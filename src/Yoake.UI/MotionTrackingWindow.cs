using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using System.Text;
using Yoake.Core.Commands;
using Yoake.Core.Media;
using Yoake.UI.ViewModels;
using Yoake.Native;

namespace Yoake.UI;

public sealed class MotionTrackingWindow : Window
{
    private readonly MainWindowViewModel _model;
    private readonly MotionTrackingSession _session;
    private readonly TrackingPreview _preview;
    private readonly Slider _frames;
    private readonly TextBlock _status = new(), _frameLabel = new();
    private readonly NumericUpDown _patternWidth, _searchWidth, _noiseThreshold;
    private readonly ComboBox _cleanup;
    private readonly TextBlock _channelStatus=new();
    private readonly Control _marks;
    private readonly ComboBox _viewable = new() { ItemsSource=new[]{"Fast","Viewable"}, SelectedIndex=0, Width=100 };
    private readonly CheckBox _normalize=new(){Content="Normalize",IsChecked=true}, _trail=new(){Content="Show track trail",IsChecked=true};
    private readonly NumericUpDown _threshold;
    private readonly Button _play;
    private readonly TrackingGraph _graph;
    private readonly ToggleButton _subtitle,_clip;
    private readonly TextBlock _reference=new();
    private readonly ComboBox _mode;
    private readonly CheckBox[] _applyOptions;
    private bool _updating;
    public MotionTrackingWindow(MainWindowViewModel model)
    {
        _model = model;
        _session = model.MotionTracking ?? throw new InvalidOperationException("No tracking session.");
        Name = "MotionTrackingWindow"; Title = "Motion Track"; Width = 780; Height = 760; MinWidth = 620; MinHeight = 650; FontSize=12;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var names = new NameScope();
        NameScope.SetNameScope(this, names);
        var root = new Grid { RowDefinitions = new("Auto,Auto,Auto,Auto,Auto,Auto,*,96,Auto"), Margin = new(6), RowSpacing = 5 };
        void Place(Control c,int row){Grid.SetRow(c,row);root.Children.Add(c);}
        Button Action(string label,string id,string? glyph=null)
        {
            var button=new Button{Name="MotionTrack_"+id,Content=label,Command=model.Actions["motion-track/"+id],Padding=new(7,3),MinWidth=72,MinHeight=24};
            ToolTip.SetTip(button,label);Avalonia.Automation.AutomationProperties.SetName(button,label);names.Register(button.Name!,button);return button;
        }
        Place(_frameLabel,0);
        var workflow=new Grid{ColumnDefinitions=new("Auto,*,Auto,Auto"),ColumnSpacing=4};
        workflow.Children.Add(Action("Track Motion","both"));
        _reference.VerticalAlignment=VerticalAlignment.Center;Grid.SetColumn(_reference,1);workflow.Children.Add(_reference);
        _subtitle=new ToggleButton{Content="Subtitle",IsChecked=true};_clip=new ToggleButton{Content=@"\clip"};
        _subtitle.Click+=(_,_)=>{if(!_updating)model.Actions["motion-track/channel"].Execute(false);Refresh();};
        _clip.Click+=(_,_)=>{if(!_updating)model.Actions["motion-track/channel"].Execute(true);Refresh();};
        Grid.SetColumn(_subtitle,2);workflow.Children.Add(_subtitle);Grid.SetColumn(_clip,3);workflow.Children.Add(_clip);Place(workflow,1);
        _preview = new TrackingPreview(_session, region => model.Actions["motion-track/pattern"].Execute(region));
        _preview.Name = "MotionTrackPreview";
        names.Register(_preview.Name!, _preview);
        Place(_preview,6);
        _trail.IsCheckedChanged+=(_,_)=>{_preview.ShowTrail=_trail.IsChecked==true;_preview.InvalidateVisual();};
        _frames = new Slider { Name="MotionTrackTimeline", Minimum = _session.FirstFrame, Maximum = _session.LastFrame, TickFrequency = 1, IsSnapToTickEnabled = true };
        names.Register(_frames.Name!,_frames);
        _frames.PropertyChanged += (_, e) => { if (!_updating && e.Property == Slider.ValueProperty) model.Actions["motion-track/frame"].Execute((int)Math.Round(_frames.Value)); };
        _marks=new HandoffBar(_session){IsHitTestVisible=false};
        var timeline=new Grid{Height=28};timeline.Children.Add(_frames);timeline.Children.Add(_marks);Place(timeline,2);
        var transport=new StackPanel{Name="MotionTrackTransport",Orientation=Orientation.Horizontal,Spacing=4};
        names.Register(transport.Name!,transport);
        _play=new Button{Name="MotionTrackPlay",Content="Play",Padding=new(7,3),MinWidth=72,MinHeight=24};
        names.Register(_play.Name!,_play);
        _play.Click+=(_,_)=>model.Actions[_session.Busy?"motion-track/stop":"motion-track/play"].Execute(null);
        transport.Children.Add(_play);
        foreach(var (label,id) in new[]{("Track to Start","backward"),("Track Previous","backward-frame"),("Track Next","forward-frame"),("Track to End","forward")})
            transport.Children.Add(Action(label,id));
        Place(transport,3);
        var handoff=new StackPanel{Orientation=Orientation.Horizontal,Spacing=4};
        handoff.Children.Add(Action("Mark Handoff Frame","mark"));handoff.Children.Add(Action("Clear Mark","clear-mark"));Place(handoff,4);
        var settings=new StackPanel{Spacing=4};
        StackPanel Row(){var row=new StackPanel{Orientation=Orientation.Horizontal,Spacing=4};settings.Children.Add(row);return row;}
        void Label(Panel row,string text)=>row.Children.Add(new TextBlock{Text=text,VerticalAlignment=VerticalAlignment.Center});
        var sizes=Row();
        var maxPattern = Math.Min(TrackingRegion.MaxPatternSize, Math.Min(_session.Width, _session.Height));
        _patternWidth=Number("Square:",_session.Region.Width,TrackingRegion.MinPatternSize,maxPattern,sizes);
        _searchWidth=Number("Search:",_session.Region.SearchWidth,TrackingRegion.MinPatternSize,TrackingRegion.MaxSearchSize,sizes);
        Label(sizes,"Threshold:");
        _threshold=new NumericUpDown{Value=.75m,Minimum=0,Maximum=1,Increment=.05m,FormatString="0.00",Width=72,Padding=new(3,0)};
        sizes.Children.Add(_threshold);sizes.Children.Add(_normalize);
        _threshold.ValueChanged+=(_,_)=>{if(!_updating&&!_session.Busy&&_threshold.Value is {} value)_session.Threshold=(double)value;};
        _normalize.IsCheckedChanged+=(_,_)=>{if(!_updating&&!_session.Busy)_session.Normalize=_normalize.IsChecked==true;};
        var output=Row();Label(output,"Output:");
        _mode=new ComboBox{Width=168,ItemsSource=new[]{"Movement only","Movement + rotation","Movement + size","Movement + size + rotation"},SelectedIndex=0};
        _mode.SelectionChanged+=(_,_)=>{if(!_updating&&_mode.SelectedIndex>=0)model.Actions["motion-track/model"].Execute((MotionModel)_mode.SelectedIndex);};
        output.Children.Add(_mode);Label(output,"View:");output.Children.Add(_viewable);
        var noise=Row();Label(noise,"Noise Cleanup:");
        _cleanup=new ComboBox{Width=140,ItemsSource=new[]{"None","Remove tiny jitter","Remove spikes","Linear cleanup"},SelectedIndex=0};
        noise.Children.Add(_cleanup);Label(noise,"Noise threshold:");
        _noiseThreshold=new NumericUpDown{Value=.5m,Minimum=0,Maximum=25,Increment=.25m,FormatString="0.00",Width=74,Padding=new(3,0)};
        noise.Children.Add(_noiseThreshold);
        _cleanup.SelectionChanged+=(_,_)=>{if(!_updating&&_cleanup.SelectedIndex>=0)_session.Cleanup=(MotionCleanup)_cleanup.SelectedIndex;};
        _noiseThreshold.ValueChanged+=(_,_)=>{if(!_updating&&_noiseThreshold.Value is {} value)_session.NoiseThreshold=(double)value;};
        settings.Children.Add(_trail);
        foreach(var number in new[]{_patternWidth,_searchWidth})number.ValueChanged+=(_,_)=>{
            if(_updating||_session.Busy)return;
            var w=Math.Clamp((int)(_patternWidth.Value??32),TrackingRegion.MinPatternSize,maxPattern);
            var search=Math.Clamp(Math.Max(w,(int)(_searchWidth.Value??96)),w,TrackingRegion.MaxSearchSize);
            var point=_session.CurrentPoint;
            var region=_session.Region with{X=Math.Clamp(point?.X??_session.Region.X,w/2d,_session.Width-w/2d),
                Y=Math.Clamp(point?.Y??_session.Region.Y,w/2d,_session.Height-w/2d),Width=w,Height=w,SearchWidth=search,SearchHeight=search,Rotation=point?.Rotation??_session.Region.Rotation};
            if(_session.HasMarker)model.Actions["motion-track/pattern"].Execute(region);
            else _session.SetPendingRegion(region);
        };
        _viewable.SelectionChanged+=(_,_)=>{if(!_updating)model.Actions["motion-track/viewable"].Execute(_viewable.SelectedIndex==1);};
        Place(settings,5);
        _graph=new TrackingGraph(_session, frame => model.Actions["motion-track/frame"].Execute(frame)){Name="MotionTrackGraph"};names.Register(_graph.Name!,_graph);Place(_graph,7);
        var footer=new StackPanel{Spacing=5};
        footer.Children.Add(new Border{Height=1,Background=Brushes.Gray});
        footer.Children.Add(_channelStatus);_status.TextWrapping=TextWrapping.Wrap;footer.Children.Add(_status);
        _applyOptions=new[]{new CheckBox{Content="X",IsChecked=true},new CheckBox{Content="Y",IsChecked=true},
            new CheckBox{Content="Size",IsChecked=true},new CheckBox{Content="Rotation",IsChecked=true},
            new CheckBox{Content="Optimize position",IsChecked=false}};
        var applyRow=new Grid{ColumnDefinitions=new("Auto,*,Auto")};
        var applyButtons=new StackPanel{Orientation=Orientation.Horizontal,Spacing=4};
        var apply=Action("Apply","apply");apply.IsDefault=true;applyButtons.Children.Add(apply);
        var advanced=new Button{Content="Advanced Apply...",MinHeight=24,Padding=new(7,3)};
        advanced.Click+=async (_,_)=>{
            var panel=new StackPanel{Margin=new(12),Spacing=6};
            var choices=_applyOptions.Select(o=>new CheckBox{Content=o.Content,IsChecked=o.IsChecked}).ToArray();
            foreach(var option in choices)panel.Children.Add(option);
            var popup=new Window{Title="Advanced Apply",Width=300,SizeToContent=SizeToContent.Height,WindowStartupLocation=WindowStartupLocation.CenterOwner,Content=panel};
            var confirm=new Button{Content="Apply",IsDefault=true};panel.Children.Add(confirm);confirm.Click+=(_,_)=>popup.Close(true);
            var cancel=new Button{Content="Cancel",IsCancel=true};panel.Children.Add(cancel);cancel.Click+=(_,_)=>popup.Close(false);
            if(await popup.ShowDialog<bool>(this)){
                for(int i=0;i<choices.Length;i++)_applyOptions[i].IsChecked=choices[i].IsChecked;
                model.Actions["motion-track/options"].Execute(new MotionApplyOptions(choices[0].IsChecked==true,choices[1].IsChecked==true,choices[2].IsChecked==true,choices[3].IsChecked==true,choices[4].IsChecked==true));
                model.Actions["motion-track/apply"].Execute(null);
            }
        };
        applyButtons.Children.Add(advanced);applyButtons.Children.Add(Action("Revert","revert"));applyRow.Children.Add(applyButtons);
        var minimize=new Button{Content="Minimize",MinHeight=24};minimize.Click+=(_,_)=>{_session.Stop();WindowState=WindowState.Minimized;};
        Grid.SetColumn(minimize,2);applyRow.Children.Add(minimize);footer.Children.Add(applyRow);
        var bottom=new Grid{ColumnDefinitions=new("Auto,*,Auto")};
        var data=new StackPanel{Orientation=Orientation.Horizontal,Spacing=4};
        var copy=new Button{Content="Copy Motion Data",MinHeight=24};
        copy.Click+=async (_,_)=>
        {
            try
            {
                var clipboard=Clipboard??throw new InvalidOperationException("Clipboard is unavailable.");
                var data=new DataTransfer();
                data.Add(DataTransferItem.CreateText(_session.ExportData()));
                await clipboard.SetDataAsync(data);
                await clipboard.FlushAsync();
            }
            catch(Exception e){_status.Text=e.Message;}
        };
        var save=new Button{Content="Save Data",MinHeight=24};
        save.Click+=async (_,_)=>{try{
            var text=_session.ExportData();
            var file=await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions{Title="Save Motion Data",SuggestedFileName="motion.txt",DefaultExtension="txt"});
            if(file is not null){await using var stream=await file.OpenWriteAsync();if(stream.CanSeek)stream.SetLength(0);await using var writer=new StreamWriter(stream,new UTF8Encoding(false));await writer.WriteAsync(text);}
        }catch(Exception e){_status.Text=e.Message;}};
        data.Children.Add(copy);data.Children.Add(save);data.Children.Add(Action("Clear","clear"));data.Children.Add(Action("New Session","new-session"));bottom.Children.Add(data);
        var close=new Button{Content="Close",IsCancel=true,MinWidth=72,MinHeight=24};close.Click+=(_,_)=>Close();Grid.SetColumn(close,2);bottom.Children.Add(close);
        footer.Children.Add(bottom);Place(footer,8);Content=root;
        _session.PropertyChanged+=(_,_)=>{advanced.IsEnabled=_session.CanApply;copy.IsEnabled=save.IsEnabled=!_session.Busy&&_session.Points.Count>0;};
        advanced.IsEnabled=_session.CanApply;copy.IsEnabled=save.IsEnabled=false;
        names.Complete();
        _session.PropertyChanged += SessionChanged; model.MotionApplied += Applied; model.Registry.CommandFailed += CommandFailed;
        Closed += (_, _) => { _session.Stop(); _session.PropertyChanged -= SessionChanged; model.MotionApplied -= Applied; model.Registry.CommandFailed -= CommandFailed; };
        Refresh();
    }
    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.Source is TextBox or NumericUpDown) { base.OnKeyDown(e); return; }
        if (e.KeyModifiers == Avalonia.Input.KeyModifiers.None)
        {
            switch (e.Key)
            {
                case Key.Left:
                    if (!_session.Busy && _session.CurrentFrame > _session.FirstFrame)
                        _model.Actions["motion-track/frame"].Execute(_session.CurrentFrame - 1);
                    e.Handled = true; return;
                case Key.Right:
                    if (!_session.Busy && _session.CurrentFrame < _session.LastFrame)
                        _model.Actions["motion-track/frame"].Execute(_session.CurrentFrame + 1);
                    e.Handled = true; return;
                case Key.Space:
                    _model.Actions[_session.Busy ? "motion-track/stop" : "motion-track/play"].Execute(null);
                    e.Handled = true; return;
                case Key.Delete or Key.Back:
                    if (!_session.Busy && _session.HasMarker)
                        _model.Actions["motion-track/delete-marker"].Execute(null);
                    e.Handled = true; return;
                case Key.OemPlus or Key.Add:
                    _preview.AdjustZoom(1.25); e.Handled = true; return;
                case Key.OemMinus or Key.Subtract:
                    _preview.AdjustZoom(0.8); e.Handled = true; return;
                case Key.D1 or Key.NumPad1:
                    _preview.ResetView(); e.Handled = true; return;
            }
        }
        base.OnKeyDown(e);
    }
    private static NumericUpDown Number(string label, int value, int minimum, int maximum, Panel panel)
    {
        panel.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, Margin = new(4, 0) });
        var number = new NumericUpDown { Value = value, Minimum = minimum, Maximum = maximum, Increment = 2, Width = 74, FormatString = "0", Padding = new(3, 0) };
        panel.Children.Add(number); return number;
    }
    private void SessionChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e) => Refresh();
    private void CommandFailed(object? sender, CommandFailureEventArgs e)
    {
        if (e.CommandId.StartsWith("motion-track/", StringComparison.Ordinal)) _status.Text = e.Exception.Message;
    }
    private void Applied(object? sender, EventArgs args) => Close();
    private void Refresh()
    {
        _updating = true;
        try
        {
            _frames.Value = _session.CurrentFrame; _frames.IsEnabled = !_session.Busy;
            _frameLabel.Text = $"Selected line frames: {_session.FirstFrame} - {_session.LastFrame}   Current: {_session.CurrentFrame}   Marks: {(_session.HandoffMarks.Count==0?"none":string.Join(", ",_session.HandoffMarks))}";
            _reference.Text=$"Main video reference: {_session.MainVideoReference}";_channelStatus.Text=_session.ChannelStatus;
            _status.Text = _session.Status;
            _patternWidth.Value = _session.Region.Width; _searchWidth.Value = _session.Region.SearchWidth;
            _subtitle.IsChecked=!_session.TrackClip;_clip.IsChecked=_session.TrackClip;
            _viewable.SelectedIndex=_session.Viewable?1:0;_mode.SelectedIndex=(int)_session.Model;
            _play.Content=_session.Busy?"Stop":"Play";
            var tip=_session.Busy?"Stop current operation":"Play selected frame range";ToolTip.SetTip(_play,tip);Avalonia.Automation.AutomationProperties.SetName(_play,tip);
            foreach (var control in new Control[] { _patternWidth, _searchWidth, _viewable, _mode, _subtitle,_clip,_threshold,_normalize,_cleanup,_noiseThreshold }) control.IsEnabled = !_session.Busy;
            foreach (var option in _applyOptions) option.IsEnabled = !_session.Busy;
            _clip.IsEnabled=!_session.Busy&&_session.ClipAvailable;
            _preview.InvalidateVisual();_graph.InvalidateVisual();_marks.InvalidateVisual();
        }
        finally { _updating = false; }
    }

    private sealed class HandoffBar(MotionTrackingSession session):Control
    {
        public override void Render(DrawingContext context)
        {
            foreach(var mark in session.HandoffMarks){var x=12+(Bounds.Width-24)*(mark-session.FirstFrame)/Math.Max(1,session.LastFrame-session.FirstFrame);context.DrawLine(new Pen(Brushes.Orange,2),new Point(x,2),new Point(x,10));}
        }
    }
    private sealed class TrackingGraph(MotionTrackingSession session, Action<int> seekFrame):Control
    {
        private bool _scrubbing;
        private int FrameAtX(double x)
        {
            var span = Math.Max(1, Bounds.Width - 52);
            var t = Math.Clamp((x - 48) / span, 0, 1);
            return Math.Clamp(session.FirstFrame + (int)Math.Round(t * (session.LastFrame - session.FirstFrame)), session.FirstFrame, session.LastFrame);
        }
        protected override void OnPointerPressed(PointerPressedEventArgs e)
        {
            base.OnPointerPressed(e);
            if (session.Busy || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
            _scrubbing = true; e.Pointer.Capture(this);
            seekFrame(FrameAtX(e.GetPosition(this).X));
            e.Handled = true;
        }
        protected override void OnPointerMoved(PointerEventArgs e)
        {
            base.OnPointerMoved(e);
            if (!_scrubbing || session.Busy) return;
            seekFrame(FrameAtX(e.GetPosition(this).X));
            e.Handled = true;
        }
        protected override void OnPointerReleased(PointerReleasedEventArgs e)
        {
            base.OnPointerReleased(e);
            if (!_scrubbing) return;
            _scrubbing = false; e.Pointer.Capture(null); e.Handled = true;
        }
        protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e) { base.OnPointerCaptureLost(e); _scrubbing = false; }
        public override void Render(DrawingContext context)
        {
            var points=session.Points;var w=Bounds.Width;var h=Bounds.Height;if(w<60||h<20)return;
            var bg=this.TryFindResource("PanelBrush",ActualThemeVariant,out var b)&&b is IBrush brush?brush:Brushes.Black;
            var fg=this.TryFindResource("IconForegroundBrush",ActualThemeVariant,out var f)&&f is IBrush foreground?foreground:Brushes.White;
            var orange=this.TryFindResource("VisualToolPrimaryBrush",ActualThemeVariant,out var o)&&o is IBrush primary?primary:Brushes.Orange;
            var blue=this.TryFindResource("VisualToolDetailBrush",ActualThemeVariant,out var d)&&d is IBrush detail?detail:Brushes.DeepSkyBlue;
            context.DrawRectangle(bg,new Pen(Brushes.Gray,.6),new Rect(Bounds.Size));
            if(points.Count==0){var hint=new FormattedText("Place and track a marker to plot data",System.Globalization.CultureInfo.CurrentCulture,FlowDirection.LeftToRight,Typeface.Default,11,fg);context.DrawText(hint,new Point(48,20));}
            var rows=new (string Name,Func<TrackingPoint,double> Read,IBrush Color)[]{
                ("X",p=>p.X,orange),("Y",p=>p.Y,blue),("Scale",p=>p.Scale,orange),("Rot",p=>p.Rotation,blue),("Conf",p=>p.Confidence,blue)};
            var lane=h/rows.Length;
            double X(int frame)=>48+(w-52)*(frame-session.FirstFrame)/Math.Max(1,session.LastFrame-session.FirstFrame);
            for(int i=0;i<rows.Length;i++)
            {
                var row=rows[i];var y=i*lane;
                var label=new FormattedText(row.Name,System.Globalization.CultureInfo.CurrentCulture,FlowDirection.LeftToRight,Typeface.Default,10,fg);
                context.DrawText(label,new Point(5,y+2));context.DrawLine(new Pen(Brushes.Gray,.4),new Point(45,y+lane),new Point(w,y+lane));
                if(points.Count<2)continue;
                var min=points.Min(row.Read);var max=points.Max(row.Read);
                double Y(TrackingPoint p)=>y+lane-3-(lane-6)*(max-min<1e-9?.5:(row.Read(p)-min)/(max-min));
                for(int j=1;j<points.Count;j++)if(points[j].Frame==points[j-1].Frame+1)
                    context.DrawLine(new Pen(row.Color,1.1),new Point(X(points[j-1].Frame),Y(points[j-1])),new Point(X(points[j].Frame),Y(points[j])));
            }
            var current=X(session.CurrentFrame);context.DrawLine(new Pen(fg,.8),new Point(current,0),new Point(current,h));
        }
    }

    private sealed class TrackingPreview(MotionTrackingSession session, Action<TrackingRegion> commit) : Control
    {
        private enum DragMode { None, DrawNew, Move, Handle, Pan }
        public bool ShowTrail { get; set; } = true;
        private DragMode _mode = DragMode.None;
        private Point _dragStartImage;
        private Point _dragStartScreen;
        private Point _moveOffset;
        private Vector _panStart;
        private TrackingRegion? _drag;
        private double _zoom = 1.0;
        private Vector _pan;

        public void AdjustZoom(double factor)
        {
            _zoom = Math.Clamp(_zoom * factor, 0.25, 8.0);
            if (Math.Abs(_zoom - 1.0) < 0.01) { _zoom = 1.0; _pan = default; }
            InvalidateVisual();
        }
        public void ResetView()
        {
            _zoom = 1.0; _pan = default; InvalidateVisual();
        }

        private Rect ImageRect
        {
            get
            {
                var fitHeight = Math.Min(Bounds.Height, Bounds.Width / Math.Max(0.01, session.AspectRatio));
                var fitWidth = fitHeight * session.AspectRatio;
                var w = fitWidth * _zoom;
                var h = fitHeight * _zoom;
                return new((Bounds.Width - w) / 2 + _pan.X, (Bounds.Height - h) / 2 + _pan.Y, w, h);
            }
        }
        private Point ImagePoint(Point point)
        {
            var rect = ImageRect;
            return new(Math.Clamp((point.X - rect.X) * session.Width / Math.Max(1, rect.Width), 0, session.Width),
                Math.Clamp((point.Y - rect.Y) * session.Height / Math.Max(1, rect.Height), 0, session.Height));
        }
        private Point ScreenPoint(double x, double y, Rect rect)
            => new(rect.X + x * rect.Width / Math.Max(1, session.Width), rect.Y + y * rect.Height / Math.Max(1, session.Height));

        private static Point RotateOffset(double dx, double dy, double degrees)
        {
            var rad = degrees * Math.PI / 180.0;
            var c = Math.Cos(rad); var s = Math.Sin(rad);
            return new(dx * c - dy * s, dx * s + dy * c);
        }

        private Point HandleScreenPoint(TrackingRegion region, double scale, Rect rect)
        {
            var half = region.Height * scale / 2d;
            var offset = RotateOffset(0, -half - Math.Max(10, half * 0.22), region.Rotation);
            return ScreenPoint(region.X + offset.X, region.Y + offset.Y, rect);
        }

        private TrackingRegion ActiveRegion(out double scale)
        {
            var current = session.CurrentPoint;
            if (_drag is { } dragged) { scale = 1.0; return dragged; }
            scale = current?.Scale ?? 1.0;
            return session.Region with
            {
                X = current?.X ?? session.Region.X,
                Y = current?.Y ?? session.Region.Y,
                Rotation = current?.Rotation ?? session.Region.Rotation
            };
        }

        private static IBrush StateBrush(TrackingPoint? current) => current?.State switch
        {
            MotionTrackState.Lost or MotionTrackState.Untracked => Brushes.Red,
            MotionTrackState.WeakTracked => Brushes.Gold,
            MotionTrackState.Predicted => Brushes.MediumPurple,
            _ => Brushes.DeepSkyBlue
        };

        public override void Render(DrawingContext context)
        {
            base.Render(context); context.FillRectangle(Brushes.Black, new Rect(Bounds.Size));
            var rect = ImageRect;
            if (session.Preview is {} image) context.DrawImage(image, new Rect(image.Size), rect);
            if (!session.HasMarker && _drag is null) return;
            var current = session.CurrentPoint;
            var region = ActiveRegion(out var scale);
            using (context.PushClip(new Rect(Bounds.Size)))
            {
                Point? last = null;
                foreach (var p in ShowTrail ? session.MarkerPoints : Array.Empty<TrackingPoint>())
                {
                    var next = ScreenPoint(p.X, p.Y, rect);
                    if (last is {} a) context.DrawLine(new Pen(Brushes.Orange, 1), a, next);
                    last = next;
                }
                var center = ScreenPoint(region.X, region.Y, rect);
                var search = new Rect(
                    ScreenPoint(region.X - region.SearchWidth / 2d, region.Y - region.SearchHeight / 2d, rect),
                    ScreenPoint(region.X + region.SearchWidth / 2d, region.Y + region.SearchHeight / 2d, rect));
                context.DrawRectangle(null, new Pen(Brushes.Orange, 1.5, DashStyle.Dash), search);

                // Draw rotated pattern square matching Aegisub Toshi-ban.
                var halfW = region.Width * scale / 2d;
                var halfH = region.Height * scale / 2d;
                var c0 = RotateOffset(-halfW, -halfH, region.Rotation);
                var c1 = RotateOffset(halfW, -halfH, region.Rotation);
                var c2 = RotateOffset(halfW, halfH, region.Rotation);
                var c3 = RotateOffset(-halfW, halfH, region.Rotation);
                var p0 = ScreenPoint(region.X + c0.X, region.Y + c0.Y, rect);
                var p1 = ScreenPoint(region.X + c1.X, region.Y + c1.Y, rect);
                var p2 = ScreenPoint(region.X + c2.X, region.Y + c2.Y, rect);
                var p3 = ScreenPoint(region.X + c3.X, region.Y + c3.Y, rect);
                var pen = new Pen(StateBrush(current), 2);
                context.DrawLine(pen, p0, p1);
                context.DrawLine(pen, p1, p2);
                context.DrawLine(pen, p2, p3);
                context.DrawLine(pen, p3, p0);

                // Top-edge rotation/resize orange handle.
                var topMid = new Point((p0.X + p1.X) / 2, (p0.Y + p1.Y) / 2);
                var handle = HandleScreenPoint(region, scale, rect);
                context.DrawLine(new Pen(Brushes.Orange, 1.5), topMid, handle);
                context.DrawEllipse(Brushes.Orange, new Pen(Brushes.Black, 1), handle, 4.5, 4.5);

                // Center crosshair.
                context.DrawLine(new Pen(Brushes.White, 1), new Point(center.X - 5, center.Y), new Point(center.X + 5, center.Y));
                context.DrawLine(new Pen(Brushes.White, 1), new Point(center.X, center.Y - 5), new Point(center.X, center.Y + 5));
            }
        }

        protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
        {
            base.OnPointerWheelChanged(e);
            if (e.Delta.Y == 0) return;
            var pointer = e.GetPosition(this);
            var oldRect = ImageRect;
            var factor = e.Delta.Y > 0 ? 1.15 : 1.0 / 1.15;
            var nextZoom = Math.Clamp(_zoom * factor, 0.25, 8.0);
            if (Math.Abs(nextZoom - _zoom) < 1e-4) return;
            var ratio = nextZoom / _zoom;
            var cx = Bounds.Width / 2 + _pan.X;
            var cy = Bounds.Height / 2 + _pan.Y;
            _pan = new Vector(_pan.X + (pointer.X - cx) * (1 - ratio), _pan.Y + (pointer.Y - cy) * (1 - ratio));
            _zoom = nextZoom;
            if (Math.Abs(_zoom - 1.0) < 0.01) { _zoom = 1.0; _pan = default; }
            InvalidateVisual();
            e.Handled = true;
        }

        protected override void OnPointerPressed(PointerPressedEventArgs e)
        {
            base.OnPointerPressed(e);
            var pos = e.GetPosition(this);
            var props = e.GetCurrentPoint(this).Properties;
            if (props.IsMiddleButtonPressed)
            {
                _mode = DragMode.Pan; _dragStartScreen = pos; _panStart = _pan;
                e.Pointer.Capture(this); e.Handled = true; return;
            }
            if (e.ClickCount == 2 && props.IsLeftButtonPressed)
            {
                ResetView(); e.Handled = true; return;
            }
            if (session.Busy || !props.IsLeftButtonPressed || !ImageRect.Contains(pos)) return;
            var imgPos = ImagePoint(pos);
            _dragStartImage = imgPos;
            _dragStartScreen = pos;

            if (session.HasMarker)
            {
                var rect = ImageRect;
                var active = ActiveRegion(out var scale);
                var handle = HandleScreenPoint(active, scale, rect);
                if (double.Hypot(pos.X - handle.X, pos.Y - handle.Y) <= 10)
                {
                    _mode = DragMode.Handle;
                    _drag = active with { Width = Math.Clamp((int)Math.Round(active.Width * scale), TrackingRegion.MinPatternSize, Math.Min(TrackingRegion.MaxPatternSize, Math.Min(session.Width, session.Height))), Height = Math.Clamp((int)Math.Round(active.Height * scale), TrackingRegion.MinPatternSize, Math.Min(TrackingRegion.MaxPatternSize, Math.Min(session.Width, session.Height))) };
                    e.Pointer.Capture(this); e.Handled = true; return;
                }
                // Hit test inside rotated marker square -> drag to move marker.
                var local = RotateOffset(imgPos.X - active.X, imgPos.Y - active.Y, -active.Rotation);
                var halfW = active.Width * scale / 2d;
                var halfH = active.Height * scale / 2d;
                if (Math.Abs(local.X) <= halfW && Math.Abs(local.Y) <= halfH)
                {
                    _mode = DragMode.Move;
                    _moveOffset = new Point(imgPos.X - active.X, imgPos.Y - active.Y);
                    _drag = active;
                    e.Pointer.Capture(this); e.Handled = true; return;
                }
            }

            _mode = DragMode.DrawNew;
            e.Pointer.Capture(this); e.Handled = true;
        }

        protected override void OnPointerMoved(PointerEventArgs e)
        {
            base.OnPointerMoved(e);
            if (_mode == DragMode.None) return;
            var pos = e.GetPosition(this);
            if (_mode == DragMode.Pan)
            {
                _pan = _panStart + (pos - _dragStartScreen);
                InvalidateVisual(); return;
            }
            var end = ImagePoint(pos);
            var maxPattern = Math.Min(TrackingRegion.MaxPatternSize, Math.Min(session.Width, session.Height));
            if (_mode == DragMode.Move && _drag is { } moving)
            {
                var w = moving.Width; var h = moving.Height;
                _drag = moving with
                {
                    X = Math.Clamp(end.X - _moveOffset.X, w / 2d, session.Width - w / 2d),
                    Y = Math.Clamp(end.Y - _moveOffset.Y, h / 2d, session.Height - h / 2d)
                };
                InvalidateVisual(); return;
            }
            if (_mode == DragMode.Handle && _drag is { } rotating)
            {
                var dx = end.X - rotating.X; var dy = end.Y - rotating.Y;
                var dist = double.Hypot(dx, dy);
                var newSize = Math.Clamp((int)Math.Round(dist * 1.6), TrackingRegion.MinPatternSize, maxPattern);
                var allowRotation = session.Model is MotionModel.PositionRotation or MotionModel.PositionScaleRotation;
                var angle = allowRotation ? Math.Atan2(dx, -dy) * 180.0 / Math.PI : rotating.Rotation;
                _drag = rotating with
                {
                    X = Math.Clamp(rotating.X, newSize / 2d, session.Width - newSize / 2d),
                    Y = Math.Clamp(rotating.Y, newSize / 2d, session.Height - newSize / 2d),
                    Width = newSize, Height = newSize,
                    SearchWidth = Math.Max(newSize, rotating.SearchWidth),
                    SearchHeight = Math.Max(newSize, rotating.SearchHeight),
                    Rotation = angle
                };
                InvalidateVisual(); return;
            }
            if (_mode == DragMode.DrawNew)
            {
                var width = Math.Clamp((int)Math.Max(Math.Abs(end.X - _dragStartImage.X), Math.Abs(end.Y - _dragStartImage.Y)), TrackingRegion.MinPatternSize, maxPattern);
                var height = width;
                _drag = session.Region with
                {
                    X = Math.Clamp((_dragStartImage.X + end.X) / 2, width / 2d, session.Width - width / 2d),
                    Y = Math.Clamp((_dragStartImage.Y + end.Y) / 2, height / 2d, session.Height - height / 2d),
                    Width = width, Height = height,
                    SearchWidth = Math.Max(width, session.Region.SearchWidth),
                    SearchHeight = Math.Max(height, session.Region.SearchHeight),
                    Rotation = 0
                };
                InvalidateVisual();
            }
        }

        protected override void OnPointerReleased(PointerReleasedEventArgs e)
        {
            base.OnPointerReleased(e);
            if (_mode == DragMode.None) return;
            var mode = _mode;
            _mode = DragMode.None;
            e.Pointer.Capture(null);
            if (mode == DragMode.Pan) { e.Handled = true; return; }
            var region = _drag ?? session.Region with
            {
                X = Math.Clamp(_dragStartImage.X, session.Region.Width / 2d, session.Width - session.Region.Width / 2d),
                Y = Math.Clamp(_dragStartImage.Y, session.Region.Height / 2d, session.Height - session.Region.Height / 2d),
                Rotation = 0
            };
            _drag = null; commit(region); InvalidateVisual(); e.Handled = true;
        }
        protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e) { base.OnPointerCaptureLost(e); _mode = DragMode.None; _drag = null; InvalidateVisual(); }
        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.Key == Key.Escape && _mode != DragMode.None) { _mode = DragMode.None; _drag = null; InvalidateVisual(); e.Handled = true; return; }
            base.OnKeyDown(e);
        }
    }
}
