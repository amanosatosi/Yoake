using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Yoake.UI.Icons;
using Yoake.Core.Hotkeys;

namespace Yoake.UI;

public sealed partial class OptionsWindow
{
    private sealed record SettingsPage(string Title, Geometry Icon, string[] Children);
    private sealed record SettingsMatch(string Label, PreferenceRow? Row = null, string? CommandQuery = null,
        string? CommandId = null, Control? Target = null)
    {
        public override string ToString() => Label;
    }

    private static readonly SettingsPage[] SettingsPages =
    [
        new("General", IconGeometries.ScriptProperties, ["Default Styles", "Import from Aegisub"]),
        new("Subtitle Editing", IconGeometries.SelectLines, ["Edit Box", "Subtitle Grid", "Character Counter"]),
        new("Audio", IconGeometries.AudioOpen, ["Timing", "Display", "Karaoke"]),
        new("Video", IconGeometries.VideoOpen, ["Playback & Navigation", "Visual Tools", "Resolution & Color Matrix"]),
        new("Appearance", IconGeometries.FormatFont, ["Themes", "Fonts", "Colors", "Icons & Toolbar"]),
        new("Hotkeys", IconGeometries.FormatBold, []),
        new("Backup & Recovery", IconGeometries.Save, []),
        new("Automation", IconGeometries.AutomationManager, ["Script Loading", "Script Appearance"]),
        new("Advanced", IconGeometries.VideoDetails, ["Audio", "Video", "Renderer", "Performance"])
    ];

    private readonly Dictionary<string, (TreeViewItem Node, TreeViewItem? Parent)> _pages = new(StringComparer.Ordinal);
    public string CurrentSettingsPage => (_navigation.SelectedItem as TreeViewItem)?.Tag as string ?? "General";

    public void SelectSettingsPage(string page)
    {
        if (!_pages.TryGetValue(page, out var match)) match = _pages["General"];
        if (match.Parent is { } parent) parent.IsExpanded = true;
        _navigation.SelectedItem = match.Node;
    }

    private Grid BuildSettingsNavigation()
    {
        foreach (var page in SettingsPages)
        {
            var root = NavigationItem(page.Title, page.Title, page.Icon);
            _navigation.Items.Add(root);
            _pages.Add(page.Title, (root, null));
            foreach (var child in page.Children)
            {
                var path = page.Title + "/" + child;
                var node = NavigationItem(child, path, null);
                root.Items.Add(node);
                _pages.Add(path, (node, root));
            }
        }

        var heading = new TextBlock { FontSize = 16, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap };
        var overview = new StackPanel { Spacing = 4 };
        _form.Children.Insert(0, overview);
        _form.Children.Insert(0, heading);
        var shortcuts = BuildShortcuts();
        var scroll = new ScrollViewer { Name = "OptionsContent", Content = _form, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        var results = new ListBox { Name = "OptionsSearchResults", IsVisible = false, HorizontalAlignment = HorizontalAlignment.Stretch };
        ScrollViewer.SetHorizontalScrollBarVisibility(results, ScrollBarVisibility.Disabled);
        Register(scroll); Register(results);
        var content = new Grid { Children = { scroll, shortcuts, results } };
        var body = new Grid { ColumnDefinitions = new("Auto,*"), ColumnSpacing = 7, Margin = new Thickness(8, 0) };
        ScrollViewer.SetHorizontalScrollBarVisibility(_navigation, ScrollBarVisibility.Disabled);
        body.Children.Add(_navigation); Grid.SetColumn(content, 1); body.Children.Add(content);

        void ShowPage()
        {
            var category = CurrentSettingsPage;
            heading.Text = category.Replace("/", " › ", StringComparison.Ordinal);
            foreach (var group in _groups) group.Value.Frame.IsVisible = group.Key.Category == category;
            overview.Children.Clear();
            var page = SettingsPages.FirstOrDefault(page => page.Title == category);
            if (page is not null && page.Children.Length > 0 && !_rows.Any(row => row.Category == category))
                foreach (var child in page.Children)
                {
                    var button = new Button { Content = child, HorizontalAlignment = HorizontalAlignment.Left };
                    button.Click += (_, _) => SelectSettingsPage(category + "/" + child);
                    overview.Children.Add(button);
                }
            overview.IsVisible = overview.Children.Count > 0;
            results.IsVisible = false;
            shortcuts.IsVisible = category == "Hotkeys";
            scroll.IsVisible = !shortcuts.IsVisible;
            scroll.Offset = default;
            _status.Text = "";
        }

        void Search()
        {
            var query = (_search.Text ?? "").Trim();
            if (query.Length == 0) { ShowPage(); return; }
            var words = query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            var matches = _rows.Where(row => words.All(word => row.Search.Contains(word, StringComparison.CurrentCultureIgnoreCase)))
                .Select(row => new SettingsMatch(row.Label + "  ·  " + row.Category.Replace("/", " › ", StringComparison.Ordinal), row)).ToList();
            if (_globalHotkeys is not null && words.All(word =>
                "Hotkeys global timing keypad overrides Medusa".Contains(word, StringComparison.OrdinalIgnoreCase)))
                matches.Add(new("Global timing keypad overrides  ·  Hotkeys", Target: _globalHotkeys));
            matches.AddRange(MatchingShortcuts(words).Select(choice =>
                new SettingsMatch(choice.Label + "  ·  Hotkeys", CommandQuery: query, CommandId: choice.Id)));
            results.ItemsSource = matches;
            results.IsVisible = true;
            shortcuts.IsVisible = scroll.IsVisible = false;
            _status.Text = matches.Count == 0 ? "No matching settings." : $"{matches.Count} results";
        }

        void NavigateSearchMatch()
        {
            if (results.SelectedItem is not SettingsMatch match) return;
            var page = match.Row?.Category ?? "Hotkeys";
            _search.Text = "";
            SelectSettingsPage(page);
            ShowPage();
            if (match.CommandQuery is { } query)
            {
                _filter.Text = query;
                _commands.SelectedItem = _commands.Items.OfType<CommandChoice>().FirstOrDefault(choice => choice.Id == match.CommandId);
                _commands.Focus();
            }
            else if (match.Target is { } control) Dispatcher.UIThread.Post(() =>
            { control.BringIntoView(); control.Focus(); }, DispatcherPriority.Background);
            else if (match.Row is { } row) Dispatcher.UIThread.Post(() =>
            { row.View.BringIntoView(); row.Input.Focus(); }, DispatcherPriority.Background);
        }

        _navigation.SelectionChanged += (_, _) => { if (!string.IsNullOrEmpty(_search.Text)) _search.Text = ""; ShowPage(); };
        _search.TextChanging += (_, _) => Search();
        results.AddHandler(PointerReleasedEvent, (_, args) =>
        {
            if (args.InitialPressMouseButton == MouseButton.Left && args.Source is Visual source &&
                source.GetVisualAncestors().Prepend(source).OfType<ListBoxItem>().Any())
                NavigateSearchMatch();
        }, RoutingStrategies.Bubble, handledEventsToo: true);
        results.AddHandler(KeyDownEvent, (_, args) =>
        {
            if (args.Key != Key.Enter) return;
            NavigateSearchMatch();
            args.Handled = true;
        }, RoutingStrategies.Tunnel);
        _search.KeyDown += (_, args) =>
        {
            if (!results.IsVisible || results.Items.Count == 0 || args.Key is not (Key.Enter or Key.Down)) return;
            results.SelectedIndex = 0;
            if (args.Key == Key.Enter) NavigateSearchMatch();
            else results.Focus();
            args.Handled = true;
        };
        return body;
    }

    private TreeViewItem NavigationItem(string title, string path, Geometry? icon)
    {
        var caption = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        if (icon is not null)
        {
            var artwork = new PathIcon { Data = icon, Width = 15, Height = 15, VerticalAlignment = VerticalAlignment.Center };
            artwork.Bind(PathIcon.ForegroundProperty, this.GetResourceObservable("VisualToolPrimaryBrush"));
            caption.Children.Add(artwork);
        }
        caption.Children.Add(new TextBlock { Text = title, TextWrapping = TextWrapping.Wrap, MaxWidth = 146 });
        var node = new TreeViewItem { Tag = path, Header = caption };
        ToolTip.SetTip(node,title);
        return node;
    }

    private void UpdateApplyButton()
    {
        if (_applyButton is null || _baseline is null || _pending is null) return;
        static T[]? EqualArray<T>(T[]? first, T[]? second) => (first ?? []).SequenceEqual(second ?? []) ? second : first;
        var comparable = _draft with
        {
            HotkeyOverrides = HotkeyProfile.SameOverrides(_draft.HotkeyOverrides, _baseline.HotkeyOverrides) ? _baseline.HotkeyOverrides : _draft.HotkeyOverrides,
            ThemeColors = EqualArray(_draft.ThemeColors, _baseline.ThemeColors),
            EditorPreferences = _draft.EditorPreferences?.Normalize(),
            AutomationAutoloadDirectories = EqualArray(_draft.AutomationAutoloadDirectories, _baseline.AutomationAutoloadDirectories),
            AutomationIncludeDirectories = EqualArray(_draft.AutomationIncludeDirectories, _baseline.AutomationIncludeDirectories),
            AutomationBaseDirectories = EqualArray(_draft.AutomationBaseDirectories, _baseline.AutomationBaseDirectories)
        };
        _applyButton.IsEnabled = !_applying && comparable != _baseline;
    }
}
