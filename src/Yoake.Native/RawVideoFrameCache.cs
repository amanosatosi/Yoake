namespace Yoake.Native;

/// <summary>Single-owner, byte-bounded LRU of immutable source frames.
/// The returned working pixels are never the cached storage. No subtitle
/// state, timeline or native handle is duplicated here.</summary>
public sealed class RawVideoFrameCache
{
    private readonly Dictionary<int,LinkedListNode<(int Index,DecodedVideoFrame Frame)>> _entries=new();
    private readonly LinkedList<(int Index,DecodedVideoFrame Frame)> _lru=new();
    private IVideoProvider? _provider;
    public long Bytes { get; private set; }
    public int Count=>_entries.Count;

    public void Clear()
    {
        _entries.Clear();_lru.Clear();Bytes=0;_provider=null;
    }

    private byte[] Evict()
    {
        var last=_lru.Last!;
        _lru.RemoveLast();_entries.Remove(last.Value.Index);
        var pixels=last.Value.Frame.Pixels;
        Bytes-=pixels.LongLength;return pixels;
    }

    public DecodedVideoFrame GetFrame(IVideoProvider provider,int index,long budget,byte[]? working,out bool hit,bool retainMiss=true)
    {
        if(!ReferenceEquals(_provider,provider)){Clear();_provider=provider;}
        budget=Math.Max(0,budget);
        while(Bytes>budget)Evict();
        if(_entries.TryGetValue(index,out var node))
        {
            _lru.Remove(node);_lru.AddFirst(node);hit=true;
            return Copy(node.Value.Frame,working);
        }
        hit=false;
        var expected=(long)provider.SourceInfo.Width*provider.SourceInfo.Height*4;
        if(!retainMiss||budget==0||expected<=0||expected>budget)
            return provider.GetFrame(index,working);
        byte[]? reuse=null;
        while(_lru.Count>0&&Bytes+expected>budget)
        {
            var released=Evict();
            if(released.LongLength==expected)reuse=released;
        }
        var frame=provider.GetFrame(index,reuse);
        // Providers may return a different stride or size than their header.
        // Enforce the actual memory budget, not just the estimate.
        if(frame.Pixels.LongLength>budget)return frame;
        while(_lru.Count>0&&Bytes+frame.Pixels.LongLength>budget)Evict();
        _entries.Add(index,_lru.AddFirst((index,frame)));
        Bytes+=frame.Pixels.LongLength;
        return Copy(frame,working);
    }

    private static DecodedVideoFrame Copy(DecodedVideoFrame source,byte[]? working)
    {
        if(working is null||working.Length!=source.Pixels.Length||ReferenceEquals(working,source.Pixels))
            working=GC.AllocateUninitializedArray<byte>(source.Pixels.Length);
        source.Pixels.CopyTo(working,0);
        return source with {Pixels=working};
    }
}
