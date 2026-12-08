using Yoake.Core.Subtitles;
using Yoake.Core.Subtitles.Drawing;

namespace Yoake.Core.Tests;

public sealed class VectorDrawingTests
{
    [Theory]
    [InlineData("", ContourOperation.Add)]
    [InlineData("h", ContourOperation.Hole)]
    [InlineData("k", ContourOperation.Knockout)]
    public void RoundTripsEveryMangetsuCommandWithItsOwnOperation(string prefix, ContourOperation operation)
    {
        var source = $" {prefix}m -10.25 2.5 {prefix}l 20 30 21 -1 {prefix}b 4 5 8 9 30 31 " +
            $"{prefix}q 50 25 35 41 {prefix}a 32.5 23 15 1 0 41 51 {prefix}s 20 10 30 40 50 70 60 80 " +
            $"{prefix}p 70 90 {prefix}c {prefix}n 1 2 {prefix}l 2 3 ";
        var drawing = VectorDrawingSource.Parse(source, DrawingFormat.Modern);
        var contours = Assert.Single(drawing.Components).Contours;
        Assert.All(contours, contour => Assert.Equal(operation, contour.Operation));
        Assert.False(contours[1].ClosePrevious);
        Assert.Equal(new VectorPoint(-10.25, 2.5), contours[0].Start);
        Assert.Equal(new[] { VectorSegmentKind.Line, VectorSegmentKind.Line, VectorSegmentKind.Cubic,
            VectorSegmentKind.Quadratic, VectorSegmentKind.Arc, VectorSegmentKind.Spline,
            VectorSegmentKind.ExtendSpline, VectorSegmentKind.ExtendSpline, VectorSegmentKind.CloseSpline },
            contours[0].Segments.Select(segment => segment.Kind));
        Assert.Equal(new VectorArc(32.5, 23, 15, true, false), contours[0].Segments[4].Arc);
        Assert.Equal(source, VectorDrawingSource.Serialize(drawing));
    }

    [Fact]
    public void ReplaceKeepsOriginalEventAndUntouchedComponentSource()
    {
        var original = @"before {\an7\draw1\future(x)}m -10.5 0 l 25 5 {\c&HFF&\4bord2}m   3 4 q 5 6 7 8{\draw0\i1}after{\iclip(3,m 0 0 a 2 3 10 0 1 5 5)}";
        var targets = EventDrawingSource.Find(original);
        Assert.Equal(2, targets.Count);
        var target = targets[0];
        var drawing = VectorDrawingSource.Parse(target.Path(original), target.Format, target.Scale);
        Assert.Equal(original, EventDrawingSource.Replace(original, target, drawing));
        drawing.Components[0].Contours[0].Segments[0].Points[0] = new(44, -12.75);
        var edited = EventDrawingSource.Replace(original, target, drawing);
        Assert.Equal(original.Replace("l 25 5 ", "l 44 -12.75 ", StringComparison.Ordinal), edited);
        var clip = targets[1];
        Assert.Equal(DrawingFormat.InverseClip, clip.Format);
        Assert.Equal(3, clip.Scale);
        var clipDrawing = VectorDrawingSource.Parse(clip.Path(original), clip.Format, clip.Scale);
        Assert.Equal(.25, clipDrawing.ScriptScale);
        Assert.Equal(VectorSegmentKind.Arc, Assert.Single(Assert.Single(clipDrawing.Components).Contours).Segments[0].Kind);
    }

    [Fact]
    public void FrontAndBackPaintComponentsShareCoordinatesAndKeepOrder()
    {
        var drawing = VectorDrawingSource.Parse(@"m -1 2 l 20 30 hm 4 5 hl 6 7{\c&HFF&}m -1 2 l 20 30 km 5 6 kl 7 8", DrawingFormat.Modern);
        var front = drawing.Components[0];
        var back = drawing.Components[1];
        front.Overrides = @"{\c&H00FF00&\3bs4\future(5)}";
        (drawing.Components[0], drawing.Components[1]) = (back, front);
        var result = VectorDrawingSource.Parse(VectorDrawingSource.Serialize(drawing), DrawingFormat.Modern);
        Assert.Equal(ContourOperation.Knockout, result.Components[0].Contours[1].Operation);
        Assert.Equal(ContourOperation.Hole, result.Components[1].Contours[1].Operation);
        Assert.Equal(result.Components[0].Contours[0].Start, result.Components[1].Contours[0].Start);
        Assert.Contains(@"\future(5)", result.Components[1].Overrides);
    }

    [Theory]
    [InlineData("m 2")]
    [InlineData("m 2 0 z")]
    [InlineData("m 0 0 kl 1 1")]
    [InlineData("m 0 0 a 2 3 4 2 0 5 6")]
    [InlineData("m 0 0 p 2 3")]
    public void InvalidDraftsReportTheSourceLocation(string input)
    {
        var error = Assert.Throws<DrawingSyntaxException>(() => VectorDrawingSource.Parse(input, DrawingFormat.Modern));
        Assert.InRange(error.Position, 0, input.Length);
        Assert.StartsWith("Column ", error.Message);
    }

    [Fact]
    public void LegacyConversionUsesScriptUnitsAndRejectsLossyConversion()
    {
        var original = @"A{\p3\bord1}m -8 4 l 16 12{\p0\i1}B";
        var target = Assert.Single(EventDrawingSource.Find(original));
        var legacy = VectorDrawingSource.Parse(target.Path(original), target.Format, target.Scale);
        var modern = VectorGeometry.Convert(legacy, DrawingFormat.Modern);
        Assert.Equal(@"A{\draw1\bord1}m -2 1 l 4 3{\draw0\i1}B", EventDrawingSource.Replace(original, target, modern));
        Assert.Throws<InvalidOperationException>(() => VectorGeometry.Convert(
            VectorDrawingSource.Parse("m 0 0 q 12 3 4 6", DrawingFormat.Modern), DrawingFormat.Legacy));
        Assert.Throws<DrawingSyntaxException>(() => VectorDrawingSource.Parse("hm 0 0 hl 3 3", DrawingFormat.Clip));
    }

    [Fact]
    public void SplitAndReverseKeepQuadraticAndCubicGeometry()
    {
        var drawing = VectorDrawingSource.Parse("m 0 0 q 20 40 40 0 b 50 10 60 10 70 0", DrawingFormat.Modern);
        var contour = Assert.Single(drawing.Components[0].Contours);
        Assert.True(VectorGeometry.Split(contour, 0));
        Assert.Equal(new VectorPoint(20, 20), contour.Segments[0].Points[^1]);
        Assert.Equal(new VectorPoint(30, 20), contour.Segments[1].Points[0]);
        Assert.True(VectorGeometry.Reverse(contour));
        Assert.Equal(new VectorPoint(70, 0), contour.Start);
        Assert.Equal(new VectorPoint(60, 10), contour.Segments[0].Points[0]);
        Assert.Equal(new VectorPoint(0, 0), contour.Pen);
    }

    [Fact]
    public void ArcSplittingKeepsTwoNativeArcsAndTheCircleMidpoint()
    {
        var contour = VectorDrawingSource.Parse("m 0 0 a 10 10 0 0 1 20 0", DrawingFormat.Modern).Components[0].Contours[0];
        Assert.True(VectorGeometry.Split(contour, 0));
        Assert.All(contour.Segments, segment => Assert.Equal(VectorSegmentKind.Arc, segment.Kind));
        Assert.Equal(10, contour.Segments[0].Points[0].X, 8);
        Assert.Equal(-10, contour.Segments[0].Points[0].Y, 8);
        Assert.Equal(new VectorPoint(20, 0), contour.Pen);
    }

    [Fact]
    public void MultilineSourcePublishesOneAssEventLine()
    {
        var drawing = VectorDrawingSource.Parse("m 0 0\r\nl 12 20", DrawingFormat.Modern);
        Assert.Equal("m 0 0\r\nl 12 20", VectorDrawingSource.Serialize(drawing));
        Assert.Equal(@"A{\draw1}m 0 0 l 12 20{\draw0}B", EventDrawingSource.Insert("AB", 1, drawing));
    }

    [Fact]
    public void LargeDrawingRetainsEveryCoordinateThroughAVisualEdit()
    {
        var original = "m 0 0 l " + string.Join(' ', Enumerable.Range(1, 10000).Select(i => FormattableString.Invariant($"{i} {-i / 4.0}")));
        var drawing = VectorDrawingSource.Parse(original, DrawingFormat.Modern);
        var segments = drawing.Components[0].Contours[0].Segments;
        Assert.Equal(10000, segments.Count);
        Assert.Equal(original, VectorDrawingSource.Serialize(drawing));
        segments[5000].Points[0] += new VectorPoint(.25, 1.5);
        var edited = VectorDrawingSource.Parse(VectorDrawingSource.Serialize(drawing), DrawingFormat.Modern);
        Assert.Equal(segments[5000].Points[0], edited.Components[0].Contours[0].Segments[5000].Points[0]);
    }
}
