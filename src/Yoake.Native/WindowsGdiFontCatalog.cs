using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Yoake.Core.Fonts;

namespace Yoake.Native;

public sealed unsafe partial class WindowsFontFileResolver
{
    private const int MaxLegacyFontName = 31;

    [StructLayout(LayoutKind.Sequential)]
    private struct LogFont
    {
        public int Height, Width, Escapement, Orientation, Weight;
        public byte Italic, Underline, StrikeOut, CharSet, OutPrecision, ClipPrecision, Quality, PitchAndFamily;
        public fixed char FaceName[MaxLegacyFontName + 1];
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct EnumLogFont
    {
        public LogFont Font;
        public fixed char FullName[64];
        public fixed char Style[32];
    }

    private sealed class GdiEnumeration(CancellationToken token)
    {
        public readonly CancellationToken Token = token;
        public readonly HashSet<string> Families = new(FontQuery.NameComparer);
        public readonly List<(LogFont Font, string Family, string Full)> Faces = [];
        public Exception? Failure;
        public bool CollectFaces;
    }

    [SupportedOSPlatform("windows")]
    public string[] GetGdiFamilyNames(CancellationToken token = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return EnumerateGdi(familiesOnly: true, token).Families.ToArray();
    }

    [SupportedOSPlatform("windows")]
    private GdiEnumeration EnumerateGdi(bool familiesOnly, CancellationToken token)
    {
        var state = new GdiEnumeration(token);
        var handle = GCHandle.Alloc(state);
        try
        {
            EnsureGdiContext();
            EnumFontFamiliesW(_dc, null, &EnumGdiFont, GCHandle.ToIntPtr(handle));
            token.ThrowIfCancellationRequested();
            if (state.Failure is not null) throw state.Failure;
            if (familiesOnly) return state;
            state.CollectFaces = true;
            foreach (var family in state.Families)
            {
                token.ThrowIfCancellationRequested();
                fixed (char* name = family)
                    EnumFontFamiliesW(_dc, name, &EnumGdiFont, GCHandle.ToIntPtr(handle));
                if (state.Failure is not null) throw state.Failure;
            }
            token.ThrowIfCancellationRequested();
            return state;
        }
        finally { handle.Free(); }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int EnumGdiFont(EnumLogFont* item, nint metrics, uint type, nint context)
    {
        var state = (GdiEnumeration)GCHandle.FromIntPtr(context).Target!;
        if (state.Token.IsCancellationRequested) return 0;
        if (item is null || (type & 1) != 0) return 1; // RASTER_FONTTYPE
        try
        {
            var family = FixedName(item->Font.FaceName, MaxLegacyFontName + 1);
            if (family.Length == 0) return 1;
            if (!state.CollectFaces) state.Families.Add(family);
            else state.Faces.Add((item->Font, family, FixedName(item->FullName, 64)));
            return 1;
        }
        catch (Exception error)
        {
            state.Failure = error;
            return 0;
        }
    }

    private static string FixedName(char* name, int capacity)
    {
        var span = new ReadOnlySpan<char>(name, capacity);
        var end = span.IndexOf('\0');
        return (end >= 0 ? span[..end] : span).ToString();
    }

    [SupportedOSPlatform("windows")]
    private void DiscoverGdiSources(CatalogInventory inventory, CancellationToken token)
    {
        var gdi = EnumerateGdi(familiesOnly: false, token);
        inventory.Families.UnionWith(gdi.Families);
        var resolved = new HashSet<(string Family, string Face, int Weight, byte Italic)>();
        foreach (var (font, family, full) in gdi.Faces.DistinctBy(item => (
            item.Family.ToUpperInvariant(), item.Full.ToUpperInvariant(), item.Font.Weight, item.Font.Italic, item.Font.CharSet)))
        {
            token.ThrowIfCancellationRequested();
            var identity = (family.ToUpperInvariant(), full.ToUpperInvariant(), font.Weight, font.Italic);
            if (resolved.Contains(identity)) continue;
            try
            {
                // Match by enumerated full name first. GDI may expose two
                // faces with equal weight and style in the same family.
                var logfont = font;
                logfont.Height = -16;
                logfont.Width = 0;
                var name = full.Length == 0 ? family : full;
                if (TryAddGdiFace(logfont, name, family, requireAlternate: false, inventory, token) ||
                    !FontQuery.NameComparer.Equals(name, family) &&
                    TryAddGdiFace(logfont, family, name, requireAlternate: true, inventory, token))
                    resolved.Add(identity);
            }
            catch (Exception error) when (IsDiscoveryFailure(error)) { }
        }
    }

    [SupportedOSPlatform("windows")]
    private bool TryAddGdiFace(LogFont logfont, string request, string alternate, bool requireAlternate, CatalogInventory inventory,
        CancellationToken token)
    {
        var requested = request.AsSpan(0, Math.Min(request.Length, MaxLegacyFontName));
        var buffer = new Span<char>(logfont.FaceName, MaxLegacyFontName + 1);
        buffer.Clear();
        requested.CopyTo(buffer);
        var hfont = CreateFontIndirectW(&logfont);
        if (hfont == 0) return false;
        nint previous = 0, face = 0;
        try
        {
            previous = SelectObject(_dc, hfont);
            if (previous is 0 or -1) return false;
            var selected = GetSelectedGdiName();
            face = CreateFaceFromSelectedHdc();
            Dictionary<int, List<string>> names;
            try { names = FaceNames(face); }
            catch (InvalidDataException) { names = []; }
            var aliases = names.Where(entry => entry.Key is 1 or 4 or 6 or 16 or 21)
                .SelectMany(entry => entry.Value).Distinct(FontQuery.NameComparer).ToArray();
            var isExact = aliases.Contains(request, FontQuery.NameComparer)
                || selected.AsSpan().Equals(request.AsSpan(), StringComparison.OrdinalIgnoreCase);
            if (!isExact) return false;
            // When retrying by family, require the enumerated full alias to
            // distinguish a real face from GDI's numerically closest member.
            if (requireAlternate && !aliases.Contains(alternate, FontQuery.NameComparer) &&
                !selected.Equals(alternate, StringComparison.OrdinalIgnoreCase))
                return false;
            return AddFaceSources(face, inventory, aliases.Append(request).Append(alternate), token);
        }
        finally
        {
            Release(face);
            if (previous is not (0 or -1)) SelectObject(_dc, previous);
            DeleteObject(hfont);
        }
    }

    [LibraryImport("gdi32.dll")]
    private static partial int EnumFontFamiliesW(nint hdc, char* family,
        delegate* unmanaged[Stdcall]<EnumLogFont*, nint, uint, nint, int> callback, nint context);

    [LibraryImport("gdi32.dll")]
    private static partial nint CreateFontIndirectW(LogFont* font);
}

