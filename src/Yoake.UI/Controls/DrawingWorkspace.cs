using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Yoake.Core.Subtitles;
using Yoake.Core.Subtitles.Drawing;
using Yoake.UI.Help;
using Yoake.UI.Icons;
using Yoake.UI.ViewModels;

namespace Yoake.UI.Controls;

internal sealed class DrawingWorkspace : Border
{
    private sealed record Snapshot(VectorDrawing Drawing, string Source);
    private sealed class Draft(VectorDrawing drawing, string source, EventDrawingTarget? target, int insertion)
    {
        public VectorDrawing Drawing = drawing;
        public string Source = source;
        public string LastValidSource = source;
        public bool HasValidGeometry;
        public string OriginalSource { get; } = source;
        public DrawingFormat OriginalFormat { get; } = drawing.Format;
        public EventDrawingTarget? Target { get; } = target;
        public int Insertion { get; } = insertion;
        public string? Error;
        public List<Snapshot> Undo { get; } = [];
        public List<Snapshot> Redo { get; } = [];
        public bool Dirty => Source != OriginalSource || OriginalFormat != Drawing.Format;
    }

    private sealed class EventDraft(string text)
    {
        public string Text { get; } = text;
        public IReadOnlyList<EventDrawingTarget> Targets { get; } = EventDrawingSource.Find(text);
        public Dictionary<int, Draft> Drafts { get; } = [];
        public int Selected;
    }

    private readonly MainWindowViewModel _model;
    private readonly DrawingCanvas _canvas = new() { Name = "DrawingCanvas" };
    private readonly ComboBox _targets = new() { MinWidth = 136, MaxWidth = 200 };
    private sealed record FormatChoice(DrawingFormat Format, string Label)
    {
        public override string ToString() => Label;
    }
    private static readonly FormatChoice[] Formats =
    [
        new(DrawingFormat.Modern, "Modern"), new(DrawingFormat.Legacy, "Legacy"),
        new(DrawingFormat.Clip, "Clip"), new(DrawingFormat.InverseClip, "Inverse clip")
    ];
    private readonly ComboBox _format = new() { Name = "DrawingFormat", ItemsSource = Formats, SelectedIndex = 0 };
    private readonly ComboBox _operation = new() { ItemsSource = new[] { "Additive", "Hole · dashed", "Knockout · dotted" }, SelectedIndex = 0 };
    private readonly ComboBox _shape = new() { ItemsSource = Enum.GetNames<DrawingShape>(), SelectedIndex = 0 };
    private readonly ComboBox _segmentType = new() { ItemsSource = new[] { "Line", "Cubic", "Quadratic" }, SelectedIndex = 0 };
    private readonly ListBox _components = new() { MaxHeight = 150 };
    private readonly ListBox _contours = new() { MaxHeight = 150 };
    private readonly TextBox _name = new() { Watermark = "Component name" };
    private readonly TextBox _paint = new() { Watermark = "{\\bord2\\blur0.5}", AcceptsReturn = false };
    private readonly TextBox _source = new() { AcceptsReturn = true, Height = 82, TextWrapping = TextWrapping.Wrap, Name = "DrawingSource" };
    private readonly NumericUpDown _radiusX = Number(32, 0, 16000000);
    private readonly NumericUpDown _radiusY = Number(32, 0, 16000000);
    private readonly NumericUpDown _rotate = Number(0, -3600, 3600);
    private readonly CheckBox _large = new() { Content = "Large arc" };
    private readonly CheckBox _sweep = new() { Content = "Clockwise", IsChecked = true };
    private readonly CheckBox _closePrevious = new() { Content = "Close previous on move", IsChecked = true };
    private readonly NumericUpDown _outlineWidth = Number(0, 0, 1000);
    private readonly NumericUpDown _shadow = Number(0, 0, 1000);
    private readonly NumericUpDown _blur = Number(0, 0, 1000);
    private readonly TextBlock _readout = new() { TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock _status = new() { TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly StackPanel _sourcePanel = new() { IsVisible = false, Spacing = 2 };
    private readonly StackPanel _properties = new() { IsVisible = false, Spacing = 4, Width = 186 };
    private readonly StackPanel _layers = new() { IsVisible = false, Spacing = 3, Width = 142 };
    private readonly Dictionary<(Guid Document, AssEvent Line), EventDraft> _events = [];
    private readonly DispatcherTimer _previewTimer = new() { Interval = TimeSpan.FromMilliseconds(90) };
    private readonly DispatcherTimer _sourceTimer = new() { Interval = TimeSpan.FromMilliseconds(160) };
    private (Guid Document, AssEvent Line)? _owner;
    private EventDraft? _event;
    private Draft? _draft;
    private Snapshot? _beforeDrag;
    private bool _sync;
    private bool _preview = true;
    private bool _previewPending;
    private bool _conversionArmed;

    public DrawingWorkspace(MainWindowViewModel model)
    {
        _model = model;
        Name = "DrawingWorkspace";
        BorderThickness = new Thickness(1);
        Bind(BackgroundProperty, this.GetResourceObservable("PanelBrush"));
        Bind(BorderBrushProperty, this.GetResourceObservable("DividerBrush"));
        ContextHelp.SetTopic(this, "drawing/workspace");
        Topic(_canvas, "drawing/canvas");
        Topic(_source, "drawing/source");
        Topic(_targets, "drawing/target");
        Topic(_format, "drawing/convert");
        Topic(_operation, "drawing/operation");
        Topic(_paint, "drawing/paint");
        Topic(_properties, "drawing/properties");
        Topic(_contours, "drawing/contours");
        Topic(_components, "drawing/components");

        var toolbar = Row(Button("workspace", "Close", nameof(IconGeometries.VisualDrawing)), _targets,
            Button("object", "Object selection", nameof(IconGeometries.VisualPosition)),
            Button("contour", "Contour selection", nameof(IconGeometries.VisualRectangle)),
            Button("node", "Node selection", nameof(IconGeometries.VectorSelect)),
            Button("line", "Line", nameof(IconGeometries.VectorLine)),
            Button("cubic", "Cubic", nameof(IconGeometries.VectorBicubic)), Button("quadratic", "Quadratic", nameof(IconGeometries.VectorSmooth)),
            Button("arc", "Arc", nameof(IconGeometries.VectorConvert)), Button("spline", "B-spline", nameof(IconGeometries.VectorFreehand)),
            Button("shape", "Shape", nameof(IconGeometries.VisualRectangle)), Button("pan", "Pan", nameof(IconGeometries.VisualCrosshair)),
            Button("fit", "Fit"), Button("reset", "1:1"), Button("snap", "Snap"),
            Button("undo", "Undo", nameof(IconGeometries.Undo)), Button("redo", "Redo", nameof(IconGeometries.Redo)));
        var actions = Row(_format, Button("new", "Insert"), Button("apply", "Apply"), Button("revert", "Revert"),
            Button("components", "Layers"), Button("properties", "Properties"), Button("source", "Source"), Button("preview", "Preview"));
        var top = new StackPanel { Spacing = 2, Children =
        {
            new ScrollViewer { Content = toolbar, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
                VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled },
            new ScrollViewer { Content = actions, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
                VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled }
        }};
        _layers.Children.AddRange([
            new TextBlock { Text = "Paint components" }, _components, _name,
            Row(Button("component/add", "+"), Button("component/copy", "Copy"), Button("component/remove", "−")),
            Row(Button("component/up", "↑"), Button("component/down", "↓"), Button("component/hide", "Hide"), Button("component/lock", "Lock")),
            new TextBlock { Text = "Contours" }, _contours,
            Button("component/move-contour", "Move to next component")
        ]);
        var gridStep = Number(16, 1, 1024);
        var showGrid = new CheckBox { Content = "Show grid", IsChecked = true };
        var sides = Number(5, 3, 64);
        var handles = new ComboBox { ItemsSource = Enum.GetNames<CubicHandleMode>(), SelectedIndex = 0 };
        Topic(gridStep, "drawing/snap"); Topic(showGrid, "drawing/snap");
        Topic(_radiusX, "drawing/arc"); Topic(_radiusY, "drawing/arc"); Topic(_rotate, "drawing/arc");
        Topic(_large, "drawing/arc"); Topic(_sweep, "drawing/arc");
        Topic(_shape, "drawing/shape"); Topic(sides, "drawing/shape");
        _properties.Children.AddRange([
            _operation, _closePrevious, Button("new-contour", "Start contour"),
            Labeled("Cubic handles", handles), Row(Button("spline/extend", "Extend spline"), Button("spline/close", "Close spline")),
            Row(Button("split", "Split segment"), Button("delete", "Delete")),
            Row(Button("reverse", "Reverse"), Button("join", "Join"), Button("separate", "Separate")),
            _segmentType, Button("segment/convert", "Convert segment"),
            _shape, Labeled("Polygon / star points", sides),
            Labeled("Arc radius X", _radiusX), Labeled("Arc radius Y", _radiusY),
            Labeled("Arc rotation", _rotate), _large, _sweep,
            showGrid, Labeled("Grid spacing", gridStep), Button("convert", "Convert format"),
            Row(Button("fill", "Fill…"), Button("border", "Outline…")), Button("gradient", "Fill gradient…"),
            Labeled("Outline thickness", _outlineWidth), Labeled("Shadow", _shadow), Labeled("Blur", _blur),
            new TextBlock { Text = "Component override tags" }, _paint
        ]);
        _sourcePanel.Children.Add(_source);
        var canvasArea = new Grid { ColumnDefinitions = new("Auto,*,Auto"), ColumnSpacing = 4 };
        AddColumn(canvasArea, Scroll(_layers), 0);
        AddColumn(canvasArea, _canvas, 1);
        AddColumn(canvasArea, Scroll(_properties), 2);
        var bottom = new Grid { ColumnDefinitions = new("*,Auto"), ColumnSpacing = 5 };
        AddColumn(bottom, _status, 0);
        AddColumn(bottom, _readout, 1);
        var content = new Grid { RowDefinitions = new("Auto,*,Auto,Auto"), RowSpacing = 4, Margin = new Thickness(5) };
        AddRow(content, top, 0); AddRow(content, canvasArea, 1); AddRow(content, _sourcePanel, 2); AddRow(content, bottom, 3);
        Child = content;

        _canvas.BeginEdit += () => { FinishSource(); _beforeDrag = Capture(); };
        _canvas.EndEdit += () =>
        {
            if (_beforeDrag is { } before) FinishVisual(before, clearCache: false);
            _beforeDrag = null;
        };
        _canvas.CancelEdit += () =>
        {
            if (_beforeDrag is { } before) Restore(before);
            _beforeDrag = null;
        };
        _canvas.PositionChanged += () =>
        {
            _readout.Text = _canvas.Readout;
            if (_beforeDrag is not null) QueuePreview();
        };
        _canvas.SelectionChanged += RefreshSelection;
        _targets.SelectionChanged += (_, _) =>
        {
            if (_sync || _event is null || _targets.SelectedIndex < 0) return;
            FinishSource();
            _event.Selected = _targets.SelectedIndex;
            OpenTarget();
        };
        _components.SelectionChanged += (_, _) =>
        {
            if (!_sync && _draft is { } draft && _components.SelectedIndex is var i && i >= 0 && i < draft.Drawing.Components.Count)
                _canvas.SetComponent(draft.Drawing.Components[i]);
        };
        _contours.SelectionChanged += (_, _) =>
        {
            if (!_sync && _canvas.Component is { } component && _contours.SelectedIndex is var i && i >= 0 && i < component.Contours.Count)
                _canvas.SetComponent(component, component.Contours[i]);
        };
        _operation.SelectionChanged += (_, _) =>
        {
            if (_sync || _operation.SelectedIndex < 0) return;
            _canvas.Operation = (ContourOperation)_operation.SelectedIndex;
            if (_canvas is { Component.Locked: false, Contour: { } contour })
                Edit(() => contour.Operation = _canvas.Operation);
        };
        _closePrevious.IsCheckedChanged += (_, _) =>
        {
            if (_sync) return;
            _canvas.ClosePrevious = _closePrevious.IsChecked == true;
            if (_canvas is { Component.Locked: false, Contour: { } contour })
                Edit(() => contour.ClosePrevious = _canvas.ClosePrevious);
        };
        _format.SelectionChanged += (_, _) => _conversionArmed = false;
        _shape.SelectionChanged += (_, _) => { if (_shape.SelectedIndex >= 0) _canvas.Shape = (DrawingShape)_shape.SelectedIndex; };
        handles.SelectionChanged += (_, _) => { if (handles.SelectedIndex >= 0) _canvas.HandleMode = (CubicHandleMode)handles.SelectedIndex; };
        sides.ValueChanged += (_, _) => _canvas.ShapeSides = (int)(sides.Value ?? 5);
        gridStep.ValueChanged += (_, _) => { _canvas.GridStep = (double)(gridStep.Value ?? 16); _canvas.InvalidateVisual(); };
        showGrid.IsCheckedChanged += (_, _) => { _canvas.ShowGrid = showGrid.IsChecked == true; _canvas.InvalidateVisual(); };
        _name.LostFocus += (_, _) =>
        {
            if (_canvas.Component is { } component) { component.Name = _name.Text ?? ""; RefreshSelection(); }
        };
        _paint.LostFocus += (_, _) => Guard(UpdatePaint);
        _outlineWidth.LostFocus += (_, _) => UpdateNumericPaint("bord", _outlineWidth);
        _shadow.LostFocus += (_, _) => UpdateNumericPaint("shad", _shadow);
        _blur.LostFocus += (_, _) => UpdateNumericPaint("blur", _blur);
        _radiusX.ValueChanged += (_, _) => ChangeArc();
        _radiusY.ValueChanged += (_, _) => ChangeArc();
        _rotate.ValueChanged += (_, _) => ChangeArc();
        _large.IsCheckedChanged += (_, _) => ChangeArc();
        _sweep.IsCheckedChanged += (_, _) => ChangeArc();
        _source.TextChanged += (_, _) =>
        {
            if (_sync || _draft is null || _draft.Source == _source.Text) return;
            _sourceTimer.Stop(); _sourceTimer.Start();
        };
        _source.LostFocus += (_, _) => FinishSource();
        _sourceTimer.Tick += (_, _) => FinishSource();
        _previewTimer.Tick += (_, _) =>
        {
            _previewTimer.Stop();
            if (_previewPending) PublishPreview();
        };
        _readout.Text = _canvas.Readout;
    }

    public void Rebind()
    {
        var current = _model.ActiveDocumentId is { } id && _model.SelectedEvent is { } line
            ? (id, line) : ((Guid, AssEvent)?)null;
        if (_owner == current && _event?.Text == _model.EditorDraft.Text) { QueuePreview(); return; }
        FinishSource();
        _canvas.Abort();
        _owner = current;
        _event = null;
        if (current is { } key)
        {
            if (!_events.TryGetValue(key, out _event))
                _events[key] = _event = new EventDraft(_model.EditorDraft.Text);
            else if (_event.Text != _model.EditorDraft.Text && !_event.Drafts.Values.Any(draft => draft.Dirty))
                _events[key] = _event = new EventDraft(_model.EditorDraft.Text);
        }
        _sync = true;
        _targets.ItemsSource = _event?.Targets.Select((target, index) => $"{index + 1}. {FormatLabel(target.Format)}").Append("New at caret").ToArray();
        _targets.SelectedIndex = _event?.Selected ?? -1;
        _sync = false;
        OpenTarget();
    }

    public void HidePreview()
    {
        FinishSource();
        _canvas.Abort();
        _previewTimer.Stop();
        _model.SetDrawingPreview(default, null, "", null);
    }

    public bool HasDraft(Guid document) => _events.Any(entry => entry.Key.Document == document && entry.Value.Drafts.Values.Any(draft => draft.Dirty));

    public void CloseDocument(Guid document)
    {
        foreach (var key in _events.Keys.Where(key => key.Document == document).ToArray()) _events.Remove(key);
        if (_owner?.Document == document) { _owner = null; _event = null; Load(null); }
    }

    public ValueTask Run(string command)
    {
        if (command is "fill" or "border") return PickColor(command == "fill");
        if (command == "gradient") return PickGradient();
        Guard(() => Execute(command));
        return ValueTask.CompletedTask;
    }

    private void Execute(string command)
    {
        if (command == "cancel" && _canvas.Abort()) return;
        if (command is not ("source" or "cancel")) FinishSource();
        switch (command)
        {
            case "object": SelectTool(DrawingTool.Object); break;
            case "contour": SelectTool(DrawingTool.Contour); break;
            case "node": SelectTool(DrawingTool.Node); break;
            case "line": SelectTool(DrawingTool.Line); break;
            case "cubic": SelectTool(DrawingTool.Cubic); break;
            case "quadratic": SelectTool(DrawingTool.Quadratic); break;
            case "arc": SelectTool(DrawingTool.Arc); break;
            case "spline": SelectTool(DrawingTool.Spline); break;
            case "spline/extend": SelectTool(DrawingTool.ExtendSpline); break;
            case "spline/close":
                Edit(() =>
                {
                    if (_canvas is { Component.Locked: false, Contour: { } spline } &&
                        spline.Segments.LastOrDefault()?.Kind is VectorSegmentKind.Spline or VectorSegmentKind.ExtendSpline)
                        spline.Segments.Add(new(VectorSegmentKind.CloseSpline));
                });
                break;
            case "shape": SelectTool(DrawingTool.Shape); _properties.IsVisible = true; break;
            case "pan": SelectTool(DrawingTool.Pan); break;
            case "snap": _canvas.Snap = !_canvas.Snap; Status(_canvas.Snap ? "Snapping on." : "Snapping off."); break;
            case "fit": _canvas.Fit(); break;
            case "reset": _canvas.Reset(); break;
            case "zoom-in": _canvas.Zoom(1.18); break;
            case "zoom-out": _canvas.Zoom(1 / 1.18); break;
            case "source": _sourcePanel.IsVisible = !_sourcePanel.IsVisible; if (_sourcePanel.IsVisible) _source.Focus(); break;
            case "properties": _properties.IsVisible = !_properties.IsVisible; RefreshSelection(); break;
            case "components": _layers.IsVisible = !_layers.IsVisible; RefreshSelection(); break;
            case "preview": _preview = !_preview; PublishPreview(); Status(_preview ? "Mangetsu video preview on." : "Mangetsu video preview paused."); break;
            case "new": Insert(); break;
            case "apply": Apply(); break;
            case "cancel": _canvas.Focus(); break;
            case "revert": Revert(); break;
            case "undo": History(undo: true); break;
            case "redo": History(undo: false); break;
            case "new-contour": _canvas.NewContour = true; SelectTool(DrawingTool.Line); break;
            case "delete": Edit(DeleteSelection); break;
            case "duplicate": Edit(() => { if (_canvas is { Component.Locked: false, Component: { } component, Contour: { } contour })
                component.Contours.Insert(component.Contours.IndexOf(contour) + 1, contour.Copy()); }); break;
            case "reverse": Edit(() => { if (_canvas.Contour is { } contour && !VectorGeometry.Reverse(contour))
                throw new InvalidOperationException("Convert spline geometry before reversing this contour."); }); break;
            case "split": Edit(() => { if (SelectedSegment() is { } node && !VectorGeometry.Split(node.Contour, node.Segment))
                throw new InvalidOperationException("Exact splitting is available for line, quadratic and cubic segments."); }); break;
            case "join": Edit(Join); break;
            case "separate": Edit(Separate); break;
            case "segment/convert": Edit(ConvertSegment); break;
            case "convert": ConvertFormat(); break;
            default: if (command.StartsWith("component/", StringComparison.Ordinal)) ManageComponent(command); break;
        }
    }

    private void OpenTarget()
    {
        if (_event is not { } session) { Load(null); return; }
        if (!session.Drafts.TryGetValue(session.Selected, out var draft) && session.Selected < session.Targets.Count)
        {
            var target = session.Targets[session.Selected];
            var path = target.Path(session.Text);
            try
            {
                var drawing = VectorDrawingSource.Parse(path, target.Format, target.Scale);
                session.Drafts.Add(session.Selected, draft = new Draft(drawing, path, target, 0) { HasValidGeometry = true });
            }
            catch (DrawingSyntaxException error)
            {
                var drawing = VectorDrawingSource.Parse("", target.Format, target.Scale);
                session.Drafts.Add(session.Selected, draft = new Draft(drawing, path, target, 0) { Error = error.Message });
            }
        }
        Load(draft);
    }

    private void Load(Draft? draft)
    {
        _draft = draft;
        _beforeDrag = null;
        _conversionArmed = false;
        _sync = true;
        _source.Text = draft?.Source ?? "";
        _source.IsReadOnly = draft is null;
        if (draft is not null) _format.SelectedItem = Formats.First(choice => choice.Format == draft.Drawing.Format);
        _sync = false;
        _canvas.SetDrawing(draft?.Drawing);
        var (width, height) = _model.ScriptResolution;
        _canvas.ScriptFrame = new Size(width, height);
        _canvas.CanEdit = draft is { Error: null };
        RefreshSelection();
        Status(draft?.Error ?? (_event is null ? "Select a subtitle event to edit its drawings." :
            draft is null ? "Place the text caret, choose a format and select Insert." : "Canvas shows paths and guides. Inspect paint in the video preview."));
        QueuePreview();
    }

    private void Insert()
    {
        if (_event is not { } session || _owner is null) throw new InvalidOperationException("Select a subtitle event before inserting a drawing.");
        var index = session.Targets.Count;
        var drawing = VectorDrawingSource.Parse("", SelectedFormat);
        var position = Math.Clamp(_model.TextCursor, 0, session.Text.Length);
        EventDrawingSource.Insert(session.Text, position, drawing);
        if (!session.Drafts.TryGetValue(index, out var draft))
            session.Drafts[index] = draft = new Draft(drawing, "", null, position) { HasValidGeometry = true };
        session.Selected = index;
        _sync = true; _targets.SelectedIndex = index; _sync = false;
        Load(draft);
        SelectTool(DrawingTool.Line);
        _canvas.NewContour = true;
    }

    private void Apply()
    {
        if (_event is not { } session || _owner is not { } owner) return;
        if (session.Drafts.Values.Any(draft => draft.Dirty && draft.Error is not null))
            throw new InvalidOperationException("Correct or revert the syntax errors before applying.");
        var result = Compose(session, includeInProgress: false);
        if (result == session.Text) return;
        if (!_model.ApplyDrawing(owner.Document, owner.Line, session.Text, result))
            throw new InvalidOperationException("The subtitle changed outside the drawing workspace. Revert the drawing draft before reopening it.");
        _events.Remove(owner);
        _owner = null;
        Rebind();
        Status("Drawing applied. One document undo restores the event.");
    }

    private void Revert()
    {
        if (_owner is not { } owner) return;
        _events.Remove(owner);
        _owner = null;
        Rebind();
        Status("Drawing drafts reverted.");
    }

    private static string Compose(EventDraft session, bool includeInProgress)
    {
        var result = session.Text;
        // Work right to left so edits never change the offsets of earlier targets.
        var drafts = session.Drafts.Values.Where(draft => draft.Dirty || includeInProgress)
            .Select(draft => (Draft: draft, Start: draft.Target is { } target && target.Format != draft.Drawing.Format
                ? target.StartMode?.Start ?? target.Start : draft.Target?.Start ?? draft.Insertion,
                End: draft.Target is { } existing && existing.Format != draft.Drawing.Format
                ? existing.EndMode?.End ?? existing.End : draft.Target?.End ?? draft.Insertion))
            .OrderByDescending(entry => entry.Start).ToArray();
        var boundary = result.Length;
        foreach (var (draft, start, end) in drafts)
        {
            if (!draft.HasValidGeometry) continue;
            if (end > boundary) throw new InvalidOperationException("The edited drawing groups overlap. Apply the owning drawing before editing a nested clip.");
            boundary = start;
            result = draft.Target is { } target ? EventDrawingSource.Replace(result, target, draft.Drawing)
                : draft.Drawing.Components.Any(component => component.Contours.Count > 0)
                    ? EventDrawingSource.Insert(result, draft.Insertion, draft.Drawing) : result;
        }
        return result;
    }

    private void PublishPreview()
    {
        _previewPending = false;
        if (!_preview || !IsVisible || _owner is not { } owner || _event is not { } session)
        { _model.SetDrawingPreview(default, null, "", null); return; }
        Guard(() =>
        {
            var result = Compose(session, includeInProgress: _beforeDrag is not null);
            _model.SetDrawingPreview(owner.Document, owner.Line, session.Text, result == session.Text ? null : result);
        });
    }

    private void QueuePreview()
    {
        _previewPending = true;
        if (!_previewTimer.IsEnabled) _previewTimer.Start();
    }

    private void FinishSource()
    {
        _sourceTimer.Stop();
        if (_draft is not { } draft || draft.Source == _source.Text) return;
        var previous = new Snapshot(draft.Drawing.Copy(), draft.LastValidSource);
        draft.Source = _source.Text ?? "";
        try
        {
            var parsed = VectorDrawingSource.Parse(draft.Source, draft.Drawing.Format, draft.Drawing.Scale);
            for (var i = 0; i < Math.Min(parsed.Components.Count, draft.Drawing.Components.Count); i++)
            {
                parsed.Components[i].Name = draft.Drawing.Components[i].Name;
                parsed.Components[i].Locked = draft.Drawing.Components[i].Locked;
                parsed.Components[i].Hidden = draft.Drawing.Components[i].Hidden;
            }
            draft.Drawing = parsed;
            draft.Error = null;
            draft.LastValidSource = draft.Source;
            draft.HasValidGeometry = true;
            _canvas.CanEdit = true;
            Push(draft.Undo, previous);
            draft.Redo.Clear();
            _canvas.SetDrawing(parsed);
            RefreshSelection();
            Status("Drawing source parsed.");
            QueuePreview();
        }
        catch (DrawingSyntaxException error)
        {
            draft.Error = error.Message;
            _canvas.CanEdit = false;
            Status(error.Message);
        }
    }

    private Snapshot? Capture()
    {
        if (_draft is not { Error: null } draft) return null;
        return new(draft.Drawing.Copy(), draft.Source);
    }

    private void Edit(Action action)
    {
        FinishSource();
        if (Capture() is not { } previous) throw new InvalidOperationException("Open a drawing and correct source errors before editing.");
        try { action(); FinishVisual(previous, clearCache: true); }
        catch { Restore(previous); throw; }
    }

    private void FinishVisual(Snapshot previous, bool clearCache)
    {
        if (_draft is not { } draft) return;
        var source = VectorDrawingSource.Serialize(draft.Drawing);
        if (source != previous.Source || draft.Drawing.Format != previous.Drawing.Format)
        {
            Push(draft.Undo, previous); draft.Redo.Clear();
            draft.Source = source;
            draft.LastValidSource = source;
            _sync = true; _source.Text = source; _sync = false;
            Status("Drawing draft updated.");
        }
        if (clearCache) _canvas.RefreshGeometry();
        RefreshSelection();
        QueuePreview();
    }

    private static void Push(List<Snapshot> history, Snapshot frame)
    {
        if (history.Count == 40) history.RemoveAt(0);
        history.Add(frame);
    }

    private void History(bool undo)
    {
        if (_draft is not { } draft) return;
        if (draft.Error is not null)
        {
            if (!undo) return;
            if (draft.HasValidGeometry) Restore(new(draft.Drawing, draft.LastValidSource));
            return;
        }
        var history = undo ? draft.Undo : draft.Redo;
        if (history.Count == 0 || Capture() is not { } current) return;
        var previous = history[^1]; history.RemoveAt(history.Count - 1);
        Push(undo ? draft.Redo : draft.Undo, current);
        Restore(previous);
    }

    private void Restore(Snapshot snapshot)
    {
        if (_draft is not { } draft) return;
        draft.Drawing = snapshot.Drawing;
        draft.Source = snapshot.Source;
        draft.LastValidSource = snapshot.Source;
        draft.HasValidGeometry = true;
        draft.Error = null;
        Load(draft);
    }

    private void ConvertFormat()
    {
        if (_draft is not { } draft) return;
        var format = SelectedFormat;
        if (draft.Drawing.Format == format) return;
        if (!_conversionArmed)
        {
            _conversionArmed = true;
            Status("Conversion may change alignment or layout. Select Convert format again to continue.");
            return;
        }
        Edit(() =>
        {
            var converted = VectorGeometry.Convert(draft.Drawing, format);
            if (draft.Target is { } target && _event is { } session) EventDrawingSource.Replace(session.Text, target, converted);
            draft.Drawing = converted;
            _canvas.SetDrawing(converted);
        });
        _conversionArmed = false;
    }

    private void SelectTool(DrawingTool tool)
    {
        if (_draft is { Error: not null } && tool is not DrawingTool.Pan)
            throw new InvalidOperationException("Correct the source syntax before editing the paths.");
        if (_draft?.Drawing.Format == DrawingFormat.Legacy && tool is DrawingTool.Quadratic or DrawingTool.Arc)
            throw new InvalidOperationException("Choose a modern drawing or vector clip for this segment.");
        _canvas.Tool = tool;
        _canvas.Focus();
        _canvas.InvalidateVisual();
        Status(tool.ToString());
    }

    private DrawingFormat SelectedFormat => (_format.SelectedItem as FormatChoice)?.Format ?? DrawingFormat.Modern;

    private void RefreshSelection()
    {
        var wasSyncing = _sync;
        _sync = true;
        try
        {
            var list = _draft?.Drawing.Components;
            if (_layers.IsVisible)
            {
                var style = _model.ActiveEditor?.Document.Styles.FirstOrDefault(style => style.Name == _model.EditorDraft.Style);
                var color = AssColor.TryParse(style?.Get("PrimaryColour"), out var primary) ? primary : new AssColor(255, 255, 255, 0);
                if (_draft?.Target is { } target && _event is { } session)
                    color = FillColor(session.Text[..target.Start], color);
                _components.ItemsSource = list?.Select((component, i) =>
                {
                    color = FillColor(component.Overrides, color);
                    var swatch = new Border { Width = 11, Height = 11, VerticalAlignment = VerticalAlignment.Center,
                        Background = new SolidColorBrush(Color.FromArgb(color.Opacity, color.Red, color.Green, color.Blue)) };
                    var label = $"{i + 1}. {(component.Name.Length == 0 ? "Component" : component.Name)}{(component.Hidden ? " · hidden" : "")}{(component.Locked ? " · locked" : "")}";
                    return Row(swatch, new TextBlock { Text = label, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 109 });
                }).ToArray();
                _components.SelectedIndex = list?.IndexOf(_canvas.Component!) ?? -1;
                _contours.ItemsSource = _canvas.Component?.Contours.Select((contour, i) =>
                    $"{i + 1}. {contour.Operation} · {contour.Segments.Count}").ToArray();
                _contours.SelectedIndex = _canvas.Component?.Contours.IndexOf(_canvas.Contour!) ?? -1;
                _name.Text = _canvas.Component?.Name;
            }
            if (_properties.IsVisible)
            {
                _paint.Text = _canvas.Component?.Overrides;
                _paint.IsReadOnly = _draft?.Drawing.Format != DrawingFormat.Modern || _canvas.Component?.Locked == true;
                BindNumericPaint(_outlineWidth, "bord");
                BindNumericPaint(_shadow, "shad");
                BindNumericPaint(_blur, "blur");
                _operation.IsEnabled = _draft?.Drawing.Format == DrawingFormat.Modern;
                _operation.SelectedIndex = (int)(_canvas.Contour?.Operation ?? ContourOperation.Add);
                _canvas.Operation = (ContourOperation)_operation.SelectedIndex;
                _closePrevious.IsChecked = _canvas.Contour?.ClosePrevious ?? true;
                if (SelectedSegment() is { } selected && selected.Contour.Segments[selected.Segment] is { Kind: VectorSegmentKind.Arc } arc)
                {
                    _radiusX.Value = (decimal)Math.Abs(arc.Arc.RadiusX);
                    _radiusY.Value = (decimal)Math.Abs(arc.Arc.RadiusY);
                    _rotate.Value = (decimal)arc.Arc.Rotation;
                    _large.IsChecked = arc.Arc.LargeArc;
                    _sweep.IsChecked = arc.Arc.Sweep;
                }
            }
            _readout.Text = _canvas.Readout;
        }
        finally { _sync = wasSyncing; }
    }

    private void ChangeArc()
    {
        if (_sync) return;
        Guard(() =>
        {
            _canvas.Arc = new((double)(_radiusX.Value ?? 0), (double)(_radiusY.Value ?? 0), (double)(_rotate.Value ?? 0),
                _large.IsChecked == true, _sweep.IsChecked == true);
            if (SelectedSegment() is { } selected && selected.Contour.Segments[selected.Segment].Kind == VectorSegmentKind.Arc)
                Edit(() => selected.Contour.Segments[selected.Segment].Arc = _canvas.Arc);
        });
    }

    private static AssColor FillColor(string source, AssColor current)
    {
        foreach (var tag in AssSyntax.Tags(source))
        {
            if (tag.Name is not ("c" or "1c" or "1a" or "alpha") ||
                !AssColor.TryParse(source[tag.ValueStart..tag.End], out var value)) continue;
            current = tag.Name is "c" or "1c" ? value with { Transparency = current.Transparency }
                : current with { Transparency = value.Red };
        }
        return current;
    }

    private DrawingCanvas.Node? SelectedSegment() => _canvas.Selection
        .Where(node => node.Segment >= 0).Select(node => (DrawingCanvas.Node?)node).FirstOrDefault();

    private void DeleteSelection()
    {
        if (_canvas is not { Component.Locked: false, Component: { } component, Contour: { } contour }) return;
        if (_canvas.Tool == DrawingTool.Object)
        {
            component.Contours.Clear();
            _canvas.SetComponent(component);
            return;
        }
        if (_canvas.Tool == DrawingTool.Contour || _canvas.Selection.Any(node => node.Segment == -1))
            component.Contours.Remove(contour);
        else
        {
            var segments = _canvas.Selection.Where(node => node.Segment >= 0).Select(node => node.Segment).Distinct().OrderDescending().ToArray();
            foreach (var index in segments)
            {
                var segment = contour.Segments[index];
                if (segment.Kind is VectorSegmentKind.Spline or VectorSegmentKind.ExtendSpline or VectorSegmentKind.CloseSpline)
                    throw new InvalidOperationException("Edit linked spline controls in Source or delete the contour.");
                contour.Segments.RemoveAt(index);
            }
        }
        _canvas.SetComponent(component, component.Contours.Contains(contour) ? contour : null);
    }

    private void Join()
    {
        if (_canvas is not { Component.Locked: false, Component: { } component, Contour: { } contour }) return;
        var next = component.Contours.IndexOf(contour) + 1;
        if (next >= component.Contours.Count || component.Contours[next].Operation != contour.Operation)
            throw new InvalidOperationException("Select a contour followed by one with the same operation.");
        var other = component.Contours[next];
        if (other.Start != contour.Pen) contour.Segments.Add(new(VectorSegmentKind.Line, other.Start));
        contour.Segments.AddRange(other.Segments);
        component.Contours.RemoveAt(next);
        _canvas.SetComponent(component, contour);
    }

    private void Separate()
    {
        if (SelectedSegment() is not { } node || _canvas.Component is not { Locked: false } component ||
            node.Segment + 1 >= node.Contour.Segments.Count) return;
        var tail = node.Contour.Segments.Skip(node.Segment + 1).ToArray();
        if (tail[0].Kind is VectorSegmentKind.ExtendSpline or VectorSegmentKind.CloseSpline)
            throw new InvalidOperationException("Separate between complete segments, outside an active B-spline.");
        var contour = new VectorContour(node.Contour.Segments[node.Segment].Points[^1], node.Contour.Operation, false);
        contour.Segments.AddRange(tail);
        node.Contour.Segments.RemoveRange(node.Segment + 1, tail.Length);
        component.Contours.Insert(component.Contours.IndexOf(node.Contour) + 1, contour);
        _canvas.SetComponent(component, contour);
    }

    private void ConvertSegment()
    {
        if (SelectedSegment() is not { } node || _canvas.Component?.Locked != false) return;
        var segment = node.Contour.Segments[node.Segment];
        if (segment.Kind is not (VectorSegmentKind.Line or VectorSegmentKind.Quadratic))
            throw new InvalidOperationException("Exact conversion is available from a line or quadratic segment.");
        var start = node.Segment == 0 ? node.Contour.Start : node.Contour.Segments[node.Segment - 1].Points.LastOrDefault();
        var end = segment.Points[^1];
        if (_segmentType.SelectedIndex == 2 && _draft?.Drawing.Format == DrawingFormat.Legacy)
            throw new InvalidOperationException("Legacy ASS drawings cannot store a quadratic curve.");
        if (_segmentType.SelectedIndex == 0 && segment.Kind != VectorSegmentKind.Line)
            throw new InvalidOperationException("A quadratic curve cannot be converted exactly to a line.");
        var control = segment.Kind == VectorSegmentKind.Quadratic ? segment.Points[0] : VectorPoint.Mix(start, end, .5);
        node.Contour.Segments[node.Segment] = _segmentType.SelectedIndex switch
        {
            1 => new(VectorSegmentKind.Cubic, VectorPoint.Mix(start, control, 2.0 / 3), VectorPoint.Mix(end, control, 2.0 / 3), end),
            2 => new(VectorSegmentKind.Quadratic, control, end),
            _ => segment
        };
        _canvas.SetComponent(_canvas.Component, node.Contour);
    }

    private void ManageComponent(string command)
    {
        if (_draft is not { Drawing.Format: DrawingFormat.Modern } draft)
            throw new InvalidOperationException("Multiple paint components require a modern drawing.");
        if (_canvas.Component is not { } current) return;
        if (command == "component/hide") { current.Hidden = !current.Hidden; RefreshSelection(); _canvas.InvalidateVisual(); return; }
        if (command == "component/lock") { current.Locked = !current.Locked; RefreshSelection(); _canvas.InvalidateVisual(); return; }
        if (current.Locked) return;
        Edit(() =>
        {
            var list = draft.Drawing.Components;
            var index = list.IndexOf(current);
            var next = current;
            switch (command)
            {
                case "component/add": next = new DrawingComponent { Overrides = "{}" }; list.Add(next); break;
                case "component/copy": next = current.Copy(); if (next.Overrides.Length == 0) next.Overrides = "{}"; list.Insert(index + 1, next); break;
                case "component/remove":
                    list.RemoveAt(index);
                    if (list.Count == 0) list.Add(new DrawingComponent());
                    next = list[Math.Min(index, list.Count - 1)];
                    break;
                case "component/up" when index > 0: (list[index - 1], list[index]) = (current, list[index - 1]); break;
                case "component/down" when index + 1 < list.Count: (list[index + 1], list[index]) = (current, list[index + 1]); break;
                case "component/move-contour" when index + 1 < list.Count && _canvas.Contour is { } contour && !list[index + 1].Locked:
                    current.Contours.Remove(contour);
                    list[index + 1].Contours.Add(contour);
                    next = list[index + 1];
                    break;
            }
            _canvas.SetComponent(next);
        });
    }

    private void UpdatePaint()
    {
        if (_sync || _draft?.Drawing.Format != DrawingFormat.Modern || _canvas.Component is not { Locked: false } component ||
            component.Overrides == (_paint.Text ?? "")) return;
        var text = _paint.Text ?? "";
        var parsed = VectorDrawingSource.Parse(text, DrawingFormat.Modern);
        if (parsed.Components.Count != 1 || parsed.Components[0].Overrides != text)
            throw new InvalidOperationException("Enter complete ASS override blocks without path geometry.");
        Edit(() => component.Overrides = text);
    }

    private void BindNumericPaint(NumericUpDown field, string tag)
    {
        var paint = _canvas.Component?.Overrides ?? "";
        var value = AssSyntax.Tags(paint).LastOrDefault(span => span.Name == tag);
        field.IsEnabled = _draft?.Drawing.Format == DrawingFormat.Modern && _canvas.Component?.Locked == false;
        field.Value = value.Name is not null && decimal.TryParse(paint.AsSpan(value.ValueStart, value.End - value.ValueStart),
            System.Globalization.CultureInfo.InvariantCulture, out var number) ? Math.Clamp(number, 0, 1000) : null;
    }

    private void UpdateNumericPaint(string tag, NumericUpDown field)
    {
        if (_sync || !field.IsEnabled || _canvas.Component is not { } component || field.Value is not { } number) return;
        Guard(() =>
        {
            var previous = AssSyntax.Tags(component.Overrides).LastOrDefault(span => span.Name == tag);
            if (previous.Name is not null && decimal.TryParse(component.Overrides.AsSpan(previous.ValueStart, previous.End - previous.ValueStart),
                System.Globalization.CultureInfo.InvariantCulture, out var value) && value == number) return;
            Edit(() => component.Overrides = SetPaint(component.Overrides, tag, number.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        });
    }

    private static string SetPaint(string source, string name, string value)
    {
        var tag = AssSyntax.Tags(source).LastOrDefault(span => span.Name == name);
        return tag.Name is not null ? source[..tag.ValueStart] + value + source[tag.End..] :
            source + "{\\" + name + value + "}";
    }

    private async ValueTask PickGradient()
    {
        if (_draft?.Drawing.Format != DrawingFormat.Modern || _canvas.Component is not { Locked: false } component ||
            TopLevel.GetTopLevel(this) is not Window owner) { Status("Select an unlocked modern paint component."); return; }
        var originalDraft = _draft;
        var original = component.Overrides;
        var before = Capture();
        if (before is null) return;
        string? Value(string name)
        {
            var tag = AssSyntax.Tags(original).LastOrDefault(span => span.Name == name);
            return tag.Name is null ? null : original[tag.ValueStart..tag.End].Trim();
        }
        void Preview(StyleGradientSelection? value)
        {
            if (_draft != originalDraft) return;
            component.Overrides = value is null ? original : SetPaint(SetPaint(original,
                "1grd", value.Color ?? "()"), "1gra", value.Alpha ?? "()");
            _beforeDrag = before;
            QueuePreview();
        }
        try
        {
            var dialog = new StyleGradientPicker(FillColor(original, new(255, 255, 255, 0)), Value("1grd"), Value("1gra"),
                false, _model.DrawingRecentColorsPath, Preview);
            var result = await dialog.ShowDialog<StyleGradientSelection?>(owner);
            if (_draft != originalDraft) return;
            Preview(result);
            if (result is not null) FinishVisual(before, clearCache: false);
        }
        finally { _beforeDrag = null; }
    }

    private async ValueTask PickColor(bool fill)
    {
        if (_draft?.Drawing.Format != DrawingFormat.Modern || _canvas.Component is not { Locked: false } component ||
            TopLevel.GetTopLevel(this) is not Window owner) { Status("Select an unlocked modern paint component."); return; }
        var originalDraft = _draft;
        var original = component.Overrides;
        var channel = fill ? "1" : "3";
        var before = Capture();
        if (before is null) return;
        var tag = AssSyntax.Tags(original).LastOrDefault(tag => tag.Name == channel + "c" || fill && tag.Name == "c");
        var alpha = AssSyntax.Tags(original).LastOrDefault(tag => tag.Name == channel + "a");
        var initial = tag.Name is not null && AssColor.TryParse(original[tag.ValueStart..tag.End], out var hue)
            ? hue : new AssColor(255, 255, 255, 0);
        if (alpha.Name is not null && AssColor.TryParse(original[alpha.ValueStart..alpha.End], out var opacity))
            initial = initial with { Transparency = opacity.Red };
        void Update(AssColor color)
        {
            if (_draft != originalDraft) return;
            component.Overrides = original + "{\\" + channel + "c" + color.RgbOverride + "\\" + channel + "a" + color.AlphaOverride + "}";
            // Keep the color picker feedback transient until it is accepted.
            _beforeDrag = before;
            QueuePreview();
        }
        try
        {
            var chosen = await new AssColorDialog(initial, _model.DrawingRecentColorsPath, previewColor: Update).ShowDialog<AssColor?>(owner);
            if (_draft != originalDraft) return;
            if (chosen is { } result) { Update(result); FinishVisual(before, clearCache: false); }
            else { component.Overrides = original; QueuePreview(); }
        }
        finally { _beforeDrag = null; }
    }

    private void Guard(Action action)
    {
        try { action(); }
        catch (Exception error) when (error is InvalidOperationException or ArgumentException or FormatException)
        { Status(error.Message); }
    }

    private void Status(string message) { _status.Text = message; ToolTip.SetTip(_status, message); }
    private static NumericUpDown Number(decimal value, decimal min, decimal max) =>
        new() { Minimum = min, Maximum = max, Value = value, Increment = 1, FormatString = "0.##", MinWidth = 55 };
    private Button Button(string id, string label, string? icon = null)
    {
        var button = new Button { Padding = new Thickness(4, 1), Command = _model.Actions["drawing/" + id],
            Content = icon is null ? label : new LayeredPathIcon { IconName = icon, Width = 15, Height = 15 } };
        ToolTip.SetTip(button, label);
        Avalonia.Automation.AutomationProperties.SetName(button, label);
        return Topic(button, "drawing/" + id);
    }
    private static T Topic<T>(T control, string id) where T : Control { ContextHelp.SetTopic(control, id); return control; }
    private static StackPanel Row(params Control[] children)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 3 };
        row.Children.AddRange(children);
        return row;
    }
    private static Control Labeled(string label, Control control) => new StackPanel { Spacing = 2, Children = { new TextBlock { Text = label }, control } };
    private static string FormatLabel(DrawingFormat format) => format switch
    {
        DrawingFormat.Legacy => "Legacy ASS drawing",
        DrawingFormat.Modern => "Mangetsu modern drawing",
        DrawingFormat.Clip => "Vector clip",
        DrawingFormat.InverseClip => "Inverse vector clip",
        _ => format.ToString()
    };
    private static ScrollViewer Scroll(Control child) => new() { Content = child, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };
    private static void AddColumn(Grid parent, Control child, int column) { Grid.SetColumn(child, column); parent.Children.Add(child); }
    private static void AddRow(Grid parent, Control child, int row) { Grid.SetRow(child, row); parent.Children.Add(child); }
}
