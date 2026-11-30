using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Yoake.Core.Subtitles;
namespace Yoake.UI;

internal sealed record StylePaintResult(AssColor? Solid,string? Gradient,string? AlphaGradient);

// Uses the canonical color picker for stops; exact source stays available for
// gradients whose expressions/positioned stops cannot be represented by the basic editor.
internal sealed class StylePaintWindow : Window
{
    public StylePaintWindow(AssColor initial,string? gradient,string? alphaGradient,string recentPath)
    {
        Title="Style paint";ShowInTaskbar=false;Width=450;SizeToContent=SizeToContent.Height;WindowStartupLocation=WindowStartupLocation.CenterOwner;
        this.Bind(BackgroundProperty,this.GetResourceObservable("AppBackgroundBrush"));
        var root=new StackPanel{Margin=new Thickness(12),Spacing=8};Content=root;
        var mode=new ComboBox{ItemsSource=new[]{"Solid","Gradient"},SelectedIndex=gradient is null&&alphaGradient is null?0:1,HorizontalAlignment=HorizontalAlignment.Stretch};root.Children.Add(mode);
        var solid=initial;
        var solidButton=new Button{Content="Choose color",HorizontalAlignment=HorizontalAlignment.Stretch};root.Children.Add(solidButton);
        var group=new StackPanel{Spacing=5};root.Children.Add(group);
        var angle=new NumericUpDown{Minimum=-360000,Maximum=360000,Value=0,Increment=1};group.Children.Add(new TextBlock{Text="Angle (degrees)"});group.Children.Add(angle);
        var stops=new List<AssColor>{initial,new AssColor(255,170,80,initial.Transparency)};
        var exact=new TextBox{Text=gradient??"",PlaceholderText="Color gradient (angle,colors...)"};
        var alpha=new TextBox{Text=alphaGradient??"",PlaceholderText="Alpha gradient (optional)"};
        var stopPanel=new StackPanel{Spacing=4};group.Children.Add(stopPanel);
        var strip=new Border{Height=30,BorderBrush=Brushes.Gray,BorderThickness=new Thickness(1)};group.Children.Add(strip);
        var add=new Button{Content="Add color stop"};group.Children.Add(add);
        var source=new Expander{Header="Exact gradient parameters",Content=new StackPanel{Spacing=4,Children={exact,alpha}}};group.Children.Add(source);
        var status=new TextBlock{TextWrapping=TextWrapping.Wrap};root.Children.Add(status);
        var bar=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right,Spacing=5};root.Children.Add(bar);
        var ok=new Button{Content="OK",IsDefault=true};var cancel=new Button{Content="Cancel",IsCancel=true};bar.Children.Add(ok);bar.Children.Add(cancel);
        bool syncing=false;
        void PaintSolid(){solidButton.Background=new SolidColorBrush(Color.FromArgb(solid.Opacity,solid.Red,solid.Green,solid.Blue));}
        void RefreshStrip(){strip.Background=BrushFor(exact.Text,alpha.Text)??Brushes.Transparent;}
        void WriteStops()
        {
            syncing=true;
            var a=(angle.Value??0).ToString(CultureInfo.InvariantCulture);
            exact.Text="("+a+","+string.Join(",",stops.Select(c=>c.RgbOverride))+")";
            alpha.Text=stops.All(c=>c.Transparency==initial.Transparency)?"":"("+a+","+string.Join(",",stops.Select(c=>c.AlphaOverride))+")";
            syncing=false;RefreshStrip();
        }
        void BuildStops()
        {
            stopPanel.Children.Clear();
            for(var i=0;i<stops.Count;i++)
            {
                var index=i;var color=stops[i];var row=new Grid{ColumnDefinitions=new("*,Auto"),ColumnSpacing=4};
                var button=new Button{Content="Stop "+(i+1)+" · "+color.RgbOverride,Background=new SolidColorBrush(Color.FromArgb(color.Opacity,color.Red,color.Green,color.Blue)),HorizontalAlignment=HorizontalAlignment.Stretch};
                button.Click+=async(_,_)=>{var chosen=await new Controls.AssColorDialog(stops[index],recentPath).ShowDialog<AssColor?>(this);if(chosen is {} result){stops[index]=result;WriteStops();BuildStops();}};
                row.Children.Add(button);var remove=new Button{Content="−",IsEnabled=stops.Count>2};remove.Click+=(_,_)=>{stops.RemoveAt(index);WriteStops();BuildStops();};Grid.SetColumn(remove,1);row.Children.Add(remove);stopPanel.Children.Add(row);
            }
        }
        void ReadSource()
        {
            if(TryStops(exact.Text,alpha.Text,out var degrees,out var parsed))
            {
                syncing=true;angle.Value=degrees;stops=parsed.Select(c=>string.IsNullOrWhiteSpace(alpha.Text)?c with{Transparency=initial.Transparency}:c).ToList();syncing=false;
                angle.IsEnabled=add.IsEnabled=stopPanel.IsEnabled=true;BuildStops();status.Text="";
            }
            else
            {
                angle.IsEnabled=add.IsEnabled=stopPanel.IsEnabled=false;source.IsExpanded=true;
                status.Text="This source uses parameters outside the basic stop editor. Edit exact parameters to preserve it.";
            }
            RefreshStrip();
        }
        if(gradient is null&&alphaGradient is null){BuildStops();WriteStops();}
        else ReadSource();
        solidButton.Click+=async(_,_)=>{var result=await new Controls.AssColorDialog(solid,recentPath).ShowDialog<AssColor?>(this);if(result is {} color){solid=color;PaintSolid();}};
        add.Click+=(_,_)=>{stops.Add(stops[^1]);WriteStops();BuildStops();};
        angle.ValueChanged+=(_,_)=>{if(!syncing&&angle.IsEnabled)WriteStops();};
        exact.PropertyChanged+=(_,e)=>{if(!syncing&&e.Property==TextBox.TextProperty)ReadSource();};
        alpha.PropertyChanged+=(_,e)=>{if(!syncing&&e.Property==TextBox.TextProperty)ReadSource();};
        void SetMode(){solidButton.IsVisible=mode.SelectedIndex==0;group.IsVisible=mode.SelectedIndex==1;}
        mode.SelectionChanged+=(_,_)=>SetMode();SetMode();PaintSolid();
        ok.Click+=(_,_)=>{try{if(mode.SelectedIndex==0){Close(new StylePaintResult(solid,null,null));return;}var rgb=string.IsNullOrWhiteSpace(exact.Text)?null:exact.Text.Trim();var a=string.IsNullOrWhiteSpace(alpha.Text)?null:alpha.Text.Trim();if(rgb is not null)StyleDefaultProperties.Validate("1grd",rgb);if(a is not null)StyleDefaultProperties.Validate("1gra",a);Close(new StylePaintResult(null,rgb,a));}catch(Exception e){status.Text=e.Message;}};
        cancel.Click+=(_,_)=>Close(null);
    }
    private static bool TryStops(string? gradient,string? alpha,out decimal angle,out List<AssColor> stops)
    {
        angle=0;stops=[];
        if(string.IsNullOrWhiteSpace(gradient)||!gradient.StartsWith('(')||!gradient.EndsWith(')'))return false;
        var parts=gradient[1..^1].Split(',');if(parts.Length<3||!decimal.TryParse(parts[0],NumberStyles.Number,CultureInfo.InvariantCulture,out angle)||angle is < -360000 or > 360000)return false;
        foreach(var part in parts.Skip(1)){if(!part.Trim().StartsWith("&H",StringComparison.OrdinalIgnoreCase)||!AssColor.TryParse(part,out var color))return false;stops.Add(color);}
        if(!string.IsNullOrWhiteSpace(alpha))
        {
            if(!alpha.StartsWith('(')||!alpha.EndsWith(')'))return false;
            var a=alpha[1..^1].Split(',');if(a.Length!=parts.Length||!decimal.TryParse(a[0],NumberStyles.Number,CultureInfo.InvariantCulture,out var degrees)||degrees!=angle)return false;
            for(var i=0;i<stops.Count;i++){var p=a[i+1].Trim();if(!p.StartsWith("&H",StringComparison.OrdinalIgnoreCase)||!byte.TryParse(p[2..].TrimEnd('&'),NumberStyles.HexNumber,CultureInfo.InvariantCulture,out var opacity))return false;stops[i]=stops[i] with{Transparency=opacity};}
        }
        return true;
    }
    internal static IBrush? BrushFor(string? gradient,string? alpha)
    {
        if(!TryStops(gradient,alpha,out var angle,out var colors))return null;
        var radians=(double)angle*Math.PI/180;var x=Math.Cos(radians)/2;var y=Math.Sin(radians)/2;
        var stops=new GradientStops();for(var i=0;i<colors.Count;i++){var c=colors[i];stops.Add(new(Color.FromArgb(c.Opacity,c.Red,c.Green,c.Blue),(double)i/(colors.Count-1)));}
        return new LinearGradientBrush{StartPoint=new(.5-x,.5-y,RelativeUnit.Relative),EndPoint=new(.5+x,.5+y,RelativeUnit.Relative),GradientStops=stops};
    }
}
