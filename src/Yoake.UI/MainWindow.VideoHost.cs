using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.Layout;
using Yoake.Core.Media;
using Yoake.UI.Controls;
using Yoake.UI.ViewModels;

namespace Yoake.UI;

public partial class MainWindow
{
    public Window? DetachedVideoWindow { get; private set; }
    private bool _movingVideo;
    private long _embeddedZoomRequest;
    private Guid? _hostDocument;
    private WindowPlacementTracker? _detachedPlacementTracker;
    private readonly Dictionary<Guid, (PixelPoint Position, double Width, double Height, WindowState State)> _videoWindows = [];
    public Task SetVideoDetachedAsync(bool detached, CancellationToken token)
    {
        token.ThrowIfCancellationRequested(); MoveVideoHost(detached); return Task.CompletedTask;
    }
    private void SynchronizeVideoHost()
    {
        if (_movingVideo || _model is null) return;
        var desired = _model.IsVideoDetached && _model.CurrentVideoDetails is not null;
        if (DetachedVideoWindow is not null && _hostDocument != _model.ActiveDocumentId) MoveVideoHost(false);
        if (desired != (DetachedVideoWindow is not null)) MoveVideoHost(desired);
        if (DetachedVideoWindow is { } detached) detached.Title = "Video: " + (_model.CurrentVideoDetails?.Source ?? _model.VideoSourcePath);
        UpdateWorkspaceView();
    }
    private void MoveVideoHost(bool detached)
    {
        if (_movingVideo || detached == (DetachedVideoWindow is not null)) return;
        _movingVideo = true;
        try
        {
            VisualOverlay.CancelInput(); VideoSeekBar.CancelInput();
            if (detached)
            {
                var host = new Window { Name = "DetachedVideoWindow", Title = "Detached Video", Width = Math.Max(440, VideoRegion.Bounds.Width + 16), Height = Math.Max(320, VideoRegion.Bounds.Height + 40), MinWidth = 240, MinHeight = 180, CanResize = true, DataContext = _model, WindowStartupLocation = WindowStartupLocation.CenterOwner };
                host.AddHandler(KeyDownEvent, HandleKey, RoutingStrategies.Tunnel);
                RegisterFileDropHost(host);
                host.Deactivated += VideoHostDeactivated; host.Closing += DetachedClosing; host.Closed += DetachedClosed;
                host.SizeChanged += DetachedResized;
                host.ScalingChanged += DetachedScalingChanged;
                _hostDocument = _model?.ActiveDocumentId;
                var placement = _hostDocument is { } id && _videoWindows.TryGetValue(id,out var saved)
                    ? new Yoake.Core.Settings.WindowPlacement(saved.Width,saved.Height,saved.Position.X,saved.Position.Y,saved.State==WindowState.Maximized)
                    : _model?.DetachedVideoPlacement;
                _detachedPlacementTracker = new WindowPlacementTracker(host,placement);
                // Drain the source layout while controls still belong to it,
                // then again while detached. Avalonia 12's queued arrange items
                // otherwise survive reparenting and target the wrong root.
                VideoCanvasHost.Width = double.NaN; VideoCanvasHost.Height = double.NaN;
                VideoCanvasHost.HorizontalAlignment = HorizontalAlignment.Stretch;
                VideoCanvasHost.VerticalAlignment = VerticalAlignment.Stretch;
                VideoRegion.VerticalAlignment = VerticalAlignment.Stretch;
                VideoRegion.RowDefinitions[0].Height = new GridLength(1, GridUnitType.Star);
                VideoRegion.UpdateLayout(); VideoDock.Child = null; VideoDock.UpdateLayout();
                host.Content = VideoRegion; DetachedVideoWindow = host;
                try
                {
                    host.Show(this); if(host.WindowState==WindowState.Normal)ConstrainVideoHost(host);
                    var state = _model?.VideoView;
                    Dispatcher.UIThread.Post(() =>
                    {
                        if (DetachedVideoWindow != host || !ReferenceEquals(_model?.VideoView, state)) return;
                        _ = VideoImage.VideoArea; state?.CompleteHostChange(); _model?.NotifyVideoPresentation();
                    }, DispatcherPriority.Background);
                }
                catch
                {
                    host.Content = null; host.UpdateLayout(); VideoDock.Child = VideoRegion; DetachedVideoWindow = null;
                    VideoRegion.VerticalAlignment = VerticalAlignment.Top; VideoRegion.RowDefinitions[0].Height = GridLength.Auto;
                    VideoCanvasHost.HorizontalAlignment = HorizontalAlignment.Left; VideoCanvasHost.VerticalAlignment = VerticalAlignment.Top;
                    RemoveVideoHandlers(host); host.Close(); throw;
                }
            }
            else if (DetachedVideoWindow is { } host)
            {
                if (_detachedPlacementTracker is {} tracker)
                {
                    var placement=tracker.Snapshot();
                    if (_hostDocument is { } id && placement.X is {} x && placement.Y is {} y)
                        _videoWindows[id]=(new PixelPoint(x,y),placement.Width,placement.Height,placement.Maximized?WindowState.Maximized:WindowState.Normal);
                    _model?.RememberDetachedVideoPlacement(placement);
                    _detachedPlacementTracker=null;
                }
                VideoRegion.UpdateLayout(); host.Content = null; host.UpdateLayout();
                VideoDock.Child = VideoRegion; DetachedVideoWindow = null; _hostDocument = null;
                VideoRegion.VerticalAlignment = VerticalAlignment.Top;
                VideoRegion.RowDefinitions[0].Height = GridLength.Auto;
                VideoCanvasHost.HorizontalAlignment = HorizontalAlignment.Left;
                VideoCanvasHost.VerticalAlignment = VerticalAlignment.Top;
                Dispatcher.UIThread.Post(UpdateEmbeddedVideoHost, DispatcherPriority.Background);
                RemoveVideoHandlers(host); host.Close();
            }
        }
        finally { _movingVideo = false; }
    }
    private void RemoveVideoHandlers(Window host)
    {
        UnregisterFileDropHost(host);
        host.RemoveHandler(KeyDownEvent, HandleKey); host.Deactivated -= VideoHostDeactivated;
        host.Closing -= DetachedClosing; host.Closed -= DetachedClosed; host.SizeChanged -= DetachedResized; host.ScalingChanged -= DetachedScalingChanged;
        host.DataContext = null;
    }
    private void ConstrainVideoHost(Window host)
    {
        var screen = Screens.ScreenFromPoint(host.Position) ?? Screens.ScreenFromWindow(this) ?? Screens.Primary;
        if (screen is null) return;
        var area = screen.WorkingArea; var scale = host.RenderScaling;
        host.Width = Math.Min(host.Width, area.Width / scale); host.Height = Math.Min(host.Height, area.Height / scale);
        host.Position = new PixelPoint(Math.Clamp(host.Position.X, area.X, Math.Max(area.X, area.Right - (int)Math.Ceiling(host.Width * scale))),
            Math.Clamp(host.Position.Y, area.Y, Math.Max(area.Y, area.Bottom - (int)Math.Ceiling(host.Height * scale))));
    }
    private void VideoHostDeactivated(object? sender, EventArgs e) => VisualOverlay.CancelInput();
    private void RefreshVideoScaling(){VisualOverlay.CancelInput();_ = VideoImage.VideoArea;UpdateEmbeddedVideoHost();_model?.NotifyVideoPresentation();}
    private void DetachedScalingChanged(object? sender,EventArgs e)=>Dispatcher.UIThread.Post(()=>{if(DetachedVideoWindow==sender)RefreshVideoScaling();});
    private void DetachedResized(object? sender, SizeChangedEventArgs e)
    {
        if (_movingVideo || _model is null) return;
        Dispatcher.UIThread.Post(() => { if (DetachedVideoWindow == sender) { _ = VideoImage.VideoArea; _model?.NotifyVideoPresentation(); } });
    }
    private void UpdateEmbeddedVideoHost()
    {
        if (_movingVideo) return;
        // No media means subtitles-only; never manufacture an empty video canvas.
        if (_model is not { ShowEmbeddedVideo: true, CurrentVideoDetails: { } video } model ||
            DetachedVideoWindow is not null)
            return;

        ConstrainEmbeddedWorkspace();
        var workspaceWidth = UpperWorkspace.Bounds.Width;
        // In the embedded host the video row is Auto, so timeline controls
        // follow immediately after the canvas instead of staying at the
        // bottom of a permanently tall star-sized video cell.
        var rowHeight = VideoDock.Bounds.Height
            - VideoRegion.Margin.Top - VideoRegion.Margin.Bottom
            - VideoRegion.RowDefinitions[1].ActualHeight
            - VideoRegion.RowDefinitions[2].ActualHeight
            - VideoRegion.RowDefinitions[3].ActualHeight
            - VideoRegion.RowSpacing * 3;
        if (workspaceWidth <= 0 || rowHeight <= 0) return; // Layout is not ready yet.

        // Reserve the text editor's minimum width. The
        // zoomed viewport claims real workspace width up to this limit.
        var chrome = VideoRegion.Margin.Left + VideoRegion.Margin.Right;
        var maxColumn = Math.Max(UpperWorkspace.ColumnDefinitions[0].MinWidth,
            workspaceWidth - UpperWorkspace.ColumnDefinitions[2].MinWidth - UpperWorkspace.ColumnDefinitions[1].ActualWidth);
        var columns = UpperWorkspace.ColumnDefinitions;
        var availableWidth = Math.Max(1, maxColumn - chrome);
        if (_videoSplitterOverride)
            availableWidth = Math.Min(availableWidth, Math.Max(1, columns[0].ActualWidth - chrome));

        var size = EmbeddedVideoSizing.Viewport(availableWidth, rowHeight,
            video.Height, model.VideoAspectRatio,
            TopLevel.GetTopLevel(VideoCanvasHost)?.RenderScaling ?? 1,
            model.VideoView?.WindowZoom);
        if (size.Width <= 0 || size.Height <= 0) return;

        if (!_videoSplitterOverride)
        {
            var columnWidth = Math.Clamp(size.Width + chrome,
                columns[0].MinWidth, maxColumn);
            if (!columns[0].Width.IsAbsolute || Math.Abs(columns[0].Width.Value - columnWidth) > 0.5)
                columns[0].Width = new GridLength(columnWidth);
        }

        // The control bounds ARE the viewport. Image and visual tools both
        // compute their transforms from these same bounds. An oversized image
        // can be moved by panning within the clipped viewport.
        if (Math.Abs(VideoCanvasHost.Width - size.Width) > 0.5 || double.IsNaN(VideoCanvasHost.Width))
            VideoCanvasHost.Width = size.Width;
        if (Math.Abs(VideoCanvasHost.Height - size.Height) > 0.5 || double.IsNaN(VideoCanvasHost.Height))
            VideoCanvasHost.Height = size.Height;
    }

    private double MaximumEmbeddedWorkspaceHeight(Grid workspace)
    {
        var fixedHeight=workspace.RowDefinitions.Select((row,index)=>index is 2 or 4 ? 0 : row.ActualHeight).Sum();
        return Math.Max(workspace.RowDefinitions[2].MinHeight,
            workspace.Bounds.Height-fixedHeight-workspace.RowDefinitions[4].MinHeight);
    }
    private void ConstrainEmbeddedWorkspace()
    {
        if(UpperWorkspace.Parent is not Grid workspace||workspace.Bounds.Height<=0)return;
        var upper=workspace.RowDefinitions[2];var maximum=MaximumEmbeddedWorkspaceHeight(workspace);
        // A smaller main window may no longer fit a previous absolute splitter
        // position. Clamp only the excess; ordinary edits keep valid user sizes.
        if(upper.Height.IsAbsolute&&upper.Height.Value>maximum+.5)
        {
            upper.Height=new GridLength(maximum);workspace.RowDefinitions[4].Height=new GridLength(1,GridUnitType.Star);
            ClampAudioBounds();
        }
    }
    private void RequestEmbeddedWorkspaceResize()
    {
        var request=++_embeddedZoomRequest;var owner=_model?.ActiveDocumentId;var state=_model?.VideoView;
        _videoSplitterOverride=false;
        // Zoom notification precedes the resulting bindings/layout. Measure the
        // actual toolbar rows after that work, instead of sizing from old cells.
        Dispatcher.UIThread.Post(()=>
        {
            if(request!=_embeddedZoomRequest||_movingVideo||DetachedVideoWindow is not null||
                _model is not { ShowEmbeddedVideo:true,CurrentVideoDetails:{} video } model||
                model.ActiveDocumentId!=owner||!ReferenceEquals(model.VideoView,state)||
                UpperWorkspace.Parent is not Grid workspace||workspace.Bounds.Height<=0||UpperWorkspace.Bounds.Width<=0)return;
            var columns=UpperWorkspace.ColumnDefinitions;
            var chromeWidth=VideoRegion.Margin.Left+VideoRegion.Margin.Right;
            var scale=TopLevel.GetTopLevel(VideoCanvasHost)?.RenderScaling??1;
            var requestedHeight=video.Height*model.VideoWindowZoom/scale;
            var maximumWidth=Math.Max(columns[0].MinWidth,UpperWorkspace.Bounds.Width-columns[2].MinWidth-columns[1].ActualWidth);
            var width=Math.Clamp(requestedHeight*model.VideoAspectRatio+chromeWidth,columns[0].MinWidth,maximumWidth);
            // Width determines the responsive toolbar rows and editor minimum.
            // Arrange that width before calculating the requested upper height.
            columns[0].Width=new GridLength(width);columns[2].Width=new GridLength(1,GridUnitType.Star);
            workspace.RowDefinitions[4].Height=new GridLength(1,GridUnitType.Star);
            UpdateLayout();
            if(request!=_embeddedZoomRequest||_movingVideo||DetachedVideoWindow is not null||
                !ReferenceEquals(_model,model)||model.ActiveDocumentId!=owner||!ReferenceEquals(model.VideoView,state))return;
            var upper=workspace.RowDefinitions[2];
            var chromeHeight=VideoRegion.Margin.Top+VideoRegion.Margin.Bottom+
                VideoRegion.RowDefinitions.Skip(1).Sum(row=>row.ActualHeight)+VideoRegion.RowSpacing*3+
                Math.Max(0,VisualColumn.Bounds.Height-VideoDock.Bounds.Height);
            var height=Math.Clamp(requestedHeight+chromeHeight,upper.MinHeight,MaximumEmbeddedWorkspaceHeight(workspace));
            upper.Height=new GridLength(height);
            _mediaWorkspaceHeight=upper.Height;
            UpdateLayout();
            UpdateEmbeddedVideoHost();
            Dispatcher.UIThread.Post(()=>
            {
                if(request==_embeddedZoomRequest&&ReferenceEquals(_model,model)&&model.ActiveDocumentId==owner&&DetachedVideoWindow is null)
                {
                    UpdateAudioBounds();
                    UpdateLayout();
                    UpdateEmbeddedVideoHost();
                }
            },DispatcherPriority.Background);
        },DispatcherPriority.Background);
    }

    private void ResizeDetachedVideo(object? sender, EventArgs e)
    {
        if (DetachedVideoWindow is not { } host || _model?.CurrentVideoDetails is not { } details)
        {
            // The same zoom command must resize the *embedded* canvas and its
            // layout column, not only repaint a larger image in the old cell.
            RequestEmbeddedWorkspaceResize();
            return;
        }
        var height = details.Height * _model.VideoWindowZoom / host.RenderScaling;
        var width = height * _model.VideoAspectRatio;
        host.Width = Math.Max(host.MinWidth, host.Width + width - VideoImage.Bounds.Width);
        host.Height = Math.Max(host.MinHeight, host.Height + height - VideoImage.Bounds.Height);
    }
    private async void DetachedClosing(object? sender, WindowClosingEventArgs e)
    {
        if (_movingVideo || _model is null || !_model.IsVideoDetached) return;
        e.Cancel = true;
        await _model.Registry.InvokeAsync("video/detach", new(_model.ActiveDocumentId));
    }
    private void DetachedClosed(object? sender, EventArgs e)
    { if (!_movingVideo && ReferenceEquals(sender, DetachedVideoWindow)) MoveVideoHost(false); }
}
