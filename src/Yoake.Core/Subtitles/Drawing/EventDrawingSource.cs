using System.Globalization;

namespace Yoake.Core.Subtitles.Drawing;

public sealed record EventDrawingTarget(DrawingFormat Format, int Scale, int Start, int End,
    AssSyntaxTagSpan? StartMode = null, AssSyntaxTagSpan? EndMode = null)
{
    public string Path(string source) => source[Start..End];
}

public static class EventDrawingSource
{
    public static IReadOnlyList<EventDrawingTarget> Find(string source)
    {
        var targets = new List<EventDrawingTarget>();
        var tags = AssSyntax.Tags(source).ToLookup(tag => tag.BlockStart);
        var format = DrawingFormat.Legacy;
        var scale = 0;
        var start = 0;
        var lastGeometryEnd = 0;
        AssSyntaxTagSpan? modeTag = null;

        void EndModern(AssSyntaxTagSpan? endTag)
        {
            if (lastGeometryEnd > start) targets.Add(new(format, 1, start, lastGeometryEnd, modeTag, endTag));
        }
        for (var position = 0; position < source.Length;)
        {
            if (source[position] == '{')
            {
                var close = source.IndexOf('}', position + 1);
                if (close < 0) break;
                foreach (var tag in tags[position])
                {
                    if (tag.Name is "clip" or "iclip" && Clip(source, tag) is { } clip) targets.Add(clip);
                    if (tag.Name is "draw" or "p" &&
                        int.TryParse(source.AsSpan(tag.ValueStart, tag.End - tag.ValueStart), NumberStyles.Integer,
                            CultureInfo.InvariantCulture, out var value))
                    {
                        if (tag.Name == "draw" && value == 1 && format != DrawingFormat.Modern)
                        {
                            format = DrawingFormat.Modern;
                            scale = 1;
                            modeTag = tag;
                            start = lastGeometryEnd = close + 1;
                        }
                        else if (format == DrawingFormat.Modern && (tag.Name == "draw" && value == 0 ||
                            tag.Name == "p" && value > 0))
                        {
                            EndModern(tag.Name == "draw" ? tag : null);
                            format = DrawingFormat.Legacy;
                            scale = tag.Name == "p" ? value : 0;
                            modeTag = tag;
                        }
                        else if (format == DrawingFormat.Legacy && tag.Name == "p")
                        {
                            scale = value;
                            modeTag = tag;
                        }
                    }
                }
                position = close + 1;
                continue;
            }

            var next = position;
            while (next < source.Length && source[next] != '{')
                next += source[next] == '\\' && next + 1 < source.Length && source[next + 1] is '{' or '}' ? 2 : 1;
            if (format == DrawingFormat.Modern && !source.AsSpan(position, next - position).Trim().IsEmpty)
                lastGeometryEnd = next;
            if (format == DrawingFormat.Legacy && scale is > 0 and <= 30 &&
                !source.AsSpan(position, next - position).Trim().IsEmpty)
            {
                var open = modeTag?.BlockEnd + 1 == position ? modeTag : null;
                AssSyntaxTagSpan? end = null;
                if (open.HasValue)
                    foreach (var tag in tags[next])
                        if (tag.Name == "p" && source.AsSpan(tag.ValueStart, tag.End - tag.ValueStart).Trim().SequenceEqual("0"))
                        { end = tag; break; }
                targets.Add(new(format, scale, position, next, open, end));
            }
            position = next;
        }
        if (format == DrawingFormat.Modern) EndModern(null);
        return targets.OrderBy(target => target.Start).ToArray();
    }

    private static EventDrawingTarget? Clip(string source, AssSyntaxTagSpan tag)
    {
        var start = tag.ValueStart;
        var end = tag.End;
        while (start < end && char.IsWhiteSpace(source[start])) start++;
        while (end > start && char.IsWhiteSpace(source[end - 1])) end--;
        if (end - start < 3 || source[start] != '(' || source[end - 1] != ')') return null;
        start++; end--;
        var scale = 1;
        var comma = source.IndexOf(',', start, end - start);
        if (comma >= 0)
        {
            if (!int.TryParse(source.AsSpan(start, comma - start), NumberStyles.Integer, CultureInfo.InvariantCulture, out scale) ||
                scale is < 1 or > 30) return null;
            start = comma + 1;
        }
        var path = source.AsSpan(start, end - start).TrimStart();
        if (path.IsEmpty || path[0] is not ('m' or 'n')) return null;
        return new(tag.Name == "clip" ? DrawingFormat.Clip : DrawingFormat.InverseClip, scale, start, end);
    }

    public static string Replace(string original, EventDrawingTarget target, VectorDrawing drawing)
    {
        var path = VectorDrawingSource.Serialize(drawing).ReplaceLineEndings(" ");
        if (target.Format == drawing.Format) return original[..target.Start] + path + original[target.End..];
        if (target.StartMode is not { } start || target.EndMode is not { } end)
            throw new InvalidOperationException("Conversion requires an explicit opening and closing tag around this drawing.");
        var modern = drawing.Format == DrawingFormat.Modern;
        var startTag = modern ? "\\draw1" : "\\p1";
        var endTag = modern ? "\\draw0" : "\\p0";
        return original[..start.Start] + startTag + original[start.End..target.Start] + path +
            original[target.End..end.Start] + endTag + original[end.End..];
    }

    public static string Insert(string original, int position, VectorDrawing drawing)
    {
        if (position < 0 || position > original.Length) throw new ArgumentOutOfRangeException(nameof(position));
        var token = AssSyntax.Tokenize(original).FirstOrDefault(token => token.Start <= position && position < token.Start + token.Length);
        if (position != original.Length && token.Kind is not (AssSyntaxKind.Text or AssSyntaxKind.Escape) ||
            position < original.Length && char.IsLowSurrogate(original[position]) ||
            token.Kind == AssSyntaxKind.Escape && position != token.Start ||
            Find(original).Any(target => !target.Format.IsVectorClip() && target.Start <= position && position <= target.End))
            throw new InvalidOperationException("Place the text caret in ordinary dialogue outside an existing drawing or override.");
        var source = VectorDrawingSource.Serialize(drawing).ReplaceLineEndings(" ");
        var insertion = drawing.Format switch
        {
            DrawingFormat.Modern => "{\\draw1}" + source + "{\\draw0}",
            DrawingFormat.Legacy => "{\\p" + drawing.Scale.ToString(CultureInfo.InvariantCulture) + "}" + source + "{\\p0}",
            DrawingFormat.Clip => "{\\clip(" + source + ")}",
            DrawingFormat.InverseClip => "{\\iclip(" + source + ")}",
            _ => throw new InvalidOperationException()
        };
        return original.Insert(position, insertion);
    }

    private static bool IsVectorClip(this DrawingFormat format) => format is DrawingFormat.Clip or DrawingFormat.InverseClip;
}
