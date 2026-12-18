using Yoake.Core.Subtitles;

namespace Yoake.Core.Tests;

public sealed class AssWordNavigationTests
{
    [Fact]
    public void MyanmarUsesEnglishWordEndAndStartRatherThanSyllableBoundaries()
    {
        const string text = "ကောင်းတယ် မြန်မာစာ။ next";
        var p = new AssEditorProjection(text, betterView: false);
        var space = text.IndexOf(' ');
        var punctuation = text.IndexOf('။');
        Assert.True(AssWordNavigation.TryMove(p, 0, true, out var right));
        Assert.Equal(space, right);
        Assert.True(AssWordNavigation.TryMove(p, space, false, out var left));
        Assert.Equal(0, left);
        Assert.True(AssWordNavigation.TryMove(p, space, true, out right));
        Assert.Equal(punctuation, right);
        Assert.True(AssWordNavigation.TryMove(p, punctuation, false, out left));
        Assert.Equal(space + 1, left);
        Assert.False(AssWordNavigation.TryMove(p, punctuation, true, out _));
        Assert.False(AssWordNavigation.TryMove(p, text.Length, false, out _));
    }

    [Theory]
    [InlineData("hello world!")]
    [InlineData("私は日本語を話します。")]
    [InlineData("é 👩‍👩‍👧‍👦 🇲🇲")]
    [InlineData("hello \r\n world")]
    public void OrdinaryTextAlwaysDelegatesToAvalonia(string text)
    {
        var p = new AssEditorProjection(text, betterView: false);
        for (var i = 0; i <= text.Length; i++)
        {
            Assert.False(AssWordNavigation.TryMove(p, i, true, out _));
            Assert.False(AssWordNavigation.TryMove(p, i, false, out _));
        }
    }

    [Fact]
    public void FontPayloadIncludesSpacesPunctuationAndNonLatinNames()
    {
        const string text = @"{\fnNoto Sans Myanmar (UI)-Bold\fs40\furim(2,3)}abc";
        var p = new AssEditorProjection(text, betterView: false);
        var start = text.IndexOf("Noto", StringComparison.Ordinal);
        var end = text.IndexOf(@"\fs", StringComparison.Ordinal);
        for (var i = start; i < end; i++)
            Assert.Equal<(int Start, int End)?>((start, end), AssWordNavigation.FontAt(p, i));
        Assert.Null(AssWordNavigation.FontAt(p, start - 1));
        Assert.Null(AssWordNavigation.FontAt(p, end));
        Assert.True(AssWordNavigation.TryMove(p, start, true, out var right));
        Assert.Equal(end, right);
        Assert.True(AssWordNavigation.TryMove(p, end, false, out var left));
        Assert.Equal(start, left);
        var extension = text.IndexOf(@"\furim", StringComparison.Ordinal);
        Assert.True(AssWordNavigation.TryMove(p, extension, true, out right));
        Assert.Equal(extension + @"\furim".Length, right);
        Assert.True(AssWordNavigation.TryMove(p, extension + @"\furim".Length, false, out left));
        Assert.Equal(extension, left);
        Assert.Equal(text, p.Source);
    }

    [Fact]
    public void FoldedTagsNeverExposeHiddenFontArguments()
    {
        var p = new AssEditorProjection(@"{\fnNoto Sans\fs40}abc", foldTags: true);
        for (var i = 0; i <= p.Display.Length; i++)
        {
            Assert.Null(AssWordNavigation.FontAt(p, i));
            Assert.False(AssWordNavigation.TryMove(p, i, true, out _));
            Assert.False(AssWordNavigation.TryMove(p, i, false, out _));
        }
    }
}
