using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using Avalonia.Threading;
using System.Runtime.InteropServices;
using Yoake.Core.Subtitles;
using Yoake.Native;

namespace Yoake.UI;

public partial class MainWindow
{
    private int _colorNavigationDepth;
    private ContextMenu? _colorVideoMenu;
    private readonly List<(Control Control,bool HitTest)> _colorInputLocks=[];
    public bool ColorNavigationActive=>_colorNavigationDepth>0;
    public event Action? ColorNavigationEnded;

    // Owned, nonmodal color windows allow only viewport navigation in the
    // underlying workspace. Existing live-paint transactions still own edits.
    internal async Task ShowColorWindowAsync(Window dialog,Window owner)
    {
        var outer=_colorNavigationDepth++==0;
        Control? ownerContent=null;bool ownerEnabled=true;
        try
        {
            if(outer)
            {
                ClearFastActorModifier();CancelAlignmentPicker();
                _model?.StopPlayback();VisualOverlay.SetNavigationOnly(true);
                _colorVideoMenu=VisualOverlay.ContextMenu;_colorVideoMenu?.Close();VisualOverlay.ContextMenu=null;
                LockWorkspace(this);
                if(DetachedVideoWindow is {} detached)LockWorkspace(detached);
            }
            if(!ReferenceEquals(owner,this)&&!ReferenceEquals(owner,DetachedVideoWindow)&&owner.Content is Control content)
            {ownerContent=content;ownerEnabled=content.IsEnabled;content.SetCurrentValue(IsEnabledProperty,false);}
            var closed=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            dialog.Closed+=(_,_)=>closed.TrySetResult();
            dialog.Show(owner);
            await closed.Task;
        }
        finally
        {
            if(ownerContent is not null)ownerContent.SetCurrentValue(IsEnabledProperty,ownerEnabled);
            if(--_colorNavigationDepth==0)
            {
                foreach(var (control,hitTest) in _colorInputLocks)control.SetCurrentValue(IsHitTestVisibleProperty,hitTest);
                _colorInputLocks.Clear();VisualOverlay.SetNavigationOnly(false);
                VisualOverlay.ContextMenu=_colorVideoMenu;_colorVideoMenu=null;
                Dispatcher.UIThread.Post(()=>ColorNavigationEnded?.Invoke(),DispatcherPriority.Background);
            }
        }
    }

    private void LockWorkspace(Window host)
    {
        if(host.Content is not Control root)return;
        void Walk(Visual visual)
        {
            if(ReferenceEquals(visual,VisualOverlay))return;
            if(!visual.IsVisualAncestorOf(VisualOverlay)&&visual is Control control)
            {
                _colorInputLocks.Add((control,control.IsHitTestVisible));
                control.SetCurrentValue(IsHitTestVisibleProperty,false);return;
            }
            foreach(var child in visual.GetVisualChildren())Walk(child);
        }
        Walk(root);
    }
    internal bool NavigateColorWheel(PixelPoint screen,Vector delta,KeyModifiers modifiers)
    {
        if(!ColorNavigationActive||!VisualOverlay.IsEffectivelyVisible)return false;
        var point=VisualOverlay.PointToClient(screen);
        return new Rect(VisualOverlay.Bounds.Size).Contains(point)&&VisualOverlay.NavigateWheel(point,delta,modifiers);
    }
    internal bool NavigateColorPan(PixelPoint from,PixelPoint to)
    {
        if(!ColorNavigationActive||!VisualOverlay.IsEffectivelyVisible||_model is null)return false;
        var start=VisualOverlay.PointToClient(from);var end=VisualOverlay.PointToClient(to);
        if(!new Rect(VisualOverlay.Bounds.Size).Contains(start))return false;
        _model.PanVideo(end.X-start.X,end.Y-start.Y);return true;
    }
    internal WindowsScreenColor.Sample? TrySampleVideoColor(int screenX,int screenY,byte transparency)
    {
        if(!VisualOverlay.IsEffectivelyVisible||_model?.VideoFrame is not {} frame)return null;
        var point=VideoImage.PointToClient(new PixelPoint(screenX,screenY));
        var bounds=VideoImage.Bounds;
        if(bounds.Width<=0||bounds.Height<=0||point.X<0||point.Y<0||point.X>=bounds.Width||point.Y>=bounds.Height)return null;
        var px=(int)Math.Clamp(Math.Floor(point.X*frame.PixelSize.Width/bounds.Width),0,frame.PixelSize.Width-1);
        var py=(int)Math.Clamp(Math.Floor(point.Y*frame.PixelSize.Height/bounds.Height),0,frame.PixelSize.Height-1);
        using var buffer=frame.Lock();
        var w=buffer.Size.Width;var h=buffer.Size.Height;var stride=buffer.RowBytes;
        var pixels=new AssColor[49];
        for(var dy=-3;dy<=3;dy++)for(var dx=-3;dx<=3;dx++)
        {
            var sx=px+dx;var sy=py+dy;
            var idx=(dy+3)*7+dx+3;
            if(sx>=0&&sx<w&&sy>=0&&sy<h)
            {
                var off=sy*stride+sx*4;
                var b=Marshal.ReadByte(buffer.Address,off);
                var g=Marshal.ReadByte(buffer.Address,off+1);
                var r=Marshal.ReadByte(buffer.Address,off+2);
                pixels[idx]=new AssColor(r,g,b,transparency);
            }
            else pixels[idx]=new AssColor(0,0,0,transparency);
        }
        return new WindowsScreenColor.Sample(screenX,screenY,pixels);
    }
}
