using Xunit;
using Yoake.Core.Subtitles;

namespace Yoake.Core.Tests;

public sealed class AssChatStyleTests
{
    [Fact]
    public void NewChatDefaultsToZeroOutlineOnBothSides()
    {
        foreach(var appearance in new[]{AssChatStyle.Defaults(),AssChatStyle.DefaultPalette()})
        {
            Assert.Equal(0,appearance.Left.OutlineWidth);
            Assert.Equal(0,appearance.Right.OutlineWidth);
            Assert.Equal(0,appearance.Left.BorderWidth);
            Assert.Equal(0,appearance.Right.BorderWidth);
            var authored=AssChatStyle.Read(@"{\bs3}Message",appearance);
            Assert.Equal(3,authored.Left.OutlineWidth);
            Assert.Equal(3,authored.Right.OutlineWidth);
        }
    }

    [Fact]
    public void RendererTupleOrderColorAndTransparencyAreIndependentForBothSides()
    {
        const string tuple = "(&H112233&,10,$white,$32,8899AA,&H03&,00FFEE,04,11000,010203,05,-2)";
        Assert.True(AssChatStyle.TryBubble(tuple, out var side));
        Assert.Equal(new AssColor(0x33, 0x22, 0x11, 0x10), side.Text);
        Assert.Equal(new AssColor(255, 255, 255, 32), side.Name);
        Assert.Equal(new AssColor(3, 2, 1, 5), side.Outline);
        Assert.Equal(10000, side.BorderWidth);
        Assert.Equal(0, side.OutlineWidth);
        var defaults = AssChatStyle.Defaults();
        var style = AssChatStyle.Read(@"{\msgright" + tuple + @"\msgleft(1,2)\readtime250}日本語", defaults);
        Assert.Equal(defaults.Left, style.Left);
        Assert.Equal(side, style.Right);
        Assert.Equal(2, style.ReadMark);
        Assert.Equal(250, style.ReadDelay);
        Assert.Equal(style.Left, style.Swap().Right);
    }

    [Fact]
    public void UnchangedDialogAndNestedAndOrdinaryInlinePaintAreLossless()
    {
        const string original = @"{\chatmode2\2c&H010101&\alpha&H22&\t(0,500,\msgtitlec&H111111&\1c&H222222&)}|名前:\N日本語||{\2c&HAA1111&\4a&H40&}မြန်မာ é|";
        var first = original.IndexOf("မြန်မာ", StringComparison.Ordinal);
        var source = new AssTextEdit(original, first, original.Length - 1);
        var appearance = AssChatStyle.Read(original, AssChatStyle.Defaults());
        Assert.Same(source, AssChatStyle.Apply(source, appearance, appearance));
        var changed = appearance with { HeaderText = new AssColor(0x22, 0x33, 0x44, 0), ReadMark = 1, ReadDelay = 25 };
        var applied = AssChatStyle.Apply(source, appearance, changed);
        Assert.Contains(@"\t(0,500,\msgtitlec&H111111&\1c&H222222&)", applied.Text);
        Assert.Contains(@"{\2c&HAA1111&\4a&H40&\msgtitlec&H443322&}", applied.Text);
        Assert.Equal(changed, AssChatStyle.Read(applied.Text, AssChatStyle.Defaults()));
        Assert.Equal(original[source.SelectionStart..source.SelectionEnd], applied.Text[applied.SelectionStart..applied.SelectionEnd]);
    }

    [Fact]
    public void ToshiBanPaletteAndIndependentStrokesRoundTripWithoutRewritingMessage()
    {
        var palette=AssChatStyle.DefaultPalette();
        Assert.Equal(new AssColor(50,120,200,0),palette.Panel);
        Assert.Equal(new AssColor(229,231,235,0),palette.Left.Background);
        Assert.Equal(new AssColor(179,230,167,0),palette.Right.Background);
        Assert.Equal(new AssColor(0,0,0,0),palette.Left.Text);
        const string source=@"{\chatmode2\msgtitle(Preview)}|Aki: Hello||May: Hi|";
        var baseline=AssChatStyle.Read(source,AssChatStyle.Defaults());
        var changed=palette with { Right=palette.Right with {
            Border=new AssColor(30,80,40,15),BorderWidth=3,
            Outline=new AssColor(255,255,255,20),OutlineWidth=1.5 }};
        var applied=AssChatStyle.Apply(new(source,0,0),baseline,changed);
        Assert.Equal(changed,AssChatStyle.Read(applied.Text,AssChatStyle.Defaults()));
        Assert.EndsWith("|Aki: Hello||May: Hi|",applied.Text);
        Assert.Contains(@"\chatmode2\msgtitle(Preview)",applied.Text);
        Assert.Equal(changed,AssChatStyle.Read(applied.Text,palette));
    }

    [Fact]
    public void PresetsPersistUnicodeNamesAndContainAppearanceOnly()
    {
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".json");
        try
        {
            var store = new ChatAppearancePresets(path);
            const string source = @"{\chatmode2\msgtitle(SECRET)\msgm(名前)\readtime500\msganim(250)}|Private|";
            var style = AssChatStyle.Read(source, AssChatStyle.Defaults());
            store.Add("မြန်မာ 日本語", style);
            Assert.Throws<ArgumentException>(() => store.Add("မြန်မာ 日本語", style));
            store.Replace("မြန်မာ 日本語", style with { ReadDelay = 105 });
            store.Rename("မြန်မာ 日本語", "Aurora");
            var reloaded = new ChatAppearancePresets(path);
            Assert.Equal(105, reloaded.Find("aurora")!.ReadDelay);
            var serialized = File.ReadAllText(path);
            Assert.DoesNotContain("chatmode", serialized);
            Assert.DoesNotContain("SECRET", serialized);
            Assert.DoesNotContain("msganim", serialized);
            Assert.DoesNotContain("Private", serialized);
            reloaded.Delete("Aurora");
            Assert.Empty(new ChatAppearancePresets(path).Names);
        }
        finally { File.Delete(path); }
    }
}
