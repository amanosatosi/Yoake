using Yoake.Core.Settings;
using Yoake.Core.Subtitles;

namespace Yoake.Core.Audio;

public enum AudioNeighborStyle { Inactive, Selected, Primary }
public readonly record struct AudioNeighborRange(long Start,long End,AudioNeighborStyle Style);

public static class AudioNeighborTiming
{
    // Match the release controller: selected lines are always separate from
    // inactive lines, even with inactive visibility disabled. Previous/next
    // picks the closest eligible row, then excludes it if already selected.
    public static IEnumerable<AssEvent> Inactive(IReadOnlyList<AssEvent> rows,AssEvent? active,
        IReadOnlySet<AssEvent> selected,AudioInactiveLineMode mode,bool includeComments)
    {
        bool Eligible(AssEvent row)=>includeComments||!row.IsComment;
        if(mode==AudioInactiveLineMode.None)yield break;
        if(mode==AudioInactiveLineMode.All)
        {
            foreach(var row in rows)
                if(!ReferenceEquals(row,active)&&!selected.Contains(row)&&Eligible(row))yield return row;
            yield break;
        }
        var index=-1;
        for(var i=0;i<rows.Count;i++)if(ReferenceEquals(rows[i],active)){index=i;break;}
        if(index<0)yield break;
        for(var i=index-1;i>=0;i--)if(Eligible(rows[i]))
        {if(!selected.Contains(rows[i]))yield return rows[i];break;}
        if(mode==AudioInactiveLineMode.PreviousAndNext)
            for(var i=index+1;i<rows.Count;i++)if(Eligible(rows[i]))
            {if(!selected.Contains(rows[i]))yield return rows[i];break;}
    }

    // Partition visible time into non-overlapping style spans. Primary wins
    // over selected, selected over inactive; overlapping neighbors never
    // accumulate alpha or obscure the primary spectrum.
    public static AudioNeighborRange[] VisibleRanges(IEnumerable<AudioNeighborRange> ranges,long start,long end)
    {
        if(end<=start)return [];
        var changes=new SortedDictionary<long,int[]>();
        void Change(long at,AudioNeighborStyle style,int delta)
        {
            if(!changes.TryGetValue(at,out var counts))changes[at]=counts=new int[3];
            counts[(int)style]+=delta;
        }
        foreach(var range in ranges)
        {
            var left=Math.Max(start,range.Start);var right=Math.Min(end,range.End);
            if(right<=left)continue;
            Change(left,range.Style,1);Change(right,range.Style,-1);
        }
        var active=new int[3];var previous=start;List<AudioNeighborRange> result=[];
        foreach(var (at,delta) in changes)
        {
            var style=Array.FindLastIndex(active,count=>count>0);
            if(at>previous&&style>=0)
            {
                var range=new AudioNeighborRange(previous,at,(AudioNeighborStyle)style);
                if(result.Count>0&&result[^1].End==previous&&result[^1].Style==range.Style)
                    result[^1]=result[^1] with{End=at};
                else result.Add(range);
            }
            for(var i=0;i<active.Length;i++)active[i]+=delta[i];
            previous=at;
        }
        return result.ToArray();
    }
}
