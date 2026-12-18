using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Yoake.Core.Commands;
using Yoake.Core.Hotkeys;
using Yoake.Core.Settings;
using Yoake.Core.Subtitles;
using Yoake.UI.Commands;
using Yoake.UI.Icons;
using Yoake.UI.ViewModels;

namespace Yoake.UI;

public sealed class FindWindow : Window
{
    private readonly MainWindowViewModel _model;
    private readonly SubtitleSearchToolState _tool;
    private readonly AssEvent[] _scope;
    private readonly TextBox _query=new(){Name="FindQuery",PlaceholderText="Find"};
    private readonly TextBox _replacement=new(){Name="FindReplacement",PlaceholderText="Replace with"};
    private readonly CheckBox _case=new(){Name="FindMatchCase",Content="Match case"};
    private readonly CheckBox _regex=new(){Name="FindRegex",Content="Regular expression"};
    private readonly CheckBox _whole=new(){Name="FindWholeField",Content="Whole field"};
    private readonly CheckBox _skipTags=new(){Name="FindSkipOverrideTags",Content="Skip override tags"};
    private readonly CheckBox _visible=new(){Name="FindVisibleText",Content="Visible text only"};
    private readonly CheckBox _comments=new(){Name="FindIgnoreComments",Content="Skip comments"};
    private readonly RadioButton _selected=new(){Name="FindSelectedRows",Content="Selected rows",GroupName="SearchScope"};
    private readonly RadioButton _all=new(){Name="FindAllRows",Content="All rows",GroupName="SearchScope"};
    private readonly RadioButton[] _fields=Enum.GetValues<SubtitleSearchField>().Select(field=>new RadioButton{Name="FindField"+field,Content=field.ToString(),GroupName="SearchField",Tag=field}).ToArray();
    private Button? _cancelSearch;
    private readonly TextBlock _status=new(){Name="FindStatus",TextWrapping=Avalonia.Media.TextWrapping.Wrap};
    private bool _closed;
    public Guid DocumentId {get;}
    public FindWindow(MainWindowViewModel model,bool focusReplacement=false)
    {
        _model=model;DocumentId=model.ActiveDocumentId??throw new InvalidOperationException("No subtitle document.");_tool=model.SearchState(DocumentId);
        _scope=model.SelectedEvents.ToArray();
        Name="SubtitleFindDialog";Title="Find / Replace";Width=540;MinWidth=500;SizeToContent=SizeToContent.Height;CanResize=true;
        WindowStartupLocation=WindowStartupLocation.CenterOwner;
        var names=new NameScope();NameScope.SetNameScope(this,names);
        foreach(var control in new Control[]{_query,_replacement,_case,_regex,_whole,_skipTags,_visible,_comments,_selected,_all,_status}.Concat(_fields))names.Register(control.Name!,control);
        var preferences=_tool.Preferences;
        _query.Text=preferences.Query;_replacement.Text=preferences.Replacement;_case.IsChecked=preferences.MatchCase;_regex.IsChecked=preferences.RegularExpression;
        _whole.IsChecked=preferences.WholeField;_visible.IsChecked=!preferences.RawSource;_skipTags.IsChecked=preferences.RawSource&&preferences.SkipOverrideTags;
        _comments.IsChecked=preferences.IgnoreComments;_selected.IsChecked=preferences.SelectionOnly;_all.IsChecked=!preferences.SelectionOnly;
        foreach(var radio in _fields)radio.IsChecked=Equals(radio.Tag,preferences.Field);
        var root=new Grid{Margin=new Thickness(10),ColumnDefinitions=new("*,112"),RowDefinitions=new("Auto,Auto,Auto"),ColumnSpacing=10,RowSpacing=6};Content=root;
        var left=new StackPanel{Spacing=4};At(left,0,0);
        left.Children.Add(Labeled("Find what:",WithHistory(_query,"Find history",()=>_model.FindHistory)));
        left.Children.Add(Labeled("Replace with:",WithHistory(_replacement,"Replacement history",()=>_model.ReplaceHistory)));
        var options=new StackPanel{Spacing=0,Margin=new Thickness(0,4,0,0)};left.Children.Add(options);
        foreach(var check in new[]{_case,_regex,_whole,_comments,_skipTags,_visible})
        {check.MinHeight=22;check.Padding=new Thickness(0);options.Children.Add(check);}
        ToolTip.SetTip(_skipTags,"Search literal ASS escapes outside protected override, drawing and furigana syntax.");
        ToolTip.SetTip(_visible,"Search rendered text: line breaks and hard spaces are decoded, and override, drawing and Mangetsu syntax is preserved.");
        var buttons=new StackPanel{Spacing=4};At(buttons,0,1);
        Add(CommandIds.FindNext,"Find next","FindNext",isDefault:true);Add("search/previous","Find previous","FindPrevious");
        Add("search/replace","Replace next","FindReplace");Add("search/replace-all","Replace all","FindReplaceAll");
        Add("search/cancel","Cancel search","FindCancel");Add("search/close","Close","FindClose",isCancel:true);
        var groups=new Grid{ColumnDefinitions=new("*,Auto"),ColumnSpacing=6};At(groups,1,0,2);
        var fields=Group("In field",_fields);groups.Children.Add(fields);
        var scope=Group("Limit to",new[]{_all,_selected});Grid.SetColumn(scope,1);groups.Children.Add(scope);
        _status.IsVisible=false;At(_status,2,0,2);
        _query.TextChanged+=OptionsChanged;_replacement.TextChanged+=OptionsChanged;
        foreach(var check in new[]{_case,_regex,_whole,_comments})check.Click+=OptionsChanged;
        _skipTags.Click+=(_,args)=>{if(_skipTags.IsChecked==true)_visible.IsChecked=false;OptionsChanged(_skipTags,args);};
        _visible.Click+=(_,args)=>{if(_visible.IsChecked==true)_skipTags.IsChecked=false;OptionsChanged(_visible,args);};
        foreach(var radio in _fields.Append(_all).Append(_selected))radio.Click+=OptionsChanged;
        _tool.PropertyChanged+=ToolChanged;_model.SearchWindowCloseRequested+=CloseRequested;
        _model.Registry.StateChanged+=CommandStateChanged;
        AddHandler(InputElement.KeyDownEvent,HandleKey,RoutingStrategies.Tunnel);
        Opened+=(_,_)=>FocusSearch(focusReplacement);
        Closed+=(_,_)=>
        {
            _closed=true;_tool.PropertyChanged-=ToolChanged;_model.SearchWindowCloseRequested-=CloseRequested;_model.Registry.StateChanged-=CommandStateChanged;
            _=_model.Registry.InvokeAsync("search/cancel",new(DocumentId));
        };
        names.Complete();ToolChanged(null,new(nameof(SubtitleSearchToolState.Status)));
        void At(Control control,int row,int column,int span=1){Grid.SetRow(control,row);Grid.SetColumn(control,column);Grid.SetColumnSpan(control,span);root.Children.Add(control);}
        void Add(string id,string label,string name,bool isDefault=false,bool isCancel=false)
        {
            var adapter=new RegistryCommand(_model.Registry,id,()=>new(DocumentId),hotkeys:()=>_model.HotkeyProfile,parameterFactory:()=>ReadRequest());
            var button=new Button{Name=name,Content=label,Command=adapter,Padding=new Thickness(6,2),MinHeight=24,HorizontalAlignment=HorizontalAlignment.Stretch,HorizontalContentAlignment=HorizontalAlignment.Center,IsDefault=isDefault,IsCancel=isCancel};
            if(id=="search/cancel"){_cancelSearch=button;button.IsVisible=false;}
            ToolTip.SetTip(button,adapter.Tooltip);adapter.PropertyChanged+=(_,args)=>{if(args.PropertyName==nameof(RegistryCommand.Tooltip))ToolTip.SetTip(button,adapter.Tooltip);};
            names.Register(name,button);buttons.Children.Add(button);
        }
        static Control Labeled(string label,Control input)
        {
            var row=new Grid{ColumnDefinitions=new("86,*"),ColumnSpacing=4};
            row.Children.Add(new TextBlock{Text=label,VerticalAlignment=VerticalAlignment.Center});
            Grid.SetColumn(input,1);row.Children.Add(input);return row;
        }
        static Control Group(string label,IEnumerable<RadioButton> radios)
        {
            var stack=new StackPanel{Spacing=2};
            stack.Children.Add(new TextBlock{Text=label,FontSize=11});
            var row=new WrapPanel{Orientation=Orientation.Horizontal};
            foreach(var radio in radios){radio.MinHeight=22;radio.Padding=new Thickness(0);radio.Margin=new Thickness(0,0,8,0);row.Children.Add(radio);}
            stack.Children.Add(row);
            return new Border{BorderBrush=new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.FromArgb(100,128,128,128)),BorderThickness=new Thickness(1),CornerRadius=new CornerRadius(3),Padding=new Thickness(6,3),Child=stack};
        }
    }
    private static Control WithHistory(TextBox input, string title, Func<IReadOnlyList<string>> values)
    {
        var history = new MenuFlyout();
        var button = new Button { Content = "⌄", Flyout = history, VerticalAlignment = VerticalAlignment.Center, Padding=new Thickness(5,0), MinWidth=24, MinHeight=20, IsTabStop=false };
        Avalonia.Automation.AutomationProperties.SetName(button, title);
        history.Opening += (_, _) =>
        {
            history.Items.Clear();
            foreach (var value in values())
            {
                var item = new MenuItem
                {
                    Header = new TextBlock { Text = value, MaxWidth = 420, TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis }
                };
                item.Click += (_, _) => { input.Text = value; input.CaretIndex = value.Length; input.Focus(); };
                history.Items.Add(item);
            }
            if (history.Items.Count == 0) history.Items.Add(new MenuItem { Header = "No entries", IsEnabled = false });
        };
        input.InnerRightContent=button;input.MinHeight=26;input.Height=26;input.Padding=new Thickness(5,0);
        input.VerticalContentAlignment=VerticalAlignment.Center;
        ToolTip.SetTip(button,title);return input;
    }
    public void FocusSearch(bool replacement=false)
    {
        Activate();Dispatcher.UIThread.Post(()=>{if(_closed)return;var input=replacement?_replacement:_query;input.Focus();input.SelectAll();});
    }
    private SubtitleSearchRequest ReadRequest()=>new(new SubtitleSearchPreferences
    {
        Query=_query.Text??"",Replacement=_replacement.Text??"",MatchCase=_case.IsChecked==true,RegularExpression=_regex.IsChecked==true,
        RawSource=_visible.IsChecked!=true,SkipOverrideTags=_skipTags.IsChecked==true,IgnoreComments=_comments.IsChecked==true,WholeField=_whole.IsChecked==true,SelectionOnly=_selected.IsChecked==true,
        Field=(SubtitleSearchField)(_fields.FirstOrDefault(field=>field.IsChecked==true)?.Tag??SubtitleSearchField.Text),
    },_scope);
    private void OptionsChanged(object? sender,EventArgs args)
    {
        // A deferred TextChanged can arrive after Find already captured exactly
        // these values. Cancel only genuinely obsolete work.
        if(_tool.Preferences!=ReadRequest().Preferences)_=_model.Registry.InvokeAsync("search/cancel",new(DocumentId));
    }
    private void CloseRequested(object? sender,SearchWindowCloseEventArgs args){if(args.Document==DocumentId)Close();}
    private void ToolChanged(object? sender,PropertyChangedEventArgs args)
    {
        if(!Dispatcher.UIThread.CheckAccess()){Dispatcher.UIThread.Post(()=>ToolChanged(sender,args));return;}
        if(!_closed)UpdateStatus();
    }
    private void CommandStateChanged(object? sender,EventArgs args)
    {
        if(!Dispatcher.UIThread.CheckAccess()){Dispatcher.UIThread.Post(()=>CommandStateChanged(sender,args));return;}
        if(!_closed)UpdateStatus();
    }
    private void UpdateStatus()
    {
        _status.Text=_model.ActiveDocumentId==DocumentId?_tool.Status:"Activate this window’s subtitle document to search.";
        _status.IsVisible=!string.IsNullOrEmpty(_status.Text);
        if(_cancelSearch is not null)_cancelSearch.IsVisible=_tool.Cancellation is not null;
    }
    private async void HandleKey(object? sender,KeyEventArgs args)
    {
        if(args.Handled)return;
        var source=args.Source as Control;var ancestors=source?.GetVisualAncestors().OfType<Control>().Prepend(source).ToArray()??[];
        if(ancestors.OfType<TextBox>().Any(input=>input.GetVisualDescendants().OfType<TextPresenter>().Any(presenter=>!string.IsNullOrEmpty(presenter.PreeditText))))
        {if(args.Key==Key.Enter)args.Handled=true;return;}
        if(args.Key==Key.Enter&&ancestors.Any(input=>input is ComboBox{IsDropDownOpen:true}))return;
        var gesture=new HotkeyGesture(EditorKeyNames.FromEvent(args),EditorKeyNames.FromModifiers(args.KeyModifiers));
        var binding=_model.Hotkeys.Resolve(gesture,[HotkeyContext.Default],_model.GlobalTimingHotkeys);
        if(binding is null||binding.CommandId is not (CommandIds.EditFind or CommandIds.FindNext or CommandIds.FindReplace))return;
        if(!HotkeyInputPolicy.MayRoute(binding,gesture,ancestors.Any(input=>input is TextBox)))return;
        args.Handled=true;await _model.Registry.InvokeAsync(binding.CommandId,new(DocumentId,FocusContext:HotkeyContext.Default.ToString()),binding.CommandId==CommandIds.FindNext?ReadRequest():null);
    }
}
