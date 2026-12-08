using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Yoake.Core.Subtitles.Drawing;

namespace Yoake.UI.Controls;

internal enum DrawingTool { Object, Contour, Node, Line, Cubic, Quadratic, Arc, Spline, ExtendSpline, Shape, Pan }
internal enum CubicHandleMode { Independent, Smooth, Symmetric }

internal sealed class DrawingCanvas : Control
{
    public static readonly StyledProperty<IBrush?> InkProperty = AvaloniaProperty.Register<DrawingCanvas, IBrush?>(nameof(Ink));
    public static readonly StyledProperty<IBrush?> GuidesProperty = AvaloniaProperty.Register<DrawingCanvas, IBrush?>(nameof(Guides));
    public static readonly StyledProperty<IBrush?> AccentProperty = AvaloniaProperty.Register<DrawingCanvas, IBrush?>(nameof(Accent));
    public static readonly StyledProperty<IBrush?> SurfaceProperty = AvaloniaProperty.Register<DrawingCanvas, IBrush?>(nameof(Surface));
    static DrawingCanvas() => AffectsRender<DrawingCanvas>(InkProperty, GuidesProperty, AccentProperty, SurfaceProperty);
    public IBrush? Ink { get => GetValue(InkProperty); set => SetValue(InkProperty, value); }
    public IBrush? Guides { get => GetValue(GuidesProperty); set => SetValue(GuidesProperty, value); }
    public IBrush? Accent { get => GetValue(AccentProperty); set => SetValue(AccentProperty, value); }
    public IBrush? Surface { get => GetValue(SurfaceProperty); set => SetValue(SurfaceProperty, value); }

    internal readonly record struct Node(VectorContour Contour, int Segment, int Point)
    {
        public bool Anchor => Segment < 0 || Point == Contour.Segments[Segment].Points.Length - 1;
        public VectorPoint Position
        {
            get => Segment < 0 ? Contour.Start : Contour.Segments[Segment].Points[Point];
            set { if (Segment < 0) Contour.Start = value; else Contour.Segments[Segment].Points[Point] = value; }
        }
    }

    private readonly Dictionary<VectorContour, StreamGeometry> _cache = [];
    private readonly HashSet<Node> _selection = [];
    private (Node Node, VectorPoint Original)[] _dragNodes = [];
    private VectorContour[] _dragContours = [];
    private (Node Driver, Node Other, VectorPoint Anchor, double Length)? _linkedHandle;
    private Point _origin = new(26, 28);
    private Point _pressed, _cursor, _originAtPress;
    private double _zoom = 1;
    private bool _panning, _selecting, _creating;
    private IPointer? _captured;
    public VectorDrawing? Drawing { get; private set; }
    public DrawingComponent? Component { get; private set; }
    public VectorContour? Contour { get; private set; }
    public IReadOnlyCollection<Node> Selection => _selection;
    public DrawingTool Tool { get; set; } = DrawingTool.Node;
    public DrawingShape Shape { get; set; }
    public int ShapeSides { get; set; } = 5;
    public double GridStep { get; set; } = 16;
    public bool ShowGrid { get; set; } = true;
    public bool Snap { get; set; }
    public bool CanEdit { get; set; } = true;
    public Size? ScriptFrame { get; set; }
    public bool NewContour { get; set; }
    public bool ClosePrevious { get; set; } = true;
    public ContourOperation Operation { get; set; }
    public VectorArc Arc { get; set; } = new(32, 32, 0, false, true);
    public CubicHandleMode HandleMode { get; set; }
    public event Action? BeginEdit;
    public event Action? EndEdit;
    public event Action? CancelEdit;
    public event Action? PositionChanged;
    public event Action? SelectionChanged;
    public string Readout
    {
        get
        {
            var point = World(_cursor, snap: false) * (Drawing?.ScriptScale ?? 1);
            return FormattableString.Invariant($"X {point.X:0.##}  Y {point.Y:0.##}    {_zoom:P0}    {_selection.Count} selected");
        }
    }

    public DrawingCanvas()
    {
        Focusable = true;
        ClipToBounds = true;
        Bind(InkProperty, this.GetResourceObservable("IconForegroundBrush"));
        Bind(GuidesProperty, this.GetResourceObservable("VisualToolPrimaryBrush"));
        Bind(AccentProperty, this.GetResourceObservable("TabAccentBrush"));
        Bind(SurfaceProperty, this.GetResourceObservable("AppBackgroundBrush"));
    }

    public void SetDrawing(VectorDrawing? drawing, DrawingComponent? component = null)
    {
        Drawing = drawing;
        Component = component ?? drawing?.Components.FirstOrDefault();
        Contour = Component?.Contours.FirstOrDefault();
        _selection.Clear();
        RefreshGeometry();
    }

    public void SetComponent(DrawingComponent? component, VectorContour? contour = null)
    {
        Component = component;
        Contour = contour ?? component?.Contours.FirstOrDefault();
        _selection.Clear();
        SelectionChanged?.Invoke();
        InvalidateVisual();
    }

    public void RefreshGeometry()
    {
        _cache.Clear();
        InvalidateVisual();
    }

    public void Reset()
    {
        _origin = new(26, 28); _zoom = 1;
        InvalidateVisual();
        PositionChanged?.Invoke();
    }

    public void Fit()
    {
        if (Drawing is null) return;
        if (Drawing.IsClip && ScriptFrame is { } frame)
        {
            var scale = Drawing.ScriptScale;
            FitBounds(new Rect(0, 0, frame.Width / scale, frame.Height / scale));
            return;
        }
        Rect bounds = default;
        var first = true;
        foreach (var contour in Drawing.Components.Where(component => !component.Hidden).SelectMany(component => component.Contours))
        {
            var rect = Geometry(contour).Bounds;
            bounds = first ? rect : bounds.Union(rect);
            first = false;
        }
        if (first) { Reset(); return; }
        FitBounds(bounds);
    }

    private void FitBounds(Rect bounds)
    {
        _zoom = Math.Clamp(Math.Min(Math.Max(1, Bounds.Width - 40) / Math.Max(1, bounds.Width),
            Math.Max(1, Bounds.Height - 40) / Math.Max(1, bounds.Height)) / (Drawing?.ScriptScale ?? 1), .01, 100);
        _origin = new(Bounds.Width / 2 - bounds.Center.X * Unit, Bounds.Height / 2 - bounds.Center.Y * Unit);
        InvalidateVisual();
        PositionChanged?.Invoke();
    }

    private double Unit => _zoom * (Drawing?.ScriptScale ?? 1);
    private Point Screen(VectorPoint point) => new(point.X * Unit + _origin.X, point.Y * Unit + _origin.Y);
    private VectorPoint World(Point point, bool snap)
    {
        var value = new VectorPoint((point.X - _origin.X) / Unit, (point.Y - _origin.Y) / Unit);
        if (!snap) return value;
        var step = Snap ? GridStep / (Drawing?.ScriptScale ?? 1) : Drawing?.Format == DrawingFormat.Legacy ? 1 : 1.0 / 64;
        return new(Math.Clamp(Math.Round(value.X / step) * step, -16000000, 16000000),
            Math.Clamp(Math.Round(value.Y / step) * step, -16000000, 16000000));
    }

    private static Point ToPoint(VectorPoint point) => new(point.X, point.Y);

    private StreamGeometry Geometry(VectorContour contour)
    {
        if (_cache.TryGetValue(contour, out var cached)) return cached;
        var geometry = new StreamGeometry();
        using (var path = geometry.Open())
        {
            path.BeginFigure(ToPoint(contour.Start), false);
            var pen = contour.Start;
            var spline = new List<VectorPoint>();
            void FlushSpline()
            {
                for (var i = 0; i + 3 < spline.Count; i++)
                {
                    var a = spline[i]; var b = spline[i + 1]; var c = spline[i + 2]; var d = spline[i + 3];
                    if (i == 0) path.LineTo(ToPoint((a + b * 4 + c) * (1.0 / 6)));
                    pen = (b + c * 4 + d) * (1.0 / 6);
                    path.CubicBezierTo(ToPoint((b * 2 + c) * (1.0 / 3)), ToPoint((b + c * 2) * (1.0 / 3)), ToPoint(pen));
                }
                spline.Clear();
            }
            foreach (var segment in contour.Segments)
            {
                var points = segment.Points;
                if (segment.Kind == VectorSegmentKind.Spline)
                {
                    FlushSpline();
                    spline.Add(pen);
                    spline.AddRange(points);
                    continue;
                }
                if (segment.Kind == VectorSegmentKind.ExtendSpline) { spline.AddRange(points); continue; }
                if (segment.Kind == VectorSegmentKind.CloseSpline)
                {
                    for (var i = 0; i < 3 && spline.Count > i; i++) spline.Add(spline[i]);
                    FlushSpline();
                    continue;
                }
                FlushSpline();
                switch (segment.Kind)
                {
                    case VectorSegmentKind.Line: path.LineTo(ToPoint(points[0])); break;
                    case VectorSegmentKind.Cubic: path.CubicBezierTo(ToPoint(points[0]), ToPoint(points[1]), ToPoint(points[2])); break;
                    case VectorSegmentKind.Quadratic: path.QuadraticBezierTo(ToPoint(points[0]), ToPoint(points[1])); break;
                    case VectorSegmentKind.Arc:
                        var arc = segment.Arc;
                        if (pen == points[0]) break;
                        if (arc.RadiusX == 0 || arc.RadiusY == 0) path.LineTo(ToPoint(points[0]));
                        else path.ArcTo(ToPoint(points[0]), new Size(Math.Abs(arc.RadiusX), Math.Abs(arc.RadiusY)),
                            arc.Rotation, arc.LargeArc, arc.Sweep ? SweepDirection.Clockwise : SweepDirection.CounterClockwise);
                        break;
                }
                pen = points[^1];
            }
            FlushSpline();
            path.EndFigure(false);
        }
        return _cache[contour] = geometry;
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        context.FillRectangle(Surface ?? Brushes.Black, new Rect(Bounds.Size));
        var axis = new Pen(Guides ?? Brushes.SkyBlue, 1);
        var grid = new Pen(Ink ?? Brushes.Gray, 1);
        if (ShowGrid && GridStep * _zoom >= 5)
        {
            var space = GridStep * _zoom;
            using (context.PushOpacity(.16))
            {
                for (var x = _origin.X % space; x < Bounds.Width; x += space) context.DrawLine(grid, new(x, 0), new(x, Bounds.Height));
                for (var y = _origin.Y % space; y < Bounds.Height; y += space) context.DrawLine(grid, new(0, y), new(Bounds.Width, y));
            }
        }
        using (context.PushOpacity(.55))
        {
            context.DrawLine(axis, new(_origin.X, 0), new(_origin.X, Bounds.Height));
            context.DrawLine(axis, new(0, _origin.Y), new(Bounds.Width, _origin.Y));
        }
        if (Drawing is null) return;
        if (Drawing.IsClip && ScriptFrame is { } frame)
            context.DrawRectangle(null, axis, new Rect(_origin, new Size(frame.Width * _zoom, frame.Height * _zoom)));
        var selectedInk = Accent ?? Brushes.Orange;
        var width = 1.5 / Unit;
        var ordinary = new Pen(Ink ?? Brushes.White, width);
        var active = new Pen(selectedInk, width);
        var hole = new Pen(Guides ?? Brushes.SkyBlue, width, new DashStyle([4, 3], 0));
        var knockout = new Pen(Guides ?? Brushes.SkyBlue, width, new DashStyle([1, 3], 0));
        using (context.PushTransform(Matrix.CreateScale(Unit, Unit) * Matrix.CreateTranslation(_origin.X, _origin.Y)))
        {
            foreach (var component in Drawing.Components)
            {
                if (component.Hidden) continue;
                for (var i = 0; i < component.Contours.Count; i++)
                {
                    var contour = component.Contours[i];
                    var pen = contour.Operation switch
                    {
                        ContourOperation.Hole => hole, ContourOperation.Knockout => knockout,
                        _ => ReferenceEquals(contour, Contour) ? active : ordinary
                    };
                    context.DrawGeometry(null, pen, Geometry(contour));
                    var closed = i + 1 == component.Contours.Count ||
                        component.Contours[i + 1].ClosePrevious || component.Contours[i + 1].Operation != contour.Operation;
                    if (closed && contour.Segments.Count > 0 && contour.Segments[^1].Kind is not (VectorSegmentKind.Spline or VectorSegmentKind.ExtendSpline or VectorSegmentKind.CloseSpline))
                        context.DrawLine(pen, ToPoint(contour.Pen), ToPoint(contour.Start));
                }
            }
        }
        if (Component is { Hidden: false, Locked: false } && Tool == DrawingTool.Node && Contour is not null)
        {
            var visible = new Rect(Bounds.Size).Inflate(8);
            var anchor = Contour.Start;
            foreach (var segment in Contour.Segments)
            {
                if (segment.Kind == VectorSegmentKind.Cubic)
                {
                    context.DrawLine(axis, Screen(anchor), Screen(segment.Points[0]));
                    context.DrawLine(axis, Screen(segment.Points[2]), Screen(segment.Points[1]));
                }
                else if (segment.Kind == VectorSegmentKind.Quadratic)
                {
                    context.DrawLine(axis, Screen(anchor), Screen(segment.Points[0]));
                    context.DrawLine(axis, Screen(segment.Points[1]), Screen(segment.Points[0]));
                }
                if (segment.Points.Length > 0) anchor = segment.Points[^1];
            }
            foreach (var node in Nodes(Contour))
            {
                var point = Screen(node.Position);
                if (!visible.Contains(point)) continue;
                var brush = _selection.Contains(node) ? selectedInk : node.Anchor ? Ink : Guides;
                if (node.Anchor) context.FillRectangle(brush ?? Brushes.White, new Rect(point.X - 3, point.Y - 3, 6, 6));
                else context.DrawEllipse(brush, null, point, 3, 3);
            }
        }
        if (_selecting || _creating && Tool == DrawingTool.Shape)
            context.DrawRectangle(null, axis, new Rect(_pressed, _cursor).Normalize());
        else if (_creating)
            context.DrawLine(axis, _pressed, _cursor);
    }

    private static IEnumerable<Node> Nodes(VectorContour contour)
    {
        yield return new(contour, -1, -1);
        for (var i = 0; i < contour.Segments.Count; i++)
            for (var j = 0; j < contour.Segments[i].Points.Length; j++) yield return new(contour, i, j);
    }

    private (DrawingComponent Component, VectorContour Contour, Node Node)? Hit(Point point)
    {
        (DrawingComponent, VectorContour, Node)? result = null;
        var best = 9 * 9.0;
        if (Drawing is null) return null;
        foreach (var component in Drawing.Components)
        {
            if (component.Hidden || component.Locked) continue;
            foreach (var contour in component.Contours)
            {
                foreach (var node in Nodes(contour))
                {
                    var delta = Screen(node.Position) - point;
                    var distance = delta.X * delta.X + delta.Y * delta.Y;
                    if (distance > best || distance == best && result?.Item1 == Component && component != Component) continue;
                    best = distance;
                    result = (component, contour, node);
                }
            }
        }
        if (result is null && Tool is DrawingTool.Contour or DrawingTool.Object)
        {
            var world = ToPoint(World(point, snap: false));
            var pen = new Pen(Brushes.White, 14 / Unit);
            for (var i = Drawing.Components.Count - 1; i >= 0; i--)
            {
                var component = Drawing.Components[i];
                if (component.Hidden || component.Locked) continue;
                for (var j = component.Contours.Count - 1; j >= 0; j--)
                {
                    var contour = component.Contours[j];
                    var geometry = Geometry(contour);
                    if (geometry.Bounds.Inflate(7 / Unit).Contains(world) && geometry.StrokeContains(pen, world))
                        return (component, contour, new(contour, -1, -1));
                }
            }
        }
        return result;
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (_captured is not null) return;
        var point = e.GetCurrentPoint(this);
        var middle = point.Properties.IsMiddleButtonPressed;
        if (!middle && !point.Properties.IsLeftButtonPressed) return;
        Focus();
        _pressed = _cursor = point.Position;
        _panning = middle || Tool == DrawingTool.Pan;
        if (_panning) _originAtPress = _origin;
        else if (Drawing is null || !CanEdit) return;
        else if (Tool is DrawingTool.Object or DrawingTool.Contour or DrawingTool.Node)
        {
            if (Hit(point.Position) is { } hit)
            {
                var additive = Tool == DrawingTool.Node && e.KeyModifiers.HasFlag(KeyModifiers.Shift);
                if (Component != hit.Component || Contour != hit.Contour) _selection.Clear();
                Component = hit.Component;
                Contour = hit.Contour;
                if (Tool == DrawingTool.Node)
                {
                    if (additive && !_selection.Add(hit.Node)) _selection.Remove(hit.Node);
                    else if (!additive && !_selection.Contains(hit.Node)) { _selection.Clear(); _selection.Add(hit.Node); }
                }
                else
                {
                    _selection.Clear();
                    var contours = Tool == DrawingTool.Object ? Component.Contours : [hit.Contour];
                    foreach (var node in contours.SelectMany(Nodes))
                        _selection.Add(node);
                }
                _dragNodes = _selection.Select(node => (node, node.Position)).ToArray();
                _dragContours = _selection.Select(node => node.Contour).Distinct().ToArray();
                if (_dragNodes.Length == 1 && HandleMode != CubicHandleMode.Independent)
                    _linkedHandle = LinkedHandle(_dragNodes[0].Node);
                if (_dragNodes.Length > 0) BeginEdit?.Invoke();
            }
            else
            {
                if (!e.KeyModifiers.HasFlag(KeyModifiers.Shift)) _selection.Clear();
                _selecting = Tool == DrawingTool.Node;
            }
            SelectionChanged?.Invoke();
        }
        else if (Component is { Locked: false, Hidden: false }) _creating = true;
        _captured = e.Pointer;
        _captured.Capture(this);
        e.Handled = true;
        InvalidateVisual();
    }

    private void Move(Point point)
    {
        _cursor = point;
        if (_panning) _origin = _originAtPress + (point - _pressed);
        if (_dragNodes.Length > 0)
        {
            var delta = World(point, true) - World(_pressed, true);
            foreach (var entry in _dragNodes)
            {
                var node = entry.Node;
                node.Position = entry.Original + delta;
            }
            if (_linkedHandle is { } linked)
            {
                var axis = linked.Anchor - linked.Driver.Position;
                var length = Math.Sqrt(axis.X * axis.X + axis.Y * axis.Y);
                var other = linked.Other;
                if (HandleMode == CubicHandleMode.Symmetric) other.Position = linked.Anchor + axis;
                else if (length > 1e-8) other.Position = linked.Anchor + axis * (linked.Length / length);
            }
            foreach (var contour in _dragContours) _cache.Remove(contour);
        }
        InvalidateVisual();
        PositionChanged?.Invoke();
    }

    private static (Node Driver, Node Other, VectorPoint Anchor, double Length)? LinkedHandle(Node node)
    {
        var segments = node.Contour.Segments;
        if (node.Segment < 0 || node.Point is not (0 or 1) || segments[node.Segment].Kind != VectorSegmentKind.Cubic) return null;
        var adjacent = node.Segment + (node.Point == 0 ? -1 : 1);
        if (adjacent < 0 || adjacent >= segments.Count || segments[adjacent].Kind != VectorSegmentKind.Cubic) return null;
        var other = new Node(node.Contour, adjacent, node.Point == 0 ? 1 : 0);
        var anchor = segments[Math.Min(node.Segment, adjacent)].Points[^1];
        var direction = other.Position - anchor;
        return (node, other, anchor, Math.Sqrt(direction.X * direction.X + direction.Y * direction.Y));
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        Move(e.GetPosition(this));
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (!ReferenceEquals(e.Pointer, _captured)) return;
        Move(e.GetPosition(this));
        if (_selecting && Contour is { } contour)
        {
            var bounds = new Rect(_pressed, _cursor).Normalize();
            foreach (var node in Nodes(contour))
                if (bounds.Contains(Screen(node.Position))) _selection.Add(node);
            SelectionChanged?.Invoke();
        }
        if (_creating) Create();
        else if (_dragNodes.Length > 0) EndEdit?.Invoke();
        ReleaseCapture();
        e.Handled = true;
    }

    private void Create()
    {
        if (Drawing is null || Component is null) return;
        var from = World(_pressed, true);
        var end = World(_cursor, true);
        BeginEdit?.Invoke();
        if (Tool == DrawingTool.Shape)
        {
            if (from.X != end.X && from.Y != end.Y)
            {
                Contour = VectorGeometry.Shape(Shape, from, end, Drawing.Format == DrawingFormat.Legacy, ShapeSides);
                Contour.Operation = Operation;
                Contour.ClosePrevious = ClosePrevious;
                Component.Contours.Add(Contour);
            }
        }
        else if (Tool == DrawingTool.ExtendSpline)
        {
            if (Contour?.Segments.LastOrDefault()?.Kind is VectorSegmentKind.Spline or VectorSegmentKind.ExtendSpline)
                Contour.Segments.Add(new(VectorSegmentKind.ExtendSpline, end));
            if (Contour is not null) _cache.Remove(Contour);
        }
        else if (Contour is null || NewContour || Contour.Operation != Operation)
        {
            Contour = new(from, Operation, ClosePrevious);
            Component.Contours.Add(Contour);
            NewContour = false;
        }
        else if (Contour.Pen != end)
        {
            var pen = Contour.Pen;
            var vector = end - pen;
            var perpendicular = new VectorPoint(-vector.Y, vector.X) * .25;
            var segment = Tool switch
            {
                DrawingTool.Cubic => new VectorSegment(VectorSegmentKind.Cubic, pen + vector * .3 + perpendicular, pen + vector * .7 - perpendicular, end),
                DrawingTool.Quadratic => new(VectorSegmentKind.Quadratic, pen + vector * .5 + perpendicular, end),
                DrawingTool.Arc => new VectorSegment(VectorSegmentKind.Arc, end) { Arc = Arc },
                DrawingTool.Spline => new(VectorSegmentKind.Spline, pen + vector * .25, pen + vector * .5 + perpendicular, end),
                _ => new(VectorSegmentKind.Line, end)
            };
            Contour.Segments.Add(segment);
            _cache.Remove(Contour);
        }
        _selection.Clear();
        EndEdit?.Invoke();
        SelectionChanged?.Invoke();
    }

    public bool Abort()
    {
        if (_captured is null) return false;
        var rollback = _dragNodes.Length > 0;
        if (_panning) _origin = _originAtPress;
        ReleaseCapture();
        if (rollback) CancelEdit?.Invoke();
        InvalidateVisual();
        return true;
    }

    private void ReleaseCapture()
    {
        var pointer = _captured;
        _captured = null;
        _dragNodes = [];
        _dragContours = [];
        _linkedHandle = null;
        _panning = _selecting = _creating = false;
        if (pointer?.Captured == this) pointer.Capture(null);
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        if (_captured is not null) Abort();
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        Zoom(Math.Pow(1.18, e.Delta.Y), e.GetPosition(this));
        e.Handled = true;
    }

    public void Zoom(double factor, Point? anchor = null)
    {
        var pivot = anchor ?? new Point(Bounds.Width / 2, Bounds.Height / 2);
        var coordinate = World(pivot, false);
        _zoom = Math.Clamp(_zoom * factor, .01, 100);
        _origin = new(pivot.X - coordinate.X * Unit, pivot.Y - coordinate.Y * Unit);
        InvalidateVisual();
        PositionChanged?.Invoke();
    }
}
