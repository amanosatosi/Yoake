using Yoake.Core.Subtitles;

namespace Yoake.UI.ViewModels;

public sealed partial class MainWindowViewModel
{
    // An inert comment block added to the transient renderer copy. Match the
    // actual parsed event even when frame-local filtering omits other events.
    private readonly string _perspectiveMarker = "{[yoake perspective " + Guid.NewGuid().ToString("N") + "]}";
    private (AssEvent Line, int Frame, int ProviderRevision, long PreviewRevision, AssPerspectiveLayout? Layout)? _perspectiveLayout;
    public bool IsPerspectiveTool => ActiveVisualTool == "Perspective";
    public AssPerspectiveLayout? PerspectiveLayout =>
        _perspectiveLayout is { } current && ReferenceEquals(current.Line, SelectedEvent) && current.Frame == CurrentFrame &&
        current.ProviderRevision == VideoProviderRevision && current.PreviewRevision == PreviewRevision ? current.Layout : null;

    private void PublishPerspectiveLayout(AssEvent line, int frame, long revision, int width, int height, AssPerspectiveLayout? layout)
    {
        var size = ScriptSize;
        AssPoint Convert(AssPoint point) => new(point.X * size.Width / width, point.Y * size.Height / height);
        AssPerspectiveLayout? converted = null;
        if (layout is not null)
        {
            var rect = layout.Rectangle;
            var topLeft = Convert(new(rect.Left, rect.Top));
            converted = new(new(topLeft.X, topLeft.Y, rect.Width * size.Width / width, rect.Height * size.Height / height),
                layout.Corners.Select(Convert).ToArray());
        }
        _perspectiveLayout = (line, frame, VideoProviderRevision, revision, converted);
        OnPropertyChanged(nameof(PerspectiveLayout));
    }
}
