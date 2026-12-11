using System.Globalization;

namespace Yoake.Core.Subtitles;

// Only override Avalonia's native word motion where Myanmar marks or ASS
// syntax change the boundary. All other input remains owned by TextBox.
public static class AssWordNavigation
{
    private const int Space = 0, Word = 1, Punctuation = 2;

    private static int NativeClass(char c) =>
        char.IsWhiteSpace(c) ? Space : char.IsLetterOrDigit(c) ? Word : Punctuation;

    private static bool MyanmarMark(char c) =>
        (c is >= '\u1000' and <= '\u109f' or >= '\uaa60' and <= '\uaa7f' or >= '\ua9e0' and <= '\ua9ff') &&
        char.GetUnicodeCategory(c) is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark or UnicodeCategory.EnclosingMark;

    private static bool Eol(char c) => c is '\r' or '\n';

    // Match Avalonia 12's direction-dependent whitespace and line semantics.
    private static int Boundary(string text, int position, bool forward, Func<int, int> at)
    {
        if (forward)
        {
            if (position == text.Length) return position;
            if (Eol(text[position]))
                return position + (text[position] == '\r' && position + 1 < text.Length && text[position + 1] == '\n' ? 2 : 1);
            while (position < text.Length && !Eol(text[position]) && at(position) == Space) position++;
            if (position == text.Length || Eol(text[position])) return position;
            var kind = at(position);
            while (position < text.Length && !Eol(text[position]) && at(position) == kind) position++;
            return position;
        }
        if (position == 0) return 0;
        if (Eol(text[position - 1]))
            return position - (text[position - 1] == '\n' && position > 1 && text[position - 2] == '\r' ? 2 : 1);
        var previous = at(position - 1);
        while (position > 0 && !Eol(text[position - 1]) && at(position - 1) == previous) position--;
        if (previous == Space && position > 0 && !Eol(text[position - 1]))
        {
            previous = at(position - 1);
            while (position > 0 && !Eol(text[position - 1]) && at(position - 1) == previous) position--;
        }
        return position;
    }

    private static bool VisibleRange(AssEditorProjection projection, int start, int end, out (int Start, int End) range)
    {
        range = (projection.ToDisplay(start), projection.ToDisplay(end));
        // Folded/motion placeholders and projected line breaks are not raw tags.
        return range.End - range.Start == end - start &&
            projection.Display.AsSpan(range.Start, range.End - range.Start)
                .SequenceEqual(projection.Source.AsSpan(start, end - start));
    }

    private static IEnumerable<(int Start, int End)> FontRanges(AssEditorProjection projection)
    {
        foreach (var tag in projection.FontArguments)
            if (tag.ValueStart < tag.End && VisibleRange(projection, tag.ValueStart, tag.End, out var range))
                yield return range;
    }

    // Toshi-ban-style double-click: select the full visible \fn payload,
    // including spaces and punctuation, not the slash/name or next tag.
    public static (int Start, int End)? FontAt(AssEditorProjection projection, int displayPosition)
    {
        foreach (var range in FontRanges(projection))
            if (displayPosition >= range.Start && displayPosition < range.End) return range;
        return null;
    }

    public static bool TryMove(AssEditorProjection projection, int position, bool forward, out int target)
    {
        var text = projection.Display;
        position = Math.Clamp(position, 0, text.Length);
        target = position;
        if (text.Length == 0) return false;

        int[]? classes = null;
        void EnsureClasses()
        {
            if (classes is not null) return;
            classes = new int[text.Length];
            for (var i = 0; i < text.Length; i++) classes[i] = NativeClass(text[i]);
        }
        for (var i = 0; i < text.Length; i++)
            if (MyanmarMark(text[i]))
            {
                EnsureClasses();
                classes![i] = Word;
            }

        var nextClass = 3;
        void Mark((int Start, int End) range)
        {
            EnsureClasses();
            Array.Fill(classes!, nextClass++, range.Start, range.End - range.Start);
        }
        foreach (var token in AssSyntax.Tokenize(projection.Source))
            if (token.Kind is AssSyntaxKind.Tag or AssSyntaxKind.MangetsuTag or AssSyntaxKind.Karaoke or AssSyntaxKind.Escape &&
                projection.Source[token.Start] == '\\' &&
                VisibleRange(projection, token.Start, token.Start + token.Length, out var range))
                Mark(range);
        foreach (var range in FontRanges(projection)) Mark(range);

        if (classes is null) return false;
        var native = Boundary(text, position, forward, i => NativeClass(text[i]));
        var changed = Boundary(text, position, forward, i => classes[i]);
        if (changed == native) return false;

        // Only our new destinations need this guard; native motion stays native.
        var starts = StringInfo.ParseCombiningCharacters(text);
        var index = changed == text.Length ? starts.Length : Array.BinarySearch(starts, changed);
        if (index < 0)
        {
            var next = ~index;
            changed = forward ? (next == starts.Length ? text.Length : starts[next]) : starts[next - 1];
        }
        if (forward ? changed <= position : changed >= position) return false;
        target = changed;
        return true;
    }
}
