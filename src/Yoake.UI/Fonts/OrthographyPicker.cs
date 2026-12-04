using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Yoake.Core.Commands;
using Yoake.UI.Commands;
using Yoake.UI.Icons;

namespace Yoake.UI.Fonts;

/// <summary>Searchable filter dropdown. Moving a favorite never commits a selection.</summary>
internal sealed class OrthographyPicker : UserControl
{
    private const string FavoriteCommand = "font_filters/toggle_favorite";
    private readonly CommandRegistry _commands = new();
    private readonly Button _open = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly TextBlock _label = new() { TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly Popup _popup = new() { IsLightDismissEnabled = true, Placement = PlacementMode.BottomEdgeAlignedLeft };
    private readonly TextBox _search = new() { PlaceholderText = "Search…", MinWidth = 0 };
    private readonly ListBox _list = new() { MaxHeight = 300, AutoScrollToSelectedItem = false };
    private readonly Border _panel;
    private readonly string _labelForAll;
    private FontFilterOption[]? _options;
    private HashSet<string> _favorites = new(StringComparer.Ordinal);
    private Func<Task>? _onOpen;
    public string? SelectedId { get; private set; }
    public event EventHandler? SelectionChanged;
    public event Action<string, bool>? FavoriteChanged;

    public OrthographyPicker(string name, string label, string all)
    {
        Name = name;
        _labelForAll = _label.Text = all;
        AutomationProperties.SetName(_open, label);
        AutomationProperties.SetName(_search, "Search " + label.ToLowerInvariant());
        AutomationProperties.SetName(_list, label);
        var icon = Icon(IconGeometries.StepDown);
        var caption = new Grid { ColumnDefinitions = new("*,Auto"), ColumnSpacing = 4 };
        caption.Children.Add(_label);
        Grid.SetColumn(icon, 1);
        caption.Children.Add(icon);
        _open.Content = caption;
        _open.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        _list.ItemTemplate = new FuncDataTemplate<FontFilterOption>((option, _) => option is null ? null : CreateRow(option));
        _commands.Register(new(new(FavoriteCommand, "Toggle favorite", "Star or unstar this filter", "Font picker"),
            (invocation, _) =>
            {
                if (invocation.Parameter is string tag)
                {
                    var add = !_favorites.Contains(tag);
                    if (add) _favorites.Add(tag); else _favorites.Remove(tag);
                    Dispatcher.UIThread.Post(() =>
                    {
                        RefreshRows();
                        if (_popup.IsOpen) _search.Focus();
                    });
                    FavoriteChanged?.Invoke(tag, add);
                }
                return ValueTask.CompletedTask;
            }));
        var layout = new Grid { RowDefinitions = new("Auto,*"), RowSpacing = 4, Margin = new(4) };
        layout.Children.Add(_search);
        Grid.SetRow(_list, 1);
        layout.Children.Add(_list);
        _panel = new Border { Child = layout, BorderThickness = new(1) };
        _panel.Bind(Border.BackgroundProperty, this.GetResourceObservable("AppBackgroundBrush"));
        _panel.Bind(Border.BorderBrushProperty, this.GetResourceObservable("DividerBrush"));
        _popup.PlacementTarget = _open;
        _popup.Child = _panel;
        Content = new Panel { Children = { _open, _popup } };

        _open.Click += (_, _) => Toggle();
        _open.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Down || _popup.IsOpen) return;
            Toggle();
            e.Handled = true;
        };
        _popup.Opened += async (_, _) =>
        {
            _search.Text = "";
            RefreshRows();
            _search.Focus();
            if (_onOpen is not null) await _onOpen();
        };
        _search.TextChanged += (_, _) => RefreshRows();
        _search.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Down && _list.ItemCount != 0)
            {
                if (_list.SelectedIndex < 0) _list.SelectedIndex = 0;
                _list.ContainerFromIndex(_list.SelectedIndex)?.Focus();
                e.Handled = true;
            }
            else if (e.Key == Key.Enter)
            {
                Choose(_list.SelectedItem as FontFilterOption ?? _list.Items.OfType<FontFilterOption>().FirstOrDefault());
                e.Handled = true;
            }
            else if (e.Key == Key.Escape) { Close(); e.Handled = true; }
        };
        _list.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key == Key.Escape) { Close(); e.Handled = true; }
            else if (e.Key == Key.Enter && Ancestor<Button>(e.Source) is null)
            {
                Choose(_list.SelectedItem as FontFilterOption);
                e.Handled = true;
            }
        }, RoutingStrategies.Tunnel);
        _list.AddHandler(PointerReleasedEvent, (_, e) =>
        {
            if (e.InitialPressMouseButton != MouseButton.Left || Ancestor<Button>(e.Source) is not null) return;
            if (Ancestor<ListBoxItem>(e.Source)?.Content is FontFilterOption option) Choose(option);
        }, RoutingStrategies.Bubble, handledEventsToo: true);
        DetachedFromVisualTree += (_, _) => _popup.IsOpen = false;
    }

    public void SetOptions(FontFilterOption[] options, string? selected, string[] favorites, Func<Task> onOpen)
    {
        _options = options;
        _onOpen = onOpen;
        SelectedId = _options.Any(option => option.Id == selected) ? selected : null;
        _label.Text = _options.FirstOrDefault(option => option.Id == SelectedId)?.Label ?? _labelForAll;
        SetFavorites(favorites);
    }

    public void SetFavorites(string[] favorites)
    {
        var values = favorites.ToHashSet(StringComparer.Ordinal);
        if (_favorites.SetEquals(values)) return;
        _favorites = values;
        RefreshRows();
    }

    public void CloseDropdown() => _popup.IsOpen = false;

    private void Toggle()
    {
        if (_options is null) return;
        _panel.Width = Math.Max(245, _open.Bounds.Width);
        _popup.IsOpen = !_popup.IsOpen;
    }

    private void Close()
    {
        _popup.IsOpen = false;
        _open.Focus();
    }

    private void Choose(FontFilterOption? option)
    {
        if (option is null) return;
        Close();
        if (SelectedId == option.Id) return;
        SelectedId = option.Id;
        _label.Text = option.Label;
        SelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    private void RefreshRows()
    {
        if (_options is null || !_popup.IsOpen) return;
        var search = _search.Text?.Trim();
        var rows = _options.Where(option => option.Id is null || string.IsNullOrEmpty(search) ||
            option.Label.Contains(search, StringComparison.CurrentCultureIgnoreCase) ||
            option.Id.Contains(search, StringComparison.OrdinalIgnoreCase))
            .OrderBy(option => option.Id is null ? 0 : _favorites.Contains(option.Id) ? 1 : 2)
            .Select(option => option with { IsFavorite = option.Id is { } id && _favorites.Contains(id), IsCurrent = option.Id == SelectedId })
            .ToArray();
        _list.ItemsSource = rows;
        // The check marks the active filter. Keyboard navigation starts at
        // the top so an active non-favorite cannot scroll the favorites away.
        _list.SelectedItem = string.IsNullOrEmpty(search) ? rows.FirstOrDefault()
            : rows.FirstOrDefault(option => option.Id is not null);
        if (rows.Length > 0) _list.ScrollIntoView(0);
    }

    private Control CreateRow(FontFilterOption option)
    {
        var row = new Grid { ColumnDefinitions = new("*,Auto,24"), ColumnSpacing = 4 };
        row.Children.Add(new TextBlock
        {
            Text = option.Label, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis
        });
        if (option.Id is { } id)
        {
            var favorite = option.IsFavorite;
            var star = new Button
            {
                Content = Icon(favorite ? IconGeometries.FavoriteFilled : IconGeometries.FavoriteOutline),
                Padding = new(3), MinWidth = 23, MinHeight = 23
            };
            var action = (favorite ? "Remove favorite: " : "Favorite: ") + option.Label;
            AutomationProperties.SetName(star, action);
            ToolTip.SetTip(star, action);
            star.Command = new RegistryCommand(_commands, FavoriteCommand, () => new(), parameterFactory: () => id);
            Grid.SetColumn(star, 1);
            row.Children.Add(star);
        }
        if (option.IsCurrent)
        {
            var indicator = Icon(IconGeometries.FilterSelected);
            Grid.SetColumn(indicator, 2);
            row.Children.Add(indicator);
        }
        return row;
    }

    private PathIcon Icon(Geometry data)
    {
        var icon = new PathIcon { Data = data, Width = 13, Height = 13 };
        icon.Bind(PathIcon.ForegroundProperty, this.GetResourceObservable("IconForegroundBrush"));
        return icon;
    }

    private static T? Ancestor<T>(object? source) where T : Visual =>
        (source as Visual)?.FindAncestorOfType<T>(includeSelf: true);
}

