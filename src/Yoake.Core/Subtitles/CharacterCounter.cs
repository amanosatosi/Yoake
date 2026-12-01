using System.Globalization;
using System.Text;
using Yoake.Core.Settings;

namespace Yoake.Core.Subtitles;

public readonly record struct CharacterCount(int Characters, int LongestLine, double? CharactersPerSecond);

public static class CharacterCounter
{
    public static CharacterCount Count(string ass, long durationMs, CharacterCounterPreferences settings)
    {
        var plain=AssTextOperations.PlainTextForSorting(ass);
        var display=new StringBuilder(plain.Length);
        for(var index=0;index<plain.Length;index++)
        {
            var character=plain[index];
            if(character=='\\'&&index+1<plain.Length)
            {
                var escaped=plain[index+1];
                if(escaped is 'N' or 'n' or 'h' or '\\' or '{' or '}')
                {
                    display.Append(escaped=='N'?'\n':escaped is 'n' or 'h'?' ':escaped);
                    index++;
                    continue;
                }
            }
            display.Append(character);
        }
        var total=0; var longest=0; var line=0;
        var elements=StringInfo.GetTextElementEnumerator(display.ToString());
        while(elements.MoveNext())
        {
            var element=elements.GetTextElement();
            if(element[0] is '\r' or '\n') {longest=Math.Max(line,longest);line=0;continue;}
            var rune=Rune.TryGetRuneAt(element,0,out var first)?first:Rune.ReplacementChar;
            if(settings.IgnoreWhitespace&&Rune.IsWhiteSpace(rune))continue;
            if(settings.IgnorePunctuation&&Rune.GetUnicodeCategory(rune) is UnicodeCategory.ConnectorPunctuation or UnicodeCategory.DashPunctuation or
                UnicodeCategory.OpenPunctuation or UnicodeCategory.ClosePunctuation or UnicodeCategory.InitialQuotePunctuation or
                UnicodeCategory.FinalQuotePunctuation or UnicodeCategory.OtherPunctuation)continue;
            total++;line++;
        }
        return new(total,Math.Max(line,longest),durationMs>0?total*1000d/durationMs:null);
    }
}
