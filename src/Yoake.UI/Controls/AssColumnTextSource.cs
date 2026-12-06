using System.Globalization;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using Avalonia.Utilities;
using Yoake.Core.Subtitles;

namespace Yoake.UI.Controls;

internal sealed class ColumnAdvances
{
    internal readonly record struct Metrics(Typeface Typeface, double Size, double LetterSpacing, FontFeatureCollection? Features);
    internal readonly record struct Advance(double Before, double After);
    public Metrics Key { get; }
    public Dictionary<int, Advance> Pipes { get; } = new();

    public ColumnAdvances(AssEditorProjection projection, AssEditorColumns columns, Metrics key)
    {
        Key = key;
        var widths = new Dictionary<(int Group, int Column), double>();
        var measured = new Dictionary<string, double>(StringComparer.Ordinal);
        var cells = new List<(AssEditorCell Cell, double Width)>();
        foreach (var cell in columns.Cells)
        {
            var start = projection.ToDisplay(cell.Column == 0 ? cell.RowStart : cell.Start);
            var end = projection.ToDisplay(cell.End);
            if (end < start) continue;
            var text = projection.Display[start..end];
            if (!measured.TryGetValue(text, out var width))
            {
                using var layout = new TextLayout(text, key.Typeface, key.Size, Brushes.Black,
                    letterSpacing: key.LetterSpacing, fontFeatures: key.Features);
                measured[text] = width = layout.WidthIncludingTrailingWhitespace;
            }
            cells.Add((cell, width));
            var slot = (cell.Group, cell.Column);
            widths[slot] = Math.Max(widths.GetValueOrDefault(slot), width);
        }

        foreach (var (cell, width) in cells)
        {
            var slot = (cell.Group, cell.Column);
            var style = columns.Styles.GetValueOrDefault(slot, AssEditorColumnStyle.Default);
            var extra = Math.Max(0, widths[slot] - width);
            var leading = cell.Column > 0 ? extra * style.Alignment / 2 : 0;
            if (cell.Column > 0)
            {
                var previous = projection.ToDisplay(cell.Start - 1);
                if (Pipes.TryGetValue(previous, out var advance))
                    Pipes[previous] = advance with { After = leading };
                else leading = 0;
            }
            if (cell.Pipe is int pipe)
                Pipes[projection.ToDisplay(pipe)] = new(extra - leading + style.Spacing, 0);
        }
    }
}

// A column delimiter remains one index in the native text layout. Its mapped
// drawing run widens the caret interval without adding spaces to the document.
internal sealed class AssColumnTextSource : ITextSource
{
    private readonly record struct Run(int Start, int End, TextRunProperties Style, ColumnAdvances.Advance? Advance);
    private readonly string _text;
    private readonly Run[] _runs;
    private readonly int[] _starts;

    public AssColumnTextSource(string text, TextRunProperties defaults,
        List<ValueSpan<TextRunProperties>> styles, Dictionary<int, ColumnAdvances.Advance> pipes)
    {
        _text = text;
        var boundaries = new SortedSet<int> { 0, text.Length };
        foreach (var style in styles)
        {
            boundaries.Add(style.Start);
            boundaries.Add(style.Start + style.Length);
        }
        foreach (var pipe in pipes.Keys)
        {
            boundaries.Add(pipe);
            boundaries.Add(pipe + 1);
        }
        var points = boundaries.ToArray();
        _starts = points[..^1];
        _runs = new Run[_starts.Length];
        var span = 0;
        for (var i = 0; i < _runs.Length; i++)
        {
            var start = points[i];
            while (span < styles.Count && styles[span].Start + styles[span].Length <= start) span++;
            var style = span < styles.Count && styles[span].Start <= start ? styles[span].Value : defaults;
            _runs[i] = new(start, points[i + 1], style, pipes.TryGetValue(start, out var advance) ? advance : null);
        }
    }

    public TextRun GetTextRun(int textSourceIndex)
    {
        if (textSourceIndex >= _text.Length) return new TextEndOfParagraph();
        var index = Array.BinarySearch(_starts, textSourceIndex);
        var run = _runs[index >= 0 ? index : ~index - 1];
        return run.Advance is { } advance ? new PipeRun(run.Style, advance) :
            new TextCharacters(_text.AsMemory(textSourceIndex, run.End - textSourceIndex), run.Style);
    }

    private sealed class PipeRun(TextRunProperties style, ColumnAdvances.Advance advance) : DrawableTextRun
    {
        private readonly FormattedText _pipe = new("|", CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
            style.Typeface, style.FontRenderingEmSize, style.ForegroundBrush ?? Brushes.Black);
        public override int Length => 1;
        public override ReadOnlyMemory<char> Text => "|".AsMemory();
        public override TextRunProperties Properties => style;
        public override Size Size => new(_pipe.WidthIncludingTrailingWhitespace + advance.Before + advance.After, _pipe.Height);
        public override double Baseline => _pipe.Baseline;
        public override void Draw(DrawingContext context, Point origin) =>
            context.DrawText(_pipe, origin + new Vector(advance.Before, 0));
    }
}
