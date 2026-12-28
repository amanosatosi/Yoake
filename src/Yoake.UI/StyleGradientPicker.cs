using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Input;
using Yoake.Core.Subtitles;
using Yoake.UI.Controls;

namespace Yoake.UI;

internal sealed record StyleGradientSelection(bool Corners,string? Color,string? Alpha);

// Native style-scoped counterpart of Toshi-ban's gradient stop tools.
// Exact source is retained until the user deliberately changes a stop.
internal sealed class StyleGradientPicker : Window
{
    private sealed record Stop(double Position,AssColor Color);
    internal MainWindow? NavigationHost {get;private set;}
    private StyleGradientSelection? _navigationResult;
    internal async Task<StyleGradientSelection?> ShowForNavigationAsync(Window owner,MainWindow host)
    {
        NavigationHost=host;await host.ShowColorWindowAsync(this,owner);return _navigationResult;
    }
    public StyleGradientPicker(AssColor initial,string? rgb,string? alpha,bool corners,string recentPath,
        Action<StyleGradientSelection?>? preview = null)
    {
        Title=corners?"VSFilterMod Gradient":"Gradient";ShowInTaskbar=false;CanResize=false;Width=corners?350:520;SizeToContent=SizeToContent.Height;WindowStartupLocation=WindowStartupLocation.CenterOwner;FontSize=12;FontWeight=FontWeight.Normal;
        this.Bind(BackgroundProperty,this.GetResourceObservable("AppBackgroundBrush"));
        Content=CreateEditor(this,initial,rgb,alpha,corners,recentPath,result=>{_navigationResult=result;Close(result);}, preview);
    }

    // The standalone style dialog and the line color center share the same
    // stop editor. Inline mode reports only intentional changes.
    internal static Control CreateEditor(Window owner,AssColor initial,string? rgb,string? alpha,bool corners,string recentPath,
        Action<StyleGradientSelection?>? close=null,Action<StyleGradientSelection?>? changed=null,bool alphaOnly=false)
    {
        var root=new StackPanel{Margin=new Thickness(close is null?0:10),Spacing=6};
        bool initialized=false;
        bool published=false;
        bool hadAlpha=!string.IsNullOrWhiteSpace(alpha);
        var angle=new NumericUpDown{Minimum=-360000,Maximum=360000,Increment=1,Width=72,Value=0};
        var stops=new List<Stop>();var selected=0;
        var exact=new TextBox{Name="StyleGradientColor",Text=rgb??"",PlaceholderText=corners?"(top left,top right,bottom left,bottom right)":"(angle,first color,position%,color,last color)"};
        var exactAlpha=new TextBox{Name="StyleGradientAlpha",Text=alpha??"",PlaceholderText="Alpha arguments (optional)"};
        var status=new TextBlock{TextWrapping=TextWrapping.Wrap};
        var strip=new Border{Name="StyleGradientStrip",Height=58,BorderThickness=new Thickness(1),BorderBrush=Brushes.Gray};
        var handles=new Canvas{Name="GradientStopHandles",Height=24,ClipToBounds=true};
        var rows=new StackPanel{Spacing=3};var position=new NumericUpDown{Minimum=0,Maximum=100,Increment=1,Width=80,FormatString="0.##"};
        var edit=new Button{Content="Color / alpha…"};var add=new Button{Content="+ Stop"};var remove=new Button{Content="Remove"};var reverse=new Button{Content="Reverse"};var flat=new Button{Content="Flat Zone"};var clear=new Button{Content="Clear"};
        var ops=new StackPanel{Orientation=Orientation.Horizontal,Spacing=4,Children={add,remove,reverse,flat,clear}};
        bool syncing=false,editable=true;
        IPointer? dragging=null;double dragOffset=0;
        List<Stop>? dragBefore=null;int dragSelected=0;
        var markers=new List<Border>();
        var slotsAndSwatches=new List<(Button Button, Border Swatch)>();
        string F(double n)=>n.ToString("0.##",CultureInfo.InvariantCulture);
        void Refresh()
        {
            if(!corners)strip.Background=BrushFor(exact.Text,exactAlpha.Text,null,null);
            rows.IsVisible=editable;
            if(!corners&&(!editable||markers.Count!=stops.Count))
            {
                handles.Children.Clear();markers.Clear();
            }
            edit.IsEnabled=editable&&stops.Count>0;add.IsEnabled=reverse.IsEnabled=flat.IsEnabled=editable&&!corners;
            remove.IsEnabled=editable&&!corners&&selected>0&&selected<stops.Count-1;
            position.IsEnabled=remove.IsEnabled;
            if(!editable||stops.Count==0)return;
            selected=Math.Clamp(selected,0,stops.Count-1);
            syncing=true;position.Value=(decimal)stops[selected].Position;syncing=false;
            if(corners)
            {
                if (slotsAndSwatches.Count == 0)
                {
                // Toshi-ban vcva_tag_gui.cpp: central four slots, four edge
                // fills and four three-corner fills. Slot order is TL/TR/BL/BR.
                var grid=new Grid{Name="CornerFillGrid",ColumnDefinitions=new("29,44,14,44,29"),RowDefinitions=new("29,44,44,29"),ColumnSpacing=5,RowSpacing=5,HorizontalAlignment=HorizontalAlignment.Left};
                void Put(Control control,int row,int column,int rowSpan=1,int columnSpan=1)
                {
                    Grid.SetRow(control,row);Grid.SetColumn(control,column);
                    Grid.SetRowSpan(control,rowSpan);Grid.SetColumnSpan(control,columnSpan);
                    grid.Children.Add(control);
                }
                void Fill(string label,string description,int row,int column,int rowSpan,int columnSpan,params int[] slots)
                {
                    var button=new Button{Content=label,Padding=new Thickness(0),MinWidth=0,MinHeight=0,
                        HorizontalAlignment=HorizontalAlignment.Stretch,VerticalAlignment=VerticalAlignment.Stretch,
                        HorizontalContentAlignment=HorizontalAlignment.Center,VerticalContentAlignment=VerticalAlignment.Center};
                    ToolTip.SetTip(button,description);
                    button.Click+=async(_,_)=>await ChooseSlots(slots);
                    Put(button,row,column,rowSpan,columnSpan);
                }
                Fill("⌈","Set slots 1, 2 and 3",0,0,1,1,0,1,2);
                Fill("⌉","Set slots 1, 2 and 4",0,4,1,1,0,1,3);
                Fill("⌊","Set slots 1, 3 and 4",3,0,1,1,0,2,3);
                Fill("⌋","Set slots 2, 3 and 4",3,4,1,1,1,2,3);
                Fill("—","Set top edge",0,1,1,3,0,1);
                Fill("—","Set bottom edge",3,1,1,3,2,3);
                Fill("|","Set left edge",1,0,2,1,0,2);
                Fill("|","Set right edge",1,4,2,1,1,3);
                for(int i=0;i<4;i++)
                {
                    int k=i;var color=stops[k].Color;
                    var swatch=new Grid{Width=34,Height=34,IsHitTestVisible=false};
                    swatch.Children.Add(new CheckerboardControl());
                    var fill = new Border();
                    swatch.Children.Add(fill);
                    var button=new Button{Name="CornerSlot"+(k+1),Content=swatch,Padding=new Thickness(2),MinHeight=0,MinWidth=0,
                        HorizontalAlignment=HorizontalAlignment.Stretch,VerticalAlignment=VerticalAlignment.Stretch,
                        HorizontalContentAlignment=HorizontalAlignment.Center,VerticalContentAlignment=VerticalAlignment.Center};
                    button.Click+=async(_,_)=>await ChooseSlots([k]);
                    Put(button,1+k/2,1+k%2*2);
                    slotsAndSwatches.Add((button, fill));
                }
                rows.Children.Add(grid);
                }
                for (var i = 0; i < slotsAndSwatches.Count; i++)
                {
                    var (button, swatch) = slotsAndSwatches[i];
                    var color = stops[i].Color;
                    var fill = Color.FromArgb(color.Opacity, color.Red, color.Green, color.Blue);
                    if (swatch.Background is not ISolidColorBrush previous || previous.Color != fill)
                        swatch.Background = new SolidColorBrush(fill);
                    ToolTip.SetTip(button, new[] { "Top left", "Top right", "Bottom left", "Bottom right" }[i] + " · " + color.StyleValue);
                }
            }
            else
            {
                if(markers.Count==0)
                {
                    for(var i=0;i<stops.Count;i++)
                    {
                        var k=i;
                        var marker=new Border{Width=14,Height=20,CornerRadius=new CornerRadius(2),RenderTransform=new TranslateTransform()};
                        markers.Add(marker);handles.Children.Add(marker);
                        marker.PointerPressed+=(_,ev)=>
                        {
                            if(!ev.GetCurrentPoint(marker).Properties.IsLeftButtonPressed||dragging is not null)return;
                            selected=k;ev.Handled=true;
                            if(k>0&&k<stops.Count-1&&handles.Bounds.Width>14)
                            {
                                dragBefore=stops.ToList();dragSelected=k;
                                dragOffset=ev.GetPosition(handles).X-((TranslateTransform)marker.RenderTransform!).X;
                                dragging=ev.Pointer;dragging.Capture(handles);
                                if(!ReferenceEquals(dragging.Captured,handles)){dragging=null;dragBefore=null;}
                            }
                            Refresh();
                        };
                    }
                }
                for(var k=0;k<stops.Count;k++)
                {
                    var marker=markers[k];var color=stops[k].Color;
                    var fill=Color.FromRgb(color.Red,color.Green,color.Blue);
                    if(marker.Background is not ISolidColorBrush previous||previous.Color!=fill)marker.Background=new SolidColorBrush(fill);
                    marker.BorderThickness=new Thickness(k==selected?2:1);
                    marker.BorderBrush=k==selected?Brushes.Orange:Brushes.Gray;
                    ((TranslateTransform)marker.RenderTransform!).X=Math.Max(0,(handles.Bounds.Width-14)*stops[k].Position/100);
                    ToolTip.SetTip(marker,F(stops[k].Position)+"% · "+color.RgbOverride);
                }
            }
        }
        void Write()
        {
            syncing=true;
            string Build(bool a)
            {
                var values=new List<string>();if(!corners)values.Add((angle.Value??0).ToString(CultureInfo.InvariantCulture));
                for(int i=0;i<stops.Count;i++){if(!corners&&i>0&&i<stops.Count-1)values.Add(F(stops[i].Position)+"%");values.Add(a?stops[i].Color.AlphaOverride:stops[i].Color.RgbOverride);}
                return "("+string.Join(",",values)+")";
            }
            exact.Text=Build(false);exactAlpha.Text=!alphaOnly&&!hadAlpha&&stops.All(s=>s.Color.Transparency==initial.Transparency)?"":Build(true);
            syncing=false;status.Text="";Refresh();
            Notify();
        }
        // As in Toshi-ban, allow crossing other interior stops without
        // changing which color the pointer owns. Keep both endpoints fixed.
        void MoveStop(double value)
        {
            if(!editable||selected<=0||selected>=stops.Count-1)return;
            var moved=stops[selected] with{Position=Math.Round(Math.Clamp(value,0,100),2)};
            if(moved.Position==stops[selected].Position)return;
            stops[selected]=moved;
            var middle=stops.Skip(1).Take(stops.Count-2).OrderBy(s=>s.Position).ToArray();
            selected=1+Array.FindIndex(middle,s=>ReferenceEquals(s,moved));
            for(var i=0;i<middle.Length;i++)stops[i+1]=middle[i];
            Write();
        }
        void MovePointer(PointerEventArgs e)
        {
            if(!ReferenceEquals(e.Pointer,dragging)||handles.Bounds.Width<=14)return;
            MoveStop((e.GetPosition(handles).X-dragOffset)*100/(handles.Bounds.Width-14));
            e.Handled=true;
        }
        void EndDrag(bool commit)
        {
            var pointer=dragging;if(pointer is null)return;
            dragging=null;
            if(!commit&&dragBefore is {} before){stops=before;selected=dragSelected;Write();}
            dragBefore=null;
            if(ReferenceEquals(pointer.Captured,handles))pointer.Capture(null);
        }
        handles.PointerMoved+=(_,e)=>MovePointer(e);
        handles.PointerReleased+=(_,e)=>{if(!ReferenceEquals(e.Pointer,dragging)||e.InitialPressMouseButton!=MouseButton.Left)return;MovePointer(e);EndDrag(true);};
        handles.PointerCaptureLost+=(_,e)=>{if(ReferenceEquals(e.Pointer,dragging))EndDrag(false);};
        root.DetachedFromVisualTree+=(_,_)=>EndDrag(true);
        Task Choose(int k)=>ChooseSlots([k]);
        async Task ChooseSlots(int[] slots)
        {
            if(slots.Length==0)return;
            var initialColor = stops[slots[0]].Color;
            var before = stops.ToList();
            var oldSelection = selected;
            var oldColor = exact.Text;
            var oldAlpha = exactAlpha.Text;
            var oldHadAlpha = hadAlpha;
            var oldPublished = published;
            var edited = false;
            void Update(AssColor color)
            {
                foreach(var k in slots)
                {
                    var previous=stops[k].Color;
                    var next=alphaOnly?previous with{Transparency=color.Transparency}:color;
                    if(previous.Transparency!=next.Transparency)hadAlpha=true;
                    stops[k]=stops[k] with{Color=next};
                }
                edited = true;
                selected=slots[0];Write();
            }
            var picker = new AssColorDialog(initialColor,recentPath,previewColor:changed is null ? null : Update);
            var navigation=owner switch { StyleGradientPicker gradient=>gradient.NavigationHost,AssColorDialog dialog=>dialog.NavigationHost,_=>null };
            if (await (navigation is null?picker.ShowDialog<AssColor?>(owner):picker.ShowForNavigationAsync(owner,navigation)) is { } color)
            {
                if (!edited) Update(color);
            }
            else if (edited)
            {
                stops = before;
                selected = oldSelection;
                hadAlpha = oldHadAlpha;
                syncing = true;
                exact.Text = oldColor;
                exactAlpha.Text = oldAlpha;
                syncing = false;
                Refresh();
                if (oldPublished) Notify();
                else { published = false; changed?.Invoke(null); }
            }
        }
        void Read()
        {
            if(syncing)return;
            if(TryRead(exact.Text,exactAlpha.Text,corners,initial.Transparency,out var degrees,out var parsed))
            {editable=true;stops=parsed;syncing=true;angle.Value=(decimal)degrees;syncing=false;status.Text="";}
            else{editable=false;status.Text="Exact source retained. Edit the arguments directly for expressions or nonmatching alpha stops.";}
            Refresh();
        }
        void Notify()
        {
            if(!initialized||changed is null)return;
            var color = string.IsNullOrWhiteSpace(exact.Text) ? null : exact.Text.Trim();
            var alpha = string.IsNullOrWhiteSpace(exactAlpha.Text) ? null : exactAlpha.Text.Trim();
            try
            {
                if (color is not null) StyleDefaultProperties.Validate(corners ? "1vc" : "1grd", color);
                if (alpha is not null) StyleDefaultProperties.Validate(corners ? "1va" : "1gra", alpha);
                changed(new(corners, color, alpha));
                published = true;
            }
            catch (ArgumentException error) { status.Text = error.Message; }
        }
        if(corners)root.Children.Add(new TextBlock{Text="Four corners · top left, top right, bottom left, bottom right"});
        else
        {
            var angles=new StackPanel{Orientation=Orientation.Horizontal,Spacing=3,Children={new TextBlock{Text="Angle",VerticalAlignment=VerticalAlignment.Center},angle}};
            foreach(var (label,value) in new[]{("→",0),("↓",90),("↑",270),("↖",225),("↗",315),("↙",135),("↘",45)})
            {var b=new Button{Content=label,Width=30,Padding=new Thickness(2)};b.Click+=(_,_)=>angle.Value=value;angles.Children.Add(b);}
            root.Children.Add(angles);
        }
        if(!corners){root.Children.Add(strip);root.Children.Add(handles);root.Children.Add(new StackPanel{Orientation=Orientation.Horizontal,Spacing=5,Children={new TextBlock{Text="Position (%)",VerticalAlignment=VerticalAlignment.Center},position,edit}});}
        root.Children.Add(rows);root.Children.Add(ops);if(corners)add.IsVisible=remove.IsVisible=reverse.IsVisible=flat.IsVisible=false;
        if(close is not null)
        {
            root.Children.Add(new TextBlock{Text="Color arguments"});root.Children.Add(exact);
            root.Children.Add(new TextBlock{Text="Alpha arguments"});root.Children.Add(exactAlpha);
        }
        root.Children.Add(status);
        var ok=new Button{Content="OK",IsDefault=true,Width=76,Height=28,HorizontalContentAlignment=HorizontalAlignment.Center,VerticalContentAlignment=VerticalAlignment.Center};var cancel=new Button{Content="Cancel",IsCancel=true,Width=76,Height=28,HorizontalContentAlignment=HorizontalAlignment.Center,VerticalContentAlignment=VerticalAlignment.Center};
        if(close is not null)root.Children.Add(new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right,Spacing=5,Children={ok,cancel}});
        handles.SizeChanged+=(_,_)=>Refresh();
        exact.PropertyChanged+=(_,e)=>{if(e.Property==TextBox.TextProperty&&!syncing){Read();Notify();}};
        exactAlpha.PropertyChanged+=(_,e)=>{if(e.Property==TextBox.TextProperty&&!syncing){Read();Notify();}};
        angle.ValueChanged+=(_,_)=>{if(!syncing&&editable)Write();};
        position.ValueChanged+=(_,_)=>{if(syncing||!editable||selected<=0||selected>=stops.Count-1||position.Value is not {} value)return;MoveStop((double)value);};
        edit.Click+=async(_,_)=>{if(editable&&stops.Count>0)await Choose(selected);};
        add.Click+=(_,_)=>{int k=Math.Clamp(selected,0,stops.Count-2);stops.Insert(k+1,new((stops[k].Position+stops[k+1].Position)/2,stops[k].Color));selected=k+1;Write();};
        remove.Click+=(_,_)=>{if(selected>0&&selected<stops.Count-1){stops.RemoveAt(selected);selected--;Write();}};
        reverse.Click+=(_,_)=>{stops=stops.AsEnumerable().Reverse().Select(s=>s with{Position=100-s.Position}).ToList();selected=stops.Count-1-selected;Write();};
        flat.Click+=(_,_)=>{
            if(!editable||stops.Count<2)return;
            int k=Math.Clamp(selected,0,stops.Count-1);
            var original=stops[k];
            var position=k==0?Math.Min(99,original.Position+5):k==stops.Count-1?Math.Max(1,original.Position-5):Math.Min(99,original.Position+3);
            var duplicate=original with{Position=position};
            var middle=stops.Skip(1).SkipLast(1).Append(duplicate).OrderBy(s=>s.Position).ToArray();
            stops=[stops[0],..middle,stops[^1]];
            selected=1+Array.FindIndex(middle,s=>ReferenceEquals(s,duplicate));Write();
        };
        clear.Click+=(_,_)=>{
            var result=new StyleGradientSelection(corners,null,null);
            if(close is not null)close(result);
            else
            {
                stops=corners?[new(0,initial),new(100,initial),new(0,initial),new(100,initial)]:[new(0,initial),new(100,initial)];
                hadAlpha=false;selected=0;editable=true;
                initialized=false;Write();initialized=true;
                changed?.Invoke(result);
                published = true;
            }
        };
        cancel.Click+=(_,_)=>close?.Invoke(null);
        ok.Click+=(_,_)=>{try{var value=string.IsNullOrWhiteSpace(exact.Text)?null:exact.Text.Trim();var a=string.IsNullOrWhiteSpace(exactAlpha.Text)?null:exactAlpha.Text.Trim();if(value is not null)StyleDefaultProperties.Validate(corners?"1vc":"1grd",value);if(a is not null)StyleDefaultProperties.Validate(corners?"1va":"1gra",a);close?.Invoke(new StyleGradientSelection(corners,value,a));}catch(Exception ex){status.Text=ex.Message;}};
        if(rgb is null&&alpha is null)
        {stops=corners?[new(0,initial),new(100,initial),new(0,initial),new(100,initial)]:[new(0,initial),new(100,new AssColor(255,170,80,initial.Transparency))];Write();}
        else Read();
        initialized=true;
        return root;
    }
    private static bool TryRead(string? rgb,string? alpha,bool corners,byte baseAlpha,out double angle,out List<Stop> stops)
    {
        angle=0;stops=[];
        if(string.IsNullOrWhiteSpace(rgb)||!rgb.StartsWith('(')||!rgb.EndsWith(')'))return false;
        var parts=rgb[1..^1].Split(',');int start=corners?0:1;
        if(corners?parts.Length!=4:parts.Length<3||!double.TryParse(parts[0],NumberStyles.Float,CultureInfo.InvariantCulture,out angle)||!double.IsFinite(angle)||Math.Abs(angle)>360000)return false;
        var positions=new List<double?>();
        for(int i=start;i<parts.Length;i++)
        {
            double? pos=null;var part=parts[i].Trim();
            if(!corners&&part.EndsWith('%')){if(!double.TryParse(part[..^1],NumberStyles.Float,CultureInfo.InvariantCulture,out var p)||!double.IsFinite(p)||p<0||p>100||++i>=parts.Length)return false;pos=p;part=parts[i].Trim();}
            if(!AssColor.TryParse(part,out var color))return false;
            positions.Add(pos);stops.Add(new(0,color with{Transparency=baseAlpha}));
        }
        if (stops.Count < 2) return false;
        if(corners){for(int i=0;i<4;i++)stops[i]=stops[i] with{Position=i%2*100};}
        else
        {
            positions[0]=0;positions[^1]=100;
            for(int i=0;i<positions.Count;){int j=i+1;while(j<positions.Count&&positions[j] is null)j++;if(j==positions.Count)break;double a=positions[i]!.Value,b=positions[j]!.Value;if(b<a)return false;for(int k=i;k<=j;k++)stops[k]=stops[k] with{Position=a+(b-a)*(k-i)/(j-i)};i=j;}
        }
        if(!string.IsNullOrWhiteSpace(alpha))
        {
            if(!alpha.StartsWith('(')||!alpha.EndsWith(')'))return false;
            var ap=alpha[1..^1].Split(',');if(ap.Length!=parts.Length||!corners&&!ap[0].Trim().Equals(parts[0].Trim(),StringComparison.Ordinal))return false;
            int k=0;
            for(int i=start;i<ap.Length;i++){if(ap[i].Trim().EndsWith('%')){if(ap[i].Trim()!=parts[i].Trim())return false;continue;}var p=ap[i].Trim();if(!p.StartsWith("&H",StringComparison.OrdinalIgnoreCase)||!byte.TryParse(p[2..].TrimEnd('&'),NumberStyles.HexNumber,CultureInfo.InvariantCulture,out var a))return false;stops[k]=stops[k] with{Color=stops[k].Color with{Transparency=a}};k++;}
            if(k!=stops.Count)return false;
        }
        return true;
    }
    internal static IBrush? BrushFor(string? rgb,string? alpha,string? corners,string? cornerAlpha)
    {
        bool vc=!string.IsNullOrWhiteSpace(corners);
        if(!TryRead(vc?corners:rgb,vc?cornerAlpha:alpha,vc,0,out var angle,out var stops))return null;
        // The native renderer provides the real style preview; this small
        // swatch approximates four corners with their top/bottom sequence.
        var radians=angle*Math.PI/180;var x=Math.Cos(radians)/2;var y=Math.Sin(radians)/2;
        var brush=new LinearGradientBrush{StartPoint=new(.5-x,.5-y,RelativeUnit.Relative),EndPoint=new(.5+x,.5+y,RelativeUnit.Relative)};
        for(int i=0;i<stops.Count;i++){var s=stops[i];brush.GradientStops.Add(new(Color.FromArgb(s.Color.Opacity,s.Color.Red,s.Color.Green,s.Color.Blue),vc?i/3d:s.Position/100));}
        return brush;
    }
}
