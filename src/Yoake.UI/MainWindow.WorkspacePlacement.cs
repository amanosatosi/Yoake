using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using Yoake.Core.Settings;
using Yoake.UI.ViewModels;

namespace Yoake.UI;

// Window geometry belongs to the host, not the subtitle document. Keep the
// last normal bounds independent of maximized and minimized native bounds.
internal sealed class WindowPlacementTracker
{
    private readonly Window _window;
    private WindowPlacement _normal;
    private bool _maximized;
    private bool _opened;
    internal WindowPlacementTracker(Window window, WindowPlacement? saved)
    {
        _window=window;
        _normal=(saved??new WindowPlacement(window.Width,window.Height)).Normalize();
        _maximized=saved?.Maximized==true;
        if(saved is not null)
        {
            var screen=saved.X is {} x && saved.Y is {} y
                ? window.Screens.ScreenFromPoint(new PixelPoint(x,y))??window.Screens.Primary
                : window.Screens.Primary;
            window.Width=_normal.Width;window.Height=_normal.Height;
            if(screen is not null)
            {
                var area=screen.WorkingArea;
                var scale=screen.Scaling;
                window.Width=Math.Max(window.MinWidth,Math.Min(window.Width,area.Width/scale));
                window.Height=Math.Max(window.MinHeight,Math.Min(window.Height,area.Height/scale));
                var maxX=Math.Max(area.X,area.Right-(int)Math.Ceiling(window.Width*scale));
                var maxY=Math.Max(area.Y,area.Bottom-(int)Math.Ceiling(window.Height*scale));
                window.WindowStartupLocation=WindowStartupLocation.Manual;
                window.Position=new PixelPoint(Math.Clamp(saved.X??area.X,area.X,maxX),
                    Math.Clamp(saved.Y??area.Y,area.Y,maxY));
                _normal=new(window.Width,window.Height,window.Position.X,window.Position.Y,_maximized);
            }
            window.WindowState=_maximized?WindowState.Maximized:WindowState.Normal;
        }
        window.Opened+=(_,_)=>{_opened=true;QueueCapture();};
        window.PositionChanged+=(_,_)=>QueueCapture();
        window.SizeChanged+=(_,_)=>QueueCapture();
        window.PropertyChanged+=(_,e)=>
        {
            if(e.Property!=Window.WindowStateProperty)return;
            if(window.WindowState!=WindowState.Minimized)
                _maximized=window.WindowState==WindowState.Maximized;
            QueueCapture();
        };
        window.Closed+=(_,_)=>_opened=false;
    }
    private bool _queued;
    private void QueueCapture()
    {
        if(!_opened||_queued)return;
        _queued=true;
        Dispatcher.UIThread.Post(()=>{_queued=false;CaptureNormal();},DispatcherPriority.Background);
    }
    private void CaptureNormal()
    {
        if(!_opened||_window.WindowState!=WindowState.Normal||_window.Bounds.Width<=0||_window.Bounds.Height<=0)return;
        _normal=new(_window.Bounds.Width,_window.Bounds.Height,_window.Position.X,_window.Position.Y);
    }
    public WindowPlacement Snapshot()
    {
        CaptureNormal();
        return (_normal with {Maximized=_maximized}).Normalize();
    }
}

public partial class MainWindow
{
    private WindowPlacementTracker? _mainPlacementTracker;
    public void InitializeWindowPlacement(MainWindowViewModel model)
    {
        _mainPlacementTracker=new(this,model.MainWindowPlacement);
        var panes=model.SavedWorkspacePanes;
        if(panes.SubtitleHeight is {} subtitle)_subtitleWorkspaceHeight=new GridLength(subtitle);
        if(panes.MediaHeight is {} media)_mediaWorkspaceHeight=new GridLength(media);
        if(panes.VideoWidth is {} video)_videoWidth=new GridLength(video);
        if(UpperWorkspace.Parent is Grid workspace)
            workspace.RowDefinitions[2].Height=_compactSubtitleLayout?_subtitleWorkspaceHeight:_mediaWorkspaceHeight;
    }
    private void RememberPanePlacement(bool video)
    {
        if(_model is not {} model)return;
        var panes=model.SavedWorkspacePanes;
        if(video)
        {
            if(!model.ShowEmbeddedVideo)return;
            var width=UpperWorkspace.ColumnDefinitions[0].ActualWidth;
            if(width<100)return;
            _videoWidth=new GridLength(width);
            panes=panes with {VideoWidth=width};
        }
        else if(UpperWorkspace.Parent is Grid workspace)
        {
            var height=workspace.RowDefinitions[2].ActualHeight;
            if(height<100)return;
            if(_compactSubtitleLayout){_subtitleWorkspaceHeight=new GridLength(height);panes=panes with {SubtitleHeight=height};}
            else{_mediaWorkspaceHeight=new GridLength(height);panes=panes with {MediaHeight=height};}
        }
        else return;
        model.RememberWorkspacePanes(panes);
    }
}
