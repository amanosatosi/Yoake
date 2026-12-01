using Avalonia;
using Avalonia.Input;
using Yoake.Core.Subtitles;

namespace Yoake.UI.VisualTools;

public sealed class PerspectiveTool : VisualTool
{
    private AssPerspectiveLayout? _baseline;
    private int _corner;
    private IReadOnlyList<AssPoint>? _dragPins;

    public override void Render(VisualCanvas canvas)
    {
        if (canvas.Context.Active is not { } active) return;
        var layout = _baseline ?? canvas.Context.Model.PerspectiveLayout;
        if (layout is null)
        {
            canvas.Label("No renderer layout for this event", canvas.Context.Video.TopLeft + new Vector(8, 8));
            return;
        }
        var corners = _dragPins?.Select(layout.Rectangle.Map).ToArray() ?? layout.Corners;
        var animated = AssPerspective.IsAnimated(active.Text);
        for (var i = 0; i < corners.Count; i++)
        {
            canvas.Line(corners[i], corners[(i + 1) % 4], animated ? canvas.Detail : canvas.Primary);
            canvas.Handle(corners[i], selected: Initial is not null && _corner == i, primary: !animated);
        }
        if (animated) canvas.Label("Animated perspective · evaluated at this frame", canvas.Context.Video.TopLeft + new Vector(8, 8));
    }

    public override bool Press(VisualToolContext context, VisualPointer pointer)
    {
        if (context.Active is not { } active || context.Model.PerspectiveLayout is not { } layout ||
            AssPerspective.IsAnimated(active.Text)) return false;
        for (var i = 0; i < layout.Corners.Count; i++)
        {
            if (!context.Near(layout.Corners[i], pointer.Screen)) continue;
            if (!Begin(context, pointer, "Edit perspective")) return false;
            _baseline = layout;
            _corner = i;
            return true;
        }
        return false;
    }

    public override void Move(VisualToolContext context, VisualPointer pointer)
    {
        if (Initial is not { } active || _baseline is not { } layout) return;
        var delta = Delta(pointer);
        var pins = layout.RelativePins.ToArray();
        if (delta == default && _dragPins is null) return;
        pins[_corner] = layout.Normalize(VisualGeometry.Add(layout.Corners[_corner], delta));
        if (!AssPerspective.IsValidQuad(pins)) return;
        _dragPins = pins;
        context.Apply(line => ReferenceEquals(line.Line, active.Line)
            ? delta == default ? active.Text : AssPerspective.Set(active.Text, pins)
            : line.Text);
    }

    public override void Cancel()
    {
        base.Cancel();
        _baseline = null;
        _dragPins = null;
    }
    public override StandardCursorType Cursor(VisualToolContext? context, VisualPointer pointer) => StandardCursorType.SizeAll;
}
