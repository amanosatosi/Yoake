namespace Yoake.Core.Subtitles.Drawing;

public enum DrawingShape { Rectangle, RoundedRectangle, Circle, Ellipse, Triangle, Polygon, Star }

public static class VectorGeometry
{
    public static VectorContour Shape(DrawingShape shape, VectorPoint from, VectorPoint to, bool legacy, int sides = 5)
    {
        var x = Math.Min(from.X, to.X);
        var y = Math.Min(from.Y, to.Y);
        var width = Math.Abs(to.X - from.X);
        var height = Math.Abs(to.Y - from.Y);
        if (shape == DrawingShape.Circle) width = height = Math.Min(width, height);
        var center = new VectorPoint(x + width / 2, y + height / 2);
        VectorContour Polygon(VectorPoint[] points)
        {
            var contour = new VectorContour(points[0]);
            contour.Segments.AddRange(points.Skip(1).Select(point => new VectorSegment(VectorSegmentKind.Line, point)));
            return contour;
        }
        if (shape == DrawingShape.Rectangle)
            return Polygon([new(x, y), new(x + width, y), new(x + width, y + height), new(x, y + height)]);
        if (shape is DrawingShape.Triangle or DrawingShape.Polygon or DrawingShape.Star)
        {
            var count = shape == DrawingShape.Triangle ? 3 : Math.Clamp(sides, 3, 64);
            if (shape == DrawingShape.Star) count *= 2;
            return Polygon(Enumerable.Range(0, count).Select(i =>
            {
                var angle = 2 * Math.PI * i / count - Math.PI / 2;
                var radius = shape == DrawingShape.Star && i % 2 == 1 ? .5 : 1;
                return center + new VectorPoint(Math.Cos(angle) * width / 2, Math.Sin(angle) * height / 2) * radius;
            }).ToArray());
        }

        var rx = shape == DrawingShape.RoundedRectangle ? Math.Min(width, height) / 6 : width / 2;
        var ry = shape == DrawingShape.RoundedRectangle ? rx : height / 2;
        var result = new VectorContour(new(x + rx, y));
        var tangent = new VectorPoint(rx, ry) * .5522847498307936;
        void Line(VectorPoint target)
        {
            if (result.Pen != target) result.Segments.Add(new(VectorSegmentKind.Line, target));
        }
        void Corner(VectorPoint target, VectorPoint control1, VectorPoint control2) =>
            result.Segments.Add(legacy ? new(VectorSegmentKind.Cubic, control1, control2, target)
                : new VectorSegment(VectorSegmentKind.Arc, target) { Arc = new(rx, ry, 0, false, true) });
        Line(new(x + width - rx, y));
        Corner(new(x + width, y + ry), result.Pen + new VectorPoint(tangent.X, 0), new(x + width, y + ry - tangent.Y));
        Line(new(x + width, y + height - ry));
        Corner(new(x + width - rx, y + height), result.Pen + new VectorPoint(0, tangent.Y), new(x + width - rx + tangent.X, y + height));
        Line(new(x + rx, y + height));
        Corner(new(x, y + height - ry), result.Pen - new VectorPoint(tangent.X, 0), new(x, y + height - ry + tangent.Y));
        Line(new(x, y + ry));
        Corner(result.Start, result.Pen - new VectorPoint(0, tangent.Y), result.Start - new VectorPoint(tangent.X, 0));
        return result;
    }

    public static bool Split(VectorContour contour, int index)
    {
        var original = contour.Segments[index];
        var start = index == 0 ? contour.Start : contour.Segments[index - 1].Points.LastOrDefault();
        if (original.Kind is not (VectorSegmentKind.Line or VectorSegmentKind.Quadratic or VectorSegmentKind.Cubic or VectorSegmentKind.Arc) ||
            index > 0 && contour.Segments[index - 1].Kind is VectorSegmentKind.Spline or VectorSegmentKind.ExtendSpline or VectorSegmentKind.CloseSpline)
            return false;
        var end = original.Points[^1];
        var a = VectorPoint.Mix(start, original.Points[0], .5);
        VectorSegment left;
        VectorSegment right;
        switch (original.Kind)
        {
            case VectorSegmentKind.Arc:
                if (!SplitArc(start, end, original.Arc, out var arcPoint, out var arc)) return false;
                left = new(original.Kind, arcPoint) { Arc = arc };
                right = new(original.Kind, end) { Arc = arc };
                break;
            case VectorSegmentKind.Cubic:
                var b = VectorPoint.Mix(original.Points[0], original.Points[1], .5);
                var c = VectorPoint.Mix(original.Points[1], end, .5);
                var d = VectorPoint.Mix(a, b, .5);
                var e = VectorPoint.Mix(b, c, .5);
                var mid = VectorPoint.Mix(d, e, .5);
                left = new(original.Kind, a, d, mid);
                right = new(original.Kind, e, c, end);
                break;
            case VectorSegmentKind.Quadratic:
                var control = VectorPoint.Mix(original.Points[0], end, .5);
                left = new(original.Kind, a, VectorPoint.Mix(a, control, .5));
                right = new(original.Kind, control, end);
                break;
            default:
                left = new(original.Kind, a);
                right = original.Copy();
                break;
        }
        contour.Segments[index] = left;
        contour.Segments.Insert(index + 1, right);
        return true;
    }

    private static bool SplitArc(VectorPoint start, VectorPoint end, VectorArc input, out VectorPoint midpoint, out VectorArc arc)
    {
        midpoint = VectorPoint.Mix(start, end, .5);
        arc = input with { LargeArc = false };
        var rx = Math.Abs(input.RadiusX);
        var ry = Math.Abs(input.RadiusY);
        if (start == end) return false;
        if (rx == 0 || ry == 0) return true;
        // SVG endpoint to center conversion, also used by Mangetsu's arc reader.
        var angle = input.Rotation * Math.PI / 180;
        var cosine = Math.Cos(angle);
        var sine = Math.Sin(angle);
        var half = (start - end) * .5;
        var x = cosine * half.X + sine * half.Y;
        var y = -sine * half.X + cosine * half.Y;
        var normalized = x * x / (rx * rx) + y * y / (ry * ry);
        if (normalized <= double.Epsilon) return false;
        if (normalized > 1)
        {
            var stretch = Math.Sqrt(normalized);
            rx *= stretch;
            ry *= stretch;
            normalized = 1;
        }
        var offset = Math.Sqrt(Math.Max(0, 1 / normalized - 1)) * (input.LargeArc == input.Sweep ? -1 : 1);
        var cx = offset * rx * y / ry;
        var cy = -offset * ry * x / rx;
        var first = Math.Atan2((y - cy) / ry, (x - cx) / rx);
        var last = Math.Atan2((-y - cy) / ry, (-x - cx) / rx);
        var sweep = last - first;
        if (input.Sweep && sweep < 0) sweep += 2 * Math.PI;
        if (!input.Sweep && sweep > 0) sweep -= 2 * Math.PI;
        var middleAngle = first + sweep / 2;
        var px = cx + rx * Math.Cos(middleAngle);
        var py = cy + ry * Math.Sin(middleAngle);
        midpoint += new VectorPoint(cosine * px - sine * py, sine * px + cosine * py);
        arc = arc with { RadiusX = rx, RadiusY = ry };
        return double.IsFinite(midpoint.X) && double.IsFinite(midpoint.Y);
    }

    public static bool Reverse(VectorContour contour)
    {
        if (contour.Segments.Any(segment => segment.Kind is VectorSegmentKind.Spline or VectorSegmentKind.ExtendSpline or VectorSegmentKind.CloseSpline))
            return false;
        var pen = contour.Start;
        var reversed = new List<VectorSegment>(contour.Segments.Count);
        foreach (var segment in contour.Segments)
        {
            var points = segment.Points.SkipLast(1).Reverse().Append(pen).ToArray();
            reversed.Add(new(segment.Kind, points) { Arc = segment.Kind == VectorSegmentKind.Arc
                ? segment.Arc with { Sweep = !segment.Arc.Sweep } : segment.Arc });
            pen = segment.Points[^1];
        }
        contour.Start = pen;
        contour.Segments.Clear();
        reversed.Reverse();
        contour.Segments.AddRange(reversed);
        return true;
    }

    public static VectorDrawing Convert(VectorDrawing original, DrawingFormat format)
    {
        if (original.IsClip || format is DrawingFormat.Clip or DrawingFormat.InverseClip)
            throw new InvalidOperationException("Clip geometry has its own scale and cannot be converted into a drawing group.");
        if (original.Format == format) return original.Copy();
        var result = original.Copy();
        var modern = format == DrawingFormat.Modern;
        if (!modern && (original.Components.Count != 1 || original.Components[0].Overrides.Length > 0 ||
            original.Components[0].Contours.Any(contour => contour.Operation != ContourOperation.Add ||
                contour.Segments.Any(segment => segment.Kind is VectorSegmentKind.Arc or VectorSegmentKind.Quadratic))))
            throw new InvalidOperationException("Legacy ASS cannot preserve this drawing’s components, subtraction, quadratic segments or arcs. The drawing was left unchanged.");
        var scale = original.ScriptScale;
        result.Format = format;
        result.Scale = 1;
        foreach (var component in result.Components)
        {
            foreach (var contour in component.Contours)
            {
                contour.Start *= scale;
                foreach (var segment in contour.Segments)
                    for (var i = 0; i < segment.Points.Length; i++)
                        segment.Points[i] *= scale;
            }
        }
        return result;
    }
}
