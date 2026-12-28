using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.Controls.Primitives;
using Avalonia.Styling;
using Yoake.Core.Commands;
using Yoake.Core.Subtitles;
using Yoake.UI.Commands;
using Yoake.UI.Controls;
using Yoake.UI.Icons;
using Yoake.UI.Fonts;

namespace Yoake.UI;

// Library, script list and directly editable style share one window. Input
// changes update a draft/preview; registry actions own persistent mutations.
public sealed class StylesWindow : Window
{
    private readonly SubtitleEditor _script;
    private readonly FontCatalogService _fontCatalog;
    private readonly Action<string>? _recordFontUse;
    private readonly AssEvent? _currentLine;
    private readonly StyleLibraryStore _library;
    private readonly string _recentColorsPath;
    private readonly CommandRegistry _commands=new();
    private readonly ListBox _scriptList=new(){Name="ScriptStyles",SelectionMode=SelectionMode.Multiple},_libraryList=new(){Name="LibraryStyles",SelectionMode=SelectionMode.Multiple};
    private readonly ComboBox _collections=new(){Name="StyleCollections",HorizontalAlignment=HorizontalAlignment.Stretch,Padding=new Thickness(4,1),MinHeight=24};

    private readonly StackPanel _fields=new(){Spacing=4},_rightFields=new(){Spacing=4};
    private bool _buildingFields;
    private Panel? _fieldTarget;
    private readonly TextBlock _status=new(){FontSize=11,TextWrapping=TextWrapping.Wrap};
    private readonly TabStrip _tabs=new(){Name="StyleTabs",ItemsSource=new[]{"Main","Furigana","Vertical","Borders","Box"},SelectedIndex=0,FontSize=12};
    private readonly Dictionary<string,string?> _defaultChanges=new(StringComparer.Ordinal);
    private bool _activeLibrary;
    private IDisposable? _libraryBorderBinding,_scriptBorderBinding;
    private int _borderLayer=1;
    private readonly TextBox _sample=new(){Name="PreviewSample",Text="Yoake\\N0123 日本語 မြန်မာ",Padding=new Thickness(4,2),MinHeight=26};
    private readonly ComboBox _previewMode=new(){SelectedIndex=0,ItemsSource=new[]{"Sample text","Current subtitle line"},Padding=new Thickness(4,1),MinHeight=24};
    private StyleCollection? _collection;
    private AssStyle? _scriptSelected,_librarySelected;
    private readonly StyleEditSession _session=new();
    private AssStyle? _selected=>_session.Style;
    private SubtitleEditor? _target=>_session.Editor;
    private StyleDraft? _draft=>_session.Draft;
    public CommandRegistry Registry=>_commands;
    private bool _refreshing,_applying,_applyOk=true,_cancelClosing;
    public StylePreviewControl Preview {get;}=new();
    public StylesWindow(SubtitleEditor editor,string? libraryPath=null,AssEvent? currentLine=null,double[]? splitWeights=null,Action<double[]>? saveLayout=null, FontCatalogService? fontCatalog=null, Action<string>? recordFontUse=null,double[]? windowSize=null,Action<double[]>? saveWindowSize=null)
    {
        _script=editor;_currentLine=currentLine;_fontCatalog=fontCatalog??FontCatalogService.Default;_recordFontUse=recordFontUse;
        var fontSections = editor.Document.CaptureFontSectionLines();
        Preview.FontSource = new(() => string.Join("\n", fontSections));
        var libraryFile=libraryPath??Path.Combine(Yoake.Core.Settings.ApplicationPaths.ForCurrentProcess().User,"style-library.json");
        _library=new(libraryFile);_recentColorsPath=Path.Combine(Path.GetDirectoryName(libraryFile)!,"recent-colors.txt");
        if(_library.Collections.Count==0)_library.Create("Personal");
        Title="Style Manager";FontWeight=FontWeight.Normal;FontSize=12;ShowInTaskbar=false;Width=1320;Height=740;MinWidth=940;MinHeight=570;WindowStartupLocation=WindowStartupLocation.CenterOwner;
        if(windowSize is {Length:2}&&windowSize.All(v=>double.IsFinite(v)&&v>0)){Width=Math.Max(MinWidth,windowSize[0]);Height=Math.Max(MinHeight,windowSize[1]);}
        this.Bind(BackgroundProperty,this.GetResourceObservable("AppBackgroundBrush"));
        ConfigureAppearance();
        // The dividers redistribute only their two adjacent panes. Explicit
        // widths avoid GridSplitter's star/minimum redistribution involving
        // the third pane and preserve the fixed toolbar track.
        CanResize=true;
        var root=new Grid{Name="StyleManagerLayout",ColumnDefinitions=new("128,10,30,128,10,570"),RowDefinitions=new("Auto,0,20,*,Auto,Auto"),Margin=new Thickness(8),ColumnSpacing=0,RowSpacing=3,ClipToBounds=true};Content=root;
        // Leave actual resize travel even at the minimum supported window.
        // Previously 144+144+570+66+16=940: every pane was hard locked.
        double[] minimum=[128,128,570];
        double[] weights=splitWeights is {Length:3}&&splitWeights.All(w=>double.IsFinite(w)&&w>0)?(double[])splitWeights.Clone():[1,1,3.4];
        double[] widths=[128,128,570];
        bool layoutChanged=false;
        const double fixedTracks=50; // two 10-DIP dividers and a separate 30-DIP toolbar
        int[] paneColumns=[0,3,5];
        void Publish(double[] values)
        {
            widths=values;
            for(var i=0;i<3;i++)root.ColumnDefinitions[paneColumns[i]].Width=new GridLength(values[i]);
        }
        void FitPanes()
        {
            // Size against the WINDOW, not the Grid's arranged width. Explicit
            // columns and an old preview bitmap can influence the Grid's
            // desired width; feeding that width back makes the panes stick.
            var client=ClientSize.Width>0?ClientSize.Width:Width;
            if(!double.IsFinite(client)||client<=fixedTracks+16)return;
            root.Width=client-16;
            var available=root.Width-fixedTracks;
            var remaining=Math.Max(available,minimum.Sum());
            var result=new double[3];var free=new List<int>{0,1,2};
            while(free.Count>0)
            {
                var sum=free.Sum(i=>weights[i]);
                var constrained=free.Where(i=>remaining*weights[i]/sum<minimum[i]).ToArray();
                if(constrained.Length==0)
                {foreach(var i in free)result[i]=remaining*weights[i]/sum;break;}
                foreach(var i in constrained){result[i]=minimum[i];remaining-=minimum[i];free.Remove(i);}
            }
            Publish(result);
        }
        PropertyChanged+=(_,e)=>{if(e.Property==ClientSizeProperty)FitPanes();};
        Opened+=(_,_)=>{if(Screens.ScreenFromWindow(this) is {} screen){Width=Math.Min(Width,Math.Max(MinWidth,screen.WorkingArea.Width/screen.Scaling));Height=Math.Min(Height,Math.Max(MinHeight,screen.WorkingArea.Height/screen.Scaling));}FitPanes();};
        FitPanes();
        void Adjust(int index,double[] baseline,double delta)
        {
            var result=(double[])baseline.Clone();
            delta=Math.Clamp(delta,minimum[index]-baseline[index],baseline[index+1]-minimum[index+1]);
            result[index]+=delta;result[index+1]-=delta;
            if(Math.Abs(widths[index]-result[index])<.01)return;
            Publish(result);
            weights=result.Select(w=>w*6.8/result.Sum()).ToArray();
            layoutChanged=true;
        }
        for(var i=0;i<2;i++)
        {
            var index=i;IPointer? pointer=null;double startX=0;double[] baseline=[];
            var splitter=new Border
            {
                Name=index==0?"StyleLibrarySplitter":"StyleEditorSplitter",
                Width=10,HorizontalAlignment=HorizontalAlignment.Stretch,
                VerticalAlignment=VerticalAlignment.Stretch,Focusable=true,
                Cursor=new Cursor(StandardCursorType.SizeWestEast),
                Background=new SolidColorBrush(Color.FromArgb(90,128,128,128))
            };
            ToolTip.SetTip(splitter,index==0?"Resize library and script lists":"Resize script list and style editor");
            splitter.PointerPressed+=(_,e)=>
            {
                if(!e.GetCurrentPoint(splitter).Properties.IsLeftButtonPressed||pointer is not null)return;
                startX=e.GetPosition(this).X;baseline=(double[])widths.Clone();
                pointer=e.Pointer;pointer.Capture(splitter);e.Handled=true;
            };
            splitter.PointerMoved+=(_,e)=>
            {
                if(!ReferenceEquals(pointer,e.Pointer))return;
                Adjust(index,baseline,e.GetPosition(this).X-startX);e.Handled=true;
            };
            splitter.PointerReleased+=(_,e)=>
            {
                if(!ReferenceEquals(pointer,e.Pointer))return;
                Adjust(index,baseline,e.GetPosition(this).X-startX);
                pointer=null;e.Pointer.Capture(null);e.Handled=true;
            };
            splitter.PointerCaptureLost+=(_,_)=>pointer=null;
            splitter.KeyDown+=(_,e)=>
            {
                if(e.Key is not (Key.Left or Key.Right))return;
                Adjust(index,(double[])widths.Clone(),e.Key==Key.Left?-12:12);e.Handled=true;
            };
            Grid.SetColumn(splitter,index==0?1:4);Grid.SetRow(splitter,index==0?2:0);Grid.SetRowSpan(splitter,index==0?3:5);root.Children.Add(splitter);
        }
        double[]? lastNormalSize=null;
        void CaptureNormalSize(){if(WindowState==WindowState.Normal&&ClientSize.Width>0&&ClientSize.Height>0)lastNormalSize=[ClientSize.Width,ClientSize.Height];}
        Opened+=(_,_)=>CaptureNormalSize();
        PropertyChanged+=(_,e)=>{if(e.Property==ClientSizeProperty)CaptureNormalSize();};
        Closing+=(_,_)=>CaptureNormalSize();
        Closed+=(_,_)=>{try{if(layoutChanged)saveLayout?.Invoke(weights);if(lastNormalSize is {} size)saveWindowSize?.Invoke(size);}catch(Exception e){_commands.ReportFailure("styles/layout",e);}};
        void Place(Control control,int column,int row){Grid.SetColumn(control,column);At(root,control,row);}
        var catalog=new Grid{Name="StyleCatalog",ColumnDefinitions=new("*,Auto"),ColumnSpacing=6};
        catalog.Children.Add(_collections);
        var catalogBar=new StackPanel{Name="StyleCatalogActions",Orientation=Orientation.Horizontal,Spacing=4};Grid.SetColumn(catalogBar,1);catalog.Children.Add(catalogBar);
        var catalogGroup=Group("Catalog of available storages",catalog);Grid.SetColumnSpan(catalogGroup,4);Place(catalogGroup,0,0);
        var libraryHeader=new TextBlock{Text="STYLE LIBRARY",FontWeight=FontWeight.Normal,FontSize=11,VerticalAlignment=VerticalAlignment.Center};
        var scriptHeader=new TextBlock{Text="CURRENT SCRIPT",FontWeight=FontWeight.Normal,FontSize=11,VerticalAlignment=VerticalAlignment.Center};
        libraryHeader.Bind(TextBlock.ForegroundProperty,this.GetResourceObservable("InactiveTabTextBrush"));
        scriptHeader.Bind(TextBlock.ForegroundProperty,this.GetResourceObservable("InactiveTabTextBrush"));
        Place(libraryHeader,0,2);Place(scriptHeader,3,2);
        foreach(var list in new[]{_libraryList,_scriptList})
        {
            list.Padding=new Thickness(3);list.BorderThickness=new Thickness(1);list.CornerRadius=new CornerRadius(3);
            list.Bind(ListBox.BackgroundProperty,this.GetResourceObservable("SubtitleEditorBackgroundBrush"));
        }
        UpdateActiveListAppearance();
        var libraryBar=new StackPanel{Orientation=Orientation.Horizontal,Spacing=2};Place(libraryBar,0,4);Place(_libraryList,0,3);
        var scriptBar=new StackPanel{Orientation=Orientation.Horizontal,Spacing=2};Place(scriptBar,3,4);Place(_scriptList,3,3);
        var copyBar=new StackPanel{Name="StyleSharedToolbar",Spacing=4,Width=30,HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center};Place(copyBar,2,3);
        var pane=new Grid{Name="StyleEditorPane",RowDefinitions=new("30,*"),RowSpacing=5,Margin=new Thickness(4,0,0,0)};Grid.SetColumn(pane,5);Grid.SetRowSpan(pane,5);root.Children.Add(pane);
        Help.ContextHelp.SetTopic(pane, "style.editor");
        _tabs.Styles.Add(new Style(selector=>selector.OfType<TabStripItem>())
        {
            Setters={new Setter(TabStripItem.FontSizeProperty,12d),new Setter(TabStripItem.FontWeightProperty,FontWeight.Normal),new Setter(TabStripItem.PaddingProperty,new Thickness(8,3)),new Setter(TabStripItem.MinWidthProperty,0d),new Setter(TabStripItem.MinHeightProperty,0d)}
        });
        var form=new Grid{Name="StyleEditorForm",ColumnDefinitions=new("*,1.25*"),RowDefinitions=new("*"),ColumnSpacing=7};
        form.ColumnDefinitions[0].MinWidth=270;form.ColumnDefinitions[0].MaxWidth=300;
        var properties=new ScrollViewer{Name="StyleProperties",Content=_fields,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
        var rightProperties=new ScrollViewer{Name="StyleRightProperties",Content=_rightFields,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,MaxHeight=300};
        var rightEditor=new Grid{RowDefinitions=new("Auto,*"),RowSpacing=4};
        rightEditor.Children.Add(rightProperties);
        form.Children.Add(properties);Grid.SetColumn(rightEditor,1);form.Children.Add(rightEditor);
        pane.Children.Add(_tabs);At(pane,form,1);
        var footer=new Grid{ColumnDefinitions=new("*,Auto")};Grid.SetRow(footer,5);Grid.SetColumnSpan(footer,6);root.Children.Add(footer);footer.Children.Add(_status);
        var editBar=new StackPanel{Orientation=Orientation.Horizontal,Spacing=3,HorizontalAlignment=HorizontalAlignment.Right};Grid.SetColumn(editBar,1);footer.Children.Add(editBar);
        var sampleRow=new Grid{ColumnDefinitions=new("115,*"),ColumnSpacing=4};sampleRow.Children.Add(_previewMode);Grid.SetColumn(_sample,1);sampleRow.Children.Add(_sample);
        var previewBody=new Grid{RowDefinitions=new("*,Auto"),RowSpacing=4,MinHeight=180};previewBody.Children.Add(Preview);At(previewBody,sampleRow,1);
        var previewGroup=Group("Preview",previewBody);At(rightEditor,previewGroup,1);
        // Both property columns scroll independently only when necessary.
        // The preview is never inside a scrollable property surface.
        form.SizeChanged+=(_,_)=>rightProperties.MaxHeight=Math.Max(80,form.Bounds.Height-215);
        _commands.CommandFailed+=(_,e)=>{_applyOk=false;_status.Text=e.Exception.Message;};
        Register("styles/undo","Undo",editBar,()=>{if(!Commit())return;_target?.Undo.Undo();SaveLibrary();Reload();});
        Register("styles/redo","Redo",editBar,()=>{if(!Commit())return;_target?.Undo.Redo();SaveLibrary();Reload();});
        editBar.Children.Add(new Border{Width=12});
        Register("styles/close","OK",editBar,()=>{if(Commit())Close();});
        Register("styles/cancel","Cancel",editBar,()=>{_cancelClosing=true;Close();});
        Register("styles/apply","Apply",editBar,()=>{var previousName=_selected?.Name;Apply();RefreshLists(previousName);});
        foreach(var button in editBar.Children.OfType<Button>()){button.MinWidth=74;button.MinHeight=28;button.HorizontalContentAlignment=HorizontalAlignment.Center;button.FontSize=12;}
        editBar.Children.OfType<Button>().Single(b=>Equals(b.Tag,"styles/close")).IsDefault=true;
        editBar.Children.OfType<Button>().Single(b=>Equals(b.Tag,"styles/cancel")).IsCancel=true;
        RegisterAsync("library/create","New",catalogBar,async()=>
        {
            if(!Commit())return;
            var name=await AskCollectionName(null);if(name is null)return;
            _collection=_library.Create(name);ResetLibrarySelection();RefreshCollections();
        });
        _commands.Register(new AppCommand(new("library/rename","Rename collection","Rename collection","Styles"),async(_,_) =>
        {
            if(_collection is not {} collection||!Commit())return;
            var name=await AskCollectionName(collection);if(name is null)return;
            _library.Rename(collection,name);RefreshCollections();
        }));
        _collections.ContextMenu=new ContextMenu{ItemsSource=new[]{new MenuItem{Header="Rename collection…",Command=new RegistryCommand(_commands,"library/rename",()=>new())}}};
        RegisterAsync("library/delete","Delete",catalogBar,async()=>
        {
            if(_collection is null||!Commit()||!await ConfirmDeleteCollection())return;
            _library.Delete(_collection);_collection=_library.Collections.FirstOrDefault();ResetLibrarySelection();RefreshCollections();
        });
        Register("styles/to-script","Library → Script",copyBar,()=>{if(!Commit())return;var styles=_script.CopyStyles(SelectedStyles(true),_collection is null?null:_library.Editor(_collection).Document);RefreshLists();SelectNames(_scriptList,styles);});
        Register("styles/to-library","Script → Library",copyBar,()=>{if(!Commit()||_collection is null)return;var styles=_library.Editor(_collection).CopyStyles(SelectedStyles(false),_script.Document);_library.Save();RefreshLists();SelectNames(_libraryList,styles);});
        copyBar.Children.Add(new Border{Height=1,Margin=new Thickness(2,3),Background=Brushes.Gray});
        foreach(var order in Enum.GetValues<StyleOrder>())
        {
            var action=order;
            Register("styles/reorder/"+action.ToString().ToLowerInvariant(),action.ToString(),copyBar,()=>
            {
                if(!Commit())return;
                var target=_activeLibrary?(_collection is null?null:_library.Editor(_collection)):_script;
                if(target is null)return;
                target.ReorderStyles(SelectedStyles(_activeLibrary),action);
                if(_activeLibrary)_library.Save();
                RefreshLists();
            });
        }
        AddOperations(scriptBar,false);AddOperations(libraryBar,true);
        ConfigureStyleContextStrip(_scriptList,false);ConfigureStyleContextStrip(_libraryList,true);
        _tabs.SelectionChanged+=(_,_)=>{if(!_buildingFields&&Commit())BuildFields();};
        _collections.SelectionChanged+=(_,_)=>
        {
            if(_refreshing)return;var next=_collections.SelectedItem as string;
            if(!Commit()){_refreshing=true;_collections.SelectedItem=_collection?.Name;_refreshing=false;return;}
            _collection=_library.Collections.FirstOrDefault(c=>c.Name==next);ResetLibrarySelection();RefreshCollections();
        };
        _scriptList.SelectionChanged+=(_,_)=>Select(false);_libraryList.SelectionChanged+=(_,_)=>Select(true);
        SelectOnFocus(_scriptList,false);SelectOnFocus(_libraryList,true);
        _sample.PropertyChanged+=(_,e)=>{if(e.Property==TextBox.TextProperty)RequestPreview();};_previewMode.SelectionChanged+=(_,_)=>RequestPreview();
        Closing+=(_,e)=>{if(!_cancelClosing&&!Commit())e.Cancel=true;};Closed+=(_,_)=>{_libraryBorderBinding?.Dispose();_scriptBorderBinding?.Dispose();Preview.Dispose();};
        AddHandler(KeyDownEvent,(_,e)=>
        {
            if(e.KeyModifiers==KeyModifiers.Control&&e.Key is Key.Z or Key.Y){Invoke(e.Key==Key.Z?"styles/undo":"styles/redo");e.Handled=true;}
        });
        _collection=_library.Collections[0];RefreshCollections();_scriptList.SelectedItem=editor.Document.Styles.FirstOrDefault(s=>s.Name==currentLine?.Style)?.Name??editor.Document.Styles.FirstOrDefault()?.Name;
        Select(false);
    }
    private static void At(Grid grid,Control child,int row){Grid.SetRow(child,row);grid.Children.Add(child);}
    private void ConfigureStyleContextStrip(ListBox list,bool library)
    {
        var menu=new ContextMenu();var strip=new MenuItem{StaysOpenOnClick=true};menu.Items.Add(strip);list.ContextMenu=menu;
        menu.Opened+=(_,_)=> 
        {
            var prefix=library?"library/preset/":"script/style/";
            ContextIconStrip.ActionItem Action(string label,Geometry geometry,string id,bool enabled,string? colorIcon=null)
                =>new(label,geometry,enabled,()=>{Select(library);Invoke(id);},colorIcon);
            var selection=SelectedStyles(library).Length>0;
            strip.Header=ContextIconStrip.Build(menu,[
                Action("Duplicate",Geometry.Parse("M3,3 L15,3 L15,6 L6,6 L6,18 L3,18 Z M8,8 L21,8 L21,21 L8,21 Z M10,10 L10,19 L19,19 L19,10 Z"),prefix+"duplicate",selection),
                Action("Move up",IconGeometries.StyleUp,"styles/reorder/up",selection,"StyleUp"),
                Action("Move down",IconGeometries.StyleDown,"styles/reorder/down",selection,"StyleDown"),
                Action("Delete",IconGeometries.Delete,prefix+"delete",selection,"Delete")
            ]);
        };
    }
    private void SelectOnFocus(ListBox list,bool library)
    {
        // Both lists retain a selection for copy commands. Returning to an
        // already selected row must still activate its inline editor.
        list.GotFocus+=(_,_)=>Dispatcher.UIThread.Post(()=>
        {
            if(list.IsKeyboardFocusWithin)Select(library);
        });
    }
    private void UpdateActiveListAppearance()
    {
        _libraryBorderBinding?.Dispose();_scriptBorderBinding?.Dispose();
        _libraryBorderBinding=_libraryList.Bind(ListBox.BorderBrushProperty,this.GetResourceObservable(_activeLibrary?"VisualToolPrimaryBrush":"DividerBrush"));
        _scriptBorderBinding=_scriptList.Bind(ListBox.BorderBrushProperty,this.GetResourceObservable(_activeLibrary?"DividerBrush":"VisualToolPrimaryBrush"));
    }

    private void ConfigureAppearance()
    {
        // Scope Fluent state resources to this dialog, not the entire editor.
        // Keep native controls, focus, keyboard and accessibility semantics.
        foreach(var dark in new[]{false,true})
        {
            var resources=new ResourceDictionary();
            IBrush B(string light,string night)=>new SolidColorBrush(Color.Parse(dark?night:light));
            var normal=B("#F6F7F9","#2C3037");var hover=B("#E7EAF0","#383E47");
            var pressed=B("#DCE1E8","#22262D");var border=B("#C8CDD6","#414650");
            var text=B("#161616","#FFFFFF");
            var accent=B("#B65B15","#F3A15D");var selected=B("#FFF0DF","#4B3528");
            var selectedHover=B("#FFE2C3","#593E2C");
            void Set(IBrush brush,params string[] keys){foreach(var key in keys)resources[key]=brush;}
            Set(normal,"ButtonBackground","ToggleButtonBackground");
            Set(hover,"ButtonBackgroundPointerOver","ToggleButtonBackgroundPointerOver","SystemControlHighlightListLowBrush");
            Set(pressed,"ButtonBackgroundPressed","ToggleButtonBackgroundPressed","SystemControlHighlightListMediumBrush");
            Set(border,"ButtonBorderBrush","ToggleButtonBorderBrush");
            Set(accent,"ButtonBorderBrushPointerOver","ToggleButtonBorderBrushPointerOver","TabItemHeaderSelectedPipeFill","ToggleButtonBorderBrushChecked","ToggleButtonBorderBrushCheckedPointerOver","ToggleButtonBorderBrushCheckedPressed");
            Set(text,"ButtonForeground","ButtonForegroundPointerOver","ToggleButtonForeground","SystemControlHighlightAltBaseHighBrush");
            Set(selected,"SystemControlHighlightListAccentLowBrush","TabItemHeaderBackgroundSelected","ToggleButtonBackgroundChecked","ToggleButtonBackgroundCheckedPressed","AccentButtonBackground");
            Set(selectedHover,"SystemControlHighlightListAccentMediumBrush","SystemControlHighlightListAccentHighBrush","TabItemHeaderBackgroundSelectedPointerOver","TabItemHeaderBackgroundSelectedPressed","ToggleButtonBackgroundCheckedPointerOver","AccentButtonBackgroundPointerOver");
            Set(accent,"AccentButtonBorderBrush","AccentButtonBorderBrushPointerOver");
            Set(text,"TabItemHeaderForegroundSelected","TabItemHeaderForegroundSelectedPointerOver","TabItemHeaderForegroundSelectedPressed");
            Set(text,"ToggleButtonForegroundChecked","ToggleButtonForegroundCheckedPointerOver","ToggleButtonForegroundCheckedPressed","AccentButtonForeground","AccentButtonForegroundPointerOver");
            Set(text,"TabItemHeaderForegroundUnselected","TabItemHeaderForegroundUnselectedPointerOver","TabItemHeaderForegroundUnselectedPressed");
            Set(Brushes.Transparent,"TabItemHeaderBackgroundUnselected");
            Set(hover,"TabItemHeaderBackgroundUnselectedPointerOver");
            Set(pressed,"TabItemHeaderBackgroundUnselectedPressed");
            Resources.ThemeDictionaries[dark?ThemeVariant.Dark:ThemeVariant.Light]=resources;
        }
        Styles.Add(new Style(x=>x.OfType<ListBoxItem>()){Setters={
            new Setter(ListBoxItem.FontWeightProperty,FontWeight.Normal),
            new Setter(ListBoxItem.FontSizeProperty,12d),new Setter(ListBoxItem.PaddingProperty,new Thickness(6,4)),
            new Setter(ListBoxItem.MinHeightProperty,26d),new Setter(ListBoxItem.CornerRadiusProperty,new CornerRadius(2))}});
        Styles.Add(new Style(x=>x.OfType<Button>()){Setters={new Setter(Button.FontWeightProperty,FontWeight.Normal),new Setter(Button.CornerRadiusProperty,new CornerRadius(3))}});
        Styles.Add(new Style(x=>x.OfType<ToggleButton>()){Setters={new Setter(ToggleButton.FontWeightProperty,FontWeight.Normal),new Setter(ToggleButton.CornerRadiusProperty,new CornerRadius(3))}});
    }

    private void Register(string id,string label,Panel bar,Action action)=>RegisterAsync(id,label,bar,()=>{action();return Task.CompletedTask;});
    private void RegisterAsync(string id,string label,Panel bar,Func<Task> action)
        => RegisterAsync(id,label,bar,_=>action());

    private void RegisterAsync(string id,string label,Panel bar,Func<CommandInvocation,Task> action)
    {
        _commands.Register(new AppCommand(new(id,label,label,"Styles"),async(invocation,_)=>await action(invocation)));
        var button=new Button{Content=label,Tag=id,HorizontalAlignment=HorizontalAlignment.Stretch,Command=new RegistryCommand(_commands,id,()=>new()),Padding=new Thickness(5,1),MinHeight=24,Margin=new Thickness(1),FontSize=11};
        var operation=id.Split('/').Last();
        var shared=id.StartsWith("styles/reorder/",StringComparison.Ordinal)||id is "styles/to-script" or "styles/to-library";
        var listAction=id.StartsWith("script/style/",StringComparison.Ordinal)||id.StartsWith("library/preset/",StringComparison.Ordinal);
        var geometry=operation switch{"up"=>IconGeometries.StyleUp,"down"=>IconGeometries.StyleDown,"top"=>IconGeometries.StyleTop,"bottom"=>IconGeometries.StyleBottom,"sort"=>IconGeometries.StyleSort,"undo"=>IconGeometries.Undo,"redo"=>IconGeometries.Redo,"new" when listAction=>IconGeometries.New,"duplicate" when listAction=>Geometry.Parse("M3,3 L15,3 L15,6 L6,6 L6,18 L3,18 Z M8,8 L21,8 L21,21 L8,21 Z M10,10 L10,19 L19,19 L19,10 Z"),"delete" when listAction=>IconGeometries.Delete,"to-script"=>Geometry.Parse("M2,10 L16,10 L11,5 L13,3 L22,12 L13,21 L11,19 L16,14 L2,14 Z"),"to-library"=>Geometry.Parse("M22,10 L8,10 L13,5 L11,3 L2,12 L11,21 L13,19 L8,14 L22,14 Z"),_=>null};
        if(geometry is not null)
        {
            var icon=new PathIcon{Width=shared||listAction?19:14,Height=shared||listAction?19:14,Data=geometry};
            icon.Bind(PathIcon.ForegroundProperty,this.GetResourceObservable("IconForegroundBrush"));
            if(shared||listAction)
            {
                var artwork=new StyleActionGlyph(operation){Width=18,Height=18};
                artwork.Bind(StyleActionGlyph.PrimaryProperty,this.GetResourceObservable("VisualToolPrimaryBrush"));
                artwork.Bind(StyleActionGlyph.DetailProperty,this.GetResourceObservable("VisualToolDetailBrush"));
                artwork.Bind(StyleActionGlyph.WarningProperty,this.GetResourceObservable("VisualToolWarningBrush"));
                button.Content=artwork;button.Padding=new Thickness(2);button.MinWidth=0;button.MinHeight=26;button.Height=26;
                if(shared){button.Width=28;button.Margin=new Thickness(0);}
                Avalonia.Automation.AutomationProperties.SetName(button,label);
            }
            else{var content=new StackPanel{Orientation=Orientation.Horizontal,Spacing=4};content.Children.Add(operation is "undo" or "redo"?new LayeredPathIcon{Width=14,Height=14,IconName=operation=="undo"?"Undo":"Redo"}:icon);content.Children.Add(new TextBlock{Text=label});button.Content=content;}
        }
        if(id=="styles/apply")button.Classes.Add("accent");
        if(id is "library/create" or "library/delete")
        {
            button.Width=58;button.MinWidth=0;button.Height=26;button.Margin=new Thickness(0);
        }
        if(listAction)
        {
            // List action widths must not grow with the list itself.
            button.Width=operation=="import"?42:24;
            button.MinWidth=0;button.Margin=new Thickness(0);
            button.Padding=new Thickness(1);button.HorizontalContentAlignment=HorizontalAlignment.Center;
        }
        ToolTip.SetTip(button,id=="styles/to-script"?"Copy the selected library preset into the current script; duplicate names get a suffix.":id=="styles/to-library"?"Copy the selected script style into this library collection; duplicate names get a suffix.":label);bar.Children.Add(button);
    }
    private void Invoke(string id)
    {
        var pending=_commands.InvokeAsync(id,new());
        if(!pending.IsCompletedSuccessfully){_ = Observe(pending);return;}
        pending.GetAwaiter().GetResult();
    }
    private async Task Observe(ValueTask<bool> pending){try{await pending;}catch(Exception exception){_commands.ReportFailure("styles/action",exception);}}
    private bool Commit(){_applyOk=true;Invoke("styles/apply");return _applyOk;}
    private void Apply()
    {
        if(_applying||_draft is null||_target is null)return;
        if(!_draft.IsChanged&&_defaultChanges.Count==0){SaveLibrary();return;}
        _applying=true;_applyOk=false;
        try
        {
            foreach(var (tag,value) in _defaultChanges)if(value is not null)StyleDefaultProperties.Validate(tag,value);
            var appliedFonts = _selected!.FieldNames.Where(IsFontField)
                .Where(field => !_draft.Get(field).Equals(_selected.Get(field), StringComparison.Ordinal))
                .Select(field => _draft.Get(field)).ToArray();
            if(_draft.IsChanged)_session.Commit();
            if(_defaultChanges.Count>0){_target.EditStyleDefaults(_selected!,_defaultChanges);_defaultChanges.Clear();}
            SaveLibrary();_applyOk=true;_status.Text="Style applied. Rename updates script references.";
            foreach(var family in appliedFonts)_recordFontUse?.Invoke(family);
        }
        finally{_applying=false;}
    }
    private void SaveLibrary(){if(_target is not null&&!ReferenceEquals(_target,_script))_library.Save();}
    private AssStyle[] SelectedStyles(bool library)
    {
        var names=(library?_libraryList:_scriptList).SelectedItems?.OfType<string>().ToHashSet()??[];
        var editor=library?_collection is null?null:_library.Editor(_collection):_script;
        return editor?.Document.Styles.Where(s=>names.Contains(s.Name)).ToArray()??[];
    }
    private void SelectNames(ListBox list,IEnumerable<AssStyle> styles)
    {
        // Replace the whole selection before activating its editor. Intermediate
        // selection notifications must not commit/rebuild fields between rows.
        _refreshing=true;
        try{list.SelectedItems?.Clear();foreach(var style in styles)list.SelectedItems?.Add(style.Name);}
        finally{_refreshing=false;}
        Select(ReferenceEquals(list,_libraryList));
    }
    private void AddOperations(Panel bar,bool library)
    {
        var prefix=library?"library/preset/":"script/style/";
        SubtitleEditor? Target()=>library?_collection is null?null:_library.Editor(_collection):_script;
        Register(prefix+"new","New",bar,()=>{if(!Commit()||Target() is not {} editor)return;var added=editor.AddStyle();if(library)_library.Save();RefreshLists();SelectNames(library?_libraryList:_scriptList,[added]);});
        Register(prefix+"duplicate","Duplicate",bar,()=>{if(!Commit()||Target() is not {} editor)return;var added=editor.CopyStyles(SelectedStyles(library));if(library)_library.Save();RefreshLists();SelectNames(library?_libraryList:_scriptList,added);});
        Register(prefix+"delete","Delete",bar,()=>
        {
            if(!Commit()||Target() is not {} editor)return;var selected=SelectedStyles(library);if(selected.Length==0)return;
            editor.DeleteStyles(selected);if(library){_library.Save();_librarySelected=null;}else _scriptSelected=null;
            _session.Select(null,null);RefreshLists();(library?_libraryList:_scriptList).SelectedIndex=0;Select(library);
        });
        RegisterAsync(prefix+"import","Import",bar,async invocation=>
        {
            if(!Commit()||Target() is not {} target)return;
            var path=invocation.Parameter as string;
            if(path is null)
            {
                var files=await StorageProvider.OpenFilePickerAsync(new(){Title="Import styles from ASS",AllowMultiple=false,FileTypeFilter=[new FilePickerFileType("ASS subtitles"){Patterns=["*.ass","*.ssa"]}]});
                if(files.Count==0||!files[0].Path.IsFile)return;
                path=files[0].Path.LocalPath;
            }
            var imported=await Task.Run(()=>AssDocument.Load(path));
            var session=target.PrepareStyleImport(imported);
            var choices=await new StyleImportWindow(session,compareResolution:!library).ShowDialog<StyleImportChoice[]?>(this);
            if(choices is null)return;
            var result=target.ApplyStyleImport(session,choices);
            if(library)_library.Save();RefreshLists();
            if(result.Count>0)SelectNames(library?_libraryList:_scriptList,result);
            _status.Text=$"Imported {result.Count} style(s).";
        });
    }
    private void RefreshCollections()
    {
        _refreshing=true;_collections.ItemsSource=_library.Collections.Select(c=>c.Name).ToArray();_collections.SelectedItem=_collection?.Name;_refreshing=false;RefreshLists();
    }
    private void RefreshLists(string? previousName=null)
    {
        _refreshing=true;
        var selectedScript=_scriptList.SelectedItems?.OfType<string>().ToArray()??[];var selectedLibrary=_libraryList.SelectedItems?.OfType<string>().ToArray()??[];
        var scriptNames=_script.Document.Styles.Select(s=>s.Name).ToArray();_scriptList.ItemsSource=scriptNames;
        RestoreSelection(_scriptList,scriptNames,selectedScript,ReferenceEquals(_target,_script)?previousName:null,_selected?.Name);
        var libraryNames=_collection is null?Array.Empty<string>():_library.Editor(_collection).Document.Styles.Select(s=>s.Name).ToArray();_libraryList.ItemsSource=libraryNames;RestoreSelection(_libraryList,libraryNames,selectedLibrary,!ReferenceEquals(_target,_script)?previousName:null,_selected?.Name);
        _refreshing=false;
    }
    private static void RestoreSelection(ListBox list,string[] names,string[] selected,string? previousName,string? currentName)
    {
        list.SelectedItems?.Clear();
        foreach(var oldName in selected)
        {
            var name=oldName==previousName?currentName:oldName;
            if(name is not null&&names.Contains(name))list.SelectedItems?.Add(name);
        }
    }
    private void Select(bool library)
    {
        if(_refreshing)return;
        var target=library?_collection is null?null:_library.Editor(_collection):_script;
        var list=library?_libraryList:_scriptList;
        var next=target?.Document.Styles.FirstOrDefault(s=>s.Name==list.SelectedItem as string);
        if(next==_selected&&target==_target){_activeLibrary=library;UpdateActiveListAppearance();return;}
        if(!Commit()){_refreshing=true;list.SelectedItem=(library?_librarySelected:_scriptSelected)?.Name;_refreshing=false;return;}
        _activeLibrary=library;UpdateActiveListAppearance();if(library)_librarySelected=next;else _scriptSelected=next;
        _session.Select(target,next);BuildFields();RefreshLists();
    }
    private void Reload(){_session.Reload();RefreshLists();BuildFields();}
    private void ResetLibrarySelection()
    {
        _librarySelected=null;
        if(!ReferenceEquals(_target,_script)){_session.Select(null,null);BuildFields();}
    }
    private Grid Group(string title,Control body)
    {
        // A legend sits over the border, not in an extra full-height row.
        var group=new Grid();
        var border=new Border{Child=body,Margin=new Thickness(0,7,0,0),Padding=new Thickness(5,10,5,5),CornerRadius=new CornerRadius(4),BorderThickness=new Thickness(1)};
        border.Bind(Border.BorderBrushProperty,this.GetResourceObservable("DividerBrush"));
        border.Bind(Border.BackgroundProperty,this.GetResourceObservable("PanelBrush"));
        group.Children.Add(border);
        var legend=new Border{Child=new TextBlock{Text=title,FontWeight=FontWeight.Normal,FontSize=12},Padding=new Thickness(3,0),Margin=new Thickness(8,0,0,0),HorizontalAlignment=HorizontalAlignment.Left,VerticalAlignment=VerticalAlignment.Top,IsHitTestVisible=false};
        legend.Bind(Border.BackgroundProperty,this.GetResourceObservable("AppBackgroundBrush"));
        group.Children.Add(legend);
        return group;
    }
    private StackPanel Section(Panel parent,string title)
    {
        var panel=new StackPanel{Spacing=2};parent.Children.Add(Group(title,panel));return panel;
    }
    private void BuildFields()
    {
        _buildingFields=true;
        try
        {
            _fields.Children.Clear();_rightFields.Children.Clear();
            if(_draft is null){Preview.Clear();return;}
            _fieldTarget=Section(_fields,"Style name");Text("Name","");
            if(_tabs.SelectedIndex>0){BuildExtensionFields();RequestPreview();return;}
            var font=Section(_fields,"Font");_fieldTarget=font;
            var fontRow=new Grid{ColumnDefinitions=new("*,72"),ColumnSpacing=4};font.Children.Add(fontRow);
            if(_draft.Has("Fontname"))
            {
                fontRow.Children.Add(BuildFontPicker("Fontname", "StyleFont"));
            }
            var sizeGroup=new StackPanel();Grid.SetColumn(sizeGroup,1);fontRow.Children.Add(sizeGroup);
            Number("Fontsize","",0.1m,10000,1,sizeGroup);
            var flags=new WrapPanel();
            foreach(var pair in new[]{("Bold","Bold"),("Italic","Italic"),("Underline","Underline"),("StrikeOut","Strikeout")})
            {
                if(!_draft.Has(pair.Item1))continue;var field=pair.Item1;
                var box=new CheckBox{Content=pair.Item2,IsChecked=_draft.Flag(field),FontSize=11,MinHeight=22,Margin=new Thickness(0,0,4,0)};
                box.Click+=(_,_)=>{Changed(field,box.IsChecked==true?"-1":"0");Invoke("styles/apply");};flags.Children.Add(box);
            }
            font.Children.Add(flags);
            var colorSection=Section(_fields,"Colors");var colors=new UniformGrid{Columns=4};colorSection.Children.Add(colors);
            foreach(var pair in new[]{("PrimaryColour","Primary"),("SecondaryColour","Secondary"),("OutlineColour","Outline"),("BackColour","Shadow")})
            {
                if(!_draft.Has(pair.Item1))continue;var field=pair.Item1;
                var input=new AssColorField{Name="Style"+field,Value=_draft.Get(field),Compact=true,RecentColorsPath=_recentColorsPath,ReportFailure=e=>_commands.ReportFailure("styles/color",e)};
                var channel=Array.IndexOf(new[]{"PrimaryColour","SecondaryColour","OutlineColour","BackColour"},field)+1;
                var tag=channel+"grd";var alphaTag=channel+"gra";var cornerTag=channel+"vc";var cornerAlpha=channel+"va";
                string? ReadPaint(string name)=>ReadDefault(name)??(channel==1&&name is "1grd" or "1vc" or "1va"?ReadDefault(name[1..]):null);
                input.PaintPreview=StyleGradientPicker.BrushFor(ReadPaint(tag),ReadPaint(alphaTag),ReadPaint(cornerTag),ReadPaint(cornerAlpha));
                input.EditPaint=async owner=>
                {
                    if(!Commit()||_selected is not {} style)return;
                    var initial=AssColor.TryParse(input.Value,out var parsed)?parsed:new AssColor(255,255,255,0);
                    StyleGradientSelection? gradient=null;
                    var picker=new AssColorDialog(initial,_recentColorsPath,async (dialog,color,vs)=>
                    {
                        var edit=new StyleGradientPicker(color,ReadPaint(vs?cornerTag:tag),ReadPaint(vs?cornerAlpha:alphaTag),vs,_recentColorsPath);
                        gradient=await edit.ShowDialog<StyleGradientSelection?>(dialog);
                        return gradient is not null;
                    });
                    var solid=await picker.ShowDialog<AssColor?>(owner);
                    if(!ReferenceEquals(style,_selected)||(solid is null&&gradient is null))return;
                    if(solid is {} color){input.Value=color.StyleValue;Changed(field,input.Value);}
                    // Replace only this channel's paint, clearing competing
                    // formats and the primary aliases, never other channels.
                    if(channel==1){SetDefault("grd",null);SetDefault("vc",null);SetDefault("va",null);}
                    SetDefault(tag,gradient is {Corners:false}?gradient.Color:null);
                    SetDefault(alphaTag,gradient is {Corners:false}?gradient.Alpha:null);
                    SetDefault(cornerTag,gradient is {Corners:true}?gradient.Color:null);
                    SetDefault(cornerAlpha,gradient is {Corners:true}?gradient.Alpha:null);
                    input.PaintPreview=StyleGradientPicker.BrushFor(ReadDefault(tag),ReadDefault(alphaTag),ReadDefault(cornerTag),ReadDefault(cornerAlpha));
                    Invoke("styles/apply");
                };
                input.ValueChanged+=(_,_)=>Changed(field,input.Value);input.ValueCommitted+=(_,_)=>Invoke("styles/apply");FinishOnBlur(input);
                var column=new StackPanel{Spacing=2,Margin=new Thickness(2,0)};
                column.Children.Add(new TextBlock{Text=pair.Item2,FontSize=10,HorizontalAlignment=HorizontalAlignment.Center});column.Children.Add(input);colors.Children.Add(column);
            }
            var placement=new Grid{ColumnDefinitions=new("*,Auto"),ColumnSpacing=5};_fields.Children.Add(placement);
            var margins=Section(placement,"Margins");var marginRow=new UniformGrid{Columns=3};margins.Children.Add(marginRow);
            foreach(var pair in new[]{("MarginL","Left"),("MarginR","Right"),("MarginV","Vert")})
            {
                var column=new StackPanel{Spacing=2};column.Children.Add(new TextBlock{Text=pair.Item2,FontSize=11,HorizontalAlignment=HorizontalAlignment.Center});
                Number(pair.Item1,"",0,int.MaxValue,1,column);marginRow.Children.Add(column);
            }
            var alignHost=new StackPanel();Grid.SetColumn(alignHost,1);placement.Children.Add(alignHost);
            var alignmentSection=Section(alignHost,"Alignment");
            if(_draft.Has("Alignment"))
            {
                var alignment=new AssAlignmentPicker{Name="StyleAlignment",Value=(int)Math.Clamp(_draft.Number("Alignment",2),1,9)};
                alignment.ValueChanged+=(_,_)=>{Changed("Alignment",alignment.Value.ToString(CultureInfo.InvariantCulture));Invoke("styles/apply");};alignmentSection.Children.Add(alignment);
            }
            margins.Children.Add(new TextBlock{Text="Text alignment",FontSize=11});
            var textAlignment=new UniformGrid{Name="StyleTextAlignment",Columns=3};margins.Children.Add(textAlignment);
            var ta=ReadDefault("ta");
            var choices=new List<ToggleButton>();
            foreach(var (label,value) in new[]{("Left","4"),("Mid","5"),("Right","6")})
            {
                var button=new ToggleButton{Content=label,IsChecked=ta==value,Padding=new Thickness(1),FontSize=11,HorizontalAlignment=HorizontalAlignment.Stretch,HorizontalContentAlignment=HorizontalAlignment.Center,MinWidth=0};
                choices.Add(button);textAlignment.Children.Add(button);ToolTip.SetTip(button,"\\"+"ta"+value+" · click again to inherit");
                button.Click+=(_,_)=>{foreach(var other in choices)if(other!=button)other.IsChecked=false;SetDefault("ta",button.IsChecked==true?value:null);Invoke("styles/apply");};
            }
            var wrapValue=_target is {} target?StyleDefaultProperties.Read(target.Document,_selected!.Name,"q"):null;
            var wrap=new ComboBox{Name="StyleWrapMode",ItemsSource=StyleDefaultProperties.WrapChoices,SelectedIndex=int.TryParse(wrapValue,out var mode)&&mode is >=0 and <=3?mode+1:0,HorizontalAlignment=HorizontalAlignment.Stretch};
            wrap.SelectionChanged+=(_,_)=>
            {
                if(_buildingFields||!Commit()||_target is not {} owner||_selected is not {} style)return;
                try{owner.EditStyleDefaults(style,new Dictionary<string,string?>{{"q",wrap.SelectedIndex<=0?null:(wrap.SelectedIndex-1).ToString(CultureInfo.InvariantCulture)}});SaveLibrary();RequestPreview();}
                catch(Exception e){_status.Text=e.Message;}
            };
            _fields.Children.Add(Row("Wrap mode",wrap,75));
            var outline=Section(_rightFields,"Outline / shadow");_fieldTarget=outline;
            Numbers(("Outline","Outline",0,1000,0.1m),("Shadow","Shadow",0,1000,0.1m));
            if(_draft.Has("BorderStyle"))
            {
                var raw=_draft.Get("BorderStyle");var values=raw is "1" or "3"?new[]{"1 · Outline","3 · Opaque box"}:new[]{"1 · Outline","3 · Opaque box",raw+" · Custom source value"};
                var input=new ComboBox{ItemsSource=values,SelectedIndex=raw=="1"?0:raw=="3"?1:2,Padding=new Thickness(4,1),MinHeight=24,HorizontalAlignment=HorizontalAlignment.Stretch};
                input.SelectionChanged+=(_,_)=>{Changed("BorderStyle",input.SelectedIndex==0?"1":input.SelectedIndex==1?"3":raw);Invoke("styles/apply");};outline.Children.Add(Row("Border",input,60));
            }
            var transform=Section(_rightFields,"Transformation");_fieldTarget=transform;
            Numbers(("ScaleX","Scale X",0.01m,100000,1),("ScaleY","Scale Y",0.01m,100000,1),("Angle","Rotation",-360000,360000,1),("Spacing","Spacing",-10000,10000,0.1m));
            if(_draft.Has("Encoding"))
            {
                var raw=_draft.Get("Encoding");
                var encodingChoices=new List<string>{"-1 - Auto-detect base direction (libass only)","0 - ANSI","1 - Default","2 - Symbol","77 - Mac","128 - Shift_JIS","129 - Hangeul","130 - Johab","134 - GB2312","136 - Chinese BIG5","161 - Greek","162 - Turkish","163 - Vietnamese","177 - Hebrew","178 - Arabic","186 - Baltic","204 - Russian","222 - Thai","238 - East European","255 - OEM"};
                var index=encodingChoices.FindIndex(c=>c.StartsWith(raw+" - ",StringComparison.Ordinal));
                if(index<0){index=encodingChoices.Count;encodingChoices.Add(raw+" - Custom source value");}
                var encoding=new ComboBox{Name="StyleEncoding",ItemsSource=encodingChoices,SelectedIndex=index,HorizontalAlignment=HorizontalAlignment.Stretch,MinWidth=0,MinHeight=24,Padding=new Thickness(4,1)};
                encoding.SelectionChanged+=(_,_)=>{if(encoding.SelectedItem is string choice)Changed("Encoding",choice.Split(" - ",2,StringSplitOptions.None)[0]);};
                transform.Children.Add(Row("Encoding",encoding,60));FinishOnBlur(encoding);
            }
            var standard=AssDocument.StyleFormat.ToHashSet(StringComparer.OrdinalIgnoreCase);
            var unknown=_selected!.FieldNames.Where(n=>!standard.Contains(n)).ToArray();
            if(unknown.Length>0)
            {
                _fieldTarget=Section(_rightFields,"Source fields");
                foreach(var field in unknown)
                {
                    if(IsFontField(field)) _fieldTarget.Children.Add(Row(field, BuildFontPicker(field, "Style" + field)));
                    else Text(field,field);
                }
            }
            RequestPreview();
        }
        finally{_buildingFields=false;}
    }
    private string? ReadDefault(string tag)=>_defaultChanges.TryGetValue(tag,out var pending)?pending:_target is {} target&&_selected is {} style?StyleDefaultProperties.Read(target.Document,style.Name,tag):null;
    private void SetDefault(string tag,string? value)
    {
        if(_buildingFields)return;
        _defaultChanges[tag]=value;
        try{if(value is not null)StyleDefaultProperties.Validate(tag,value);RequestPreview();}
        catch(Exception e){_status.Text=e.Message;}
    }
    private void BuildExtensionFields()
    {
        var page=_tabs.SelectedIndex switch{1=>"Furigana",2=>"Vertical",3=>"Multi-border",_=>"Extended boxes"};
        var fields=Section(_fields,page);
        if(page=="Multi-border")
        {
            var layers=new ComboBox{ItemsSource=Enumerable.Range(1,10).Select(n=>"Border layer "+n).ToArray(),SelectedIndex=_borderLayer-1,HorizontalAlignment=HorizontalAlignment.Stretch,Padding=new Thickness(4,1),MinHeight=24};
            fields.Children.Add(layers);
            layers.SelectionChanged+=(_,_)=>{if(_buildingFields||!Commit())return;_borderLayer=Math.Max(1,layers.SelectedIndex+1);BuildFields();};
        }
        var definitions=StyleDefaultProperties.Fields(page,_borderLayer);
        if(page=="Multi-border")definitions=definitions.Concat(StyleDefaultProperties.Fields("Gradient defaults",_borderLayer).Where(p=>p.Tag==$"{_borderLayer}bgrd"||p.Tag==$"{_borderLayer}bgra")).ToArray();
        if(page=="Extended boxes")definitions=definitions.Concat(StyleDefaultProperties.Fields("Gradient defaults").Where(p=>p.Tag=="pgrd")).ToArray();
        foreach(var field in definitions)
        {
            var value=ReadDefault(field.Tag);
            var row=new Grid{ColumnDefinitions=new("112,*,Auto"),ColumnSpacing=4};
            row.Children.Add(new TextBlock{Text=field.Label,FontSize=11,TextWrapping=TextWrapping.Wrap,VerticalAlignment=VerticalAlignment.Center});
            Control input;Action reset;
            if(field.Choices is {} choices&&(value is null||int.TryParse(value,out var index)&&index>=0&&index<choices.Length))
            {
                var choice=new ComboBox{ItemsSource=choices.Prepend("Inherit").ToArray(),SelectedIndex=value is null?0:int.Parse(value)+1,HorizontalAlignment=HorizontalAlignment.Stretch,MinHeight=24,MinWidth=0,Padding=new Thickness(4,1)};
                choice.SelectionChanged+=(_,_)=>SetDefault(field.Tag,choice.SelectedIndex<=0?null:(choice.SelectedIndex-1).ToString(CultureInfo.InvariantCulture));
                input=choice;reset=()=>choice.SelectedIndex=0;
            }
            else
            {
                var text=new TextBox{Text=value??"",PlaceholderText=string.IsNullOrEmpty(field.Hint)?"Inherit":field.Hint,MinHeight=24,MinWidth=0,Padding=new Thickness(4,1)};
                text.PropertyChanged+=(_,e)=>{if(e.Property==TextBox.TextProperty)SetDefault(field.Tag,string.IsNullOrWhiteSpace(text.Text)?null:text.Text.Trim());};
                input=text;reset=()=>text.Text="";
            }
            ToolTip.SetTip(input,"\\"+field.Tag+" · "+field.Hint);Grid.SetColumn(input,1);row.Children.Add(input);
            var clear=new Button{Content="Reset",VerticalAlignment=VerticalAlignment.Center,Padding=new Thickness(4,1),MinHeight=24,FontSize=11};
            clear.Click+=(_,_)=>{reset();SetDefault(field.Tag,null);};Grid.SetColumn(clear,2);row.Children.Add(clear);fields.Children.Add(row);
        }
    }
    private static bool IsFontField(string field) => field.Equals("Fontname", StringComparison.OrdinalIgnoreCase) ||
        field.Equals("FontFamily", StringComparison.OrdinalIgnoreCase) ||
        field.Equals("FuriganaFont", StringComparison.OrdinalIgnoreCase) ||
        field.Equals("FuriganaFontName", StringComparison.OrdinalIgnoreCase) ||
        field.Equals("FuriFont", StringComparison.OrdinalIgnoreCase) ||
        field.Equals("FuriFontName", StringComparison.OrdinalIgnoreCase);

    private FontPicker BuildFontPicker(string field, string name)
    {
        var picker = new FontPicker { Name = name, FontName = _draft!.Get(field), Catalog = _fontCatalog,
            Document = ReferenceEquals(_target, _script) ? _script.Document : null,
            ReportCatalogFailure = error => _commands.ReportFailure("font_manager/picker", error) };
        picker.ValueChanged += (_, _) => Changed(field, picker.FontName);
        FinishOnBlur(picker);
        return picker;
    }

    private static Grid Row(string label,Control input,int labelWidth=90)
    {
        var row=new Grid{ColumnDefinitions=new(string.IsNullOrEmpty(label)?"*":$"{labelWidth},*"),ColumnSpacing=4};
        if(!string.IsNullOrEmpty(label)){row.Children.Add(new TextBlock{Text=label,FontSize=12,VerticalAlignment=VerticalAlignment.Center});Grid.SetColumn(input,1);}
        row.Children.Add(input);return row;
    }
    private void Heading(string text)=>(_fieldTarget??_fields).Children.Add(new TextBlock{Text=text,FontWeight=FontWeight.Normal,FontSize=12,Margin=new Thickness(0,5,0,1)});
    private void Text(string field,string label)
    {
        if(_draft?.Has(field)!=true)return;var input=new TextBox{Name="Style"+field,Text=_draft.Get(field),Padding=new Thickness(4,1),MinHeight=24};input.PropertyChanged+=(_,e)=>{if(e.Property==TextBox.TextProperty)Changed(field,input.Text??"");};FinishOnBlur(input);(_fieldTarget??_fields).Children.Add(Row(label,input,string.IsNullOrEmpty(label)?0:90));
    }
    private void Numbers(params (string Field,string Label,decimal Minimum,decimal Maximum,decimal Increment)[] values)
    {
        var group=new UniformGrid{Columns=2};(_fieldTarget??_fields).Children.Add(group);
        foreach(var value in values)Number(value.Field,value.Label,value.Minimum,value.Maximum,value.Increment,group);
    }
    private void Number(string field,string label,decimal minimum,decimal maximum,decimal increment,Panel? parent=null)
    {
        if(_draft?.Has(field)!=true)return;var value=_draft.Number(field);var input=new NumericUpDown{Name="Style"+field,MinWidth=0,Minimum=Math.Min(minimum,value),Maximum=Math.Max(maximum,value),Value=value,Increment=increment,Padding=new Thickness(4,1),MinHeight=24,FormatString=increment<1?"0.##":"0"};
        input.ValueChanged+=(_,_)=>{if(input.Value is {} number)Changed(field,number.ToString(CultureInfo.InvariantCulture));};FinishOnBlur(input);
        input.HorizontalAlignment=HorizontalAlignment.Stretch;
        var row=Row(label,input,string.IsNullOrEmpty(label)?0:parent is null?60:58);
        var fieldInset = field is "MarginL" or "MarginR" or "MarginV" ? 0 : 1;
        row.Margin=string.IsNullOrEmpty(label)?new Thickness(fieldInset,0,fieldInset,1):new Thickness(0,0,3,2);
        (parent??_fieldTarget??_fields).Children.Add(row);
    }
    private void FinishOnBlur(Control input)
    {
        var style=_selected;
        input.LostFocus+=(_,_)=>Dispatcher.UIThread.Post(()=>
        {
            if(!_cancelClosing&&IsVisible&&ReferenceEquals(style,_selected)&&!input.IsKeyboardFocusWithin)Invoke("styles/apply");
        });
    }
    private void Changed(string field,string value)
    {
        if(_draft is null||_applying||_buildingFields)return;_draft.Set(field,value);RequestPreview();
    }
    private void RequestPreview()
    {
        if(_draft is null)return;
        try
        {
            var style=_draft.Preview();var useLine=_previewMode.SelectedIndex==1;
            // Match Aegisub's sample: center it without altering the real style.
            if(!useLine)
            {
                if(style.FieldNames.Contains("Alignment",StringComparer.OrdinalIgnoreCase))style.Set("Alignment","5");
                foreach(var margin in new[]{"MarginL","MarginR","MarginV"})
                    if(style.FieldNames.Contains(margin,StringComparer.OrdinalIgnoreCase))style.Set(margin,"0");
            }
            var resX=useLine?_script.Document.GetScriptInfo("PlayResX"):"640";var resY=useLine?_script.Document.GetScriptInfo("PlayResY"):"300";
            var doc=AssDocument.Parse($"[Script Info]\nScriptType: v4.00+\nPlayResX: {resX}\nPlayResY: {resY}\n[V4+ Styles]\n");var editor=new SubtitleEditor(doc);
            foreach(var other in _script.Document.Styles.Where(s=>s.Name!=_selected!.Name))editor.AddStyle(other);
            var copied=editor.AddStyle(style);
            if(_target is {} target)editor.CopyPreviewStyleDefaults(target.Document,_selected!.Name,copied.Name);
            if(_defaultChanges.Count>0)editor.EditStyleDefaults(copied,_defaultChanges);
            var line=editor.Insert(null,false);editor.SetField(line,"Style",copied.Name,"Preview");
            var wrap=StyleDefaultProperties.Read(doc,copied.Name,"q");
            editor.SetField(line,"Text",useLine?_currentLine?.Text??_sample.Text??"":(wrap is null?@"{\q2}":"")+(_sample.Text??""),"Preview");
            Preview.Update((width,height)=>
            {
                if(!useLine)editor.SetScriptInfo(new Dictionary<string,string>
                {
                    ["PlayResX"]=width.ToString(CultureInfo.InvariantCulture),
                    ["PlayResY"]=height.ToString(CultureInfo.InvariantCulture)
                });
                return doc.Serialize();
            });
        }
        catch(Exception exception){_status.Text="Draft: "+exception.Message;Preview.ReportPreparationError(exception);}
    }
    private async Task<string?> AskCollectionName(StyleCollection? existing)
    {
        var dialog=new Window{Title=existing is null?"New collection":"Rename collection",Width=340,SizeToContent=SizeToContent.Height,CanResize=false,ShowInTaskbar=false,WindowStartupLocation=WindowStartupLocation.CenterOwner,FontWeight=FontWeight.Normal,FontSize=12};
        var panel=new StackPanel{Margin=new Thickness(12),Spacing=8};
        var name=new TextBox{Name="CollectionName",Text=existing?.Name??"",PlaceholderText="Collection name"};
        var error=new TextBlock{FontSize=11,TextWrapping=TextWrapping.Wrap};
        error.Bind(TextBlock.ForegroundProperty,this.GetResourceObservable("VisualToolWarningBrush"));
        panel.Children.Add(new TextBlock{Text="Collection name"});panel.Children.Add(name);panel.Children.Add(error);
        var bar=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right,Spacing=5};
        var ok=new Button{Content=existing is null?"Create":"Rename",IsDefault=true};var cancel=new Button{Content="Cancel",IsCancel=true};
        ok.Click+=(_,_)=>
        {
            var value=(name.Text??"").Trim();
            if(value.Length==0||_library.Collections.Any(c=>c!=existing&&c.Name.Equals(value,StringComparison.OrdinalIgnoreCase)))
            {error.Text="Enter a unique, non-empty collection name.";return;}
            dialog.Close(value);
        };
        cancel.Click+=(_,_)=>dialog.Close(null);bar.Children.Add(ok);bar.Children.Add(cancel);panel.Children.Add(bar);dialog.Content=panel;
        dialog.Opened+=(_,_)=>{name.Focus();name.SelectAll();};
        return await dialog.ShowDialog<string?>(this);
    }

    private async Task<bool> ConfirmDeleteCollection()
    {
        var dialog=new Window{Title="Delete style collection",Width=360,SizeToContent=SizeToContent.Height,CanResize=false,WindowStartupLocation=WindowStartupLocation.CenterOwner};
        var panel=new StackPanel{Margin=new Thickness(12),Spacing=8};panel.Children.Add(new TextBlock{Text=$"Delete collection '{_collection?.Name}' and its presets?",TextWrapping=TextWrapping.Wrap});var yes=new Button{Content="Delete collection"};yes.Click+=(_,_)=>dialog.Close(true);var no=new Button{Content="Cancel",IsCancel=true};no.Click+=(_,_)=>dialog.Close(false);panel.Children.Add(yes);panel.Children.Add(no);dialog.Content=panel;return await dialog.ShowDialog<bool>(this);
    }
}
