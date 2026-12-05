using System.Globalization;

namespace Yoake.Core.Subtitles;

public readonly record struct AssEditorCell(int Group, int Column, int RowStart, int Start, int End, int? Pipe);
public readonly record struct AssEditorColumnStyle(int Alignment, double Spacing)
{
    public static AssEditorColumnStyle Default => new(0, 1);
}

/// <summary>Source boundaries for the columns in one edited ASS event.</summary>
public sealed record AssEditorColumns(AssEditorCell[] Cells, int[] Breaks,
    IReadOnlyDictionary<(int Group, int Column), AssEditorColumnStyle> Styles)
{
    internal static AssEditorColumns Parse(string source, IReadOnlyList<AssSyntaxToken> tokens, AssOverrideBlock[] blocks)
    {
        var cells = new List<AssEditorCell>();
        var breaks = new List<int>();
        var styles = new Dictionary<(int, int), AssEditorColumnStyle>();
        var finalized = new HashSet<(int, int)>();
        var group = 0;
        var column = 0;
        var rowStart = 0;
        var cellStart = 0;
        var drawing = false;

        void Finish(int end, int? pipe = null)
        {
            if (group == 0 || end < cellStart) return;
            cells.Add(new(group, column, rowStart, cellStart, end, pipe));
            finalized.Add((group, column));
        }

        var blockIndex = 0;
        foreach (var token in tokens)
        {
            var i = token.Start;
            var limit = i + token.Length;
            while (i < limit)
            {
                if (blockIndex < blocks.Length && i >= blocks[blockIndex].Start)
                {
                    var block = blocks[blockIndex];
                    if (i == block.Start && block.Closed)
                    {
                        foreach (var tag in AssSyntax.TagsInRange(source, block.Start + 1, block.End - 1,
                            block.Start, block.End - 1))
                        {
                            var value = source.AsSpan(tag.ValueStart, tag.End - tag.ValueStart).Trim();
                            if (tag.Name == "r") drawing = false;
                            if (tag.Name == "p" && int.TryParse(value, CultureInfo.InvariantCulture, out var scale))
                                drawing = scale > 0;
                            if (tag.Name == "col" && int.TryParse(value, CultureInfo.InvariantCulture, out var next)
                                && next is >= 0 and <= 10 && next != group)
                            {
                                Finish(block.Start);
                                if (next == 0) finalized.RemoveWhere(key => key.Item1 == group);
                                group = next;
                                cellStart = block.Start;
                            }
                            var key = (group, column);
                            if (group == 0) continue;
                            var style = styles.GetValueOrDefault(key, AssEditorColumnStyle.Default);
                            if (tag.Name == "colan" && !finalized.Contains(key) && int.TryParse(value, CultureInfo.InvariantCulture, out var align)
                                && align is >= 1 and <= 9)
                                styles[key] = style with { Alignment = (align - 1) % 3 };
                            if (tag.Name == "colsp" && double.TryParse(value, NumberStyles.Float,
                                CultureInfo.InvariantCulture, out var spacing) && double.IsFinite(spacing) && spacing >= 0)
                                styles[key] = style with { Spacing = spacing <= 0 ? 1 : Math.Min(spacing, 512) };
                        }
                    }
                    i = block.End;
                    if (i <= limit) blockIndex++;
                    continue;
                }
                if (i < cellStart) { i++; continue; }
                if (token.Kind == AssSyntaxKind.Escape && source[i] == '\\' && i + 1 < limit)
                {
                    var escape = source[i + 1];
                    if (!drawing && escape == 'N')
                    {
                        if (group != 0) { Finish(i); breaks.Add(i); }
                        rowStart = cellStart = i + 2;
                        column = 0;
                    }
                    i += escape == '|' && i + 2 < limit && source[i + 2] == '\\' ? 3 : 2;
                    continue;
                }
                if (!drawing && group != 0 && source[i] == '|' && token.Kind == AssSyntaxKind.Text)
                {
                    Finish(i, i);
                    column++;
                    cellStart = i + 1;
                }
                if (!drawing && source[i] == '\n')
                {
                    Finish(i);
                    rowStart = cellStart = i + 1;
                    column = 0;
                }
                i++;
            }
        }
        Finish(source.Length);
        return new(cells.ToArray(), breaks.ToArray(), styles);
    }
}
