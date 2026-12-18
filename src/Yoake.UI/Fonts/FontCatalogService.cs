using System.Buffers.Binary;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Avalonia.Media;
using Avalonia.Media.Fonts;
using Yoake.Core.Fonts;
using Yoake.Core.Settings;
using Yoake.Core.Subtitles;
using Yoake.Native;

namespace Yoake.UI.Fonts;

public sealed record FontCatalogSnapshot(CatalogFamily[] Families, Dictionary<string, DateTimeOffset> Added,
    int Unreadable = 0);

/// <summary>One installed catalog per settings profile. Attachments remain scoped to their document.</summary>
public sealed class FontCatalogService
{
    private readonly string _cachePath;
    private readonly string _organizationPath;
    private readonly Lazy<Task<FontOrganization>> _loadOrganization;
    private readonly Lazy<Task<CatalogFamily[]>> _names;
    private long _lastFamilyRequest;
    private static readonly TimeSpan InventoryLifetime = TimeSpan.FromSeconds(30);
    private readonly SemaphoreSlim _scan = new(1);
    private readonly SemaphoreSlim _save = new(1);
    private readonly ConditionalWeakTable<AssDocument, DocumentFonts> _documents = new();
    private FontCatalogSnapshot? _installed;
    private DateTimeOffset _scannedAt;
    private FontOrganization? _organization;

    private static readonly Lazy<FontCatalogService> DefaultCatalog = new(() =>
    {
        var paths = ApplicationPaths.ForCurrentProcess();
        return new(paths.User, paths.Local);
    });
    public static FontCatalogService Default => DefaultCatalog.Value;

    public FontCatalogService(string directory, string? cacheDirectory = null)
    {
        _cachePath = Path.Combine(cacheDirectory ?? directory, "font-catalog-cache.json");
        _organizationPath = Path.Combine(directory, "font-organization.json");
        _loadOrganization = new(() => Task.Run(() => FontCatalogStorage.ReadOrganization(_organizationPath)));
        _names = new(() =>
        {
            Interlocked.CompareExchange(ref _lastFamilyRequest, Environment.TickCount64, 0);
            return Task.Run(ReadFamilyNames);
        });
    }

    public async Task<FontOrganization> GetOrganizationAsync()
    {
        var loaded = await _loadOrganization.Value.ConfigureAwait(false);
        return Volatile.Read(ref _organization) ?? loaded;
    }

    public async Task ChangeOrganizationAsync(Func<FontOrganization, FontOrganization> change)
    {
        await _save.WaitAsync().ConfigureAwait(false);
        try
        {
            var updated = change(await GetOrganizationAsync().ConfigureAwait(false));
            await Task.Run(() => FontCatalogStorage.WriteOrganization(_organizationPath, updated)).ConfigureAwait(false);
            Volatile.Write(ref _organization, updated);
        }
        finally { _save.Release(); }
    }

    public async Task<CatalogFamily[]> GetFamiliesAsync(AssDocument? document, CancellationToken token)
    {
        var attached = GetDocumentFontsAsync(document, token);
        var systemFonts = Volatile.Read(ref _installed)?.Families ??
            await _names.Value.WaitAsync(token).ConfigureAwait(false);
        var scriptFonts = await attached.ConfigureAwait(false);
        return scriptFonts.Length == 0 ? systemFonts : Merge(systemFonts, scriptFonts);
    }

    // The typing path can use the cheap initial family list. After that
    // list ages, refresh through the same installed snapshot used by the
    // manager and its explicit Refresh action.
    internal Task<CatalogFamily[]> GetCurrentFamiliesAsync(AssDocument? document, CancellationToken token)
    {
        var started = Volatile.Read(ref _lastFamilyRequest);
        if (started != 0 && Environment.TickCount64 - started > InventoryLifetime.TotalMilliseconds)
            return GetAnalyzedFamiliesAsync(document, token);
        return GetFamiliesAsync(document, token);
    }

    private async Task<CatalogFamily[]> GetAnalyzedFamiliesAsync(AssDocument? document, CancellationToken token) =>
        (await GetCatalogAsync(document, false, token).ConfigureAwait(false)).Families;

    public async Task<FontCatalogSnapshot> GetCatalogAsync(AssDocument? document, bool refresh, CancellationToken token)
    {
        var attached = GetDocumentFontsAsync(document, token);
        FontCatalogSnapshot snapshot;
        await _scan.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if (refresh || _installed is null || DateTimeOffset.UtcNow - _scannedAt > InventoryLifetime)
            {
                var analyzed = await Task.Run(() => ScanInstalledAsync(token), token).ConfigureAwait(false);
                Volatile.Write(ref _installed, analyzed);
                _scannedAt = DateTimeOffset.UtcNow;
                Volatile.Write(ref _lastFamilyRequest, Environment.TickCount64);
            }
            snapshot = _installed;
        }
        finally { _scan.Release(); }
        var scriptFonts = await attached.ConfigureAwait(false);
        return scriptFonts.Length == 0 ? snapshot : snapshot with { Families = Merge(snapshot.Families, scriptFonts) };
    }

    private Task<CatalogFamily[]> GetDocumentFontsAsync(AssDocument? document, CancellationToken token)
    {
        if (document is null) return Task.FromResult<CatalogFamily[]>([]);
        // Capture the immutable source on the document's owning thread.
        var state = _documents.GetOrCreateValue(document);
        if (state.Revision != document.Revision || state.Result is null || state.Result.IsCanceled || state.Result.IsFaulted)
        {
            var snapshot = document.CaptureSnapshot();
            state.Revision = document.Revision;
            state.Result = Task.Run(() => ReadAttachments(snapshot.GetAttachments(token), token), token);
        }
        return state.Result.WaitAsync(token);
    }

    private sealed class DocumentFonts
    {
        public long Revision;
        public Task<CatalogFamily[]>? Result;
    }

    private static CatalogFamily[] ReadFamilyNames()
    {
        var names = new HashSet<string>(FontQuery.NameComparer);
        try { names.UnionWith(FontManager.Current.SystemFonts.Select(family => family.Name)); }
        catch (Exception failure) when (IsFontFailure(failure)) { }
        if (OperatingSystem.IsWindows())
        {
            try
            {
                using var resolver = new WindowsFontFileResolver();
                names.UnionWith(resolver.GetGdiFamilyNames());
            }
            catch (Exception failure) when (IsFontFailure(failure)) { }
        }
        return names.Order(FontQuery.DisplayOrder).Select(name => new CatalogFamily(name, [], [])).ToArray();
    }

    private async Task<FontCatalogSnapshot> ScanInstalledAsync(CancellationToken token)
    {
        var cache = FontCatalogStorage.ReadCache(_cachePath);
        var updated = FontCatalogCache.Empty;
        var windows = GetWindowsInventory(token);
        var sources = windows?.Sources ?? (await InstalledFilesAsync(token).ConfigureAwait(false))
            .Select(path => new WindowsFontSource(path, null, null, [])).ToArray();
        var catalog = new List<CatalogFamily>();
        var unreadable = 0;
        foreach (var source in sources)
        {
            token.ThrowIfCancellationRequested();
            var path = source.Path;
            if (path is not null && Path.GetExtension(path).ToLowerInvariant() is not (".ttf" or ".otf" or ".ttc" or ".otc")) continue;
            try
            {
                var key = path ?? "memory:" + source.Fingerprint;
                var stamp = path is not null ? FontFileStamp.Read(path) : new FontFileStamp(source.Bytes!.LongLength, 0, 0);
                if (!cache.TryGet(key, stamp, out var cached))
                {
                    using Stream stream = path is not null ? OpenFile(path) : new MemoryStream(source.Bytes!, writable: false);
                    cached = new(stamp, OpenTypeMetadata.ReadCatalog(stream, token));
                    if (path is not null && FontFileStamp.Read(path) != stamp) continue;
                }
                updated.Files[key] = cached!;
                catalog.AddRange(FromFile(cached!.Faces, path, source: source));
            }
            catch (Exception failure) when (IsFontFailure(failure)) { unreadable++; }
        }

        // The platform collection can contain fonts without local files, or
        // process-private faces. Ask only that family for its own tables.
        var knownNames = catalog.SelectMany(family => family.Aliases.Prepend(family.Name)).ToHashSet(FontQuery.NameComparer);
        var platformFamilies = windows is not null
            ? windows.Families.Select(name => new CatalogFamily(name, [], []))
            : ReadFamilyNames();
        foreach (var family in platformFamilies.DistinctBy(f => f.Name, FontQuery.NameComparer))
        {
            token.ThrowIfCancellationRequested();
            if (knownNames.Contains(family.Name) || family.Name.StartsWith('@') && knownNames.Contains(family.Name[1..])) continue;
            try
            {
                var system = FontManager.Current.SystemFonts;
                var typefaces = system.TryGetFamilyTypefaces(family.Name, out var found) && found.Count != 0
                    ? found : [new Typeface(family.Name)];
                var faces = new List<CatalogFace>();
                foreach (var typeface in typefaces)
                {
                    token.ThrowIfCancellationRequested();
                    if (!system.TryGetGlyphTypeface(family.Name, typeface.Style, typeface.Weight, typeface.Stretch, out var glyph) ||
                        !IsExactFamily(glyph, family.Name)) continue;
                    var cmap = Table(glyph, "cmap");
                    var gsub = Table(glyph, "GSUB");
                    var gpos = Table(glyph, "GPOS");
                    var fingerprint = TableStamp(cmap.Span, gsub.Span, gpos.Span, glyph.GlyphCount);
                    var key = $"platform:{family.Name}/{(int)typeface.Weight}/{(int)typeface.Stretch}/{(int)typeface.Style}";
                    if (!cache.TryGet(key, fingerprint, out var cached))
                    {
                        var coverage = new OpenTypeCoverage(cmap.Span, gsub.Span, gpos.Span, glyph.GlyphCount).Classify(token);
                        var meta = new OpenTypeFaceMetadata(0, null, glyph.VariationAxes.Count > 0, [family.Name],
                            [], glyph.FaceNames.Values.ToArray(), []);
                        cached = new(fingerprint, [new(meta, (int)typeface.Weight, (int)typeface.Stretch, (int)typeface.Style, coverage)]);
                    }
                    updated.Files[key] = cached!;
                    var face = cached!.Faces.FirstOrDefault();
                    if (face is not null) faces.Add(ToFace(face));
                }
                catalog.Add(family with { Faces = faces.ToArray() });
            }
            catch (Exception failure) when (IsFontFailure(failure)) { unreadable++; catalog.Add(family); }
        }

        var families = Merge(catalog);
        var now = DateTimeOffset.UtcNow;
        var existing = new Dictionary<string, DateTimeOffset?>(cache.FirstSeen, FontQuery.NameComparer);
        foreach (var family in families)
            updated.FirstSeen[family.Name] = existing.TryGetValue(family.Name, out var first) ? first
                : existing.Count == 0 ? null : now;
        try { FontCatalogStorage.WriteCache(_cachePath, updated); }
        catch (Exception failure) when (IsFontFailure(failure)) { }
        return new(families, updated.FirstSeen.Where(item => item.Value.HasValue)
            .ToDictionary(item => item.Key, item => item.Value!.Value, FontQuery.NameComparer), unreadable);
    }

    private static ReadOnlyMemory<byte> Table(GlyphTypeface glyph, string name) =>
        glyph.PlatformTypeface.TryGetTable(new OpenTypeTag(name[0], name[1], name[2], name[3]), out var table) ? table : default;

    private static FontFileStamp TableStamp(ReadOnlySpan<byte> cmap, ReadOnlySpan<byte> gsub, ReadOnlySpan<byte> gpos, int glyphCount)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        Span<byte> sizes = stackalloc byte[16];
        BinaryPrimitives.WriteInt32LittleEndian(sizes, cmap.Length);
        BinaryPrimitives.WriteInt32LittleEndian(sizes[4..], gsub.Length);
        BinaryPrimitives.WriteInt32LittleEndian(sizes[8..], gpos.Length);
        BinaryPrimitives.WriteInt32LittleEndian(sizes[12..], glyphCount);
        hash.AppendData(sizes);
        hash.AppendData(cmap);
        hash.AppendData(gsub);
        hash.AppendData(gpos);
        Span<byte> digest = stackalloc byte[32];
        hash.GetHashAndReset(digest);
        return new(BinaryPrimitives.ReadInt64LittleEndian(digest), BinaryPrimitives.ReadInt64LittleEndian(digest[8..]),
            BinaryPrimitives.ReadInt64LittleEndian(digest[16..]));
    }

    internal static bool IsExactFamily(GlyphTypeface glyph, string name) => FontQuery.NameComparer.Equals(glyph.FamilyName, name)
        || glyph.FamilyNames.Values.Contains(name, FontQuery.NameComparer);

    // SkiaSharp reports some malformed or unsupported faces with a plain Exception.
    internal static bool IsFontFailure(Exception error) => error is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException
        or InvalidOperationException or NotSupportedException or COMException or TypeInitializationException
        or System.ComponentModel.Win32Exception or InvalidCastException || error.GetType() == typeof(Exception);

    internal static FileStream OpenFile(string path) => new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

    private static WindowsFontInventory? GetWindowsInventory(CancellationToken token)
    {
        if (!OperatingSystem.IsWindows()) return null;
        try
        {
            using var resolver = new WindowsFontFileResolver();
            return resolver.DiscoverInstalledFonts(token);
        }
        catch (Exception failure) when (IsFontFailure(failure)) { return null; }
    }

    private static async Task<string[]> InstalledFilesAsync(CancellationToken token)
    {
        try
        {
            if (!OperatingSystem.IsLinux()) return [];
            using var process = new Process
            {
                StartInfo = new("fc-list")
                {
                    ArgumentList = { "--format", "%{file}\\n" }, RedirectStandardOutput = true, UseShellExecute = false,
                    CreateNoWindow = true
                }
            };
            if (!process.Start()) return [];
            using var registration = token.Register(() =>
            {
                try { if (!process.HasExited) process.Kill(); }
                catch (Exception failure) when (IsFontFailure(failure)) { }
            });
            var files = await process.StandardOutput.ReadToEndAsync(token).ConfigureAwait(false);
            await process.WaitForExitAsync(token).ConfigureAwait(false);
            return process.ExitCode == 0 ? files.Split('\n', StringSplitOptions.RemoveEmptyEntries)
                .Distinct(StringComparer.Ordinal).ToArray() : [];
        }
        catch (Exception failure) when (IsFontFailure(failure)) { return []; }
    }

    private static CatalogFamily[] ReadAttachments(AssAttachment[] attachments, CancellationToken token)
    {
        var result = new List<CatalogFamily>();
        foreach (var attachment in attachments.Where(item => item.Kind == AssAttachmentKind.Font))
        {
            token.ThrowIfCancellationRequested();
            try
            {
                using var stream = new MemoryStream(attachment.Decode(token), writable: false);
                result.AddRange(FromFile(OpenTypeMetadata.ReadCatalog(stream, token), attachment: attachment));
            }
            catch (Exception failure) when (IsFontFailure(failure)) { }
        }
        return Merge(result);
    }

    private static IEnumerable<CatalogFamily> FromFile(OpenTypeCatalogFace[] faces, string? path = null,
        AssAttachment? attachment = null, WindowsFontSource? source = null) =>
        faces.Where(face => face.Metadata.Families.Length > 0).Select(face => new CatalogFamily(face.Metadata.Families[0],
            face.Metadata.Families.Skip(1).Concat(face.Metadata.FullNames)
                .Concat(source?.FaceAliases.GetValueOrDefault(face.Metadata.Index) ?? [])
                .Where(name => !FontQuery.NameComparer.Equals(name, face.Metadata.Families[0]))
                .Distinct(FontQuery.NameComparer).ToArray(), [ToFace(face, path, attachment, source?.Bytes)]));

    private static CatalogFace ToFace(OpenTypeCatalogFace face, string? path = null, AssAttachment? attachment = null,
        byte[]? bytes = null) =>
        new(face.Metadata.Faces.FirstOrDefault() ?? (face.Style == 0 ? "Regular" : "Italic"), face.Weight, face.Width,
            face.Style, face.Metadata.Variable, face.Coverage, path, face.Metadata.Index, attachment, bytes);

    private static CatalogFamily[] Merge(IEnumerable<CatalogFamily> installed, IEnumerable<CatalogFamily>? attached = null) =>
        installed.Concat(attached ?? []).GroupBy(f => f.Name, FontQuery.NameComparer)
            .Select(group => new CatalogFamily(group.Key, group.SelectMany(f => f.Aliases).Distinct(FontQuery.NameComparer).ToArray(),
                group.SelectMany(f => f.Faces).OrderBy(f => f.Attachment is null ? 1 : 0).ThenBy(f => f.Style)
                    .ThenBy(f => Math.Abs(f.Weight - 400)).ThenBy(f => Math.Abs(f.Width - 5)).ToArray()))
            .OrderBy(f => f.Name, FontQuery.DisplayOrder).ToArray();
}
