using Yoake.Core.Subtitles;

namespace Yoake.Core.Tests;

public sealed class GridScrollPolicyTests
{
    [Theory]
    [InlineData(400,20,380)]
    [InlineData(400,60,340)]
    [InlineData(20,40,0)]
    [InlineData(0,20,0)]
    [InlineData(400,0,0)]
    public void TrailingSpaceAllowsTheLastRealRowToReachTheTop(double viewport,double row,double expected)
        => Assert.Equal(expected,GridScrollPolicy.TrailingSpace(viewport,row));
}
