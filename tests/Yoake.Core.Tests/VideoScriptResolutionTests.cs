using Xunit;
using Yoake.Core.Settings;
using Yoake.Core.Subtitles;

namespace Yoake.Core.Tests;

public sealed class VideoScriptResolutionTests
{
    [Theory]
    [InlineData(ScriptResolutionMismatchMode.Never)]
    [InlineData(ScriptResolutionMismatchMode.Ask)]
    [InlineData(ScriptResolutionMismatchMode.Set)]
    [InlineData(ScriptResolutionMismatchMode.Resample)]
    public void ExactMultiplesAndDummyVideoPreserveExplicitResolution(ScriptResolutionMismatchMode mode)
    {
        Assert.Equal(VideoScriptResolutionAction.Keep,VideoScriptResolution.Decide(1920,1080,(640,360),false,mode));
        Assert.Equal(VideoScriptResolutionAction.Keep,VideoScriptResolution.Decide(1920,1080,(800,450),true,mode));
        Assert.Equal(VideoScriptResolutionAction.Initialize,VideoScriptResolution.Decide(0,0,(640,360),false,mode));
        Assert.Equal(VideoScriptResolutionAction.Initialize,VideoScriptResolution.Decide(0,0,(640,360),true,mode));
    }
    [Theory]
    [InlineData(ScriptResolutionMismatchMode.Never,VideoScriptResolutionAction.Keep)]
    [InlineData(ScriptResolutionMismatchMode.Ask,VideoScriptResolutionAction.Ask)]
    [InlineData(ScriptResolutionMismatchMode.Set,VideoScriptResolutionAction.Set)]
    [InlineData(ScriptResolutionMismatchMode.Resample,VideoScriptResolutionAction.Resample)]
    public void NonMultipleSameAspectHonorsPolicy(ScriptResolutionMismatchMode mode,VideoScriptResolutionAction expected)
        => Assert.Equal(expected,VideoScriptResolution.Decide(1920,1080,(1280,720),false,mode));

    [Fact]
    public void AspectChangeRequiresResamplingConsentAndPartialHeaderIsNotUnset()
    {
        Assert.Equal(VideoScriptResolutionAction.Ask,VideoScriptResolution.Decide(1920,1080,(640,480),false,ScriptResolutionMismatchMode.Resample));
        Assert.Equal(VideoScriptResolutionAction.Keep,VideoScriptResolution.Decide(1920,0,(640,360),false,ScriptResolutionMismatchMode.Never));
        Assert.Equal(VideoScriptResolutionAction.Keep,VideoScriptResolution.Decide(0,1080,(640,360),true,ScriptResolutionMismatchMode.Set));
    }
}
