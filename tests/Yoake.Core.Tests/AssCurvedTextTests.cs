using Xunit;
using Yoake.Core.Subtitles;

namespace Yoake.Core.Tests;

public sealed class AssCurvedTextTests
{
    [Fact]
    public void ThreeHandlesProduceAnOpenCurveThroughTheMiddlePoint()
    {
        var start = new AssPoint(-100, 0);
        var middle = new AssPoint(10, -55);
        var end = new AssPoint(120, 15);
        var path = AssCurvedText.Arc(start, middle, end);
        var curve = Assert.Single(path.Curves());
        Assert.Equal(start, curve.Start);
        Assert.True(VisualGeometry.Distance(middle, curve.At(0.5)) < 1e-8);
        Assert.Equal(end, curve.End);
        Assert.Equal(start, Assert.Single(AssCurvedText.Reverse(path).Curves()).End);
    }

    [Fact]
    public void EditsFirstUsablePathAndPreservesTransformsAlignmentAndOtherPaths()
    {
        const string source = @"{\ct(bad)\ta7\t(0,800,\ctx30)}日本語{\ct(m -50 0 b -25 -10 25 -10 50 0)\rOther\ct(m 0 0 l 20 1)}မြန်မာ";
        var path = AssCurvedText.ReadPath(source)!;
        Assert.Equal(@"{\ct(bad)\ta7\t(0,800,\ctx30)}日本語{\ct(m -50 0 l 50 0)\rOther\ct(m 0 0 l 20 1)}မြန်မာ",
            AssCurvedText.SetPath(source, AssCurvedText.Straighten(path)));
        Assert.Equal(@"{\ta7\t(0,800,\ctx30)}日本語{\rOther}မြန်မာ", AssCurvedText.RemovePath(source));
    }

    [Fact]
    public void AnchorsAndOffsetsKeepUnrelatedSourceAndDoNotFlattenAnimations()
    {
        const string source = @"{\an7\ta9\ctan2\rBase\ctan8\ctx4\t(0,1000,\cty15)}text";
        Assert.Equal(8, AssCurvedText.Anchor(source, 7));
        var anchored = AssCurvedText.SetAnchor(source, 5);
        Assert.Equal(5, AssCurvedText.Anchor(anchored, 7));
        var moved = AssCurvedText.SetOffset(anchored, "ctx", -21.5);
        Assert.Equal(-21.5, AssCurvedText.Offset(moved, "ctx"));
        Assert.Equal(@"{\an7\ta9\rBase\ctx-21.5\t(0,1000,\cty15)}text", AssCurvedText.SetAnchor(moved, 0));
    }
}
