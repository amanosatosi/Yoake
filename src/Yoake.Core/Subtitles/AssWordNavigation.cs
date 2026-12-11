using System.Globalization;
using System.Text;

namespace Yoake.Core.Subtitles;

// Word-start movement follows the observable Scintilla behavior shipped in
// Toshi-ban's wxWidgets 3.2.10 (Document::NextWordStart and WordCharacterClass).
// This implementation operates on .NET text elements rather than UTF-8
// code points, so every destination is a complete grapheme boundary.
public static class AssWordNavigation
{
    private enum Kind { Space, Newline, Word, Punctuation }

    public static int Move(string text,int position,bool forward)
    {
        ArgumentNullException.ThrowIfNull(text);
        position=Math.Clamp(position,0,text.Length);
        if(text.Length==0||forward&&position==text.Length||!forward&&position==0)return position;
        var starts=StringInfo.ParseCombiningCharacters(text);
        var index=position==text.Length?starts.Length:Array.BinarySearch(starts,position);
        if(index<0)
        {
            // A programmatic caret may be inside a cluster. Repair it in the
            // requested direction without skipping a second cluster.
            var next=~index;
            return forward?(next==starts.Length?text.Length:starts[next]):starts[next-1];
        }
        Kind At(int i)=>Classify(text,starts[i]);
        if(forward)
        {
            var kind=At(index);
            do{index++;}while(index<starts.Length&&At(index)==kind);
            while(index<starts.Length&&At(index)==Kind.Space)index++;
        }
        else
        {
            while(index>0&&At(index-1)==Kind.Space)index--;
            if(index>0)
            {
                var kind=At(index-1);
                do{index--;}while(index>0&&At(index-1)==kind);
            }
        }
        return index==starts.Length?text.Length:starts[index];
    }

    private static Kind Classify(string text,int start)
    {
        if(!Rune.TryGetRuneAt(text,start,out var rune))return Kind.Space;
        var value=rune.Value;
        if(value is 10 or 13)return Kind.Newline;
        if(value<128)
        {
            if(value<32||value==32)return Kind.Space;
            if(value is >=65 and <=90 or >=97 and <=122 or >=48 and <=57 or 95)return Kind.Word;
            return Kind.Punctuation;
        }
        return Rune.GetUnicodeCategory(rune) switch
        {
            UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator=>Kind.Newline,
            UnicodeCategory.SpaceSeparator or UnicodeCategory.Control or UnicodeCategory.Format or
                UnicodeCategory.Surrogate or UnicodeCategory.PrivateUse or UnicodeCategory.OtherNotAssigned=>Kind.Space,
            UnicodeCategory.UppercaseLetter or UnicodeCategory.LowercaseLetter or UnicodeCategory.TitlecaseLetter or
                UnicodeCategory.ModifierLetter or UnicodeCategory.OtherLetter or UnicodeCategory.DecimalDigitNumber or
                UnicodeCategory.LetterNumber or UnicodeCategory.OtherNumber or UnicodeCategory.NonSpacingMark or
                UnicodeCategory.SpacingCombiningMark or UnicodeCategory.EnclosingMark=>Kind.Word,
            _=>Kind.Punctuation
        };
    }
}
