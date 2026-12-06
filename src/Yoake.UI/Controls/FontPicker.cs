using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Media;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.VisualTree;
using Avalonia.Styling;
using Avalonia.Layout;
using Avalonia.Automation;
using Yoake.Core.Fonts;
using Yoake.UI.Fonts;
using Yoake.UI.Icons;
using Yoake.Core.Subtitles;

namespace Yoake.UI.Controls;

public sealed class FontPicker : UserControl
{
    public static readonly StyledProperty<string> FontNameProperty=AvaloniaProperty.Register<FontPicker,string>(nameof(FontName),"",defaultBindingMode:BindingMode.TwoWay);
    public FontCatalogService Catalog { get; init; } = FontCatalogService.Default;
    public AssDocument? Document { get; init; }
    public Action<Exception>? ReportCatalogFailure { get; init; }
    private readonly OrthographyPicker _scripts = new("PickerWritingSystem", "Writing system", "All writing systems");
    private readonly OrthographyPicker _languages = new("PickerLanguage", "Language", "All languages");
    private readonly ComboBox _groups = new() { HorizontalAlignment = HorizontalAlignment.Stretch, MinWidth = 0 };
    private readonly TextBlock _browserStatus = new() { FontSize = 11, TextWrapping = TextWrapping.Wrap };
    private readonly StackPanel _filters = new() { Spacing = 3, Margin = new(4), IsVisible = false };
    private FontOrganization _organization = FontOrganization.Empty;
    private FontFilter _filter = new();
    private CatalogFamily[] _families = [];
    private bool _updatingFilters;
    private bool _loaded;
    private CancellationTokenSource? _lifetime;
    private CancellationTokenSource? _browseLoad;
    private readonly AutoCompleteBox _entry=new(){MinimumPrefixLength=0,MinimumPopulateDelay=TimeSpan.FromMilliseconds(100),MaxDropDownHeight=260,FilterMode=AutoCompleteFilterMode.Contains,Padding=new Thickness(4,1),MinWidth=120,MinHeight=26};
    private readonly TextBlock _status=new(){FontSize=10,Opacity=0.8,IsVisible=false};
    private string[] _fonts=[];
    private string[] _aliases=[];
    private string[] _eligible=[];
    private bool _sync;
    private bool _browserFocusPending;
    private readonly Button _browse=new(){Name="BrowseFonts",Width=26,Padding=new Thickness(2),MinHeight=26};
    private readonly ListBox _list=new(){Name="InstalledFonts",MaxHeight=300,MinWidth=0};
    private readonly Popup _popup=new(){Name="FontBrowserPopup",Placement=PlacementMode.BottomEdgeAlignedLeft,IsLightDismissEnabled=true};
    public IReadOnlyList<string> InstalledFamilies=>_fonts;
    public bool IsBrowserOpen=>_popup.IsOpen;
    public string FontName {get=>GetValue(FontNameProperty);set=>SetValue(FontNameProperty,value);}
    public event EventHandler? ValueChanged;
    public FontPicker()
    {
        _list.Styles.Add(new Style(s=>s.OfType<ListBoxItem>()){Setters={new Setter(ListBoxItem.MinHeightProperty,new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("YoakeUiRowHeight")),new Setter(ListBoxItem.PaddingProperty,new Thickness(6,0)),new Setter(ListBoxItem.VerticalContentAlignmentProperty,Avalonia.Layout.VerticalAlignment.Center)}});
        var panel=new StackPanel();var row=new Grid{ColumnDefinitions=new("*,Auto")};row.Children.Add(_entry);Grid.SetColumn(_browse,1);row.Children.Add(_browse);panel.Children.Add(row);panel.Children.Add(_status);Content=panel;
        var arrow=new PathIcon{Width=12,Height=12,Data=IconGeometries.StepDown};arrow.Bind(PathIcon.ForegroundProperty,this.GetResourceObservable("IconForegroundBrush"));_browse.Content=arrow;
        var filterToggle = new Button { Content = "Filters", Padding = new(5, 1) };
        var manager = new Button { Content = "Preview…", Padding = new(5, 1) };
        var commands = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, Margin = new(4, 3) };
        commands.Children.Add(filterToggle);
        commands.Children.Add(manager);
        AutomationProperties.SetName(_scripts, "Writing system");
        AutomationProperties.SetName(_languages, "Language");
        AutomationProperties.SetName(_groups, "Font collection");
        _filters.Children.Add(_scripts);
        _filters.Children.Add(_languages);
        _filters.Children.Add(_groups);
        _filters.Children.Add(_browserStatus);
        var body = new StackPanel();
        body.Children.Add(commands);
        body.Children.Add(_filters);
        body.Children.Add(_list);
        _popup.PlacementTarget=row;var browser=new Border{Child=body,BorderThickness=new Thickness(1),BorderBrush=Brushes.Gray};_popup.Child=browser;panel.Children.Add(_popup);
        filterToggle.Click += async (_, _) =>
        {
            _filters.IsVisible = !_filters.IsVisible;
            if (_filters.IsVisible) await LoadBrowserAsync();
        };
        manager.Click += async (_, _) => await ShowManagerAsync();
        _scripts.SelectionChanged += (_, _) => _ = FilterChangedAsync();
        _languages.SelectionChanged += (_, _) => _ = FilterChangedAsync();
        _groups.SelectionChanged += (_, _) => _ = FilterChangedAsync();
        _scripts.FavoriteChanged += (tag, favorite) => _ = SaveOrthographyFavoriteAsync(false, tag, favorite);
        _languages.FavoriteChanged += (tag, favorite) => _ = SaveOrthographyFavoriteAsync(true, tag, favorite);
        _popup.Closed += (_, _) =>
        {
            _scripts.CloseDropdown();
            _languages.CloseDropdown();
            _browseLoad?.Cancel();
        };
        browser.Bind(Border.BackgroundProperty,this.GetResourceObservable("AppBackgroundBrush"));
        browser.Bind(Border.BorderBrushProperty,this.GetResourceObservable("DividerBrush"));
        row.SizeChanged+=(_,_)=>{if(row.Bounds.Width>0)browser.Width=Math.Max(238,row.Bounds.Width);};
        _browse.Click+=(_,_)=>{if(_popup.IsOpen)CloseBrowser();else OpenBrowser();};ToolTip.SetTip(_browse,"Browse and filter font families (Alt+Down)");
        _entry.KeyDown+=(_,e)=>{if(e.Key==Key.Down&&(e.KeyModifiers is KeyModifiers.None or KeyModifiers.Alt)){OpenBrowser();_list.Focus();e.Handled=true;}else if(e.Key==Key.Escape)_popup.IsOpen=false;};
        // Avalonia's ListBoxItem consumes Enter for selection during bubbling.
        // Accept the family first; leave directional navigation with ListBox.
        _list.AddHandler(KeyDownEvent,(_,e)=>{if(e.Key==Key.Enter){Choose();e.Handled=true;}else if(e.Key==Key.Escape){CloseBrowser();_entry.Focus();e.Handled=true;}},Avalonia.Interactivity.RoutingStrategies.Tunnel);
        _list.LayoutUpdated+=(_,_)=>
        {
            // ListBox navigation starts from a realized, focused row. Opening
            // at an off-screen family needs a layout pass after ScrollIntoView.
            FocusBrowserRow();
        };
        _list.AddHandler(PointerReleasedEvent,(_,e)=>
        {
            if(e.InitialPressMouseButton!=MouseButton.Left||e.Source is not Control source)return;
            // Scrollbar/thumb releases must keep the browser open. Only a
            // font row represents a choice, including its text/template children.
            if(source is ListBoxItem||source.GetVisualAncestors().OfType<ListBoxItem>().Any())Choose();
        },Avalonia.Interactivity.RoutingStrategies.Bubble,handledEventsToo:true);
        ToolTip.SetTip(_entry,"Search installed families or type an exact font name. Missing families are preserved. ↓ opens suggestions.");
        _entry.PropertyChanged += (_, e) =>
        {
            if (e.Property != AutoCompleteBox.TextProperty || _sync) return;
            SetCurrentValue(FontNameProperty, _entry.Text ?? "");
            if (_popup.IsOpen) PopulateBrowser(search: true);
            ValueChanged?.Invoke(this, EventArgs.Empty);
        };
        AttachedToVisualTree += async (_, _) =>
        {
            var lifetime = new CancellationTokenSource();
            _lifetime = lifetime;
            try
            {
                _organization = await Catalog.GetOrganizationAsync();
                var remembered = Name is { } key ? _organization.PickerFilters.GetValueOrDefault(key) : null;
                _filter = remembered ?? new();
                _families = await Catalog.GetFamiliesAsync(Document, lifetime.Token);
                lifetime.Token.ThrowIfCancellationRequested();
                _loaded = true;
                ApplyFilter();
                if (_popup.IsOpen) await LoadBrowserAsync();
            }
            catch (OperationCanceledException) { }
            catch (Exception error) when (FontCatalogService.IsFontFailure(error)) { ShowFailure(error); }
        };
        DetachedFromVisualTree += (_, _) =>
        {
            CloseBrowser();
            _lifetime?.Cancel();
            _lifetime?.Dispose();
            _lifetime = null;
        };
    }

    private void ApplyFilter()
    {
        _fonts = _families.Select(family => family.Name).ToArray();
        _aliases = _families.SelectMany(family => family.Aliases).Distinct(FontQuery.NameComparer).ToArray();
        if (_filter.Group is { } group && !_organization.Groups.Any(g => g.Id == group))
            _filter = _filter with { Group = null };
        var eligible = FontQuery.Apply(_families, _organization, _filter).Select(family => family.Name).ToArray();
        if (!_eligible.SequenceEqual(eligible, StringComparer.Ordinal))
        {
            _eligible = eligible;
            _entry.ItemsSource = _eligible;
            if (_popup.IsOpen) PopulateBrowser();
        }
        Refresh();
    }

    private bool NeedsCoverage => _filter.Script is not null || _filter.Language is not null;

    private async Task LoadBrowserAsync()
    {
        if (_lifetime is null || !_loaded) return;
        _browseLoad?.Cancel();
        var load = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _browseLoad = load;
        try
        {
            _organization = await Catalog.GetOrganizationAsync();
            load.Token.ThrowIfCancellationRequested();
            _updatingFilters = true;
            if (_filters.IsVisible)
            {
                FontFilterOptions.SetOrthographies(_scripts, _languages, _filter, _organization, RefreshOrthographyFavoritesAsync);
                FontFilterOptions.Set(_groups, FontFilterOptions.Groups(_organization),
                    _filter.Favorites ? "favorites" : _filter.Group?.ToString());
            }
            _updatingFilters = false;
            if (NeedsCoverage)
            {
                _browserStatus.Text = "Checking writing systems…";
                _families = (await Catalog.GetCatalogAsync(Document, false, load.Token)).Families;
            }
            else _families = await Catalog.GetFamiliesAsync(Document, load.Token);
            load.Token.ThrowIfCancellationRequested();
            _browserStatus.Text = "";
            ApplyFilter();
        }
        catch (OperationCanceledException) { }
        catch (Exception error) when (FontCatalogService.IsFontFailure(error)) { ShowFailure(error); }
        finally
        {
            if (_browseLoad == load) _browseLoad = null;
            load.Dispose();
        }
    }

    private async Task FilterChangedAsync()
    {
        if (_updatingFilters || !_filters.IsVisible) return;
        var group = FontFilterOptions.Selected(_groups);
        _filter = new(_scripts.SelectedId, _languages.SelectedId,
            Guid.TryParse(group, out var id) ? id : null, group == "favorites");
        var filter = _filter;
        ApplyFilter();
        var analysis = LoadBrowserAsync();
        try
        {
            if (Name is { } key) await Catalog.ChangeOrganizationAsync(state => state.SetPickerFilter(key, filter));
        }
        catch (Exception error) when (FontCatalogService.IsFontFailure(error)) { ShowFailure(error); }
        await analysis;
    }

    private async Task RefreshOrthographyFavoritesAsync()
    {
        try
        {
            _organization = await Catalog.GetOrganizationAsync();
            _scripts.SetFavorites(_organization.FavoriteScripts);
            _languages.SetFavorites(_organization.FavoriteLanguages);
        }
        catch (Exception error) when (FontCatalogService.IsFontFailure(error)) { ShowFailure(error); }
    }

    private async Task SaveOrthographyFavoriteAsync(bool language, string tag, bool favorite)
    {
        try { await Catalog.ChangeOrganizationAsync(state => state.SetOrthographyFavorite(language, tag, favorite)); }
        catch (Exception error) when (FontCatalogService.IsFontFailure(error))
        {
            ShowFailure(error);
            await RefreshOrthographyFavoritesAsync();
        }
    }

    private async Task ShowManagerAsync()
    {
        CloseBrowser();
        if (TopLevel.GetTopLevel(this) is not Window owner) return;
        try
        {
            var family = await new FontManagerWindow(Catalog, Document, _filter, selectFont: true, filterContext: Name)
                .ShowDialog<string?>(owner);
            if (_lifetime is null) return;
            _organization = await Catalog.GetOrganizationAsync();
            if (Name is { } key && _organization.PickerFilters.TryGetValue(key, out var filter)) _filter = filter;
            ApplyFilter();
            if (family is not null) SelectFamily(family);
        }
        catch (Exception error) when (FontCatalogService.IsFontFailure(error)) { ShowFailure(error); }
    }

    private void ShowFailure(Exception error)
    {
        _browserStatus.Text = "Font catalog unavailable.";
        ReportCatalogFailure?.Invoke(error);
        if (!_loaded)
        {
            _status.Text = _browserStatus.Text;
            _status.IsVisible = true;
        }
    }

    private void PopulateBrowser(bool search = false)
    {
        var rows = search
            ? FontQuery.Apply(_families, _organization, _filter with { Search = FontName }).Select(family => family.Name).ToArray()
            : _eligible;
        _list.ItemsSource = rows;
        _list.SelectedItem = rows.FirstOrDefault(name => name.Equals(FontName, StringComparison.OrdinalIgnoreCase));
        if (_list.SelectedItem is { } selected) _list.ScrollIntoView(selected);
        if (rows.Length == 0 && _browserStatus.Text != "Checking writing systems…")
            _browserStatus.Text = _loaded ? "No matching fonts." : "Loading font families…";
    }
    public ListBox BrowserList=>_list;
    private void FocusBrowserRow()
    {
        if(!_browserFocusPending||!_popup.IsOpen)return;
        if(_list.ContainerFromIndex(Math.Max(0,_list.SelectedIndex)) is ListBoxItem row&&row.Focus())_browserFocusPending=false;
    }
    public void OpenBrowser()
    {
        _entry.IsDropDownOpen = false;
        if (_popup.PlacementTarget is Control target && _popup.Child is Control child && target.Bounds.Width > 0)
            child.Width = Math.Max(238, target.Bounds.Width);
        if (_filter != new FontFilter()) _filters.IsVisible = true;
        PopulateBrowser();
        _browserFocusPending = true;
        _popup.IsOpen = true;
        _ = LoadBrowserAsync();
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            if (!_popup.IsOpen) return;
            _list.Focus();
            if (_list.SelectedItem is { } selected) _list.ScrollIntoView(selected);
            FocusBrowserRow();
        });
    }
    public void CloseBrowser(){_browserFocusPending=false;_popup.IsOpen=false;}
    private void Choose()
    {
        if (_list.SelectedItem is not string family) return;
        CloseBrowser();
        SelectFamily(family);
    }
    private void SelectFamily(string family)
    {
        SetCurrentValue(FontNameProperty, family);
        _entry.IsDropDownOpen = false;
        ValueChanged?.Invoke(this, EventArgs.Empty);
        _entry.Focus();
    }
    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if(change.Property==FontNameProperty){_sync=true;_entry.Text=FontName;_sync=false;Refresh();}
    }
    private void Refresh()
    {
        _status.Text=_fonts.Length==0||string.IsNullOrWhiteSpace(FontName)?"":(FontAvailability.IsInstalled(FontName,_fonts)||FontAvailability.IsInstalled(FontName,_aliases))?"":"Unavailable family; exact name retained";
        _status.IsVisible=!string.IsNullOrEmpty(_status.Text);
    }
}
