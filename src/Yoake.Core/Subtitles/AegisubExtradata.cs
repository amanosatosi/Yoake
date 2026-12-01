using System.Globalization;

namespace Yoake.Core.Subtitles;

internal static class AegisubExtradata
{
    internal const string Section = "[Aegisub Extradata]";
    internal const string FoldKey = "_aegi_folddata";
    internal readonly record struct Reference(uint Id, string Digits);
    internal sealed record Entry(uint Id, string EncodedKey, string EncodedValue)
    {
        public bool IsFold => DecodeAscii(EncodedKey) == FoldKey;
        public string Serialize() => "Data: " + Id.ToString(CultureInfo.InvariantCulture) + "," + EncodedKey + "," + EncodedValue;
    }

    internal static bool TryPrefix(string text, out int length)
    {
        length = 0;
        if (!text.StartsWith("{=", StringComparison.Ordinal)) return false;
        var index = 1;
        while (index < text.Length && text[index] == '=')
        {
            var start = ++index;
            while (index < text.Length && char.IsAsciiDigit(text[index])) index++;
            if (!uint.TryParse(text.AsSpan(start, index - start), NumberStyles.None, CultureInfo.InvariantCulture, out _)) return false;
        }
        if (index >= text.Length || text[index] != '}') return false;
        length = index + 1;
        return true;
    }

    internal static IEnumerable<Reference> References(string prefix)
    {
        if (prefix.Length == 0) yield break;
        foreach (var value in prefix[2..^1].Split('='))
            yield return new(uint.Parse(value, NumberStyles.None, CultureInfo.InvariantCulture), value);
    }

    internal static string Prefix(IEnumerable<string> digits)
    {
        var values = string.Join('=', digits);
        return values.Length == 0 ? "" : "{=" + values + "}";
    }

    internal static Entry? Parse(string text)
    {
        if (!text.StartsWith("Data:", StringComparison.OrdinalIgnoreCase)) return null;
        var parts = text[5..].Split(',', 3);
        if (parts.Length != 3 || parts[1].Length == 0 || parts[2].Length == 0 ||
            !uint.TryParse(parts[0].Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var id)) return null;
        return new(id, parts[1], parts[2]);
    }

    internal static string DecodeAscii(string encoded)
    {
        if (!encoded.Contains('#')) return encoded;
        var output = new System.Text.StringBuilder(encoded.Length);
        for (var index = 0; index < encoded.Length; index++)
        {
            if (encoded[index] == '#' && index + 2 < encoded.Length && byte.TryParse(encoded.AsSpan(index + 1, 2),
                NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var value))
            { output.Append((char)value); index += 2; }
            else output.Append(encoded[index]);
        }
        return output.ToString();
    }
}

public sealed partial class AssDocument
{
    private LineFoldIndex? _lineFolds;
    private HashSet<AssEvent> _foldOpeners = [];
    public LineFoldIndex LineFolds
    {
        get
        {
            if (_lineFolds is not null) return _lineFolds;
            _lineFolds = LineFoldIndex.Read(this);
            var previous = _foldOpeners;
            _foldOpeners = _lineFolds.Folds.Select(fold => fold.First).ToHashSet();
            foreach (var row in previous) if (!_foldOpeners.Contains(row)) row.ShowFold(null);
            foreach (var fold in _lineFolds.Folds) fold.First.ShowFold(fold);
            return _lineFolds;
        }
    }

    internal Dictionary<uint,AegisubExtradata.Entry> Extradata()
    {
        var entries = new Dictionary<uint,AegisubExtradata.Entry>();
        var inside = false;
        foreach (var line in Source)
        {
            if (line.IsSectionHeader) inside = line.Raw.Trim().Equals(AegisubExtradata.Section, StringComparison.OrdinalIgnoreCase);
            else if (inside && AegisubExtradata.Parse(line.Raw) is { } entry) entries.TryAdd(entry.Id, entry);
        }
        return entries;
    }

    internal void AddExtradata(IReadOnlyList<AegisubExtradata.Entry> entries)
    {
        if (entries.Count == 0) return;
        var index = Source.FindLastIndex(line => line.IsSectionHeader && line.Raw.Trim().Equals(AegisubExtradata.Section, StringComparison.OrdinalIgnoreCase));
        if (index < 0)
        {
            Terminate();
            Source.Add(new(AegisubExtradata.Section, _newline, IsSectionHeader: true));
            index = Source.Count - 1;
        }
        index++;
        while (index < Source.Count && !Source[index].IsSectionHeader) index++;
        if (Source[index - 1].Ending.Length == 0) Source[index - 1] = Source[index - 1] with { Ending = _newline };
        Source.InsertRange(index, entries.Select(entry => new SourceLine(entry.Serialize(), _newline)));
        _lineFolds = null;
        Touch();
    }

    internal void RemoveFoldData(IReadOnlySet<uint> ids)
    {
        if (ids.Count == 0) return;
        var inside = false;
        for (var index = 0; index < Source.Count;)
        {
            var line = Source[index];
            if (line.IsSectionHeader) inside = line.Raw.Trim().Equals(AegisubExtradata.Section, StringComparison.OrdinalIgnoreCase);
            if (inside && AegisubExtradata.Parse(line.Raw) is { IsFold: true } entry && ids.Contains(entry.Id)) Source.RemoveAt(index);
            else index++;
        }
        _lineFolds = null;
        Touch();
    }
}
