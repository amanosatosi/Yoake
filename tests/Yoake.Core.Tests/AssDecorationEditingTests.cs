using Xunit;
using Yoake.Core.Subtitles;

namespace Yoake.Core.Tests;

public sealed class AssDecorationEditingTests
{
    private static AssStyle Style => AssDocument.CreateEmpty().Styles[0];

    [Fact]
    public void ReadsOnlyStaticDecorationTagsAndResetsOnStyleChange()
    {
        const string text = @"{\u1\ut200%\upad(-3,5)\t(0,500,\ut9)\future(x)\st6}A{\rOther\uy2}B";
        var before = AssDecorationEditing.ReadInline(text,text.IndexOf('A'),"u");
        Assert.Equal("200%",before["ut"]);
        Assert.Equal("(-3,5)",before["upad"]);
        Assert.False(before.ContainsKey("st"));
        var after = AssDecorationEditing.ReadInline(text,text.Length,"u");
        Assert.Single(after);
        Assert.Equal("2",after["uy"]);
        Assert.Contains(AssSyntax.Tokenize(text),token => token.Kind == AssSyntaxKind.MangetsuTag);
    }

    [Fact]
    public void SelectedRunRestoresPriorValuesAndLeavesOtherSyntaxIntact()
    {
        const string text = @"{\ut200%\uc&H001122&\ugrd(0,&HFFFFFF&,&H000000&)\future(x)}abc{\s1}def";
        var start=text.IndexOf("abc",StringComparison.Ordinal);
        var edit=AssDecorationEditing.Apply(text,start,start+3,"u",
            new Dictionary<string,string>{{"ut","4"},{"uc","&H332211&"},{"ubord","0"}},Style);
        Assert.Equal("abc",edit.Text[edit.SelectionStart..edit.SelectionEnd]);
        Assert.Contains(@"{\u1\ut4\uc&H332211&\ubord0}abc",edit.Text);
        Assert.Contains(@"\ut200%\uc&H001122&\ubord\ugrd(0,&HFFFFFF&,&H000000&)",edit.Text);
        Assert.Contains(@"\future(x)",edit.Text);
        Assert.EndsWith(@"{\s1}def",edit.Text);
    }

    [Fact]
    public void BareRestoresStyleAndUnchangedPopupDoesNotTouchSource()
    {
        const string text=@"{\s1\st3\unknown(abc)}日本語";
        var noChange=AssDecorationEditing.Apply(text,0,0,"s",new Dictionary<string,string>(),Style);
        Assert.Equal(text,noChange.Text);
        var edit=AssDecorationEditing.Apply(text,text.Length,text.Length,"s",new Dictionary<string,string>{{"st",""}},Style);
        Assert.EndsWith(@"{\s1\st}",edit.Text);
        Assert.DoesNotContain(@"\u1",edit.Text);
    }

    [Theory]
    [InlineData("t","150%",true)]
    [InlineData("t","-2",false)]
    [InlineData("pad","(-5,10)",true)]
    [InlineData("pad","(1,2,3)",false)]
    [InlineData("a","&HFF&",true)]
    [InlineData("c","&H001122&",true)]
    [InlineData("bord","2\0",false)]
    [InlineData("layer","3",false)]
    public void ValidatesEditedLiterals(string property,string value,bool valid) =>
        Assert.Equal(valid,AssDecorationEditing.IsValid(property,value));
}
