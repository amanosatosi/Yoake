using System.Globalization;

namespace Yoake.Core.Subtitles;

public readonly record struct AssTransformColorScope(int Start, int End);

public static class AssTransformColors
{
    public static AssTransformColorScope? Resolve(string text, int start, int end)
    {
        var left = ScopeAt(text, Math.Min(start, end));
        var right = start == end ? left : ScopeAt(text, Math.Max(start, end));
        if (left != right) throw new ArgumentException("Select one transformation segment to edit its colors.");
        return left;
    }

    private static AssTransformColorScope? ScopeAt(string text, int caret)
    {
        IEnumerable<AssSyntaxTagSpan> tags = AssSyntax.Tags(text);
        (int Start, int End)? payload = null;
        for (var depth = 0; ; depth++)
        {
            var transform = tags.FirstOrDefault(tag => tag.Name == "t" && caret > tag.ValueStart && caret <= tag.End);
            if (transform.Name is null) break;
            if (depth == 64) throw new ArgumentException("The transformation is nested too deeply to edit.");
            var open = transform.ValueStart;
            while (open < transform.End && char.IsWhiteSpace(text[open])) open++;
            if (open == transform.End || text[open] != '(' || caret <= open) break;
            var nesting = 1;
            var close = open + 1;
            for (; close < transform.End; close++)
            {
                if (text[close] == '(') nesting++;
                else if (text[close] == ')' && --nesting == 0) break;
            }
            if (close == transform.End || transform.BlockEnd == text.Length)
                throw new ArgumentException("Close the transformation and override block before editing its colors.");
            if (caret > close) break;
            var body = open + 1;
            while (body < close && text[body] != '\\') body++;
            if (body == close)
            {
                var prefix = text.AsSpan(open + 1, close - open - 1).Trim();
                if (!prefix.IsEmpty && prefix[^1] != ',')
                    throw new ArgumentException("Add a comma after the transformation timing before inserting colors.");
            }
            payload = (body, close);
            tags = AssSyntax.TagsInRange(text, body, close, transform.BlockStart, transform.BlockEnd);
        }
        if (payload is not { } span) return null;
        var start = span.Start;
        var end = span.End;
        foreach (var divider in tags.Where(tag => tag.Name == "N"))
        {
            if (divider.Start >= caret) { end = divider.Start; break; }
            start = Math.Min(end, divider.Start + 2);
        }
        return new(start, end);
    }

    public static AssColor Read(string text, AssTransformColorScope scope, int channel, AssColor fallback)
    {
        var prefix = Channel(channel);
        var result = fallback;
        foreach (var tag in AssSyntax.TagsInRange(text, scope.Start, scope.End, scope.Start, scope.End))
        {
            if (!AssColor.TryParse(text[tag.ValueStart..tag.End], out var color)) continue;
            if (tag.Name == prefix + "c" || channel == 1 && tag.Name == "c")
                result = color with { Transparency = result.Transparency };
            else if (tag.Name == prefix + "a" || tag.Name == "alpha")
                result = result with { Transparency = color.Red };
        }
        return result;
    }

    public static AssTextEdit Apply(string text, int start, int end, int channel, AssColor color)
    {
        var scope = Resolve(text, start, end) ?? throw new ArgumentException("Place the caret inside a transformation.");
        var tags = AssSyntax.TagsInRange(text, scope.Start, scope.End, scope.Start, scope.End).ToArray();
        var original = text;
        var prefix = Channel(channel);
        var rgb = tags.LastOrDefault(tag => tag.Name == prefix + "c" || channel == 1 && tag.Name == "c");
        var alpha = tags.LastOrDefault(tag => tag.Name == prefix + "a");
        var globalAlpha = tags.LastOrDefault(tag => tag.Name == "alpha").Start;
        var missing = "";
        var replacements = new List<(int Start, int End, string Value)>(3);
        Add(rgb, "c", color.RgbOverride);
        Add(alpha.Start >= globalAlpha ? alpha : default, "a", color.AlphaOverride);
        if (missing.Length > 0) replacements.Insert(0, (scope.End, scope.End, missing));
        foreach (var item in replacements.OrderByDescending(item => item.Start))
        {
            text = text[..item.Start] + item.Value + text[item.End..];
            start = Map(start, item.Start, item.End, item.Value.Length);
            end = Map(end, item.Start, item.End, item.Value.Length);
        }
        return new(text, start, end);

        void Add(AssSyntaxTagSpan tag, string kind, string value)
        {
            if (tag.Name is null) { missing += "\\" + prefix + kind + value; return; }
            var left = tag.ValueStart;
            var right = tag.End;
            while (left < right && char.IsWhiteSpace(original[left])) left++;
            while (right > left && char.IsWhiteSpace(original[right - 1])) right--;
            replacements.Add((left, right, value));
        }
    }

    public static AssTextEdit InsertValue(string text, int start, int end, AssColor color)
    {
        var bounds = StringInfo.ParseCombiningCharacters(text);
        var first = Math.Clamp(Math.Min(start, end), 0, text.Length);
        var last = Math.Clamp(Math.Max(start, end), 0, text.Length);
        if (first < text.Length) first = bounds.LastOrDefault(value => value <= first);
        if (start == end) last = first;
        else last = bounds.FirstOrDefault(value => value >= last, text.Length);
        if (text.AsSpan(first, last - first).IndexOfAny('{', '}', '\\') >= 0)
            throw new ArgumentException("Select only the color value or place the caret where the value belongs.");
        var value = color.RgbOverride;
        var caret = first + value.Length;
        return new(text[..first] + value + text[last..], caret, caret);
    }

    private static string Channel(int channel) => channel is >= 1 and <= 5
        ? ((char)('0' + channel)).ToString() : throw new ArgumentOutOfRangeException(nameof(channel));

    private static int Map(int index, int left, int right, int length) =>
        index < left ? index : index < right ? left + Math.Min(index - left, length) : index + length - (right - left);
}
