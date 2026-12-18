using Yoake.Core.Media;
using Yoake.Native;
using Xunit;

namespace Yoake.UI.Tests;

public sealed class RawVideoFrameCacheTests
{
    [Fact]
    public void RevisitedFramesAreRawAndBudgetEvictsLeastRecentlyUsed()
    {
        using var provider=new DummyVideoProvider(new DummyVideoOptions{Width=32,Height=16,FrameCount=10,Checkerboard=true});
        var cache=new RawVideoFrameCache();
        var budget=32*16*4*2;
        var first=cache.GetFrame(provider,1,budget,null,out var hit);
        Assert.False(hit);var expected=(byte[])first.Pixels.Clone();
        Array.Fill(first.Pixels,(byte)123);
        var second=cache.GetFrame(provider,2,budget,first.Pixels,out hit);Assert.False(hit);
        var revisit=cache.GetFrame(provider,1,budget,second.Pixels,out hit);
        Assert.True(hit);Assert.Equal(expected,revisit.Pixels);
        cache.GetFrame(provider,3,budget,revisit.Pixels,out hit);Assert.False(hit);
        cache.GetFrame(provider,2,budget,null,out hit);Assert.False(hit);
        Assert.Equal(2,cache.Count);Assert.True(cache.Bytes<=budget);
        cache.GetFrame(provider,2,0,null,out hit);Assert.False(hit);Assert.Equal(0,cache.Bytes);
    }

    [Fact]
    public void ChangingProviderNeverReusesOldPixels()
    {
        using var first=new DummyVideoProvider(new DummyVideoOptions{Width=32,Height=16,FrameCount=10});
        using var second=new DummyVideoProvider(new DummyVideoOptions{Width=32,Height=16,FrameCount=10,Checkerboard=true});
        var cache=new RawVideoFrameCache();
        cache.GetFrame(first,0,4096,null,out _);
        cache.GetFrame(second,0,4096,null,out var hit);
        Assert.False(hit);Assert.Equal(1,cache.Count);
        cache.GetFrame(second,0,1,null,out hit);Assert.False(hit);Assert.Equal(0,cache.Bytes);
    }

    [Fact]
    public void SequentialMissDoesNotPollutePausedCacheOrAliasRawPixels()
    {
        using var provider=new DummyVideoProvider(new DummyVideoOptions{Width=32,Height=16,FrameCount=10});
        var cache=new RawVideoFrameCache();
        var budget=32*16*4*2;
        var first=cache.GetFrame(provider,0,budget,null,out _);
        var expected=(byte[])first.Pixels.Clone();
        Array.Fill(first.Pixels,(byte)3);
        var playback=cache.GetFrame(provider,1,budget,first.Pixels,out var hit,retainMiss:false);
        Assert.False(hit);Assert.Same(first.Pixels,playback.Pixels);
        Assert.Equal(1,cache.Count);
        Array.Fill(playback.Pixels,(byte)7);
        var revisit=cache.GetFrame(provider,0,budget,playback.Pixels,out hit,retainMiss:false);
        Assert.True(hit);Assert.Equal(expected,revisit.Pixels);
    }
}
