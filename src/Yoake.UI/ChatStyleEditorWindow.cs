using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Yoake.Core.Commands;
using Yoake.Core.Subtitles;
using Yoake.UI.Commands;
using Yoake.UI.Controls;
using Yoake.UI.Services;

namespace Yoake.UI;

internal sealed class ChatStyleEditorWindow : Window
{
    private static readonly string[] Surfaces = ["Chat background", "Header text", "Header background", "Left message", "Left contact",
        "Left bubble", "Left border", "Left outline", "Right message", "Right contact", "Right bubble", "Right border", "Right outline", "Read receipt"];
    private readonly ChatStyleEditorRequest _request;
    private readonly CommandRegistry _commands = new();
    private readonly ComboBox _surface = new() { Name = "ChatSurface", ItemsSource = Surfaces, SelectedIndex = 0, HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly ComboBox _preset = new() { Name = "ChatPreset", MinWidth = 135, PlaceholderText = "Choose a preset" };
    private readonly TextBox _presetName = new() { Name = "ChatPresetName", MinWidth = 144, PlaceholderText = "Preset name" };
    private readonly NumericUpDown _width = new() { Name = "ChatWidth", Minimum = 0, Maximum = 10000, Increment = 0.25m, FormatString = "0.###", MinWidth = 116 };
    private readonly NumericUpDown _alpha = new() { Name = "ChatAlpha", Minimum = 0, Maximum = 255, FormatString = "0", MinWidth = 116 };
    private readonly ComboBox _receipt = new() { Name = "ChatReceipt", ItemsSource = new[] { "Hidden", "Sent (one check)", "Read (two checks)" }, MinWidth = 142 };
    private readonly NumericUpDown _delay = new() { Name = "ChatReadDelay", Minimum = 0, Maximum = int.MaxValue, Increment = 25, FormatString = "0", MinWidth = 116 };
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap };
    private readonly ChatPhonePreview _preview;
    private readonly Button _color;
    private readonly Control _alphaRow, _widthRow, _receiptRow, _delayRow;
    private readonly ChatAppearancePresets? _presets;
    private AssTextEdit _source;
    private ChatAppearance _baseline, _draft;
    private bool _refreshing;

    public ChatStyleEditorWindow(ChatStyleEditorRequest request)
    {
        _request = request;
        _source = request.Source;
        _baseline = _draft = AssChatStyle.Read(_source.Text, request.Defaults);
        try { _presets = new(request.PresetPath); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        { _status.Text = error.Message; }

        Name = "MangetsuChatStyle";
        Title = "Mangetsu Chat Style";
        ShowInTaskbar = false;
        Width = 750; Height = 510; MinWidth = 540; MinHeight = 455;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        this.Bind(BackgroundProperty, this.GetResourceObservable("AppBackgroundBrush"));
        _status.Bind(TextBlock.ForegroundProperty, this.GetResourceObservable("VisualToolWarningBrush"));
        _commands.CommandFailed += (_, error) => _status.Text = error.Exception.Message;

        var presetBar = new WrapPanel { Orientation = Orientation.Horizontal };
        presetBar.Children.Add(_preset);
        presetBar.Children.Add(_presetName);
        void NamedPreset(string id, string caption, Action<ChatAppearancePresets, string> edit, bool requiresSelection = false)
        {
            presetBar.Children.Add(ActionButton(id, caption, () =>
            {
                if (_presets is null) return;
                var name = (_presetName.Text ?? "").Trim();
                edit(_presets, name);
                RefreshPresets(id == "delete" ? null : id == "save" ? SelectedPreset : name);
            }, () => _presets is not null && (!requiresSelection || SelectedPreset is not null)));
        }
        NamedPreset("new", "New", (store, name) => store.Add(name, request.Defaults));
        NamedPreset("save", "Save", (store, _) => store.Replace(SelectedPreset!, _draft), true);
        NamedPreset("save-as", "Save As", (store, name) => store.Add(name, _draft));
        NamedPreset("rename", "Rename", (store, name) => store.Rename(SelectedPreset!, name), true);
        NamedPreset("delete", "Delete", (store, _) => store.Delete(SelectedPreset!), true);
        presetBar.Children.Add(ActionButton("load", "Load", () =>
        { if (_presets?.Find(SelectedPreset) is { } appearance) Update(appearance); }, () => SelectedPreset is not null));
        _preset.SelectionChanged += (_, _) =>
        {
            if (!_refreshing) _presetName.Text = SelectedPreset ?? "";
            _commands.NotifyStateChanged();
        };

        _preview = new ChatPhonePreview(_draft) { Name = "ChatPhonePreview" };
        _preview.Selected += (_, index) => _surface.SelectedIndex = index;
        _color = AsyncButton("color", "Choose color…", ChooseColorAsync);
        _color.Name = "ChatColor";
        _alphaRow = Row("Transparency (0–255)", _alpha);
        _widthRow = Row("Width (script units)", _width);
        _receiptRow = Row("Receipt", _receipt);
        _delayRow = Row("Read delay (ms)", _delay);
        var inspector = new StackPanel { Spacing = 7, Children = { Row("Property", _surface), _color, _alphaRow, _widthRow, _receiptRow, _delayRow } };
        var edits = new WrapPanel { Orientation = Orientation.Horizontal };
        edits.Children.Add(ActionButton("swap", "Swap Left / Right", () => Update(_draft.Swap())));
        edits.Children.Add(ActionButton("reset-property", "Reset selected", ResetSelected));
        edits.Children.Add(ActionButton("reset-all", "Reset all", () => Update(_request.Defaults)));
        inspector.Children.Add(edits);
        var form = new Grid { ColumnDefinitions = new("*,*"), ColumnSpacing = 14 };
        form.Children.Add(_preview);
        var properties = new ScrollViewer { Content = inspector, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };
        Grid.SetColumn(properties, 1); form.Children.Add(properties);

        var apply = ActionButton("apply", "Apply", () => Commit()); apply.Name = "ChatApply";
        var ok = ActionButton("ok", "OK", () => { if (Commit()) Close(); }); ok.IsDefault = true; ok.Name = "ChatOk";
        var cancel = ActionButton("cancel", "Cancel", Close); cancel.IsCancel = true; cancel.Name = "ChatCancel";
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { apply, ok, cancel } };
        var footer = new Grid { ColumnDefinitions = new("*,Auto"), ColumnSpacing = 8 };
        footer.Children.Add(_status); Grid.SetColumn(buttons, 1); footer.Children.Add(buttons);
        var root = new Grid { RowDefinitions = new("Auto,*,Auto"), RowSpacing = 10, Margin = new Thickness(12) };
        root.Children.Add(presetBar); Grid.SetRow(form, 1); root.Children.Add(form); Grid.SetRow(footer, 2); root.Children.Add(footer);
        var names = new NameScope(); NameScope.SetNameScope(this, names);
        foreach (var control in new Control[] { _preset, _presetName, _preview, _surface, _color, _alpha, _width, _receipt, _delay, apply, ok, cancel })
            names.Register(control.Name!, control);
        names.Complete(); Content = root;
        AutomationProperties.SetName(_surface, "Chat appearance property");
        AutomationProperties.SetName(_alpha, "ASS transparency");
        AutomationProperties.SetName(_width, "Chat stroke width");
        AutomationProperties.SetName(_delay, "Read delay in milliseconds");
        AutomationProperties.SetName(_receipt, "Read receipt state");

        _surface.SelectionChanged += (_, _) => RefreshInspector();
        _alpha.ValueChanged += (_, _) =>
        { if (!_refreshing && _alpha.Value is { } alpha) Update(SetColor(_draft, _surface.SelectedIndex, ColorOf(_draft, _surface.SelectedIndex) with { Transparency = (byte)alpha })); };
        _width.ValueChanged += (_, _) =>
        { if (!_refreshing && _width.Value is { } width) Update(SetWidth(_draft, _surface.SelectedIndex, (double)width)); };
        _receipt.SelectionChanged += (_, _) =>
        { if (!_refreshing && _receipt.SelectedIndex >= 0) Update(_draft with { ReadMark = _receipt.SelectedIndex }); };
        _delay.ValueChanged += (_, _) =>
        { if (!_refreshing && _delay.Value is { } delay) Update(_draft with { ReadDelay = (int)delay }); };
        RefreshPresets(null); RefreshInspector();
    }

    private string? SelectedPreset => _preset.SelectedItem as string;

    private void RefreshPresets(string? name)
    {
        _refreshing = true;
        _preset.ItemsSource = _presets?.Names;
        _preset.SelectedItem = name;
        _presetName.Text = name ?? "";
        _refreshing = false;
        _commands.NotifyStateChanged();
    }

    private Button ActionButton(string id, string label, Action action, Func<bool>? canExecute = null) =>
        AsyncButton(id, label, () => { action(); return Task.CompletedTask; }, canExecute);

    private Button AsyncButton(string id, string label, Func<Task> action, Func<bool>? canExecute = null)
    {
        var commandId = "chat/style/" + id;
        _commands.Register(new AppCommand(new(commandId, label, label, "Chat appearance"), async (_, token) =>
        {
            token.ThrowIfCancellationRequested(); _status.Text = ""; await action();
        }, _ => canExecute?.Invoke() ?? true));
        return new Button { Content = label, Padding = new Thickness(9, 4), Margin = new Thickness(0, 0, 4, 3), Command = new RegistryCommand(_commands, commandId, () => new()) };
    }

    private static Grid Row(string label, Control input)
    {
        var grid = new Grid { ColumnDefinitions = new("*,1.3*"), ColumnSpacing = 6 };
        grid.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center });
        Grid.SetColumn(input, 1); grid.Children.Add(input); return grid;
    }

    private void RefreshInspector()
    {
        var index = _surface.SelectedIndex;
        if (index < 0) return;
        _refreshing = true;
        _preview.Update(_draft, index);
        _color.IsVisible = index != 13;
        _alphaRow.IsVisible = index != 13 && index is not (1 or 2);
        _widthRow.IsVisible = index is 6 or 7 or 11 or 12;
        _receiptRow.IsVisible = _delayRow.IsVisible = index == 13;
        var color = ColorOf(_draft, index);
        _alpha.Value = color.Transparency;
        _width.Value = (decimal)WidthOf(_draft, index);
        _receipt.SelectedIndex = _draft.ReadMark;
        _delay.Value = _draft.ReadDelay;
        _color.Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = {
            new Border { Width = 18, Height = 14, CornerRadius = new CornerRadius(2), Background = ChatPhonePreview.Brush(color) },
            new TextBlock { Text = "Choose color…  " + color.RgbOverride } } };
        _refreshing = false;
    }

    private async Task ChooseColorAsync()
    {
        var index = _surface.SelectedIndex;
        if (index < 0 || index == 13) return;
        var color = await new AssColorDialog(ColorOf(_draft, index), _request.RecentColorsPath).ShowDialog<AssColor?>(this);
        if (color is { } chosen && IsVisible) Update(SetColor(_draft, index, chosen));
    }

    private void Update(ChatAppearance appearance) { _draft = appearance; RefreshInspector(); }

    private bool Commit()
    {
        var result = AssChatStyle.Apply(_source, _baseline, _draft);
        if (result.Text == _source.Text) return true;
        if (!_request.Apply(result)) { _status.Text = "The active event changed while the dialog was open."; return false; }
        _source = result; _baseline = _draft; return true;
    }

    private void ResetSelected()
    {
        var index = _surface.SelectedIndex;
        var defaults = _request.Defaults;
        Update(index switch
        {
            1 => _draft with { HeaderText = defaults.HeaderText }, 2 => _draft with { HeaderBackground = defaults.HeaderBackground },
            13 => _draft with { ReadMark = defaults.ReadMark, ReadDelay = defaults.ReadDelay },
            _ => SetWidth(SetColor(_draft, index, ColorOf(defaults, index)), index, WidthOf(defaults, index))
        });
    }

    private static ChatBubbleStyle Side(ChatAppearance appearance, int index) => index >= 8 ? appearance.Right : appearance.Left;
    private static ChatAppearance SetSide(ChatAppearance appearance, int index, ChatBubbleStyle side) => index >= 8 ? appearance with { Right = side } : appearance with { Left = side };
    private static AssColor ColorOf(ChatAppearance appearance, int index)
    {
        var side = Side(appearance, index);
        return index switch
        {
            0 => appearance.Panel, 1 => appearance.EffectiveHeaderText, 2 => appearance.EffectiveHeaderBackground,
            3 or 8 => side.Text, 4 or 9 => side.Name, 5 or 10 => side.Background, 6 or 11 => side.Border,
            7 or 12 => side.Outline, _ => default
        };
    }

    private static ChatAppearance SetColor(ChatAppearance appearance, int index, AssColor color)
    {
        var side = Side(appearance, index);
        return index switch
        {
            0 => appearance with { Panel = color }, 1 => appearance with { HeaderText = color with { Transparency = 0 } },
            2 => appearance with { HeaderBackground = color with { Transparency = 0 } },
            3 or 8 => SetSide(appearance, index, side with { Text = color }), 4 or 9 => SetSide(appearance, index, side with { Name = color }),
            5 or 10 => SetSide(appearance, index, side with { Background = color }), 6 or 11 => SetSide(appearance, index, side with { Border = color }),
            7 or 12 => SetSide(appearance, index, side with { Outline = color }), _ => appearance
        };
    }

    private static double WidthOf(ChatAppearance appearance, int index) => index switch
    { 6 or 11 => Side(appearance, index).BorderWidth, 7 or 12 => Side(appearance, index).OutlineWidth, _ => 0 };

    private static ChatAppearance SetWidth(ChatAppearance appearance, int index, double width) => index switch
    {
        6 or 11 => SetSide(appearance, index, Side(appearance, index) with { BorderWidth = width }),
        7 or 12 => SetSide(appearance, index, Side(appearance, index) with { OutlineWidth = width }), _ => appearance
    };
}
