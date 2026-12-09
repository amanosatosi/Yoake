using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using Avalonia.Threading;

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
}
