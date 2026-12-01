using Xunit;
using Yoake.Core.Subtitles;

namespace Yoake.Core.Tests;

public sealed class AssPerspectiveTests
{
    private static readonly AssPoint[] Pins = [new(0.1, 0), new(1, 0.2), new(1, 0.8), new(0, 1)];

    [Fact]
    public void ReplacesEffectivePerspectiveWithoutChangingOtherTagFamilies()
    {
        const string source = @"{\mpersp()\ta3\distort(1,0,1,1,0,1)}日本語{\mpersp(0,0,1,0,1,1,0,1)  \future(x)}မြန်မာ";
        const string expected = @"{\mpersp()\ta3\distort(1,0,1,1,0,1)}日本語{\mpersp(0.1,0,1,0.2,1,0.8,0,1)  \future(x)}မြန်မာ";
        Assert.Equal(expected, AssPerspective.Set(source, Pins));
    }

    [Fact]
    public void LeavesAnimatedAndInvalidQuadsUnchanged()
    {
        const string animated = @"{\t(0,500,2,\frz20\mpersp(0,0,1,0,1,1,0,1))}text";
        Assert.True(AssPerspective.IsAnimated(animated));
        Assert.Equal(animated, AssPerspective.Set(animated, Pins));
        Assert.Equal("abc", AssPerspective.Set("abc", [new(0, 0), new(1, 1), new(1, 0), new(0, 1)]));
    }

    [Fact]
    public void NormalizedPinsRemainTheSameForWiderOrTallerRendererBounds()
    {
        AssBox first = new(20, 100, 100, 40), second = new(80, 50, 400, 100);
        foreach (var rect in new[] { first, second })
        {
            var normalized = new AssPerspectiveLayout(rect, Pins.Select(rect.Map).ToArray()).RelativePins;
            Assert.All(Pins.Zip(normalized), pair => Assert.True(VisualGeometry.Distance(pair.First, pair.Second) < 1e-12));
        }
    }
}
