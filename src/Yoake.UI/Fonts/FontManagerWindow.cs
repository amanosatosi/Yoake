using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Automation;
using Avalonia.VisualTree;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Yoake.Core.Commands;
using Yoake.Core.Fonts;
using Yoake.Core.Subtitles;
using Yoake.UI.Commands;

namespace Yoake.UI.Fonts;

public sealed class FontManagerWindow : Window
{
    private readonly FontCatalogService _catalog;
    private readonly AssDocument? _document;
    private readonly bool _selectFont;
    private readonly CommandRegistry _commands = new();
    private readonly OrthographyPicker _scripts = new("FontScripts", "Writing system", "All writing systems");
    private readonly OrthographyPicker _languages = new("FontLanguages", "Language", "All languages");
    private readonly ComboBox _sort = FilterBox("FontSort", "Sort fonts");
    private readonly ComboBox _faces = FilterBox("FontFaces", "Preview face");
    private readonly ComboBox _addTo = FilterBox("AddFontsTo", "Destination collection");
    private readonly ListBox _groups = new() { Name = "FontGroups" };
    private readonly ListBox _list = new() { Name = "FontFamilies", SelectionMode = SelectionMode.Multiple };
    private readonly TextBox _search = new() { Name = "FontSearch", PlaceholderText = "Search name, style or weight…" };
    private readonly TextBox _sample = new() { Name = "FontSample", PlaceholderText = "Custom preview text", MaxLength = 2048 };
    private readonly NumericUpDown _size = new() { Name = "FontSampleSize", Value = 32, Minimum = 10, Maximum = 120, Increment = 2, Width = 110 };
    private readonly FontFacePreview _preview = new() { Name = "FontPreview", Margin = new(8), ClipToBounds = true };
    private readonly TextBlock _status = new() { Name = "FontCatalogStatus", TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _previewStatus = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _information = new() { TextWrapping = TextWrapping.Wrap };
    private readonly CancellationTokenSource _lifetime = new();
    private readonly DispatcherTimer _searchDelay = new() { Interval = TimeSpan.FromMilliseconds(120) };
    private CancellationTokenSource? _scan;
    private CancellationTokenSource? _faceLoad;
    private FontOrganization _organization = FontOrganization.Empty;
    private FontCatalogSnapshot _snapshot = new([], new());
    private readonly FontFilter? _initial;
    private readonly string _filterContext;
    private bool _updating;
    private bool _scanning;
    private bool _faceAvailable;
    private (CatalogFamily Family, CatalogFace Face)? _previewed;
    private string _scanStatus = "";

    public FontManagerWindow(FontCatalogService catalog, AssDocument? document = null,
        FontFilter? initial = null, bool selectFont = false, string? filterContext = null)
    {
        _catalog = catalog;
        _document = document;
        _selectFont = selectFont;
        _initial = initial;
        _filterContext = filterContext ?? "FontManager";
        Name = "FontManagerDialog";
        Title = selectFont ? "Choose a font" : "Font Manager";
        Width = 1090;
        Height = 690;
        MinWidth = 800;
        MinHeight = 485;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        this.Bind(BackgroundProperty, this.GetResourceObservable("AppBackgroundBrush"));

        _sort.ItemsSource = new[] { "Name A–Z", "Name Z–A", "Recently used", "Most used", "Recently added", "Custom order" };
        _sort.SelectedIndex = 0;
        _list.ItemTemplate = new FuncDataTemplate<CatalogFamily>((item, _) =>
            new TextBlock { Text = item?.Name, TextTrimming = TextTrimming.CharacterEllipsis });
        _preview.MessageChanged += (_, _) => Dispatcher.UIThread.Post(() =>
        {
            if (_faceAvailable) _previewStatus.Text = _preview.Message;
        });
        _commands.CommandFailed += (_, error) => Dispatcher.UIThread.Post(() => _status.Text = error.Exception.Message);

        var root = new Grid { Margin = new(10), ColumnDefinitions = new("208,8,*,8,1.12*"), RowDefinitions = new("*,Auto"), RowSpacing = 8 };
        root.ColumnDefinitions[0].MinWidth = 167;
        root.ColumnDefinitions[2].MinWidth = 240;
        root.ColumnDefinitions[4].MinWidth = 280;
        var left = new Grid { RowDefinitions = new("Auto,Auto,Auto,Auto,Auto,*,Auto"), RowSpacing = 4 };
        Add(left, new TextBlock { Text = "Writing system" }, 0);
        Add(left, _scripts, 1);
        Add(left, new TextBlock { Text = "Language" }, 2);
        Add(left, _languages, 3);
        Add(left, new TextBlock { Text = "Collections" }, 4);
        Add(left, _groups, 5);
        var groupActions = new WrapPanel();
        groupActions.Children.Add(Action("new", "New…", async _ =>
        {
            if (await PromptName("New collection", "") is { } name)
            {
                var id = Guid.NewGuid();
                await ChangeOrganizationAsync(state => state.SaveGroup(id, name), id.ToString());
            }
        }));
        groupActions.Children.Add(Action("rename", "Rename…", async _ =>
        {
            if (CurrentGroup is { } group && await PromptName("Rename collection", group.Name) is { } name)
                await ChangeOrganizationAsync(state => state.SaveGroup(group.Id, name));
        }, () => CurrentGroup is not null));
        groupActions.Children.Add(Action("delete", "Delete…", async _ =>
        {
            if (CurrentGroup is { } group && await ConfirmDelete(group.Name))
                await ChangeOrganizationAsync(state => state.RemoveGroup(group.Id), "");
        }, () => CurrentGroup is not null));
        groupActions.Children.Add(Action("group_up", "↑", _ => MoveGroup(-1), () => CurrentGroup is not null, "Move collection up"));
        groupActions.Children.Add(Action("group_down", "↓", _ => MoveGroup(1), () => CurrentGroup is not null, "Move collection down"));
        Add(left, groupActions, 6);
        Add(root, left, column: 0);
        Add(root, Splitter(), column: 1);

        var center = new Grid { RowDefinitions = new("Auto,Auto,*,Auto,Auto"), RowSpacing = 5 };
        Add(center, _search, 0);
        Add(center, _sort, 1);
        Add(center, _list, 2);
        var destinations = new Grid { ColumnDefinitions = new("*,Auto"), ColumnSpacing = 4 };
        destinations.Children.Add(_addTo);
        Add(destinations, Action("add_to_collection", "Add", async _ =>
        {
            if (_addTo.SelectedItem is FontGroup group) await ChangeMembershipAsync(group.Id, true);
        }, () => _addTo.SelectedItem is FontGroup && _list.SelectedItems?.Count > 0), column: 1);
        Add(center, destinations, 3);
        var fontActions = new WrapPanel();
        fontActions.Children.Add(Action("favorite", "Favorite", _ => ChangeMembershipAsync(null, true), () => _list.SelectedItems?.Count > 0));
        fontActions.Children.Add(Action("unfavorite", "Unfavorite", _ => ChangeMembershipAsync(null, false), () => _list.SelectedItems?.Count > 0));
        fontActions.Children.Add(Action("remove_from_collection", "Remove from collection", async _ =>
        {
            if (CurrentGroup is { } group) await ChangeMembershipAsync(group.Id, false);
        }, () => CurrentGroup is not null && _list.SelectedItems?.Count > 0));
        fontActions.Children.Add(Action("font_up", "↑", _ => MoveFonts(-1), CanMoveFonts, "Move selected fonts up in custom order"));
        fontActions.Children.Add(Action("font_down", "↓", _ => MoveFonts(1), CanMoveFonts, "Move selected fonts down in custom order"));
        Add(center, fontActions, 4);
        Add(root, center, column: 2);
        Add(root, Splitter(), column: 3);

        var right = new Grid { RowDefinitions = new("Auto,Auto,*,Auto,1.1*"), RowSpacing = 5 };
        Add(right, _faces, 0);
        var sampleControls = new Grid { ColumnDefinitions = new("*,Auto"), ColumnSpacing = 4 };
        sampleControls.Children.Add(_sample);
        Add(sampleControls, _size, column: 1);
        AutomationProperties.SetName(_size, "Preview size");
        Add(right, sampleControls, 1);
        var previewScroll = new ScrollViewer { Content = _preview, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        var previewBorder = new Border { Child = previewScroll, BorderThickness = new(1) };
        previewBorder.Bind(Border.BackgroundProperty, this.GetResourceObservable("PanelBrush"));
        previewBorder.Bind(Border.BorderBrushProperty, this.GetResourceObservable("DividerBrush"));
        Add(right, previewBorder, 2);
        Add(right, _previewStatus, 3);
        Add(right, new ScrollViewer { Content = _information, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled }, 4);
        Add(root, right, column: 4);

        var footer = new DockPanel { LastChildFill = true };
        var footerButtons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5 };
        DockPanel.SetDock(footerButtons, Dock.Right);
        footer.Children.Add(footerButtons);
        footerButtons.Children.Add(Action("refresh", "Refresh", _ => LoadAsync(true), () => !_scanning));
        footerButtons.Children.Add(Action("cancel_scan", "Stop scan", _ =>
        {
            _scan?.Cancel();
            return Task.CompletedTask;
        }, () => _scanning));
        if (selectFont)
        {
            footerButtons.Children.Add(Action("select", "Use font", _ =>
            {
                if (_list.SelectedItem is CatalogFamily family) Close(family.Name);
                return Task.CompletedTask;
            }, () => _list.SelectedItem is CatalogFamily));
            _list.DoubleTapped += (_, e) =>
            {
                if (e.Source is Control source && source.FindAncestorOfType<ListBoxItem>(includeSelf: true) is not null)
                    _ = _commands.InvokeAsync("font_manager/select", new());
            };
        }
        var close = new Button { Content = selectFont ? "Cancel" : "Close", IsCancel = true };
        close.Click += (_, _) => Close();
        footerButtons.Children.Add(close);
        footer.Children.Add(_status);
        Add(root, footer, 1);
        Grid.SetColumnSpan(footer, 5);
        Content = root;

        _search.TextChanged += (_, _) => { _searchDelay.Stop(); _searchDelay.Start(); };
        _searchDelay.Tick += (_, _) => { _searchDelay.Stop(); RefreshResults(); };
        _scripts.SelectionChanged += (_, _) => _ = SaveOrthographySelectionAsync();
        _languages.SelectionChanged += (_, _) => _ = SaveOrthographySelectionAsync();
        _scripts.FavoriteChanged += (tag, favorite) => _ = SaveOrthographyFavoriteAsync(false, tag, favorite);
        _languages.FavoriteChanged += (tag, favorite) => _ = SaveOrthographyFavoriteAsync(true, tag, favorite);
        _groups.SelectionChanged += (_, _) => RefreshResults();
        _sort.SelectionChanged += (_, _) => RefreshResults();
        _groups.SelectionChanged += (_, _) =>
        {
            if (!_updating && CurrentGroup is { } group) _addTo.SelectedItem = group;
        };
        _addTo.SelectionChanged += (_, _) => _commands.NotifyStateChanged();
        _list.SelectionChanged += (_, _) => UpdateFaces();
        _faces.SelectionChanged += (_, _) => { if (!_updating) _ = LoadSelectedFaceAsync(); };
        _sample.TextChanged += (_, _) => UpdateSample();
        _size.ValueChanged += (_, _) => UpdateSample();
        ActualThemeVariantChanged += (_, _) => _preview.ResetLayout();
        Opened += async (_, _) =>
        {
            _search.Focus();
            try
            {
                _organization = await _catalog.GetOrganizationAsync();
                if (_lifetime.IsCancellationRequested) return;
                _updating = true;
                var initialFilter = _initial ?? _organization.PickerFilters.GetValueOrDefault(_filterContext) ?? new();
                FontFilterOptions.SetOrthographies(_scripts, _languages, initialFilter, _organization, RefreshOrthographyFavoritesAsync);
                SetGroups(initialFilter.Favorites ? "favorites" : initialFilter.Group?.ToString());
                _updating = false;
                await LoadAsync(false);
            }
            catch (Exception error) when (FontCatalogService.IsFontFailure(error)) { _commands.ReportFailure("font_manager/open", error); }
        };
        Closed += (_, _) =>
        {
            _lifetime.Cancel();
            _lifetime.Dispose();
            _searchDelay.Stop();
            _preview.Dispose();
        };
    }

    private string? GroupKey => (_groups.SelectedItem as FontFilterOption)?.Id;
    private FontGroup? CurrentGroup => Guid.TryParse(GroupKey, out var id) ? _organization.Groups.FirstOrDefault(g => g.Id == id) : null;
    private FontFilter Filter => new(_scripts.SelectedId, _languages.SelectedId,
        CurrentGroup?.Id, GroupKey == "favorites", _search.Text);

    private async Task SaveOrthographySelectionAsync()
    {
        RefreshResults();
        var script = _scripts.SelectedId;
        var language = _languages.SelectedId;
        try
        {
            await _catalog.ChangeOrganizationAsync(state => state.SetPickerFilter(_filterContext,
                (state.PickerFilters.GetValueOrDefault(_filterContext) ?? new()) with { Script = script, Language = language }));
        }
        catch (Exception error) when (FontCatalogService.IsFontFailure(error))
        { _commands.ReportFailure("font_manager/remember_filter", error); }
    }

    private async Task SaveOrthographyFavoriteAsync(bool language, string tag, bool favorite)
    {
        try { await _catalog.ChangeOrganizationAsync(state => state.SetOrthographyFavorite(language, tag, favorite)); }
        catch (Exception error) when (FontCatalogService.IsFontFailure(error))
        {
            _commands.ReportFailure("font_manager/favorite_orthography", error);
            await RefreshOrthographyFavoritesAsync();
        }
    }

    private async Task RefreshOrthographyFavoritesAsync()
    {
        try
        {
            _organization = await _catalog.GetOrganizationAsync();
            _scripts.SetFavorites(_organization.FavoriteScripts);
            _languages.SetFavorites(_organization.FavoriteLanguages);
        }
        catch (Exception error) when (FontCatalogService.IsFontFailure(error))
        { _commands.ReportFailure("font_manager/read_favorites", error); }
    }

    private Button Action(string id, string label, Func<CancellationToken, Task> callback, Func<bool>? available = null, string? tooltip = null)
    {
        var command = "font_manager/" + id;
        _commands.Register(new(new(command, label, tooltip ?? label, "Font Manager"),
            async (_, token) => await callback(token), _ => !_lifetime.IsCancellationRequested && (available?.Invoke() ?? true)));
        var button = new Button { Content = label, Command = new RegistryCommand(_commands, command, () => new()), Margin = new(0, 0, 3, 3) };
        if (tooltip is not null)
        {
            ToolTip.SetTip(button, tooltip);
            AutomationProperties.SetName(button, tooltip);
        }
        return button;
    }

    private async Task LoadAsync(bool refresh)
    {
        var scan = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _scan = scan;
        _scanning = true;
        _scanStatus = "Checking installed fonts and writing systems…";
        _commands.NotifyStateChanged();
        try
        {
            if (_snapshot.Families.Length == 0)
            {
                _snapshot = new(await _catalog.GetFamiliesAsync(_document, scan.Token), new());
                RefreshResults();
            }
            else RefreshResults();
            _snapshot = await _catalog.GetCatalogAsync(_document, refresh, scan.Token);
            _scanStatus = _snapshot.Unreadable == 0 ? "" : $"{_snapshot.Unreadable} font sources could not be read";
        }
        catch (OperationCanceledException) { _scanStatus = "Font scan stopped"; }
        catch (Exception error) when (FontCatalogService.IsFontFailure(error)) { _scanStatus = "Font scan failed: " + error.Message; }
        finally
        {
            _scan = null;
            scan.Dispose();
            _scanning = false;
            if (!_lifetime.IsCancellationRequested) RefreshResults();
        }
    }

    private async Task ChangeOrganizationAsync(Func<FontOrganization, FontOrganization> change, string? group = null)
    {
        await _catalog.ChangeOrganizationAsync(change);
        if (_lifetime.IsCancellationRequested) return;
        _organization = await _catalog.GetOrganizationAsync();
        _updating = true;
        SetGroups(group ?? GroupKey);
        _updating = false;
        RefreshResults();
    }

    private void SetGroups(string? key)
    {
        var options = FontFilterOptions.Groups(_organization);
        _groups.ItemsSource = options;
        _groups.SelectedItem = options.FirstOrDefault(option => option.Id == key) ?? options[0];
        var destination = (_addTo.SelectedItem as FontGroup)?.Id ?? CurrentGroup?.Id;
        _addTo.ItemsSource = _organization.Groups;
        _addTo.SelectedItem = _organization.Groups.FirstOrDefault(g => g.Id == destination) ?? _organization.Groups.FirstOrDefault();
    }

    private Task ChangeMembershipAsync(Guid? group, bool add)
    {
        var selected = SelectedNames();
        return ChangeOrganizationAsync(state => state.SetMembership(group, selected, add));
    }

    private Task MoveGroup(int direction) => CurrentGroup is { } group
        ? ChangeOrganizationAsync(state => state.MoveGroup(group.Id, direction)) : Task.CompletedTask;

    private bool CanMoveFonts() => _sort.SelectedIndex == (int)FontSort.Custom && _list.SelectedItems?.Count > 0;
    private Task MoveFonts(int direction)
    {
        var all = _snapshot.Families.Select(f => f.Name).ToArray();
        var selected = SelectedNames();
        var group = CurrentGroup?.Id;
        var visible = _list.Items.OfType<CatalogFamily>().Select(f => f.Name).ToArray();
        return ChangeOrganizationAsync(state => state.MoveFonts(all, selected, group, direction, visible));
    }

    private string[] SelectedNames() => _list.SelectedItems?.OfType<CatalogFamily>().Select(f => f.Name).ToArray() ?? [];

    private void RefreshResults()
    {
        if (_updating) return;
        var selected = SelectedNames().ToHashSet(FontQuery.NameComparer);
        var rows = FontQuery.Apply(_snapshot.Families, _organization, Filter, (FontSort)_sort.SelectedIndex, _snapshot.Added).ToArray();
        _updating = true;
        _list.ItemsSource = rows;
        if (_list.SelectedItems is { } items)
            foreach (var row in rows.Where(family => selected.Contains(family.Name))) items.Add(row);
        _updating = false;
        _status.Text = $"{rows.Length:N0} families" + (_scanStatus.Length == 0 ? "" : " · " + _scanStatus);
        UpdateFaces();
    }

    private void UpdateFaces()
    {
        if (_updating) return;
        var previous = _faces.SelectedItem as CatalogFace;
        var available = (_list.SelectedItem as CatalogFamily)?.Faces ?? [];
        var filter = Filter;
        _updating = true;
        _faces.ItemsSource = available;
        _faces.SelectedItem = previous is not null && available.Contains(previous)
            && FontQuery.MatchesFace(previous, filter) ? previous
            : available.FirstOrDefault(face => FontQuery.MatchesFace(face, filter)) ?? available.FirstOrDefault();
        _updating = false;
        _commands.NotifyStateChanged();
        _ = LoadSelectedFaceAsync();
    }

    private async Task LoadSelectedFaceAsync()
    {
        if (_list.SelectedItem is CatalogFamily selected && _faces.SelectedItem is CatalogFace chosen &&
            _previewed == (selected, chosen))
        {
            UpdateSample();
            return;
        }

        _faceLoad?.Cancel();
        _previewed = null;
        _faceAvailable = false;
        _preview.Clear();
        _previewStatus.Text = "";
        _information.Text = "";
        if (_list.SelectedItem is not CatalogFamily family) return;
        if (_faces.SelectedItem is not CatalogFace face)
        {
            _information.Text = family.Name + "\n\nFace information is unavailable.";
            return;
        }

        _previewed = (family, face);
        var scripts = face.Coverage.Scripts.Select(tag => FontOrthographies.ScriptNames.GetValueOrDefault(tag, tag));
        var languages = face.Coverage.Languages.Select(FontOrthographies.LanguageName).Order(FontQuery.DisplayOrder);
        var origin = face.Attachment is { } attachment ? "Script attachment · " + attachment.Name
            : face.File is { } path ? path
            : face.SourceBytes is not null ? "Private Windows font resource" : "Platform font · file location unavailable";
        _information.Text = $"{family.Name}\n{face.StyleDescription}\n{origin}\n\nWriting systems\n{string.Join(", ", scripts.DefaultIfEmpty("None verified"))}" +
            $"\n\nLanguages\n{string.Join(", ", languages.DefaultIfEmpty("None verified"))}";
        var load = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _faceLoad = load;
        _previewStatus.Text = "Loading preview…";
        try
        {
            _faceAvailable = await _preview.LoadAsync(family, face, load.Token);
            UpdateSample();
            _previewStatus.Text = _faceAvailable ? _preview.Message : "This face is unavailable for preview.";
        }
        catch (OperationCanceledException) { }
        catch (Exception error) when (FontCatalogService.IsFontFailure(error))
        {
            if (!load.IsCancellationRequested) _previewStatus.Text = "This face could not be opened.";
        }
        finally
        {
            if (_faceLoad == load) _faceLoad = null;
            load.Dispose();
        }
    }

    private void UpdateSample()
    {
        if (_faces.SelectedItem is not CatalogFace face) return;
        var (text, language) = FontFilterOptions.Sample(Filter, face);
        _preview.SetSample(string.IsNullOrEmpty(_sample.Text) ? text : _sample.Text, (double)(_size.Value ?? 32), language);
    }

    private Task<string?> PromptName(string title, string name) => Prompt(title, new TextBox { Text = name, MaxLength = 100 }, "Save");
    private async Task<bool> ConfirmDelete(string name) =>
        await Prompt("Delete collection?", new TextBlock { Text = $"Delete “{name}”?", TextWrapping = TextWrapping.Wrap }, "Delete") is not null;

    private Task<string?> Prompt(string title, Control content, string accept)
    {
        var dialog = new Window { Title = title, Width = 350, SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false };
        var panel = new StackPanel { Margin = new(12), Spacing = 8 };
        panel.Children.Add(content);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 6 };
        var ok = new Button { Content = accept, IsDefault = true };
        var cancel = new Button { Content = "Cancel", IsCancel = true };
        ok.Click += (_, _) => dialog.Close(content is TextBox input ? input.Text ?? "" : accept);
        cancel.Click += (_, _) => dialog.Close();
        buttons.Children.Add(cancel);
        buttons.Children.Add(ok);
        panel.Children.Add(buttons);
        dialog.Content = panel;
        dialog.Opened += (_, _) => { if (content is TextBox input) { input.Focus(); input.SelectAll(); } };
        return dialog.ShowDialog<string?>(this);
    }

    private static ComboBox FilterBox(string name, string accessibilityName)
    {
        var combo = new ComboBox { Name = name, HorizontalAlignment = HorizontalAlignment.Stretch, MinWidth = 0 };
        AutomationProperties.SetName(combo, accessibilityName);
        return combo;
    }

    private static GridSplitter Splitter()
    {
        var splitter = new GridSplitter { ResizeDirection = GridResizeDirection.Columns, ResizeBehavior = GridResizeBehavior.PreviousAndNext,
            HorizontalAlignment = HorizontalAlignment.Stretch, Width = 8 };
        splitter.Bind(BackgroundProperty, splitter.GetResourceObservable("DividerBrush"));
        return splitter;
    }

    private static void Add(Grid grid, Control child, int row = 0, int column = 0)
    {
        Grid.SetRow(child, row);
        Grid.SetColumn(child, column);
        grid.Children.Add(child);
    }
}
