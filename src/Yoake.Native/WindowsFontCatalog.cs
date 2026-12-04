using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using Microsoft.Win32;
using Yoake.Core.Fonts;

namespace Yoake.Native;

public sealed record WindowsFontSource(string? Path, byte[]? Bytes, string? Fingerprint,
    Dictionary<int, string[]> FaceAliases);
public sealed record WindowsFontInventory(string[] Families, WindowsFontSource[] Sources);

public sealed unsafe partial class WindowsFontFileResolver
{
    private sealed class CatalogInventory
    {
        public readonly HashSet<string> Families = new(FontQuery.NameComparer);
        private readonly Dictionary<string, Source> _sources = new(StringComparer.OrdinalIgnoreCase);
        private sealed record Source(string? Path, byte[]? Bytes, string? Fingerprint, Dictionary<int, HashSet<string>> Aliases);

        public void Add(string? path, int index, IEnumerable<string> names, byte[]? bytes = null)
        {
            var fingerprint = bytes is null ? null : Convert.ToHexString(SHA256.HashData(bytes));
            var key = path ?? "memory:" + fingerprint;
            if (!_sources.TryGetValue(key, out var source))
                _sources[key] = source = new(path, bytes, fingerprint, []);
            if (index < 0) return;
            if (!source.Aliases.TryGetValue(index, out var aliases))
                source.Aliases[index] = aliases = new(FontQuery.NameComparer);
            aliases.UnionWith(names.Where(name => !string.IsNullOrWhiteSpace(name) && !name.Any(char.IsControl)));
        }

        public WindowsFontInventory Export() => new(Families.ToArray(), _sources.Values.Select(source =>
            new WindowsFontSource(source.Path, source.Bytes, source.Fingerprint,
                source.Aliases.ToDictionary(item => item.Key, item => item.Value.ToArray()))).ToArray());
    }

    [SupportedOSPlatform("windows")]
    public WindowsFontInventory DiscoverInstalledFonts(CancellationToken token = default) =>
        DiscoverInstalledFonts(includeSupplemental: true, token);

    [SupportedOSPlatform("windows")]
    internal WindowsFontInventory DiscoverInstalledFonts(bool includeSupplemental, CancellationToken token = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var inventory = new CatalogInventory();
        var familyCount = ((delegate* unmanaged[Stdcall]<nint, uint>)Method(_collection, 3))(_collection);
        for (uint i = 0; i < familyCount && i < 50000; i++)
        {
            token.ThrowIfCancellationRequested();
            nint family = 0;
            try
            {
                Check(((delegate* unmanaged[Stdcall]<nint, uint, nint*, int>)Method(_collection, 4))(_collection, i, &family));
                var names = NamesAt(family, 6);
                inventory.Families.UnionWith(names);
                var fontCount = ((delegate* unmanaged[Stdcall]<nint, uint>)Method(family, 4))(family);
                for (uint j = 0; j < fontCount && j < 4096; j++)
                {
                    token.ThrowIfCancellationRequested();
                    nint font = 0, face = 0, localized = 0;
                    try
                    {
                        Check(((delegate* unmanaged[Stdcall]<nint, uint, nint*, int>)Method(family, 5))(family, j, &font));
                        Check(((delegate* unmanaged[Stdcall]<nint, nint*, int>)Method(font, 13))(font, &face));
                        if (((delegate* unmanaged[Stdcall]<nint, uint>)Method(face, 6))(face) != 0) continue;
                        int exists = 0;
                        var getNames = (delegate* unmanaged[Stdcall]<nint, uint, nint*, int*, int>)Method(font, 9);
                        var full = getNames(font, 16, &localized, &exists) >= 0 && exists != 0 ? Names(localized) : [];
                        AddFaceSources(face, inventory, names.Concat(full), token);
                    }
                    catch (Exception error) when (IsDiscoveryFailure(error)) { }
                    finally { Release(localized); Release(face); Release(font); }
                }
            }
            catch (Exception error) when (IsDiscoveryFailure(error)) { }
            finally { Release(family); }
        }

        // GDI sees fonts registered outside DirectWrite's system collection.
        // Retain source identity by file and collection index across providers.
        if (includeSupplemental)
        {
            try { DiscoverGdiSources(inventory, token); }
            catch (Exception error) when (IsDiscoveryFailure(error)) { }
            AddRegisteredFonts(inventory, perUser: false, token);
            AddRegisteredFonts(inventory, perUser: true, token);
        }
        return inventory.Export();
    }

    private static bool AddFaceSources(nint face, CatalogInventory inventory, IEnumerable<string> names,
        CancellationToken token)
    {
        var index = ((delegate* unmanaged[Stdcall]<nint, uint>)Method(face, 5))(face);
        if (index > int.MaxValue) return false;
        uint count = 0;
        var getFiles = (delegate* unmanaged[Stdcall]<nint, uint*, nint*, int>)Method(face, 4);
        if (getFiles(face, &count, null) < 0 || count is 0 or > 16) return false;
        var files = new nint[count];
        var added = false;
        try
        {
            fixed (nint* pointer = files)
                if (getFiles(face, &count, pointer) < 0) return false;
            foreach (var file in files)
            {
                token.ThrowIfCancellationRequested();
                string? path = null;
                try { path = FilePath(file); }
                catch (Exception error) when (IsDiscoveryFailure(error)) { }
                if (path is not null && File.Exists(path))
                {
                    inventory.Add(path, (int)index, names);
                    added = true;
                }
                else if (files.Length == 1)
                {
                    // Private font loaders may have streams and collection
                    // indices without an on-disk path.
                    var bytes = ReadFontStream(file, token);
                    if (bytes is { Length: > 0 })
                    {
                        inventory.Add(null, (int)index, names, bytes);
                        added = true;
                    }
                }
            }
        }
        finally { foreach (var file in files) Release(file); }
        return added;
    }

    private static byte[]? ReadFontStream(nint file, CancellationToken token)
    {
        nint loader = 0, stream = 0;
        void* key = null;
        uint keySize = 0;
        try
        {
            Check(((delegate* unmanaged[Stdcall]<nint, void**, uint*, int>)Method(file, 3))(file, &key, &keySize));
            Check(((delegate* unmanaged[Stdcall]<nint, nint*, int>)Method(file, 4))(file, &loader));
            Check(((delegate* unmanaged[Stdcall]<nint, void*, uint, nint*, int>)Method(loader, 3))(loader, key, keySize, &stream));
            ulong size = 0;
            Check(((delegate* unmanaged[Stdcall]<nint, ulong*, int>)Method(stream, 5))(stream, &size));
            if (size is 0 or > 128 * 1024 * 1024) return null;
            var bytes = new byte[(int)size];
            var read = (delegate* unmanaged[Stdcall]<nint, void**, ulong, ulong, void**, int>)Method(stream, 3);
            var release = (delegate* unmanaged[Stdcall]<nint, void*, void>)Method(stream, 4);
            for (var offset = 0; offset < bytes.Length;)
            {
                token.ThrowIfCancellationRequested();
                var length = Math.Min(1024 * 1024, bytes.Length - offset);
                void* fragment = null, context = null;
                Check(read(stream, &fragment, (ulong)offset, (ulong)length, &context));
                try
                {
                    if (fragment == null) return null;
                    new ReadOnlySpan<byte>(fragment, length).CopyTo(bytes.AsSpan(offset));
                }
                finally { release(stream, context); }
                offset += length;
            }
            return bytes;
        }
        catch (Exception error) when (IsDiscoveryFailure(error)) { return null; }
        finally { Release(stream); Release(loader); }
    }

    private static bool IsDiscoveryFailure(Exception error) => error is COMException or IOException or InvalidDataException
        or ArgumentException or InvalidOperationException or InvalidCastException or UnauthorizedAccessException
        or NotSupportedException or System.ComponentModel.Win32Exception or System.Security.SecurityException;

    [SupportedOSPlatform("windows")]
    private static void AddRegisteredFonts(CatalogInventory inventory, bool perUser, CancellationToken token)
    {
        try
        {
            var root = perUser ? Registry.CurrentUser : Registry.LocalMachine;
            using var fonts = root.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Fonts");
            if (fonts is null) return;
            var directory = perUser
                ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "Windows", "Fonts")
                : Environment.GetFolderPath(Environment.SpecialFolder.Fonts);
            foreach (var key in fonts.GetValueNames())
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    if (fonts.GetValue(key) is not string value || string.IsNullOrWhiteSpace(value)) continue;
                    var absolute = Path.IsPathFullyQualified(value) ? Path.GetFullPath(value) : Path.GetFullPath(value, directory);
                    if (File.Exists(absolute)) inventory.Add(absolute, -1, []);
                }
                catch (Exception error) when (IsDiscoveryFailure(error)) { }
            }
        }
        catch (Exception error) when (IsDiscoveryFailure(error)) { }
    }
}
