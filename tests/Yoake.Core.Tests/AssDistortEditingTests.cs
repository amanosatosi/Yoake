using Xunit;
using Yoake.Core.Subtitles;

namespace Yoake.Core.Tests;

public sealed class AssDistortEditingTests
{
    [Fact]
    public void EditsOneCornerInTheInitialRunAndPreservesOtherOperands()
    {
        const string source = @"{\distort(1,0,1,1,0,1,)\distort(~+0.2, 0,1,1,0,1,0,0)}日本語\hword{\r\distort(2,0,1,1,0,1)\mpersp()}မြန်မာ";
        var pins = AssVisualTags.Distort(source)!.ToArray();
        Assert.Equal(new AssPoint(1.2, 0), pins[1]);
        pins[0] = new(0.1, 0.2);
        Assert.Equal(source.Replace("1,1,0,1,0,0)", "1,1,0,1,0.1,0.2)", StringComparison.Ordinal),
            AssVisualTags.SetDistort(source, pins, 0));
    }

    [Fact]
    public void LegacyTrailingCommaHasImplicitTopLeftAndUpgradesOnEdit()
    {
        const string source = @"{\distort(1,0,1,1,0,1,)}A";
        var pins = AssVisualTags.Distort(source)!.ToArray();
        Assert.Equal(default, pins[0]);
        pins[0] = new(0.2, 0.1);
        Assert.Equal(@"{\distort(1,0,1,1,0,1,0.2,0.1)}A", AssVisualTags.SetDistort(source, pins, 0));
    }

    [Fact]
    public void MeasurementDomainIncludesSpacesNonBreakingSpacesAndLayoutOverrides()
    {
        const string domain = "{\\fs40}  日本 語\\hword\u00a0မြန်မာ\\N{\\an5}second line";
        Assert.Equal(domain, AssVisualTags.DistortMeasurementSource(domain + @"{\fs50}other domain"));
    }
}
