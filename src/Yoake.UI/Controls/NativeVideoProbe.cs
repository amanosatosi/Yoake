using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform;
using Avalonia.Threading;
using Yoake.Core.Logging;
using Yoake.Core.Media;
using Yoake.Core.Subtitles;
using Yoake.Native;
using Yoake.UI.ViewModels;
using Yoake.UI.VisualTools;

namespace Yoake.UI.Controls;

// Opt-in A/B probe: only paused video with the default crosshair.
// Normal playback and every other visual tool retain the established host.
internal sealed class NativeVideoProbe : NativeControlHost
{
    private MainWindowViewModel? _model;
    private WindowsGlVideoSurface? _surface;
    private bool _failed, _queued;
    private bool _uploaded;
    public NativeVideoProbe() { IsVisible = false; ClipToBounds = true; }

    public MainWindowViewModel? Model
    {
        get => _model;
        set
        {
            if (ReferenceEquals(value, _model)) return;
            if (_model is {} old) { old.PropertyChanged -= Changed; old.FrameReady -= FrameReady; }
            _model = value; _uploaded = false; _surface?.Clear();
            if (value is {} model) { model.PropertyChanged += Changed; model.FrameReady += FrameReady; }
            QueueUpdate();
        }
    }
    protected override IPlatformHandle CreateNativeControlCore(IPlatformHandle parent)
    {
        if (_failed) return base.CreateNativeControlCore(parent);
        try
        {
            _surface = new WindowsGlVideoSurface(parent.Handle);
            _surface.PointerPosition += point => _model?.ReportVideoPointer(point);
            _surface.DoubleClick += OnDoubleClick;
            _surface.Failed += Fail;
            _uploaded = false;
            StartupDiagnostics.Checkpoint("Experimental native WGL video surface initialized");
            QueueUpdate();
            return new PlatformHandle(_surface.Handle, "HWND");
        }
        catch (Exception ex)
        {
            _surface?.Dispose(); _surface = null;
            Fail(ex);
            return base.CreateNativeControlCore(parent);
        }
    }
    protected override void DestroyNativeControlCore(IPlatformHandle control)
    {
        if (_surface is {} surface) { _surface = null; surface.Dispose(); _uploaded = false; }
        else base.DestroyNativeControlCore(control);
    }
    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == BoundsProperty) QueueUpdate();
    }
    private void Changed(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(MainWindowViewModel.VideoFrame) or nameof(MainWindowViewModel.VideoSourcePath) or nameof(MainWindowViewModel.ActiveDocumentId))
        { _uploaded = false; _surface?.Clear(); }
        if (e.PropertyName is nameof(MainWindowViewModel.VideoFrame) or nameof(MainWindowViewModel.VideoSourcePath) or nameof(MainWindowViewModel.ActiveDocumentId)
            or nameof(MainWindowViewModel.ActiveVisualTool) or nameof(MainWindowViewModel.IsPlaying) or nameof(MainWindowViewModel.VideoPresentationRevision)
            or nameof(MainWindowViewModel.VideoAspectRatio) or nameof(MainWindowViewModel.ShowVideoOverscan) or nameof(MainWindowViewModel.ShowVideo)
            or nameof(MainWindowViewModel.PreviewRevision))
            QueueUpdate();
    }
    private void FrameReady(object? sender, EventArgs e)
    {
        _uploaded = false;
        QueueUpdate();
    }
    private void QueueUpdate()
    {
        if (_queued || _failed) return;
        _queued = true;
        Dispatcher.UIThread.Post(() => { _queued = false; UpdateSurface(); });
    }
    private void UpdateSurface()
    {
        if (_failed) { IsVisible = false; return; }
        var active = _model is { VideoFrame: not null, ActiveVisualTool: "Crosshair", IsPlaying: false, ShowVideo: true, ShowVideoOverscan: false };
        if (!active) { IsVisible = false; _surface?.Clear(); _uploaded = false; return; }
        if (_surface is not {} surface || _model is not { VideoFrame: {} frame } model || Bounds.Width <= 0 || Bounds.Height <= 0) return;
        try
        {
            var dpi = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1;
            var area = model.VideoViewport(Bounds.Width, Bounds.Height, dpi);
            var script = model.ScriptSize;
            surface.SetViewport(new VideoPresentation(area.X * dpi, area.Y * dpi, area.Width * dpi, area.Height * dpi), script.Width, script.Height);
            if (!_uploaded)
            {
                using var buffer = frame.Lock();
                surface.Upload(buffer.Address, frame.PixelSize.Width, frame.PixelSize.Height, buffer.RowBytes);
                _uploaded = true;
            }
            IsVisible = true;
            TryUpdateNativeControlPosition();
            surface.Redraw();
        }
        catch (Exception ex) { Fail(ex); }
    }
    private void OnDoubleClick(AssPoint point)
    {
        if (_model is not { ActiveVisualTool: "Crosshair", IsPlaying: false } model) return;
        var area = VideoPresentationControl.Rect(model.VideoViewport(Bounds.Width, Bounds.Height, TopLevel.GetTopLevel(this)?.RenderScaling ?? 1));
        var context = new VisualToolContext(model, area, model.VisibleVisualLines(false));
        new CrosshairTool().Press(context, new VisualPointer(context.Screen(point), point, Avalonia.Input.KeyModifiers.None, 2));
    }
    private void Fail(Exception ex)
    {
        if (_failed) return;
        _failed = true;
        StartupDiagnostics.Checkpoint("Experimental native WGL video disabled: " + ex.Message);
        // May be called inside the native WndProc. Hide after it returns.
        Dispatcher.UIThread.Post(() => IsVisible = false);
    }
}
