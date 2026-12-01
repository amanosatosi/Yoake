using System.Globalization;

namespace Yoake.Core.Subtitles;

public sealed record AssPerspectiveLayout(AssBox Rectangle, IReadOnlyList<AssPoint> Corners)
{
    public IReadOnlyList<AssPoint> RelativePins => Corners.Select(Normalize).ToArray();
    public AssPoint Normalize(AssPoint point) =>
        new((point.X - Rectangle.Left) / Rectangle.Width, (point.Y - Rectangle.Top) / Rectangle.Height);
}

public static class AssPerspective
{
    public static bool IsAnimated(string source)
    {
        foreach (var tag in AssSyntax.Tags(source).Where(tag => tag.Name == "t"))
        {
            // A balanced transform is opaque to ordinary ASS source edits.
            // Scan just its payload to detect nested perspective instructions.
            for (var at = tag.ValueStart; at < tag.End; at++)
            {
                if (source[at] != '\\') continue;
                var name = AssTagCatalog.Match(source.AsSpan(at + 1, tag.End - at - 1));
                if (name.Length == 6 && source.AsSpan(at + 1, 6).SequenceEqual("mpersp")) return true;
            }
        }
        return false;
    }

    public static bool IsValidQuad(IReadOnlyList<AssPoint> pins)
    {
        if (pins.Count != 4 || pins.Any(p => !double.IsFinite(p.X) || !double.IsFinite(p.Y))) return false;
        var winding = 0d;
        for (var i = 0; i < 4; i++)
        {
            var a = VisualGeometry.Subtract(pins[(i + 1) % 4], pins[i]);
            var b = VisualGeometry.Subtract(pins[(i + 2) % 4], pins[(i + 1) % 4]);
            var turn = a.X * b.Y - a.Y * b.X;
            if (!double.IsFinite(turn) || Math.Abs(turn) < 1e-8 || i > 0 && Math.Sign(turn) != Math.Sign(winding)) return false;
            winding = turn;
        }
        return true;
    }

    public static string Set(string source, IReadOnlyList<AssPoint> pins)
    {
        if (!IsValidQuad(pins) || IsAnimated(source)) return source;
        var tag = @"\mpersp(" + string.Join(',', pins.SelectMany(pin => new[] { pin.X, pin.Y })
            .Select(value => value.ToString("0.#######", CultureInfo.InvariantCulture))) + ")";
        var current = AssSyntax.Tags(source).LastOrDefault(candidate => candidate.Name == "mpersp" &&
            candidate.BlockEnd < source.Length && ValidArguments(source.AsSpan(candidate.ValueStart, candidate.End - candidate.ValueStart)));
        if (current.Name is null) return "{" + tag + "}" + source;
        var end = current.End;
        while (end > current.ValueStart && char.IsWhiteSpace(source[end - 1])) end--;
        return source[..current.Start] + tag + source[end..];
    }

    private static bool ValidArguments(ReadOnlySpan<char> value)
    {
        value = value.Trim();
        if (value.Length < 2 || value[0] != '(' || value[^1] != ')') return false;
        if (value[1..^1].Trim().IsEmpty) return true;
        var fields = value[1..^1].ToString().Split(',');
        return fields.Length == 8 && fields.All(field => double.TryParse(field, NumberStyles.Float, CultureInfo.InvariantCulture, out var coordinate)
            && double.IsFinite(coordinate));
    }
}
