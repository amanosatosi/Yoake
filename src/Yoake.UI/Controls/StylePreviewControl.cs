using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using Yoake.Core.Jobs;
using Yoake.Native;

namespace Yoake.UI.Controls;

// Actual Mangetsu output over a checkerboard destination; rendering stays off UI.
public sealed class StylePreviewControl : UserControl, IDisposable
{
    private readonly BackgroundJobService _jobs=new();
    private readonly SemaphoreSlim _gate=new(1,1);
    private readonly Image _image=new(){Stretch=Stretch.None,ClipToBounds=true};
    private readonly Grid _viewport=new(){Name="StylePreviewViewport",ClipToBounds=true};
    private readonly TextBlock _status=new(){FontSize=10,TextWrapping=TextWrapping.Wrap,IsVisible=false};
    private byte[] _pixels=[];
    private Func<int,int,string>? _source;
    private double _time = .5;
    private Window? _owner;
    private BackgroundJobHandle? _job;
    private readonly DispatcherTimer _refreshTimer=new(){Interval=TimeSpan.FromMilliseconds(16)};
    private bool _pending;
    private long _session;
    public bool LiveUpdates {get;set;}
    internal Lazy<string>? FontSource { get; set; }
    private MangetsuSubtitleRenderer? _renderer;
    private WriteableBitmap? _bitmap;
    private long _revision;
    private bool _disposed;
    public bool HasFrame {get;private set;}
    public long RequestedRevision=>Interlocked.Read(ref _revision);
    public long DisplayedRevision {get;private set;}
    public bool HasCurrentFrame=>HasFrame&&DisplayedRevision==RequestedRevision;
    public string? LastError {get;private set;}
    public StylePreviewControl()
    {
        // The bitmap is an output, not a sizing input. An empty Image with
        // Stretch.None can arrange to zero and never request its first frame.
        _viewport.Children.Add(new CheckerboardControl());_viewport.Children.Add(_image);
        var grid=new Grid{RowDefinitions=new("*,Auto"),MinHeight=150,ClipToBounds=true};grid.Children.Add(_viewport);Grid.SetRow(_status,1);grid.Children.Add(_status);Content=grid;
        _refreshTimer.Tick+=(_,_)=>StartLatestPreview();
        _viewport.SizeChanged+=(_,_)=>RenderPreview();
        Loaded+=(_,_)=>{if(_owner is null&&TopLevel.GetTopLevel(this) is Window owner){_owner=owner;owner.ScalingChanged+=OwnerScalingChanged;}RenderPreview();};
    }
    public void Clear()
    {
        if(_disposed)return;
        _source=null;_pending=false;_refreshTimer.Stop();_job?.Cancel();++_session;Interlocked.Increment(ref _revision);
        _image.Source=null;HasFrame=false;DisplayedRevision=0;LastError=null;_status.IsVisible=false;
    }
    internal void ReportPreparationError(Exception exception)
    {
        if(_disposed)return;
        _source=null;_pending=false;_refreshTimer.Stop();_job?.Cancel();++_session;Interlocked.Increment(ref _revision);
        LastError=exception.Message;_status.Text="Preview: "+exception.Message;_status.IsVisible=true;
    }
    private void OwnerScalingChanged(object? sender,EventArgs e)=>RenderPreview();
    public void Update(string assSource, double time = .5)=>Update((_,_)=>assSource, time);
    public void Update(Func<int,int,string> source, double time = .5)
    {
        if(_disposed)return;_source=source;_time=time;RenderPreview();
    }
    private void RenderPreview()
    {
        if(_disposed||_source is null)return;
        Interlocked.Increment(ref _revision);
        _pending=true;LastError=null;
        if(!_refreshTimer.IsEnabled)_refreshTimer.Start();
    }
    private void StartLatestPreview()
    {
        if(_disposed||!_pending||_source is not {} source){_refreshTimer.Stop();return;}
        if(_job is {Completion.IsCompleted:false})return;
        _pending=false;_refreshTimer.Stop();
        var scale=TopLevel.GetTopLevel(this)?.RenderScaling??1;
        var time = _time;
        var width=(int)Math.Round(_viewport.Bounds.Width*scale);
        var height=(int)Math.Round(_viewport.Bounds.Height*scale);
        if(width<=0||height<=0)return;
        var revision=Interlocked.Read(ref _revision);var session=_session;LastError=null;
        string assSource;
        try{assSource=source(width,height);}
        catch(Exception exception){ReportPreparationError(exception);return;}
        _job=_jobs.Run("Mangetsu style preview",async token=>
        {
            try
            {
                await _gate.WaitAsync(token);
                try
                {
                    token.ThrowIfCancellationRequested();if(_disposed)return;
                    var fonts = FontSource?.Value;
                    if(_renderer is null)_renderer=new MangetsuSubtitleRenderer(assSource,width,height,fontSource:fonts);
                    else _renderer.UpdateTrack(assSource,fonts);
                    var bytes=checked(width*height*4);if(_pixels.Length!=bytes)_pixels=new byte[bytes];
                    for(var y=0;y<height;y++)for(var x=0;x<width;x++)
                    {
                        var i=(y*width+x)*4;var light=(x/10+y/10)%2==0;
                        _pixels[i]=(byte)(light?65:49);_pixels[i+1]=(byte)(light?53:39);_pixels[i+2]=(byte)(light?43:31);_pixels[i+3]=255;
                    }
                    _renderer.Composite(new(width,height,width*4,_pixels),time);
                    token.ThrowIfCancellationRequested();
                    await Dispatcher.UIThread.InvokeAsync(()=>
                    {
                        if(_disposed||session!=_session||revision<DisplayedRevision||(!LiveUpdates&&revision!=_revision))return;
                        var size=new PixelSize(width,height);var dpi=new Vector(96*scale,96*scale);
                        if(_bitmap is null||_bitmap.PixelSize!=size||_bitmap.Dpi!=dpi)
                        {
                            var old=_bitmap;_bitmap=new WriteableBitmap(size,dpi,PixelFormat.Bgra8888,AlphaFormat.Unpremul);
                            _image.Source=_bitmap;old?.Dispose();
                        }
                        using(var framebuffer=_bitmap.Lock())for(var y=0;y<height;y++)Marshal.Copy(_pixels,y*width*4,framebuffer.Address+y*framebuffer.RowBytes,width*4);
                        _image.Source=_bitmap;_image.InvalidateVisual();HasFrame=true;DisplayedRevision=revision;_status.IsVisible=false;
                    });
                }
                finally{_gate.Release();}
            }
            catch(OperationCanceledException){}
            catch(Exception exception)
            {
                await Dispatcher.UIThread.InvokeAsync(()=>{if(!_disposed&&revision==_revision){LastError=exception.Message;_status.Text="Preview: "+exception.Message;_status.IsVisible=true;}});
            }
        });
    }
    public void Dispose()
    {
        if(_disposed)return;_disposed=true;_source=null;_pending=false;_refreshTimer.Stop();++_session;if(_owner is not null)_owner.ScalingChanged-=OwnerScalingChanged;_owner=null;
        Interlocked.Increment(ref _revision);_jobs.CancelAll();_image.Source=null;_bitmap?.Dispose();
        _=Task.Run(async()=>{await _gate.WaitAsync();try{_renderer?.Dispose();_renderer=null;}finally{_gate.Release();}});
    }
}
