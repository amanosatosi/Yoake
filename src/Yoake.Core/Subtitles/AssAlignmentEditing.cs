namespace Yoake.Core.Subtitles;

[Flags]
public enum AlignmentDirections { None = 0, Left = 1, Right = 2, Up = 4, Down = 8 }

public static class AssAlignmentEditing
{
    public static int FromDirections(AlignmentDirections directions)
    {
        var horizontal = directions & (AlignmentDirections.Left | AlignmentDirections.Right);
        var vertical = directions & (AlignmentDirections.Up | AlignmentDirections.Down);
        if (horizontal == (AlignmentDirections.Left | AlignmentDirections.Right) ||
            vertical == (AlignmentDirections.Up | AlignmentDirections.Down)) return 5;
        var center = vertical == AlignmentDirections.Up ? 8 : vertical == AlignmentDirections.Down ? 2 : 5;
        return center + (horizontal == AlignmentDirections.Left ? -1 : horizontal == AlignmentDirections.Right ? 1 : 0);
    }

    public static AssTextEdit SetEvent(string source, int start, int end, int alignment)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(alignment, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(alignment, 9);
        var existing = Tags(source, "an", 0, source.Length);
        var leading = InitialBlock(source, 0);
        if (leading && existing.Length == 1 && existing[0].Start == 1 &&
            ReadAlignment(source, existing[0]) == alignment)
            return new(source, start, end);
        var edit = new AssTextEdit(source, start, end);
        for (var i = existing.Length - 1; i >= 0; i--) edit = Remove(edit, existing[i]);
        return Insert(edit, 0, @"\an" + (char)('0' + alignment));
    }

    public static (int Explicit, int Inherited) ReadLogicalLine(string source, int caret, int fallback)
    {
        var (start, end) = LogicalLine(source, caret);
        var current = Tags(source, "ta", start, end);
        var previous = Tags(source, "ta", 0, start);
        return (current.Length == 0 ? 0 : ReadAlignment(source, current[0]),
            previous.Length == 0 ? fallback : ReadAlignment(source, previous[^1]));
    }

    public static AssTextEdit SetLogicalLine(string source, int start, int end, int alignment)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(alignment);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(alignment, 9);
        var (first, last) = LogicalLine(source, Math.Min(start, end));
        var tags = Tags(source, "ta", first, last);
        var edit = new AssTextEdit(source, start, end);
        if (alignment == 0)
        {
            for (var i = tags.Length - 1; i >= 0; i--) edit = Remove(edit, tags[i]);
            return edit;
        }
        var value = (char)('0' + alignment);
        if (tags.Length == 0) return Insert(edit, first, @"\ta" + value);
        var tag = tags[0];
        var digit = Digit(source, tag);
        return source[digit] == value ? edit : Replace(edit, digit, digit + 1, value.ToString());
    }

    private static (int Start, int End) LogicalLine(string source, int caret)
    {
        var start = 0;
        foreach (var token in AssSyntax.Tokenize(source))
        {
            if (token.Kind != AssSyntaxKind.Escape) continue;
            for (var i = token.Start; i < token.Start + token.Length;)
            {
                if (source[i + 1] == 'N')
                {
                    if (caret < i + 2) return (start, i);
                    start = i + 2;
                }
                i += source[i + 1] == '|' && i + 2 < source.Length && source[i + 2] == '\\' ? 3 : 2;
            }
        }
        return (start, source.Length);
    }

    private static AssSyntaxTagSpan[] Tags(string source, string name, int start, int end) =>
        AssSyntax.Tags(source).Where(tag => tag.Name == name && tag.Start >= start && tag.Start < end &&
            tag.BlockEnd < source.Length && Digit(source, tag) >= 0).ToArray();

    private static int Digit(string source, AssSyntaxTagSpan tag)
    {
        var value = source.AsSpan(tag.ValueStart, tag.End - tag.ValueStart).Trim();
        if (value.Length != 1 || value[0] is < '1' or > '9') return -1;
        var i = tag.ValueStart;
        while (char.IsWhiteSpace(source[i])) i++;
        return i;
    }

    private static int ReadAlignment(string source, AssSyntaxTagSpan tag) => source[Digit(source, tag)] - '0';

    private static bool InitialBlock(string source, int at) =>
        source.AsSpan(at).StartsWith(@"{\") && source.IndexOf('}', at + 2) >= 0;

    private static AssTextEdit Insert(AssTextEdit edit, int at, string tag) =>
        InitialBlock(edit.Text, at) ? Replace(edit, at + 1, at + 1, tag) : Replace(edit, at, at, "{" + tag + "}");

    private static AssTextEdit Remove(AssTextEdit edit, AssSyntaxTagSpan tag)
    {
        var end = Digit(edit.Text, tag) + 1;
        if (tag.Start == tag.BlockStart + 1 && end < edit.Text.Length && edit.Text[end] == '}')
            return Replace(edit, tag.BlockStart, end + 1, "");
        return Replace(edit, tag.Start, end, "");
    }

    private static AssTextEdit Replace(AssTextEdit edit, int start, int end, string replacement)
    {
        int Map(int position) => position < start ? position : position < end ? start : position + replacement.Length - (end - start);
        return new(edit.Text[..start] + replacement + edit.Text[end..], Map(edit.SelectionStart), Map(edit.SelectionEnd));
    }
}
