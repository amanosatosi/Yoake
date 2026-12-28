using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Interactivity;
using Yoake.UI.Icons;
using Avalonia.Media;
using Yoake.Core.Commands;
using Yoake.Core.Logging;
using Yoake.Core.Settings;
using Yoake.Core.Subtitles;
using Yoake.Native;
using Yoake.UI.Commands;

namespace Yoake.UI.Controls;

public class AssColorDialog : Window
{
    private AssColor _color;
    private readonly ColorSpectrum _spectrum=new(){Name="ColorSpectrum"};
    private readonly ColorStrip _hue=new(){Name="ColorHue",Maximum=359.99};
    private readonly ColorStrip _alpha=new(){Name="ColorTransparency",Maximum=255};
    private readonly NumericUpDown[][] _channels=[new NumericUpDown[3],new NumericUpDown[3],new NumericUpDown[3]];
    private readonly NumericUpDown _alphaNumber=new(){Minimum=0,Maximum=255,Increment=1,MinWidth=0,MinHeight=24,FormatString="0",Padding=new Thickness(3,1)};
    private readonly TextBox _exact=new(){Name="AssHex",Padding=new Thickness(4,1)};
    private readonly TextBox _html=new(){Name="HtmlHex",Padding=new Thickness(4,1)};
    private readonly Border _preview=new();
    private readonly Border _transparencyGradient=new();
    private readonly TextBlock _error=new(){TextWrapping=TextWrapping.Wrap,FontSize=11};
    private readonly RecentColorStore _recent;
    private readonly CommandRegistry _commands;
    private readonly ScreenColorDropper _dropper=new();
    private IPointer? _lastPointer;
    private bool _sync,_valid=true;
    private AssColor _lastPublished;
    protected event Action<AssColor>? ColorChanged;
    internal MainWindow? NavigationHost {get;private set;}
    private bool _navigationAccepted;
    internal async Task<AssColor?> ShowForNavigationAsync(Window owner,MainWindow host)
    {
        NavigationHost=host;
        _dropper.NavigateWheel=host.NavigateColorWheel;
        _dropper.NavigatePan=host.NavigateColorPan;
        _dropper.InAppSampler=host.TrySampleVideoColor;
        await host.ShowColorWindowAsync(this,owner);
        return _navigationAccepted?_color:null;
    }
    public AssColor SelectedColor=>_color;
    protected bool IsColorValid=>_valid;
    public AssColorDialog(AssColor color,string? historyPath=null,Func<Window,AssColor,bool,Task<bool>>? editGradient=null,bool embedded=false,
        Action<AssColor>? previewColor=null)
    {
        var paths = ApplicationPaths.ForCurrentProcess();
        _commands = new(new FileAppLog(Path.Combine(paths.Logs, "authoring.log")));
        _color=color;_recent=new(historyPath??Path.Combine(paths.User,"recent-colors.txt"));
        _lastPublished = color;
        ColorChanged = previewColor;
        Title="Select Color";Width=624;SizeToContent=SizeToContent.Height;CanResize=false;ShowInTaskbar=false;WindowStartupLocation=WindowStartupLocation.CenterOwner;FontSize=12;FontWeight=FontWeight.Normal;
        this.Bind(BackgroundProperty,this.GetResourceObservable("AppBackgroundBrush"));
        var root=new Grid{Name="CompactColorLayout",Margin=new Thickness(8),ColumnDefinitions=new("312,*"),RowDefinitions=new("Auto,Auto"),ColumnSpacing=6,RowSpacing=6};Content=root;
        var left=new StackPanel{Spacing=5};
        root.Children.Add(Group("Color spectrum",left));
        var previews=new StackPanel{Orientation=Orientation.Horizontal,Spacing=5,VerticalAlignment=VerticalAlignment.Center};
        previews.Children.Add(new TextBlock{Text="HSV/H",VerticalAlignment=VerticalAlignment.Center});
        var original=Preview(color);original.Width=34;original.Height=24;
        ToolTip.SetTip(original,"Original color");previews.Children.Add(original);
        var current=new Grid{Width=34,Height=24};current.Children.Add(new CheckerboardControl());current.Children.Add(_preview);
        ToolTip.SetTip(current,"Current color");previews.Children.Add(current);left.Children.Add(previews);
        _hue.Width=_alpha.Width=16;
        var spectra=new Grid{ColumnDefinitions=new("256,16,16"),ColumnSpacing=4,Height=256,HorizontalAlignment=HorizontalAlignment.Left};spectra.Children.Add(_spectrum);
        // Paint gradients separately; dedicated input controls only draw thin markers.
        var hueStrip=new Grid{Name="HueStrip"};var hueGradient=new Border();hueStrip.Children.Add(hueGradient);hueStrip.Children.Add(_hue);Grid.SetColumn(hueStrip,1);spectra.Children.Add(hueStrip);
        var alphaStrip=new Grid();alphaStrip.Children.Add(new CheckerboardControl());alphaStrip.Children.Add(_transparencyGradient);alphaStrip.Children.Add(_alpha);Grid.SetColumn(alphaStrip,2);spectra.Children.Add(alphaStrip);left.Children.Add(spectra);
        var hueStops=new GradientStops();for(var h=0;h<=360;h+=60){var c=ColorSpace.FromHsv(h,1,1);hueStops.Add(new(Color.FromRgb(c.Red,c.Green,c.Blue),h/360d));}
        hueGradient.Background=new LinearGradientBrush{StartPoint=new(0,0,RelativeUnit.Relative),EndPoint=new(0,1,RelativeUnit.Relative),GradientStops=hueStops};
        ToolTip.SetTip(_hue,"Hue (degrees)");ToolTip.SetTip(_alpha,"ASS transparency: 00 opaque, FF transparent");
        var right=new StackPanel{Spacing=4};Grid.SetColumn(right,1);root.Children.Add(right);
        var rgb=new Grid{Name="RgbAndHex",ColumnDefinitions=new("*,*"),RowDefinitions=new("Auto,Auto,Auto"),ColumnSpacing=5,RowSpacing=3};
        right.Children.Add(Group("RGB color",rgb));
        var cylindrical=new Grid{Name="HslHsvGroups",ColumnDefinitions=new("*,*"),ColumnSpacing=5};right.Children.Add(cylindrical);
        var hsl=new StackPanel{Spacing=3};var hsv=new StackPanel{Spacing=3};
        cylindrical.Children.Add(Group("HSL color",hsl));var hsvGroup=Group("HSV color",hsv);Grid.SetColumn(hsvGroup,1);cylindrical.Children.Add(hsvGroup);
        for(var space=0;space<3;space++)
        {
            var index=space;
            for(var channel=0;channel<3;channel++)
            {
                var label=(space==0?new[]{"Red","Green","Blue"}:space==1?new[]{"Hue","Sat.","Value"}:new[]{"Hue","Sat.","Lum."})[channel];
                var input=new NumericUpDown{Minimum=0,Maximum=space==0?255:channel==0?360:100,Increment=1,FormatString=space==0?"0":"0.##",MinWidth=0,MinHeight=24,Padding=new Thickness(2,1)};
                _channels[space][channel]=input;
                var row=Field(label,input,space==0?38:34);
                if(space==0){Grid.SetRow(row,channel);rgb.Children.Add(row);}
                else (space==1?hsv:hsl).Children.Add(row);
                input.ValueChanged+=(_,_)=>{if(!_sync)FromNumbers(index);};
            }
        }
        foreach(var (label,field,row) in new (string,Control,int)[]{("ASS",_exact,0),("HTML",_html,1),("Alpha",_alphaNumber,2)})
        {
            field.MinWidth=0;var entry=Field(label,field,32);Grid.SetColumn(entry,1);Grid.SetRow(entry,row);rgb.Children.Add(entry);
        }
        _exact.FontSize=_html.FontSize=11;_exact.MinHeight=_html.MinHeight=24;
        ToolTip.SetTip(_exact,"Exact ASS &HAABBGGRR");ToolTip.SetTip(_html,"HTML #RRGGBB; alpha stays separate");ToolTip.SetTip(_alphaNumber,"ASS transparency: 0 opaque, 255 transparent");
        _spectrum.ValueChanged+=(_,_)=>{if(!_sync){_color=_spectrum.Color(_color.Transparency);Refresh(updateSpectrum:false);}};
        _hue.PropertyChanged+=(_,e)=>{if(e.Property==ColorStrip.ValueProperty&&!_sync)_spectrum.SetHue(_hue.Value);};
        _alpha.PropertyChanged+=(_,e)=>{if(e.Property==ColorStrip.ValueProperty&&!_sync){_color=_color with{Transparency=(byte)Math.Round(_alpha.Value)};Refresh(updateSpectrum:false);}};
        _alphaNumber.ValueChanged+=(_,_)=>{if(!_sync&&_alphaNumber.Value is {} value){_color=_color with{Transparency=(byte)value};Refresh(updateSpectrum:false);}};
        _exact.PropertyChanged+=(_,e)=>{if(e.Property!=TextBox.TextProperty||_sync)return;if(AssColor.TryParse(_exact.Text,out var c)){_color=c;Refresh(false);}else Invalid("Enter a complete ASS hex or signed decimal color.");};
        _html.PropertyChanged+=(_,e)=>{if(e.Property!=TextBox.TextProperty||_sync)return;if(ColorSpace.TryHtml(_html.Text,_color.Transparency,out var c)){_color=c;Refresh(updateHtml:false);}else Invalid("Enter HTML #RRGGBB.");};
        var fixedColors=new uint[]{0xFFFFFF,0xC0C0C0,0x808080,0x000000,0xFF0000,0xFF8000,0xFFFF00,0x80FF00,0x00FF00,0x00FFFF,0x0080FF,0x0000FF,0x8000FF,0xFF00FF,0xFF80C0,0x804000};
        var footer=new StackPanel{Spacing=3};Grid.SetRow(footer,1);Grid.SetColumnSpan(footer,2);root.Children.Add(footer);footer.Children.Add(_error);
        _error.IsVisible=false;
        _error.PropertyChanged+=(_,args)=>{if(args.Property==TextBlock.TextProperty)_error.IsVisible=!string.IsNullOrWhiteSpace(_error.Text);};
        var bar=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right,Spacing=5};
        var footerRow=new Grid{ColumnDefinitions=new("*,Auto"),ColumnSpacing=6};Grid.SetColumn(bar,1);footerRow.Children.Add(bar);footer.Children.Add(footerRow);
        if(editGradient is not null)
        {
            var gradientBar=new StackPanel{Name="ColorGradientActions",Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Left,Spacing=5};footerRow.Children.Add(gradientBar);
            ActionButton(gradientBar,"color/gradient","Mangetsu Gradient",async()=>{if(_valid&&await editGradient(this,_color,false))Close((AssColor?)null);});
            ActionButton(gradientBar,"color/vsfilter-gradient","VSFilterMod Gradient",async()=>{if(_valid&&await editGradient(this,_color,true))Close((AssColor?)null);});
        }
        _commands.CommandFailed+=(_,e)=>_error.Text=e.Exception.Message;
        _commands.Register(new AppCommand(new("color/eyedropper","Sample desktop","Sample desktop","Color"),(i,_)=>{if(i.Parameter is ValueTuple<IPointer,PixelPoint> press)_dropper.Begin(press.Item1,press.Item2);else if(_lastPointer is {} pointer)_dropper.Begin(pointer);return ValueTask.CompletedTask;},_=>ScreenColorCapture.IsSupported));
        _commands.Register(new AppCommand(new("color/eyedropper/select","Choose sampled pixel","Choose sampled pixel","Color"),(i,_)=>{if(i.Parameter is AssColor sample){_color=sample with{Transparency=_color.Transparency};Refresh();}return ValueTask.CompletedTask;}));
        var dropperRow=new StackPanel{Orientation=Orientation.Horizontal,Spacing=7};
        var dropperIcon=new PathIcon{Data=IconGeometries.Eyedropper,Width=18,Height=18,IsHitTestVisible=false};
        var dropperButton=new Button{Name="Eyedropper",Content=dropperIcon,Command=new RegistryCommand(_commands,"color/eyedropper",()=>new()),Padding=new Thickness(5),IsEnabled=ScreenColorCapture.IsSupported};
        _dropper.SamplingChanged+=active=>dropperIcon.Opacity=active?0:1;
        ToolTip.SetTip(dropperButton,"Sample desktop · drag or click to activate · Esc cancels");
        dropperButton.AddHandler(PointerPressedEvent,(_,e)=>{if(!e.GetCurrentPoint(dropperButton).Properties.IsLeftButtonPressed)return;_lastPointer=e.Pointer;_commands.InvokeAsync("color/eyedropper",new(),(e.Pointer,dropperButton.PointToScreen(e.GetPosition(dropperButton)))).GetAwaiter().GetResult();e.Handled=true;},RoutingStrategies.Tunnel);
        PointerMoved+=(_,e)=>_lastPointer=e.Pointer;
        _dropper.ColorPicked+=sample=>_commands.InvokeAsync("color/eyedropper/select",new(),sample).GetAwaiter().GetResult();
        _dropper.SamplingFailed+=e=>_commands.ReportFailure("color/eyedropper",e);
        dropperButton.VerticalAlignment=VerticalAlignment.Center;
        dropperRow.Children.Add(dropperButton);dropperRow.Children.Add(_dropper);
        var recent=Palette("Recent colors",LoadRecentColors().Concat(fixedColors.Select(rgb=>new AssColor((byte)(rgb>>16),(byte)(rgb>>8),(byte)rgb,0))).Distinct().Take(32),true,8);recent.Name="RecentColors";
        var sampling=new Grid{Name="SamplingAndRecent",ColumnDefinitions=new("Auto,*"),ColumnSpacing=6};sampling.Children.Add(dropperRow);Grid.SetColumn(recent,1);sampling.Children.Add(recent);right.Children.Add(sampling);

        // The 32 recent swatches occupy the space formerly used by the fixed palette.

        if(!embedded)
        {
            ActionButton(bar,"color/accept","OK",()=>{if(_valid){RememberColor();_navigationAccepted=true;Close((AssColor?)_color);}return Task.CompletedTask;},accept:true);
            ActionButton(bar,"color/cancel","Cancel",()=>{Close();return Task.CompletedTask;},cancel:true);
        }
        AddHandler(KeyDownEvent,(_,e)=>
        {
            if (e.Key != Key.Escape) return;
            if (_dropper.IsSampling) _dropper.Cancel();
            else Close();
            e.Handled = true;
        },RoutingStrategies.Tunnel);
        Deactivated+=(_,_)=>_dropper.Cancel();Closed+=(_,_)=>_dropper.Cancel();Refresh();
    }
    // Color history is optional; failure must not block color selection.
    private IReadOnlyList<AssColor> LoadRecentColors()
    {
        try{return _recent.Load();}
        catch(Exception e) when(e is IOException or UnauthorizedAccessException){System.Diagnostics.Debug.WriteLine(e.Message);return [];}
    }
    protected void RememberColor()
    {
        try{_recent.Remember(_color);}
        catch(Exception e) when(e is IOException or UnauthorizedAccessException){System.Diagnostics.Debug.WriteLine(e.Message);}
    }
    private void ActionButton(Panel bar,string id,string text,Func<Task> action,bool enabled=true,bool cancel=false,bool accept=false)
    {
        _commands.Register(new AppCommand(new(id,text,text,"Color"),async(_,_)=>await action(),_=>enabled));
        bar.Children.Add(new Button{Content=text,IsCancel=cancel,IsDefault=accept,Command=new RegistryCommand(_commands,id,()=>new()),Padding=new Thickness(7,2),Width=accept||cancel?76:double.NaN,Height=28,MinWidth=0,MinHeight=28,HorizontalContentAlignment=HorizontalAlignment.Center,VerticalContentAlignment=VerticalAlignment.Center,FontWeight=FontWeight.Normal});
    }
    private static Grid Field(string label,Control input,double labelWidth)
    {
        var row=new Grid{ColumnDefinitions=new($"{labelWidth.ToString(System.Globalization.CultureInfo.InvariantCulture)},*"),ColumnSpacing=2};
        row.Children.Add(new TextBlock{Text=label,FontSize=11,VerticalAlignment=VerticalAlignment.Center});
        Grid.SetColumn(input,1);row.Children.Add(input);return row;
    }
    private Grid Group(string title,Control content)
    {
        var group=new Grid();
        var border=new Border{Child=content,BorderThickness=new Thickness(1),CornerRadius=new CornerRadius(3),Margin=new Thickness(0,6,0,0),Padding=new Thickness(6,9,6,6)};
        border.Bind(Border.BorderBrushProperty,this.GetResourceObservable("DividerBrush"));
        group.Children.Add(border);
        var caption=new Border{Child=new TextBlock{Text=title,FontSize=11,FontWeight=FontWeight.Normal},Padding=new Thickness(3,0),Margin=new Thickness(5,0,0,0),HorizontalAlignment=HorizontalAlignment.Left,VerticalAlignment=VerticalAlignment.Top,IsHitTestVisible=false};
        caption.Bind(Border.BackgroundProperty,this.GetResourceObservable("AppBackgroundBrush"));group.Children.Add(caption);return group;
    }
    private static Grid Preview(AssColor color){var grid=new Grid();grid.Children.Add(new CheckerboardControl());grid.Children.Add(new Border{Background=new SolidColorBrush(Color.FromArgb(color.Opacity,color.Red,color.Green,color.Blue))});return grid;}
    private StackPanel Palette(string label,IEnumerable<AssColor> colors,bool exact,int columns)
    {
        var panel=new StackPanel{Spacing=2};panel.Children.Add(new TextBlock{Text=label,FontSize=11,FontWeight=FontWeight.Normal});var swatches=new UniformGrid{Columns=columns,HorizontalAlignment=HorizontalAlignment.Left};panel.Children.Add(swatches);
        foreach(var color in colors){var button=new Button{Content=Preview(color),Width=20,Height=20,MinWidth=0,MinHeight=0,Padding=new Thickness(0),Margin=new Thickness(0),BorderThickness=new Thickness(0),CornerRadius=new CornerRadius(0)};ToolTip.SetTip(button,color.StyleValue+" · "+ColorSpace.Html(color));button.Click+=(_,_)=>{_color=exact?color:color with{Transparency=_color.Transparency};Refresh();};swatches.Children.Add(button);}
        if(!swatches.Children.Any())panel.Children.Add(new TextBlock{Text="No recent colors",FontSize=11});return panel;
    }
    private void FromNumbers(int space)
    {
        var numbers=_channels[space];double N(int i)=>(double)(numbers[i].Value??0);
        if(space==0){_color=new((byte)N(0),(byte)N(1),(byte)N(2),_color.Transparency);Refresh();return;}
        var saturation=N(1)/100;var component=N(2)/100;
        if(space==2){var v=component+saturation*Math.Min(component,1-component);saturation=v==0?0:2*(1-component/v);component=v;}
        _spectrum.SetHsv(new(N(0),saturation,component));_color=_spectrum.Color(_color.Transparency);Refresh(updateSpectrum:false);
    }
    private void Invalid(string message){_valid=false;_error.Text=message;}
    private void Refresh(bool updateExact=true,bool updateHtml=true,bool updateSpectrum=true)
    {
        _sync=true;_valid=true;_error.Text="";_dropper.Transparency=_color.Transparency;if(updateSpectrum)_spectrum.SetColor(_color);_hue.Value=_spectrum.Hue;_alpha.Value=_color.Transparency;_alphaNumber.Value=_color.Transparency;
        var hsv=_spectrum.Hsv;var hsl=ColorSpace.Hsl(_color);double[][] values=[[_color.Red,_color.Green,_color.Blue],[_spectrum.Hue,hsv.Saturation*100,hsv.Component*100],[_spectrum.Hue,hsl.Saturation*100,hsl.Component*100]];
        for(var s=0;s<3;s++)for(var i=0;i<3;i++)_channels[s][i].Value=(decimal)Math.Round(values[s][i],2);
        if(updateExact)_exact.Text=_color.StyleValue;if(updateHtml)_html.Text=ColorSpace.Html(_color);
        _preview.Background=new SolidColorBrush(Color.FromArgb(_color.Opacity,_color.Red,_color.Green,_color.Blue));
        _transparencyGradient.Background=new LinearGradientBrush{StartPoint=new(0,0,RelativeUnit.Relative),EndPoint=new(0,1,RelativeUnit.Relative),GradientStops=[new(Color.FromRgb(_color.Red,_color.Green,_color.Blue),0),new(Colors.Transparent,1)]};_sync=false;
        if (_color == _lastPublished) return;
        _lastPublished = _color;
        try { ColorChanged?.Invoke(_color); }
        catch (ArgumentException error) { _error.Text = error.Message; }
    }
}
