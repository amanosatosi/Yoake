using System.Globalization;
using Yoake.Core.Audio;

namespace Yoake.Core.Subtitles;

public enum DialogTimeChangeKind { TrimStart, TrimEnd, Split, NextBoundary, PreviousBoundary }

public readonly record struct DialogTimeChange(DialogTimeChangeKind Kind, AudioClipInterval Active, AudioClipInterval? Other,
    AudioClipInterval Preview)
{
    public static DialogTimeChange? Plan(AudioClipInterval active, AudioClipInterval? next, AudioClipInterval? previous,
        long press, long release)
    {
        if (press < 0 || release < 0 || !Valid(active)) return null;
        press -= press % 10;
        release -= release % 10;
        if (press == release) return null;
        if (Contains(active, press) && Contains(active, release))
        {
            var first = Math.Min(press, release);
            var last = Math.Max(press, release);
            var left = new AudioClipInterval(active.StartMilliseconds, first);
            var right = new AudioClipInterval(last, active.EndMilliseconds);
            if (first == active.StartMilliseconds)
                return Valid(right) ? new(DialogTimeChangeKind.TrimStart, right, null, right) : null;
            if (last == active.EndMilliseconds)
                return Valid(left) ? new(DialogTimeChangeKind.TrimEnd, left, null, left) : null;
            return Valid(left) && Valid(right) ? new(DialogTimeChangeKind.Split, left, right, active) : null;
        }
        bool Crosses(AudioClipInterval other) =>
            Contains(active, press) && Contains(other, release) || Contains(other, press) && Contains(active, release);
        if (next is { } after && Crosses(after))
        {
            var first = new AudioClipInterval(active.StartMilliseconds, release);
            var second = new AudioClipInterval(release, after.EndMilliseconds);
            return Valid(first) && Valid(second)
                ? new(DialogTimeChangeKind.NextBoundary, first, second, new(first.StartMilliseconds, second.EndMilliseconds)) : null;
        }
        if (previous is { } before && Crosses(before))
        {
            var first = new AudioClipInterval(before.StartMilliseconds, release);
            var second = new AudioClipInterval(release, active.EndMilliseconds);
            return Valid(first) && Valid(second)
                ? new(DialogTimeChangeKind.PreviousBoundary, second, first, new(first.StartMilliseconds, second.EndMilliseconds)) : null;
        }
        return null;
    }

    public static AudioClipInterval? Range(AssEvent? line) =>
        line is not null && MangetsuMetadata.Kind(line) == MangetsuMetadataKind.None && !MangetsuMetadata.IsInherited(line) &&
        line.StartMilliseconds is { } start && line.EndMilliseconds is { } end && start >= 0 && end > start
            ? new(start, end) : null;

    internal static bool Contains(AudioClipInterval range, long position) =>
        position >= range.StartMilliseconds && position <= range.EndMilliseconds;
    private static bool Valid(AudioClipInterval range) => range.StartMilliseconds >= 0 &&
        range.EndMilliseconds >= range.StartMilliseconds && range.EndMilliseconds - range.StartMilliseconds >= 100;
}

// Raw ASS offsets, never display indices. Reject unsafe cuts rather than
// corrupting an override, escape, complex-script cluster or furigana group.
public static class DialogTimeText
{
    public static (string Before, string After)? SplitAtCaret(string source, int position)
    {
        if (position < 0 || position > source.Length) return null;
        if (position != source.Length &&
            Array.BinarySearch(StringInfo.ParseCombiningCharacters(source), position) < 0) return null;
        var tokens = AssSyntax.Tokenize(source);
        foreach (var block in AssTextOperations.Blocks(source, tokens))
            if (position > block.Start && (position < block.End || !block.Closed && position == block.End))
                return null;
        foreach (var token in tokens)
        {
            if (token.Kind == AssSyntaxKind.Escape && position > token.Start && position < token.Start + token.Length)
            {
                for (var i = token.Start; i < token.Start + token.Length;)
                {
                    var length = source[i + 1] == '|' && i + 2 < source.Length && source[i + 2] == '\\' ? 3 : 2;
                    if (position > i && position < i + length) return null;
                    i += length;
                }
            }
            if (token.Kind == AssSyntaxKind.Furigana && source[token.Start] == '<')
            {
                var group = AssSyntax.Furigana(source, token.Start);
                if (group.Valid && position > token.Start && position < group.End) return null;
            }
        }
        return (source[..position].TrimEnd(' ', '\t', '\r', '\n'),
            source[position..].TrimStart(' ', '\t', '\r', '\n'));
    }

    public static string Join(string before, string after)
    {
        if (before.Length == 0) return after;
        if (after.Length == 0) return before;
        return before.EndsWith(@"\N", StringComparison.Ordinal) ||
            after.StartsWith(@"\N", StringComparison.Ordinal) ||
            before[^1] is ' ' or '\t' or '\r' or '\n' ||
            after[0] is ' ' or '\t' or '\r' or '\n'
            ? before + after : before + " " + after;
    }
}

public sealed partial class SubtitleEditor
{
    public (DialogTimeChange Change, AssEvent? Other, int? Caret)? ApplyDialogTimeChange(AssEvent active, long press, long release, int? caret = null)
    {
        Require(active);
        var index = Document.Events.IndexOf(active);
        var next = Document.Events.ElementAtOrDefault(index + 1);
        var previous = index > 0 ? Document.Events[index - 1] : null;
        if (DialogTimeChange.Range(active) is not { } range || DialogTimeChange.Plan(range, DialogTimeChange.Range(next),
            DialogTimeChange.Range(previous), press, release) is not { } change) return null;

        var pieces = caret is int position ? DialogTimeText.SplitAtCaret(active.Text, position) : null;
        if (change.Kind == DialogTimeChangeKind.Split && pieces is null) return null;
        var adjacent = change.Kind == DialogTimeChangeKind.NextBoundary ? next :
            change.Kind == DialogTimeChangeKind.PreviousBoundary ? previous : null;
        var entering = DialogTimeChange.Range(adjacent) is { } neighbor &&
            DialogTimeChange.Contains(neighbor, press - press % 10) &&
            DialogTimeChange.Contains(range, release - release % 10);
        int? newCaret = null;

        using var transaction = Undo.IsTransactionActive ? null : Undo.BeginTransaction("Dialog Time Changer");
        using var update = Document.BeginUpdate();
        void SetRange(AssEvent line, AudioClipInterval interval)
        {
            if (line.StartMilliseconds != interval.StartMilliseconds)
                SetField(line, "Start", AssTime.Format(interval.StartMilliseconds), "Dialog Time Changer");
            if (line.EndMilliseconds != interval.EndMilliseconds)
                SetField(line, "End", AssTime.Format(interval.EndMilliseconds), "Dialog Time Changer");
        }
        SetRange(active, change.Active);
        AssEvent? other = null;
        if (change.Other is { } interval)
        {
            if (change.Kind == DialogTimeChangeKind.Split)
            {
                var split = pieces!.Value;
                other = active.Clone();
                StripFoldReference(other);
                SetField(active, "Text", split.Before, "Dialog Time Changer");
                other.Text = split.After;
                newCaret = split.Before.Length;
                other.Start = AssTime.Format(interval.StartMilliseconds);
                other.End = AssTime.Format(interval.EndMilliseconds);
                var copy = other;
                Structure("Split around removed audio range", () => Document.Insert(copy, next));
            }
            else
            {
                other = change.Kind == DialogTimeChangeKind.NextBoundary ? next! : previous!;
                SetRange(other, interval);
                if (entering && pieces is { } split)
                {
                    if (change.Kind == DialogTimeChangeKind.PreviousBoundary && split.Before.Length > 0)
                    {
                        SetField(other, "Text", DialogTimeText.Join(other.Text, split.Before), "Dialog Time Changer");
                        SetField(active, "Text", split.After, "Dialog Time Changer");
                        newCaret = 0;
                    }
                    else if (change.Kind == DialogTimeChangeKind.NextBoundary && split.After.Length > 0)
                    {
                        SetField(other, "Text", DialogTimeText.Join(split.After, other.Text), "Dialog Time Changer");
                        SetField(active, "Text", split.Before, "Dialog Time Changer");
                        newCaret = split.Before.Length;
                    }
                }
            }
        }
        transaction?.Commit();
        return (change, other, newCaret);
    }
}
