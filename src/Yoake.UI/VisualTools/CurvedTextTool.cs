using Avalonia;
using Avalonia.Input;
using Avalonia.Media;
using Yoake.Core.Subtitles;
using Yoake.UI.ViewModels;

namespace Yoake.UI.VisualTools;

public sealed class CurvedTextTool : VisualTool
{
    private AssVectorPath? _baseline;
    private string? _cachedText;
    private AssVectorPath? _cachedPath;
    private bool _hasPathSource;
    private string _mode = "Arc";
    private HashSet<int> _selected = [];
    private AssEvent? _selectionLine;
    private int _handle;
    private double _scale;
    private bool _box;
    private AssPoint _boxEnd;
    private HashSet<int> _boxOriginal = [];

    private AssVectorPath? Path(VisualToolContext context, VisualLine line)
    {
        if (_cachedText != line.Text)
        {
            _cachedText = line.Text;
            _cachedPath = AssCurvedText.ReadPath(line.Text);
            _hasPathSource = _cachedPath is not null || AssCurvedText.HasPathSource(line.Text);
        }
        if (_hasPathSource) return _cachedPath;
        var width = context.Model.ScriptSize.Width * 0.38;
        var start = new AssPoint(-width * ((line.Alignment - 1) % 3) / 2, 0);
        var path = new AssVectorPath();
        path.Append(start, false);
        path.Append(VisualGeometry.Add(start, new(width, 0)), false);
        return path;
    }

    private static double Scale(VisualLine line) => Math.Max(0, AssVisualTags.Scalar(line.Text, "scale", 100) / 100);
    private static AssPoint Map(VisualLine line, double scale, AssPoint point) => VisualGeometry.Add(line.Position, VisualGeometry.Multiply(point, scale));

    public override void Render(VisualCanvas canvas)
    {
        if (canvas.Context.Active is not { } line) return;
        PrepareSelection(line);
        var path = Path(canvas.Context, line);
        if (path is null)
        {
            canvas.Label("This curve uses path syntax the visual tool cannot edit", canvas.Context.Video.TopLeft + new Vector(8, 8));
            return;
        }
        var scale = Scale(line);
        if (scale <= 0) return;
        Point Screen(AssPoint point) => canvas.Screen(Map(line, scale, point));
        var geometry = new StreamGeometry();
        using (var drawing = geometry.Open())
        {
            drawing.BeginFigure(Screen(path.Commands[0].Points[0]), false);
            foreach (var curve in path.Curves())
            {
                if (curve.Cubic) drawing.CubicBezierTo(Screen(curve.Control1), Screen(curve.Control2), Screen(curve.End));
                else drawing.LineTo(Screen(curve.End));
            }
            drawing.EndFigure(false);
        }
        canvas.Path(geometry);
        var mode = Mode(canvas.Context, path);
        if (mode == "Arc")
        {
            var arc = path.Curves().Single();
            for (var i = 0; i < 3; i++) canvas.Handle(Map(line, scale, arc.At(i * 0.5)), HandleShape.Circle, Initial is not null && i == _handle);
        }
        else if (mode is "Along path" or "Normal offset")
        {
            var (point, normal) = OffsetPoint(path, AssCurvedText.Offset(line.Text, "ctx"));
            var offset = mode == "Normal offset" ? AssCurvedText.Offset(line.Text, "cty") : 0;
            var handle = Map(line, scale, VisualGeometry.Add(point, VisualGeometry.Multiply(normal, offset)));
            if (mode == "Normal offset") canvas.Line(Map(line, scale, point), handle, canvas.Detail, dashed: true);
            canvas.Handle(handle, HandleShape.Circle, Initial is not null);
        }
        else if (mode == "Move curve") canvas.Handle(line.Position, HandleShape.Triangle, Initial is not null);
        else
        {
            foreach (var curve in path.Curves().Where(curve => curve.Cubic))
            {
                canvas.ScreenLine(Screen(curve.Start), Screen(curve.Control1), canvas.Detail, true);
                canvas.ScreenLine(Screen(curve.Control2), Screen(curve.End), canvas.Detail, true);
            }
            foreach (var item in path.Handles())
                canvas.Handle(Map(line, scale, item.Point), item.Control ? HandleShape.Square : HandleShape.Circle, _selected.Contains(item.Index));
        }
        if (_box) canvas.Rectangle(Anchor.Script, _boxEnd, inverse: false, shade: false);
    }

    public override bool Press(VisualToolContext context, VisualPointer pointer)
    {
        if (context.Active is not { } line || Path(context, line) is not { } path || Scale(line) is not > 0) return false;
        PrepareSelection(line);
        _scale = Scale(line);
        _mode = Mode(context, path);
        _handle = -1;
        var local = VisualGeometry.Multiply(VisualGeometry.Subtract(pointer.Script, line.Position), 1 / _scale);
        var tolerance = context.ScriptDistance(10) / _scale;
        bool Near(AssPoint point) => context.Near(Map(line, _scale, point), pointer.Screen);
        if (_mode == "Arc")
        {
            var arc = path.Curves().Single();
            for (var i = 0; i < 3; i++) if (Near(arc.At(i * 0.5))) { _handle = i; break; }
            if (_handle < 0) return false;
        }
        else if (_mode is "Along path" or "Normal offset")
        {
            var (point, normal) = OffsetPoint(path, AssCurvedText.Offset(line.Text, "ctx"));
            var offset = _mode == "Normal offset" ? AssCurvedText.Offset(line.Text, "cty") : 0;
            if (!Near(VisualGeometry.Add(point, VisualGeometry.Multiply(normal, offset)))) return false;
        }
        else if (_mode == "Move curve")
        {
            if (!context.Near(line.Position, pointer.Screen) &&
                (path.Nearest(local, closing: false) is not { } nearest || nearest.Distance > tolerance)) return false;
        }
        else if (_mode is "Insert point" or "Convert segment")
        {
            if (path.Nearest(local, closing: false) is not { } nearest || nearest.Distance > tolerance) return false;
            path = path.Copy();
            if (_mode == "Insert point") path.Split(nearest.Curve, nearest.T); else path.Convert(nearest.Curve);
            return OneShot(context, pointer, line, path);
        }
        else if (_mode is "Append line" or "Append Bézier")
        {
            path = path.Copy();
            path.Append(local, _mode == "Append Bézier");
            return OneShot(context, pointer, line, path);
        }
        else
        {
            foreach (var item in path.Handles().Reverse()) if (Near(item.Point)) { _handle = item.Index; break; }
            if (_mode == "Remove point")
            {
                if (_handle < 0) return false;
                path = path.Copy(); path.Remove(_handle);
                return OneShot(context, pointer, line, path);
            }
            if (_handle < 0)
            {
                Anchor = pointer; _boxEnd = pointer.Script; _box = true;
                _boxOriginal = new(_selected);
                if (!pointer.Ctrl) _selected.Clear();
                return true;
            }
            if (!pointer.Ctrl && !_selected.Contains(_handle)) _selected.Clear();
            if (pointer.Ctrl && _selected.Remove(_handle)) return false;
            _selected.Add(_handle);
        }
        if (!Begin(context, pointer, "Edit curved text")) return false;
        _baseline = path;
        return true;
    }

    public override void Move(VisualToolContext context, VisualPointer pointer)
    {
        if (_box)
        {
            _boxEnd = pointer.Script;
            var rect = new Rect(Anchor.Screen, pointer.Screen);
            if (context.Active is { } selection && Path(context, selection) is { } selectionPath)
            {
                _selected = pointer.Ctrl ? new(_boxOriginal) : [];
                foreach (var item in selectionPath.Handles())
                    if (rect.Contains(context.Screen(Map(selection, _scale, item.Point)))) _selected.Add(item.Index);
            }
            return;
        }
        if (Initial is not { } line || _baseline is not { } path) return;
        var delta = Delta(pointer);
        if (delta == default) { Apply(context, line, line.Text); return; }
        var local = VisualGeometry.Multiply(delta, 1 / _scale);
        var source = line.Text;
        if (_mode == "Arc")
        {
            var arc = path.Curves().Single();
            var points = new[] { arc.Start, arc.At(0.5), arc.End };
            points[_handle] = VisualGeometry.Add(points[_handle], local);
            source = AssCurvedText.SetPath(source, AssCurvedText.Arc(points[0], points[1], points[2]));
        }
        else if (_mode is "Along path" or "Normal offset")
        {
            if (!AssCurvedText.HasPathSource(source)) source = AssCurvedText.SetPath(source, path);
            var along = AssCurvedText.Offset(line.Text, "ctx");
            var (point, normal) = OffsetPoint(path, along);
            if (_mode == "Along path") source = AssCurvedText.SetOffset(source, "ctx", NearestDistance(path, VisualGeometry.Add(point, local)));
            else source = AssCurvedText.SetOffset(source, "cty", AssCurvedText.Offset(line.Text, "cty") + Dot(local, normal));
        }
        else if (_mode == "Move curve") source = AssVisualTags.ShiftPosition(source, line.Position, delta, shiftOrigin: false);
        else
        {
            var moved = path.Copy(); moved.Translate(_selected, local);
            source = AssCurvedText.SetPath(source, moved);
        }
        Apply(context, line, source);
    }

    private bool OneShot(VisualToolContext context, VisualPointer pointer, VisualLine line, AssVectorPath path)
    {
        var source = AssCurvedText.SetPath(line.Text, path);
        if (source == line.Text || !Begin(context, pointer, "Edit curved text path")) return false;
        _selected.Clear();
        Apply(context, line, source);
        context.Model.EndGesture();
        return false;
    }

    private static void Apply(VisualToolContext context, VisualLine active, string source) =>
        context.Apply(line => ReferenceEquals(line.Line, active.Line) ? source : line.Text);

    private static string Mode(VisualToolContext context, AssVectorPath path) => context.Model.CurvedTextMode == "Arc" &&
        (path.Commands.Count != 2 || !IsSimple(path.Curves().Single())) ? "Edit path" : context.Model.CurvedTextMode;

    private static bool IsSimple(AssCurve curve) => !curve.Cubic || VisualGeometry.Distance(
        VisualGeometry.Add(curve.Start, VisualGeometry.Multiply(VisualGeometry.Subtract(curve.Control1, curve.Start), 1.5)),
        VisualGeometry.Add(curve.End, VisualGeometry.Multiply(VisualGeometry.Subtract(curve.Control2, curve.End), 1.5))) < 0.001;

    private static IEnumerable<(AssPoint Start, AssPoint End)> Segments(AssVectorPath path)
    {
        foreach (var curve in path.Curves())
        {
            var samples = curve.Cubic ? 32 : 1;
            var start = curve.Start;
            for (var i = 1; i <= samples; i++)
            {
                var end = curve.At((double)i / samples);
                if (start != end) yield return (start, end);
                start = end;
            }
        }
    }

    private static (AssPoint Point, AssPoint Normal) OffsetPoint(AssVectorPath path, double distance)
    {
        var result = (Point: path.Commands[0].Points[0], Normal: new AssPoint(0, 1));
        distance = Math.Max(0, distance);
        foreach (var segment in Segments(path))
        {
            var direction = VisualGeometry.Subtract(segment.End, segment.Start);
            var length = VisualGeometry.Distance(segment.Start, segment.End);
            result = (VisualGeometry.Lerp(segment.Start, segment.End, Math.Min(1, distance / length)), new(-direction.Y / length, direction.X / length));
            if (distance <= length) break;
            distance -= length;
        }
        return result;
    }

    private static double NearestDistance(AssVectorPath path, AssPoint point)
    {
        var best = double.PositiveInfinity;
        var travelled = 0d;
        var result = 0d;
        foreach (var segment in Segments(path))
        {
            var direction = VisualGeometry.Subtract(segment.End, segment.Start);
            var amount = Math.Clamp(Dot(direction, VisualGeometry.Subtract(point, segment.Start)) / Dot(direction, direction), 0, 1);
            var distance = VisualGeometry.Distance(point, VisualGeometry.Lerp(segment.Start, segment.End, amount));
            var length = VisualGeometry.Distance(segment.Start, segment.End);
            if (distance < best) { best = distance; result = travelled + length * amount; }
            travelled += length;
        }
        return result;
    }

    private static double Dot(AssPoint a, AssPoint b) => a.X * b.X + a.Y * b.Y;

    private void PrepareSelection(VisualLine line)
    {
        if (!ReferenceEquals(line.Line, _selectionLine)) { _selected.Clear(); _selectionLine = line.Line; }
    }

    public override void Cancel()
    {
        base.Cancel();
        _baseline = null;
        if (_box) _selected = _boxOriginal;
        _box = false;
    }

    public override void Release(VisualToolContext context, VisualPointer pointer)
    {
        base.Release(context, pointer);
        _box = false;
    }
}
