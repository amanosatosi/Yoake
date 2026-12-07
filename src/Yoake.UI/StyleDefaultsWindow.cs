using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Yoake.Core.Subtitles;

namespace Yoake.UI;

// The six native style pages use explicit renderer parameters, with reset
// removing the corresponding source assignment instead of inventing a value.
internal sealed class StyleDefaultsWindow : Window
{
    private readonly Dictionary<string,string?> _changes=new(StringComparer.Ordinal);
    public StyleDefaultsWindow(SubtitleEditor editor,AssStyle style,string page)
    {
        Title=page;ShowInTaskbar=false;WindowStartupLocation=WindowStartupLocation.CenterOwner;
        Width=520;Height=560;MinWidth=390;MinHeight=300;
        this.Bind(BackgroundProperty,this.GetResourceObservable("AppBackgroundBrush"));
        var root=new Grid{Margin=new Thickness(12),RowDefinitions=new("Auto,*,Auto,Auto"),RowSpacing=8};
        var header=new StackPanel{Spacing=5};
        header.Children.Add(new TextBlock{Text=style.Name,FontWeight=FontWeight.SemiBold});
        header.Children.Add(new TextBlock{Text="Empty fields inherit. Existing relative values and unrelated tags are preserved.",TextWrapping=TextWrapping.Wrap});
        if(page=="Furigana")
        {
            header.Children.Add(new TextBlock{Text="Reading margins: X follows the reading axis; positive Y moves away from the base. Negative Y allows overlap. (0,0) explicitly overrides legacy offsets.",TextWrapping=TextWrapping.Wrap});
            if(StyleDefaultProperties.Read(editor.Document,style.Name,"furipos") is {} legacy)
                header.Children.Add(new TextBlock{Text="Legacy furipos "+legacy+" is preserved. An explicit furim takes precedence; reset restores the legacy fallback.",TextWrapping=TextWrapping.Wrap});
        }
        root.Children.Add(header);
        var fields=new StackPanel{Spacing=5};
        var scroll=new ScrollViewer{Content=fields};Grid.SetRow(scroll,1);root.Children.Add(scroll);
        var status=new TextBlock{TextWrapping=TextWrapping.Wrap};Grid.SetRow(status,2);root.Children.Add(status);
        var buttons=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right,Spacing=6};
        var ok=new Button{Content="OK",IsDefault=true};var cancel=new Button{Content="Cancel",IsCancel=true};
        buttons.Children.Add(ok);buttons.Children.Add(cancel);Grid.SetRow(buttons,3);root.Children.Add(buttons);
        var layer=1;
        void Build()
        {
            fields.Children.Clear();
            foreach(var field in StyleDefaultProperties.Fields(page,layer))
            {
                var value=_changes.TryGetValue(field.Tag,out var pending)?pending:StyleDefaultProperties.Read(editor.Document,style.Name,field.Tag);
                var grid=new Grid{ColumnDefinitions=new("155,*,Auto"),ColumnSpacing=6};
                grid.Children.Add(new TextBlock{Text=field.Label,VerticalAlignment=VerticalAlignment.Center,TextWrapping=TextWrapping.Wrap});
                Control input;Action reset;
                if(field.Choices is {} choices&&(value is null||int.TryParse(value,out var index)&&index>=0&&index<choices.Length))
                {
                    var choice=new ComboBox{ItemsSource=choices.Prepend("Inherit").ToArray(),SelectedIndex=value is null?0:int.Parse(value)+1,HorizontalAlignment=HorizontalAlignment.Stretch};
                    choice.SelectionChanged+=(_,_)=>_changes[field.Tag]=choice.SelectedIndex<=0?null:(choice.SelectedIndex-1).ToString(System.Globalization.CultureInfo.InvariantCulture);
                    input=choice;reset=()=>choice.SelectedIndex=0;
                }
                else
                {
                    var text=new TextBox{Text=value??"",PlaceholderText=string.IsNullOrEmpty(field.Hint)?"Inherit":field.Hint};
                    text.PropertyChanged+=(_,e)=>{if(e.Property==TextBox.TextProperty)_changes[field.Tag]=string.IsNullOrWhiteSpace(text.Text)?null:text.Text.Trim();};
                    input=text;reset=()=>text.Text="";
                }
                ToolTip.SetTip(input,"\\"+field.Tag+" · "+field.Hint);
                Grid.SetColumn(input,1);grid.Children.Add(input);
                var clear=new Button{Content="Reset"};clear.Click+=(_,_)=>{reset();_changes[field.Tag]=null;};
                Grid.SetColumn(clear,2);grid.Children.Add(clear);fields.Children.Add(grid);
            }
        }
        if(page is "Multi-border" or "Gradient defaults")
        {
            var layers=new ComboBox{ItemsSource=Enumerable.Range(1,10).Select(n=>"Border layer "+n).ToArray(),SelectedIndex=0,HorizontalAlignment=HorizontalAlignment.Stretch};
            layers.SelectionChanged+=(_,_)=>{layer=Math.Max(1,layers.SelectedIndex+1);Build();};header.Children.Add(layers);
        }
        ok.Click+=(_,_)=>
        {
            try
            {
                foreach(var (tag,value) in _changes)if(value is not null)StyleDefaultProperties.Validate(tag,value);
                Close(new Dictionary<string,string?>(_changes,StringComparer.Ordinal));
            }
            catch(Exception e){status.Text=e.Message;}
        };
        cancel.Click+=(_,_)=>Close(null);
        Content=root;Build();
    }
}
