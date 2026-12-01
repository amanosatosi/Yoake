namespace Yoake.Core.Subtitles;

public static partial class AssVisualTags
{
    private static readonly double[] IdentityDistort = [1, 0, 1, 1, 0, 1, 0, 0];

    public static IReadOnlyList<AssPoint>? Distort(string text) => ReadDistort(text).Pins;

    private static (IReadOnlyList<AssPoint>? Pins, AssSyntaxTagSpan Tag, string[]? Fields, int Insert) ReadDistort(string text)
    {
        var values = (double[])IdentityDistort.Clone();
        AssSyntaxTagSpan current = default;
        string[]? fields = null;
        var insert = 0;
        var editable = true;
        var cursor = 0;
        foreach (var block in AssSyntax.Tags(text).Where(tag => tag.BlockEnd < text.Length).GroupBy(tag => tag.BlockStart))
        {
            if (HasDistortText(text.AsSpan(cursor, block.Key - cursor))) break;
            insert = block.First().BlockEnd;
            cursor = insert + 1;
            foreach (var tag in block)
            {
                if (tag.Name == "r")
                {
                    IdentityDistort.CopyTo(values, 0);
                    current = default;
                    fields = null;
                    editable = true;
                }
                if (tag.Name != "distort") continue;
                var argument = text.AsSpan(tag.ValueStart, tag.End - tag.ValueStart).TrimEnd();
                if (argument.Length < 2 || argument[0] != '(' || argument[^1] != ')') continue;
                var coordinates = argument[1..^1].ToString().Split(',');
                if (coordinates.Length == 7 && string.IsNullOrWhiteSpace(coordinates[6])) coordinates = coordinates[..6];
                if (coordinates.Length is not (6 or 8)) continue;
                current = tag;
                fields = coordinates;
                for (var i = 0; i < coordinates.Length; i++)
                {
                    var coordinate = coordinates[i].AsSpan().Trim();
                    if (coordinate.IsEmpty) continue;
                    var relative = coordinate[0] == '~';
                    if (!TryNumber((relative ? coordinate[1..] : coordinate).ToString(), out var value)) { editable = false; continue; }
                    values[i] = relative ? values[i] + value : value;
                }
                if (coordinates.Length == 6) values[6] = values[7] = 0;
            }
        }
        return (fields is null || !editable || values.Any(value => !double.IsFinite(value)) ? null :
            [new(values[6], values[7]), new(values[0], values[1]), new(values[2], values[3]), new(values[4], values[5])], current, fields, insert);
    }

    public static string SetDistort(string text, IReadOnlyList<AssPoint> points, int changedCorner = -1)
    {
        if (points.Count != 4) throw new ArgumentException("Four corners required.", nameof(points));
        if (points.Any(point => !double.IsFinite(point.X) || !double.IsFinite(point.Y))) return text;
        var state = ReadDistort(text);
        if (state.Fields is not null && state.Pins is null) return text;
        var fields = state.Fields is { Length: 8 } existing && changedCorner is >= 0 and < 4
            ? existing : new string[8];
        foreach (var corner in new[] { 1, 2, 3, 0 })
        {
            if (ReferenceEquals(fields, state.Fields) && corner != changedCorner) continue;
            var index = (corner + 3) % 4 * 2;
            fields[index] = points[corner].X.ToString("0.######", System.Globalization.CultureInfo.InvariantCulture);
            fields[index + 1] = points[corner].Y.ToString("0.######", System.Globalization.CultureInfo.InvariantCulture);
        }
        var value = @"\distort(" + string.Join(',', fields) + ")";
        if (state.Fields is null)
            return state.Insert == 0 ? "{" + value + "}" + text : text.Insert(state.Insert, value);
        var end = state.Tag.End;
        while (end > state.Tag.ValueStart && char.IsWhiteSpace(text[end - 1])) end--;
        return text[..state.Tag.Start] + value + text[end..];
    }

    // Mangetsu derives a shared distortion domain until the first effective
    // paint/shape change. Placement tags and whitespace stay inside that run.
    public static string DistortMeasurementSource(string text)
    {
        var style = new Dictionary<string, string>(StringComparer.Ordinal);
        var foundText = false;
        var cursor = 0;
        foreach (var block in AssSyntax.Tags(text).Where(tag => tag.BlockEnd < text.Length).GroupBy(tag => tag.BlockStart))
        {
            foundText |= HasDistortText(text.AsSpan(cursor, block.Key - cursor));
            cursor = block.First().BlockEnd + 1;
            foreach (var tag in block)
            {
                if (tag.Name is "pos" or "move" or "org" or "an" or "a" or "q" or "clip" or "iclip" ||
                    AssTagCatalog.Match(text.AsSpan(tag.Start + 1, tag.End - tag.Start - 1)).Kind == AssSyntaxKind.Unknown) continue;
                var value = text[tag.ValueStart..tag.End].Trim();
                if (foundText && (tag.Name == "r" || style.GetValueOrDefault(tag.Name) != value)) return text[..block.Key];
                if (tag.Name == "r") style.Clear();
                style[tag.Name] = value;
            }
        }
        return text;
    }

    private static bool HasDistortText(ReadOnlySpan<char> span)
    {
        for (var i = 0; i < span.Length; i++)
        {
            if (char.IsWhiteSpace(span[i])) continue;
            if (span[i] == '\\' && i + 1 < span.Length && span[i + 1] is 'N' or 'n' or 'h') { i++; continue; }
            if (span[i] == '{' && (i == 0 || span[i - 1] != '\\'))
            {
                var closing = span[(i + 1)..].IndexOf('}');
                if (closing >= 0) { i += closing + 1; continue; }
            }
            return true;
        }
        return false;
    }
}
