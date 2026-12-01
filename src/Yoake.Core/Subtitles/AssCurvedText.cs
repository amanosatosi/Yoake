using System.Globalization;

namespace Yoake.Core.Subtitles;

public static class AssCurvedText
{
    public static AssVectorPath? ReadPath(string source) => FindPath(source).Path;

    private static (AssSyntaxTagSpan Tag, AssVectorPath? Path) FindPath(string source)
    {
        foreach (var tag in AssSyntax.Tags(source).Where(tag => tag.Name == "ct" && tag.BlockEnd < source.Length))
        {
            var value = source.AsSpan(tag.ValueStart, tag.End - tag.ValueStart).TrimEnd();
            if (value.Length < 3 || value[0] != '(' || value[^1] != ')') continue;
            if (AssVectorPath.Parse(value[1..^1].ToString()) is { } path && IsUsable(path)) return (tag, path);
        }
        return default;
    }

    public static bool HasPathSource(string source) => AssSyntax.Tags(source).Any(tag => tag.Name == "ct");

    public static bool IsUsable(AssVectorPath path) => path.Commands.Count >= 2 && path.Commands[0].Kind == 'm' &&
        path.Commands.Skip(1).All(command => command.Kind is 'l' or 'b') &&
        path.Handles().All(handle => double.IsFinite(handle.Point.X) && double.IsFinite(handle.Point.Y)) &&
        path.Curves().Any(curve => curve.Start != curve.End || curve.Cubic && (curve.Start != curve.Control1 || curve.End != curve.Control2));

    public static string SetPath(string source, AssVectorPath path)
    {
        if (!IsUsable(path)) return source;
        var current = FindPath(source);
        if (current.Path is null && HasPathSource(source)) return source;
        var drawing = string.Join(' ', path.Commands.Select(command => command.Kind + " " + string.Join(' ',
            command.Points.SelectMany(point => new[] { Format(point.X), Format(point.Y) }))));
        return Write(source, current.Tag, @"\ct(" + drawing + ")");
    }

    public static AssVectorPath Arc(AssPoint start, AssPoint middle, AssPoint end)
    {
        // Convert the quadratic passing through the three handles at t=0,.5,1 to cubic form.
        var control = VisualGeometry.Subtract(VisualGeometry.Multiply(middle, 2), VisualGeometry.Lerp(start, end, 0.5));
        var path = new AssVectorPath();
        path.Append(start, false);
        path.Commands.Add(new('b', [VisualGeometry.Lerp(start, control, 2d / 3), VisualGeometry.Lerp(end, control, 2d / 3), end]));
        return path;
    }

    public static AssVectorPath Reverse(AssVectorPath path)
    {
        var reversed = new AssVectorPath();
        reversed.Append(path.Commands[^1].Points[^1], false);
        foreach (var curve in path.Curves().Reverse())
            reversed.Commands.Add(curve.Cubic ? new('b', [curve.Control2, curve.Control1, curve.Start]) : new('l', [curve.Start]));
        return reversed;
    }

    public static AssVectorPath Straighten(AssVectorPath path)
    {
        var straight = new AssVectorPath();
        straight.Append(path.Commands[0].Points[0], false);
        straight.Append(path.Commands[^1].Points[^1], false);
        return straight;
    }

    public static string RemovePath(string source) => Remove(source, "ct");

    public static double Offset(string source, string name) => AssVisualTags.Scalar(source, name, 0);
    public static string SetOffset(string source, string name, double offset)
    {
        if (name is not ("ctx" or "cty") || !double.IsFinite(offset)) return source;
        var tag = InitialTags(source).Reverse().TakeWhile(tag => tag.Name != "r").FirstOrDefault(tag => tag.Name == name);
        return Write(source, tag, "\\" + name + Format(offset));
    }

    public static int Anchor(string source, int fallback)
    {
        foreach (var tag in InitialTags(source).Reverse().TakeWhile(tag => tag.Name != "r").Reverse())
            if (tag.Name == "ctan" && int.TryParse(source.AsSpan(tag.ValueStart, tag.End - tag.ValueStart), NumberStyles.Integer,
                CultureInfo.InvariantCulture, out var anchor) && anchor is >= 1 and <= 9) return anchor;
        return fallback;
    }

    public static string SetAnchor(string source, int anchor)
    {
        if (anchor is < 0 or > 9) return source;
        if (anchor == 0) return Remove(source, "ctan");
        var tag = InitialTags(source).Reverse().TakeWhile(tag => tag.Name != "r").Reverse().FirstOrDefault(tag => tag.Name == "ctan");
        return Write(source, tag, @"\ctan" + anchor.ToString(CultureInfo.InvariantCulture));
    }

    private static string Remove(string source, string name)
    {
        foreach (var block in AssSyntax.Tags(source).Where(tag => tag.Name == name && tag.BlockEnd < source.Length)
            .GroupBy(tag => tag.BlockStart).Reverse())
        {
            var end = block.First().BlockEnd;
            foreach (var tag in block.Reverse())
            {
                source = source.Remove(tag.Start, ValueEnd(source, tag) - tag.Start);
                end = source.IndexOf('}', block.Key + 1);
            }
            if (source.AsSpan(block.Key + 1, end - block.Key - 1).IsEmpty) source = source.Remove(block.Key, end - block.Key + 1);
        }
        return source;
    }

    private static string Write(string source, AssSyntaxTagSpan tag, string value)
    {
        if (tag.Name is not null) return source[..tag.Start] + value + source[ValueEnd(source, tag)..];
        var insertion = InitialBlockEnd(source);
        return insertion == 0 ? "{" + value + "}" + source : source.Insert(insertion - 1, value);
    }

    private static int ValueEnd(string source, AssSyntaxTagSpan tag)
    {
        var end = tag.End;
        while (end > tag.ValueStart && char.IsWhiteSpace(source[end - 1])) end--;
        return end;
    }

    private static IEnumerable<AssSyntaxTagSpan> InitialTags(string source)
    {
        var end = InitialBlockEnd(source);
        return AssSyntax.Tags(source).TakeWhile(tag => tag.BlockEnd < end);
    }

    private static int InitialBlockEnd(string source)
    {
        var pointer = 0;
        var end = 0;
        while (pointer < source.Length)
        {
            if (char.IsWhiteSpace(source[pointer])) { pointer++; continue; }
            if (source[pointer] != '{') break;
            var closing = source.IndexOf('}', pointer + 1);
            if (closing < 0) break;
            pointer = end = closing + 1;
        }
        return end;
    }

    private static string Format(double value) => value.ToString("0.####", CultureInfo.InvariantCulture);
}
