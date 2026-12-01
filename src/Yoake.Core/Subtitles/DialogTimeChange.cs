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

    private static bool Contains(AudioClipInterval range, long position) =>
        position >= range.StartMilliseconds && position <= range.EndMilliseconds;
    private static bool Valid(AudioClipInterval range) => range.StartMilliseconds >= 0 &&
        range.EndMilliseconds >= range.StartMilliseconds && range.EndMilliseconds - range.StartMilliseconds >= 100;
}

public sealed partial class SubtitleEditor
{
    public (DialogTimeChange Change, AssEvent? Other)? ApplyDialogTimeChange(AssEvent active, long press, long release)
    {
        Require(active);
        var index = Document.Events.IndexOf(active);
        var next = Document.Events.ElementAtOrDefault(index + 1);
        var previous = index > 0 ? Document.Events[index - 1] : null;
        if (DialogTimeChange.Range(active) is not { } range || DialogTimeChange.Plan(range, DialogTimeChange.Range(next),
            DialogTimeChange.Range(previous), press, release) is not { } change) return null;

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
                other = active.Clone();
                StripFoldReference(other);
                other.Start = AssTime.Format(interval.StartMilliseconds);
                other.End = AssTime.Format(interval.EndMilliseconds);
                var copy = other;
                Structure("Split around removed audio range", () => Document.Insert(copy, next));
            }
            else
            {
                other = change.Kind == DialogTimeChangeKind.NextBoundary ? next! : previous!;
                SetRange(other, interval);
            }
        }
        transaction?.Commit();
        return (change, other);
    }
}
