using System.Buffers.Binary;
using System.Globalization;
using System.Text;

namespace Yoake.Core.Fonts;

public sealed record FontCoverage(string[] Scripts, string[] Languages)
{
    public static readonly FontCoverage Unknown = new([], []);

    public static FontCoverage Classify(Func<int, bool> hasGlyph, Func<string, bool> canShape,
        CancellationToken token = default)
    {
        var languages = new List<string>();
        var scripts = new HashSet<string>(StringComparer.Ordinal);
        foreach (var orthography in FontOrthographies.All)
        {
            token.ThrowIfCancellationRequested();
            if (!orthography.Scripts.All(canShape) || !orthography.Ranges.All(range => Covers(range, hasGlyph)))
                continue;
            languages.Add(orthography.Tag);
            scripts.UnionWith(orthography.Scripts);
        }
        return new(scripts.Order(StringComparer.Ordinal).ToArray(), languages.ToArray());
    }

    private static bool Covers((int First, int Last) range, Func<int, bool> hasGlyph)
    {
        for (var scalar = range.First; scalar <= range.Last; scalar++)
            if (!hasGlyph(scalar)) return false;
        return true;
    }
}

public sealed record FontOrthography(string Tag, string[] Scripts, (int First, int Last)[] Ranges);

public static class FontOrthographies
{
    private static readonly Lazy<(Dictionary<string, string> Scripts, FontOrthography[] Languages)> Data = new(Load);

    public static IReadOnlyList<FontOrthography> All => Data.Value.Languages;
    public static IReadOnlyDictionary<string, string> ScriptNames => Data.Value.Scripts;

    public static string LanguageName(string tag)
    {
        if (tag is "zh-cn" or "zh-sg" or "zh-tw" or "zh-hk" or "zh-mo")
            return tag is "zh-cn" or "zh-sg" ? $"Chinese, Simplified ({tag})" : $"Chinese, Traditional ({tag})";
        try
        {
            var name = CultureInfo.GetCultureInfo(tag).DisplayName;
            return name.Equals(tag, StringComparison.OrdinalIgnoreCase) ? tag : $"{name} ({tag})";
        }
        catch (CultureNotFoundException) { return tag; }
    }

    private static (Dictionary<string, string>, FontOrthography[]) Load()
    {
        using var stream = typeof(FontOrthographies).Assembly.GetManifestResourceStream("Yoake.FontOrthographies")!;
        using var reader = new StreamReader(stream);
        var scripts = new Dictionary<string, string>(StringComparer.Ordinal);
        var orthographies = new List<FontOrthography>();
        while (reader.ReadLine() is { } line)
        {
            if (line.StartsWith('#')) continue;
            var cells = line.Split('\t');
            if (line.StartsWith('@'))
            {
                scripts.Add(cells[0][1..], cells[1]);
                continue;
            }
            var ranges = cells[2].Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(range =>
            {
                var ends = range.Split('-');
                return (Convert.ToInt32(ends[0], 16), Convert.ToInt32(ends[^1], 16));
            }).ToList();
            // fc-lang's Burmese set omits encoding-critical virama, asat and medials.
            // Require the Unicode values used by standard Burmese shaping sequences.
            if (cells[0] == "my") ranges.AddRange([(0x102B, 0x102B), (0x1036, 0x103E)]);
            orthographies.Add(new(cells[0], cells[1].Split(',', StringSplitOptions.RemoveEmptyEntries), ranges.ToArray()));
        }
        return (scripts, orthographies.ToArray());
    }
}

/// <summary>Unicode cmap access for installed and script-attached OpenType faces.</summary>
public sealed class OpenTypeCoverage
{
    private readonly byte[][] _maps;
    private readonly HashSet<string> _substitution;
    private readonly HashSet<string> _positioning;
    private readonly int _glyphCount;
    private readonly bool _myanmarShaping;
    private enum LayoutFeature { Any, MyanmarSyllables, Composition, Marks }

    public OpenTypeCoverage(ReadOnlySpan<byte> cmap, ReadOnlySpan<byte> gsub, ReadOnlySpan<byte> gpos,
        int glyphCount = 65536)
    {
        var maps = new List<byte[]>();
        if (cmap.Length >= 4)
        {
            var count = U16(cmap, 2);
            for (var i = 0; i < count && 4 + i * 8 <= cmap.Length - 8; i++)
            {
                var record = 4 + i * 8;
                var platform = U16(cmap, record);
                var encoding = U16(cmap, record + 2);
                if (platform != 0 && (platform != 3 || encoding is not (1 or 10))) continue;
                var offset = U32(cmap, record + 4);
                if (offset > cmap.Length - 4) continue;
                var table = cmap[(int)offset..];
                var format = U16(table, 0);
                var length = format switch
                {
                    4 => U16(table, 2),
                    12 or 13 when table.Length >= 16 => U32(table, 4),
                    _ => 0u
                };
                if (length < 16 || length > table.Length) continue;
                var map = table[..(int)length].ToArray();
                if (!maps.Any(previous => previous.AsSpan().SequenceEqual(map))) maps.Add(map);
            }
        }
        _maps = maps.OrderBy(map => U16(map, 0) == 4).ToArray();
        _glyphCount = glyphCount;
        _substitution = LayoutScripts(gsub);
        _positioning = LayoutScripts(gpos);
        if (_substitution.Contains("mymr") || _substitution.Contains("mym2"))
        {
            var syllables = LayoutScripts(gsub, LayoutFeature.MyanmarSyllables);
            _myanmarShaping = syllables.Contains("mym2") || syllables.Contains("mymr");
            if (!_myanmarShaping)
            {
                // Some Unicode Myanmar families use ccmp and mark positioning
                // under the original mymr shaper rather than Indic feature tags.
                var composition = LayoutScripts(gsub, LayoutFeature.Composition);
                var marks = LayoutScripts(gpos, LayoutFeature.Marks);
                _myanmarShaping = composition.Any(tag => tag is "mymr" or "mym2" && marks.Contains(tag));
            }
        }
    }

    public FontCoverage Classify(CancellationToken token = default) => FontCoverage.Classify(HasGlyph, CanShape, token);

    public bool HasGlyph(int scalar)
    {
        if (!Rune.IsValid(scalar)) return false;
        foreach (var map in _maps)
        {
            var format = U16(map, 0);
            // Use the preferred Unicode subtable. Format 4 can supplement a
            // non-BMP table that deliberately leaves part of the BMP unmapped.
            var glyph = format == 4 ? BmpGlyph(map, scalar) : GroupGlyph(map, scalar, format == 13);
            if (glyph > 0 && glyph < _glyphCount) return true;
        }
        return false;
    }

    public bool CanShape(string script)
    {
        if (script == "Mymr")
            return _myanmarShaping;
        return script switch
        {
            "Arab" => HasLayout("arab"),
            "Beng" => HasLayout("bng2", "beng"),
            "Deva" => HasLayout("dev2", "deva"),
            "Gujr" => HasLayout("gjr2", "gujr"),
            "Guru" => HasLayout("gur2", "guru"),
            "Knda" => HasLayout("knd2", "knda"),
            "Khmr" => HasLayout("khmr"),
            "Mlym" => HasLayout("mlm2", "mlym"),
            "Orya" => HasLayout("ory2", "orya"),
            "Sinh" => HasLayout("sinh"),
            "Taml" => HasLayout("tml2", "taml"),
            "Telu" => HasLayout("tel2", "telu"),
            "Tibt" => HasLayout("tibt"),
            _ => true
        };
    }

    private bool HasLayout(string tag, string? legacy = null) => _substitution.Contains(tag) || _positioning.Contains(tag)
        || legacy is not null && (_substitution.Contains(legacy) || _positioning.Contains(legacy));

    private static uint BmpGlyph(ReadOnlySpan<byte> map, int scalar)
    {
        if (scalar > 0xFFFF) return 0;
        var count = U16(map, 6) / 2;
        if (count == 0 || 16 + 8 * count > map.Length) return 0;
        var first = 0;
        var last = count - 1;
        while (first <= last)
        {
            var i = (first + last) / 2;
            var end = U16(map, 14 + 2 * i);
            var start = U16(map, 16 + 2 * count + 2 * i);
            if (scalar > end) { first = i + 1; continue; }
            if (scalar < start) { last = i - 1; continue; }
            var delta = U16(map, 16 + 4 * count + 2 * i);
            var rangePosition = 16 + 6 * count + 2 * i;
            var rangeOffset = U16(map, rangePosition);
            if (rangeOffset == 0) return (ushort)(scalar + delta);
            var address = rangePosition + rangeOffset + (scalar - start) * 2;
            if (address > map.Length - 2) return 0;
            var glyph = U16(map, address);
            return glyph == 0 ? 0u : (ushort)(glyph + delta);
        }
        return 0;
    }

    private static uint GroupGlyph(ReadOnlySpan<byte> map, int scalar, bool constant)
    {
        var count = U32(map, 12);
        if (count > (map.Length - 16) / 12) return 0;
        var first = 0;
        var last = (int)count - 1;
        while (first <= last)
        {
            var i = (first + last) / 2;
            var offset = 16 + 12 * i;
            var start = U32(map, offset);
            var end = U32(map, offset + 4);
            if (scalar > end) { first = i + 1; continue; }
            if (scalar < start) { last = i - 1; continue; }
            var glyph = U32(map, offset + 8);
            var result = (ulong)glyph + (constant ? 0 : (uint)scalar - start);
            return result <= ushort.MaxValue ? (uint)result : 0;
        }
        return 0;
    }

    private static HashSet<string> LayoutScripts(ReadOnlySpan<byte> table, LayoutFeature scope = LayoutFeature.Any)
    {
        var scripts = new HashSet<string>(StringComparer.Ordinal);
        if (table.Length < 10 || U16(table, 0) != 1) return scripts;
        var offset = U16(table, 4);
        var features = U16(table, 6);
        var lookups = U16(table, 8);
        if (offset == 0 || offset > table.Length - 2 || features == 0 || features > table.Length - 2 ||
            lookups == 0 || lookups > table.Length - 2) return scripts;
        var count = U16(table, offset);
        for (var i = 0; i < count; i++)
        {
            var record = offset + 2 + i * 6;
            if (record > table.Length - 6) break;
            var definition = offset + U16(table, record + 4);
            if (definition > table.Length - 4) continue;
            var standard = U16(table, definition);
            var languages = U16(table, definition + 2);
            var found = standard != 0 && HasFeatures(table, definition + standard, features, lookups, scope);
            for (var j = 0; j < languages && !found; j++)
            {
                var language = definition + 4 + j * 6;
                if (language > table.Length - 6) break;
                found = HasFeatures(table, definition + U16(table, language + 4), features, lookups, scope);
            }
            if (found) scripts.Add(Encoding.ASCII.GetString(table.Slice(record, 4)));
        }
        return scripts;
    }

    private static bool HasFeatures(ReadOnlySpan<byte> table, int language, int features, int lookups, LayoutFeature scope)
    {
        if (language > table.Length - 6) return false;
        var required = U16(table, language + 2);
        var count = U16(table, language + 4);
        if (count > (table.Length - language - 6) / 2) return false;
        for (var i = -1; i < count; i++)
        {
            var index = i == -1 ? required : U16(table, language + 6 + i * 2);
            var record = features + 2 + index * 6;
            if (index >= U16(table, features) || record > table.Length - 6) continue;
            // A script tag attached only to generic alternates or local forms
            // does not establish that legacy-encoded glyphs can form syllables.
            var tag = U32(table, record);
            var relevant = scope switch
            {
                LayoutFeature.MyanmarSyllables => tag is 0x61627673 or 0x626C7766 or 0x626C7773 or 0x70726566
                    or 0x70726573 or 0x70737466 or 0x70737473 or 0x72706866, // abvs/blwf/blws/pref/pres/pstf/psts/rphf
                LayoutFeature.Composition => tag == 0x63636D70, // ccmp
                LayoutFeature.Marks => tag is 0x6D61726B or 0x6D6B6D6B, // mark/mkmk
                _ => true
            };
            if (!relevant) continue;
            var definition = features + U16(table, record + 4);
            if (definition > table.Length - 6 || U16(table, definition + 2) == 0) continue;
            if (U16(table, definition + 4) < U16(table, lookups)) return true;
        }
        return false;
    }

    private static ushort U16(ReadOnlySpan<byte> bytes, int offset) => BinaryPrimitives.ReadUInt16BigEndian(bytes[offset..]);
    private static uint U32(ReadOnlySpan<byte> bytes, int offset) => BinaryPrimitives.ReadUInt32BigEndian(bytes[offset..]);
}
