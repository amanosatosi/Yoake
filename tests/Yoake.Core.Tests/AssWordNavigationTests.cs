using System.Globalization;
using Yoake.Core.Subtitles;

namespace Yoake.Core.Tests;

public sealed class AssWordNavigationTests
{
    [Fact] public void MyanmarCombiningMarksStayWithinWords()
    {
        const string text="မြန်မာ စာသား";
        var second=text.IndexOf(' ');
        Assert.Equal(second+1,AssWordNavigation.Move(text,0,true));
        Assert.Equal(text.Length,AssWordNavigation.Move(text,second+1,true));
        Assert.Equal(second+1,AssWordNavigation.Move(text,text.Length,false));
        Assert.Equal(0,AssWordNavigation.Move(text,second+1,false));
    }

    [Fact] public void WordStartsSkipFollowingWhitespaceButKeepPunctuationAndNewlinesDistinct()
    {
        const string text="abc_def  !? 日本語\nnext";
        var punctuation=text.IndexOf('!');
        var japanese=text.IndexOf('日');
        var newline=text.IndexOf('\n');
        Assert.Equal(punctuation,AssWordNavigation.Move(text,0,true));
        Assert.Equal(japanese,AssWordNavigation.Move(text,punctuation,true));
        Assert.Equal(newline,AssWordNavigation.Move(text,japanese,true));
        Assert.Equal(newline+1,AssWordNavigation.Move(text,newline,true));
        Assert.Equal(japanese,AssWordNavigation.Move(text,newline,false));
        Assert.Equal(punctuation,AssWordNavigation.Move(text,japanese,false));
        Assert.Equal(0,AssWordNavigation.Move(text,punctuation,false));
    }

    [Fact] public void EveryDestinationIsAGraphemeBoundaryIncludingEmojiAndCombiningSequences()
    {
        const string text="မြန်မာ é 👩‍👩‍👧‍👦 🇲🇲 日本語";
        var boundaries=StringInfo.ParseCombiningCharacters(text).Append(text.Length).ToHashSet();
        for(var i=0;i<=text.Length;i++)
        {
            Assert.Contains(AssWordNavigation.Move(text,i,true),boundaries);
            Assert.Contains(AssWordNavigation.Move(text,i,false),boundaries);
            if(i<text.Length)Assert.True(AssWordNavigation.Move(text,i,true)>i);
            if(i>0)Assert.True(AssWordNavigation.Move(text,i,false)<i);
        }
        var latin=text.IndexOf("é",StringComparison.Ordinal);
        var emoji=text.IndexOf("👩",StringComparison.Ordinal);
        Assert.Equal(emoji,AssWordNavigation.Move(text,latin,true));
        Assert.Equal(latin,AssWordNavigation.Move(text,emoji,false));
        Assert.Equal(latin+2,AssWordNavigation.Move(text,latin+1,true));
        Assert.Equal(latin,AssWordNavigation.Move(text,latin+1,false));
    }

    [Fact] public void EmptyAndBoundaryNavigationIsStable()
    {
        Assert.Equal(0,AssWordNavigation.Move("",0,true));
        Assert.Equal(0,AssWordNavigation.Move("abc",0,false));
        Assert.Equal(3,AssWordNavigation.Move("abc",3,true));
    }
}
