using Yoake.Core.Audio;

namespace Yoake.Core.Tests;

public sealed class SyntheticAudioTests
{
    [Fact]
    public void BlankHasAegisubDurationAndNoNoise()
    {
        Assert.Equal(396900000L,SyntheticAudio.SampleCount);
        Assert.True(SyntheticAudio.TryParse(SyntheticAudio.BlankSource,out var noise));
        Assert.False(noise);
        Assert.All(SyntheticAudio.Read(noise,123,500),x=>Assert.Equal(0f,x));
        Assert.Equal(3,SyntheticAudio.Read(false,SyntheticAudio.SampleCount-3,50).Length);
        Assert.Empty(SyntheticAudio.Read(false,SyntheticAudio.SampleCount,50));
    }

    [Fact]
    public void NoiseIsBoundedAndIndependentOfRequestSize()
    {
        Assert.True(SyntheticAudio.TryParse(SyntheticAudio.NoiseSource,out var noise));
        Assert.True(noise);
        var first=SyntheticAudio.Read(noise,12345,1000);
        Assert.Equal(first.Skip(100).Take(300).ToArray(),SyntheticAudio.Read(noise,12445,300));
        Assert.All(first,x=>Assert.InRange(x,-SyntheticAudio.NoiseAmplitude,SyntheticAudio.NoiseAmplitude));
        Assert.Contains(first,x=>x!=0f);
        Assert.False(SyntheticAudio.TryParse("dummy-audio:arbitrary",out _));
    }
}
