using Yoake.Core.Subtitles;

namespace Yoake.Core.Tests;

public sealed class AdvancedPaintTests
{
    private static readonly AssGradientTarget Primary = new(AssGradientSurface.Text, 1, false);

    [Fact]
    public void TransformColorChoosesInnermostScopeWithoutEnteringAnotherPayload()
    {
        const string source = @"{\c&H000000&\t(0,100,2,\blur2\t(30,60,\c&H00FF00&\future(x,y))\alpha&H80&)}日本語 မြန်မာ";
        var caret = source.IndexOf("00FF00", StringComparison.Ordinal);
        var scope = AssTransformColors.Resolve(source, caret, caret)!.Value;
        Assert.Equal(new AssColor(0, 255, 0, 0), AssTransformColors.Read(source, scope, 1, default));
        var edit = AssTransformColors.Apply(source, caret, caret, 1, new(255, 30, 0, 92));
        Assert.Equal(@"{\c&H000000&\t(0,100,2,\blur2\t(30,60,\c&H001EFF&\future(x,y)\1a&H5C&)\alpha&H80&)}日本語 မြန်မာ", edit.Text);
        Assert.Throws<ArgumentException>(() => AssTransformColors.Resolve(source, caret, source.Length));
        Assert.Throws<ArgumentException>(() => AssTransformColors.Resolve(@"{\t(0,50,\c&HFF&}text", 14, 14));
    }

    [Fact]
    public void ShortAndEmptyPaintTokensKeepTheirDelimiters()
    {
        const string source = @"{\t(0,500,\c)}x";
        var caret = source.IndexOf(')');
        var edit = AssTransformColors.Apply(source, caret, caret, 1, new(19, 10, 2, 4));
        Assert.Equal(@"{\t(0,500,\c&H020A13&\1a&H04&)}x", edit.Text);
        var value = AssTransformColors.InsertValue(edit.Text, edit.Text.IndexOf('&'), edit.Text.IndexOf(@"\1a", StringComparison.Ordinal), new(255, 0, 0, 0));
        Assert.Contains(@"\c&H0000FF&\1a", value.Text);
        Assert.Throws<ArgumentException>(() => AssTransformColors.InsertValue(source, 0, 3, default));
    }

    [Fact]
    public void SelectedFormattingSnapsToWholeOverridesAndProtectsExistingSyntax()
    {
        var style = AssDocument.CreateEmpty().Styles[0];
        const string source = @"é{ translator note }{ \t(10,40,\c&H12&) \future(keep) }မြန်မာ";
        var edit = AssFormatting.Apply(source, 1, source.IndexOf("note", StringComparison.Ordinal), new Dictionary<string, string> { ["1c"] = "&H000102&" }, style);
        Assert.Contains("{ translator note }", edit.Text);
        Assert.Contains(@"{ \t(10,40,\c&H12&) \future(keep) }", edit.Text);
        Assert.StartsWith(@"{\1c&H000102&}é", edit.Text);
    }

    [Fact]
    public void GradientStyleUsesFirstValidSourceAcrossAliasesAndInlineUsesLastValid()
    {
        const string first = @"{\1grd()\1grd(bad)\grd(45,&H123456&,$white)}";
        const string second = @"{\1vc(&H01&,&H02&,&H03&,&H04&)}";
        Assert.Equal("grd", AssGradientEditing.ReadStyle([first, second], Primary)?.Tag);
        var inline = first + second + "日本語";
        Assert.Equal(AssGradientFormat.VSFilterMod, AssGradientEditing.ReadInline(inline, inline.Length, Primary)?.Format);
        var edit = AssGradientEditing.Apply(inline, inline.Length, inline.Length, Primary, AssGradientFormat.Mangetsu, "(90,&HFF&,&HFFFF&)");
        Assert.StartsWith(first, edit.Text);
        Assert.Contains(@"{\1grd(90,&HFF&,&HFFFF&)}日本語", edit.Text);
    }

    [Fact]
    public void GradientSelectionRestoresTheOriginalSourceAndKeepsEveryOtherTarget()
    {
        const string before = @"{\1grd(0,&H00&,&Hff&)\10bga(45,$0,$255)\1grds17\t(0,50,\grds33\c&HFFFFFF&)}";
        const string source = before + @"前{\future(foo)\rAlt}日本語\Nမြန်မာ";
        var start = source.IndexOf('前');
        var end = source.IndexOf(@"\N", StringComparison.Ordinal);
        var edit = AssGradientEditing.Apply(source, start, end, Primary, AssGradientFormat.VSFilterMod, "(&H00&,&H01&,&H02&,&H03&)");
        Assert.Contains(before, edit.Text);
        Assert.Contains(@"\rAlt\1vc(", edit.Text);
        Assert.EndsWith(@"{\1vc()}\Nမြန်မာ", edit.Text);
        var slide = AssGradientEditing.SetSlide(edit, "grds", "42");
        Assert.Equal("42", AssGradientEditing.ReadSlide(slide.Text, "grds"));
        Assert.Equal("17", AssGradientEditing.ReadSlide(slide.Text, "1grds"));
        Assert.Contains(@"\t(0,50,\grds33\c&HFFFFFF&)", slide.Text);
        Assert.Contains(@"\10bga(45,$0,$255)", slide.Text);
    }
}
