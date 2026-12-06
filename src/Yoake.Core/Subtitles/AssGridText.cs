using System.Text;

namespace Yoake.Core.Subtitles;

public enum GridTagDisplayMode { Full, Simplified, Hidden }

public static class AssGridText
{
    public const char FoldedTag = '☀';
    // A projection only. The exact event text, escapes, drawing and Mangetsu
    // syntax remain untouched. Incomplete blocks remain visible for repair.
    public static string Project(string source, GridTagDisplayMode mode, bool showLineBreaks = false, bool compactMotion = false,
        string hiddenPlaceholder = "")
    {
        ArgumentNullException.ThrowIfNull(source);
        if(!Enum.IsDefined(mode))throw new ArgumentException("Unknown tag display mode.",nameof(mode));
        StringBuilder? result = null;
        var previous = 0;
        using var breaks = showLineBreaks ? AssEditorProjection.HardBreakPositions(source).GetEnumerator() : null;
        var hasBreak = breaks?.MoveNext() == true;
        void Append(int end)
        {
            while (hasBreak && breaks!.Current < end)
            {
                var offset = breaks.Current;
                hasBreak = breaks.MoveNext();
                if (offset < previous) continue;
                result ??= new StringBuilder(source.Length);
                result.Append(source, previous, offset - previous).Append('\n');
                previous = offset + 2;
            }
            if (result is not null)
            {
                result.Append(source, previous, end - previous);
                previous = end;
            }
        }
        if (mode != GridTagDisplayMode.Full || compactMotion && source.Contains("{[", StringComparison.Ordinal))
        {
            foreach (var block in AssTextOperations.Blocks(source))
            {
                if (!block.Closed) break;
                var motion = compactMotion && mode != GridTagDisplayMode.Hidden && AssEditorProjection.IsMotionBlock(source, block);
                if (mode == GridTagDisplayMode.Full && !motion) continue;
                result ??= new StringBuilder(source.Length);
                Append(block.Start);
                if (motion) result.Append(AssEditorProjection.MotionPlaceholder);
                else if (mode == GridTagDisplayMode.Simplified) result.Append(FoldedTag);
                else if (mode == GridTagDisplayMode.Hidden) result.Append(hiddenPlaceholder);
                previous = block.End;
            }
        }
        Append(source.Length);
        return result?.ToString() ?? source;
    }
}
