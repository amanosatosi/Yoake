using Yoake.Core.Subtitles;

namespace Yoake.Core.Tests;

public sealed class AssEditorProjectionTests
{
    [Theory]
    [InlineData(@"Hello\NWorld", "Hello\nWorld")]
    [InlineData(@"a\\Nb", @"a\\Nb")]
    [InlineData(@"{\future(\N)}a\Nb", "{\\future(\n)}a\nb")]
    [InlineData(@"{\future(\Next)\N\bord2}日本語\Nမြန်မာ", "{\\future(\\Next)\n\\bord2}日本語\nမြန်မာ")]
    [InlineData(@"a\n\h\N日本語 é", "a\\n\\h\n日本語 é")]
    [InlineData(@"{\furi0}a\\Nb", "{\\furi0}a\\\nb")]
    public void ProjectionRoundTripsWithoutChangingOtherSyntax(string source, string display)
    {
        var projection = new AssEditorProjection(source);
        Assert.Equal(display, projection.Display);
        Assert.Equal(source, projection.Edit(display));
        for (var index = 0; index <= display.Length; index++)
            Assert.Equal(index, projection.ToDisplay(projection.ToSource(index)));
    }

    [Fact]
    public void SelectionAndFormattingUseSourceCoordinatesAfterBreak()
    {
        var projection = new AssEditorProjection(@"Hello\NWorld");
        Assert.Equal(7, projection.ToSource(6));
        Assert.Equal(12, projection.ToSource(11));
        var style = AssDocument.CreateEmpty().Styles[0];
        var edit = AssFormatting.Apply(projection.Source, projection.ToSource(6), projection.ToSource(11),
            new Dictionary<string, string> { ["1c"] = "&H0000FF&" }, style);
        Assert.StartsWith(@"Hello\N{\1c&H0000FF&}World", edit.Text);
    }

    [Fact]
    public void CutPasteAcrossBreaksPreservesLiteralEscapesAndUnknownTags()
    {
        var projection = new AssEditorProjection(@"{\future(x)}a\\Nb\NWorld\Nend");
        var display = projection.Display;
        var start = display.IndexOf("b\n", StringComparison.Ordinal);
        var end = display.IndexOf("end", StringComparison.Ordinal);
        var cut = projection.Edit(display[..start] + display[end..]);
        Assert.Equal(@"{\future(x)}a\\Nend", cut);
        Assert.Equal(@"{\future(x)}a\\Nb\NWorld\Nend", new AssEditorProjection(cut).Edit(display));
        Assert.Equal(@"x\Ny\Nz", new AssEditorProjection("x").Edit("x\r\ny\nz"));
    }
    [Theory]
    [InlineData("[yoake motion position]")]
    [InlineData("[toshiban motion track helper]")]
    public void BetterViewKeepsMotionSourceWhileEditingAroundItsCompactDisplay(string marker)
    {
        var helper="{"+marker+@"\t(0,100,\pos(~+1,~-2))}";
        var source="日本語"+helper+@"\Nမြန်မာ";var projection=new AssEditorProjection(source);
        Assert.Equal("日本語{motion tracking}\nမြန်မာ",projection.Display);
        Assert.Equal(source,projection.Edit(projection.Display));
        Assert.Equal("日本語!"+helper+@"\Nမြန်မာ",projection.Edit(projection.Display.Insert(3,"!")));
        Assert.Equal("日本語"+helper+@"\Nမြန်မာ!",projection.Edit(projection.Display+"!"));
        var begin=projection.Display.IndexOf("{motion tracking}",StringComparison.Ordinal);
        Assert.Equal(3,projection.ToSource(begin));Assert.Equal(3+helper.Length,projection.ToSource(begin+"{motion tracking}".Length));
        Assert.False(projection.TryEdit(projection.Display.Remove(begin+2,1),out var unchanged));Assert.Equal(source,unchanged);
        Assert.Equal("日本語"+@"\Nမြန်မာ",projection.Edit(projection.Display.Remove(begin,"{motion tracking}".Length)));
        Assert.Equal("日本語"+helper+"\nမြန်မာ",new AssEditorProjection(source,true,true).Display);
        Assert.Equal(source,new AssEditorProjection(source,false).Display);
    }
    [Fact] public void BetterViewOnlyCollapsesCompleteRecognizedBlocks()
    {
        const string source=@"x{[other motion]tag}y{[yoake motion position]unterminated";
        Assert.Equal(source,new AssEditorProjection(source).Display);
    }
    [Fact] public void MotionBlocksCanExpandIndependentlyAndRemainLossless()
    {
        const string first=@"{[yoake motion position]\pos(1,2)}";
        const string second=@"{[toshiban motion track helper]\move(1,2,3,4)}";
        var source="a"+first+"b"+second+"c";
        var projection=new AssEditorProjection(source,true,false,new HashSet<int>{1});
        Assert.Equal("a"+first+"b{motion tracking}c",projection.Display);
        var expanded=projection.MotionAtDisplay(2);Assert.NotNull(expanded);Assert.False(expanded.Value.Collapsed);
        var collapsed=projection.MotionAtDisplay(projection.Display.IndexOf("motion tracking",StringComparison.Ordinal));
        Assert.NotNull(collapsed);Assert.True(collapsed.Value.Collapsed);
        Assert.Equal(second,source[collapsed.Value.SourceStart..collapsed.Value.SourceEnd]);
        Assert.Equal(source,projection.Edit(projection.Display));
    }

    [Fact]
    public void AdjacentOverrideMarkersMapDeletionAndClipboardToTheExactBlock()
    {
        const string first = @"{translator note\future(~+4)}";
        const string second = @"{\c&HFF0000&\furi1}";
        var source = first + second + @"မြန်မာ\N日本語";
        var folded = new AssEditorProjection(source, foldTags: true);
        var raw = new AssEditorProjection(source);
        var marker = AssGridText.FoldedTag;
        Assert.Equal($"{marker}{marker}မြန်မာ\n日本語", folded.Display);
        Assert.Equal(first + second, source[folded.ToSource(0)..folded.ToSource(2)]);
        Assert.True(folded.TryEdit(folded.Display[1..], (0, 1), out var edited, out var map));
        Assert.Equal(second + @"မြန်မာ\N日本語", edited);
        Assert.Equal(second.Length, map.ToSource(folded, folded.Display[1..], 1));
        Assert.Equal(first.Length + second.Length, raw.ToSource(raw.ToDisplay(folded.ToSource(2))));
        Assert.Equal(first + second + "မြန်မာ\n日本語", new AssEditorProjection(source, foldTags: false).Display);
        Assert.Equal(marker + second + "မြန်မာ\n日本語", new AssEditorProjection(source, foldTags: true, expandedTag: first.Length).Display);
    }

    [Fact]
    public void ColumnRowsRespectDrawingFuriganaEscapesAndGroupBoundaries()
    {
        const string source = @"outside|{\col1\colsp8}HP||မြန်မာ\N<日本|にほん>|{\p1}m 0 0 | 1 1{\p0}end{\col0}\Nbefore|{\col2}A\|B|2\NC|3{\col0}tail|";
        var projection = new AssEditorProjection(source, betterView: false, foldTags: true);
        var columns = Assert.IsType<AssEditorColumns>(projection.Columns);
        var pipes = columns.Cells.Where(c => c.Pipe.HasValue).ToArray();
        Assert.Equal(new[] { 1, 1, 1, 2, 2 }, pipes.Select(c => c.Group));
        Assert.Equal(new[] { 0, 1, 0, 0, 0 }, pipes.Select(c => c.Column));
        Assert.Equal(pipes[1].Start, pipes[1].End);
        Assert.Equal(2, columns.Breaks.Length);
        Assert.Equal(8, columns.Styles[(1, 0)].Spacing);
        Assert.All(pipes, cell => Assert.Equal('|', projection.Display[projection.ToDisplay(cell.Pipe!.Value)]));
        Assert.Equal(source, projection.Edit(projection.Display));
        Assert.Contains(@"\Nbefore|", projection.Display);
    }
}
