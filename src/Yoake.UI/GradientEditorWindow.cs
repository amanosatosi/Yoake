using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Yoake.Core.Subtitles;
using Yoake.UI.Controls;
using Yoake.UI.Services;

namespace Yoake.UI;

internal sealed class GradientEditorWindow : Window
{
    private sealed record SurfaceChoice(AssGradientSurface Surface, int Index, string Label)
    {
        public override string ToString() => Label;
    }
    private sealed record Paint(AssGradientFormat Format, string Value);

    private readonly GradientEditorRequest _request;
    private readonly Dictionary<AssGradientTarget, Paint> _paints = [];
    private readonly Dictionary<string, string> _widths = new(StringComparer.Ordinal);
    private readonly ComboBox _surfaces = new() { Name = "GradientTarget", HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly ComboBox _formats = new() { Name = "GradientFormat", HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly CheckBox _alpha = new() { Name = "GradientAlpha", Content = "Alpha stops" };
    private readonly TextBox _arguments = new() { Name = "GradientArguments", Watermark = "Gradient arguments" };
    private readonly TextBox _globalWidth = new() { Name = "GradientGlobalSlide", Watermark = "Inherit" };
    private readonly TextBox _targetWidth = new() { Name = "GradientTargetSlide", Watermark = "Inherit" };
    private readonly Button _paint = new() { Content = "Edit stops…" };
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap };
    private readonly StylePreviewControl _preview = new() { Name = "GradientPreview" };
    private AssTextEdit _base;
    private bool _loading;

    private AssGradientTarget Target
    {
        get
        {
            var surface = (SurfaceChoice)_surfaces.SelectedItem!;
            return new(surface.Surface, surface.Index, surface.Surface == AssGradientSurface.PositionedAlpha || _alpha.IsChecked == true);
        }
    }
    private AssGradientFormat Format => _formats.SelectedItem is AssGradientFormat selected ? selected : AssGradientFormat.Mangetsu;

    public GradientEditorWindow(GradientEditorRequest request)
    {
        _request = request;
        _base = request.Source;
        Title = "Subtitle Gradients";
        Name = "GradientEditor";
        Width = 640;
        Height = 515;
        MinWidth = 460;
        MinHeight = 390;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        this.Bind(BackgroundProperty, this.GetResourceObservable("AppBackgroundBrush"));
        var surfaces = new List<SurfaceChoice>
        {
            new(AssGradientSurface.Text, 1, "Primary fill"), new(AssGradientSurface.Text, 2, "Secondary karaoke fill"),
            new(AssGradientSurface.Text, 4, "Shadow / box fill"), new(AssGradientSurface.Text, 5, "Underline / strikeout"),
            new(AssGradientSurface.WaitingOutline, 1, "Waiting karaoke outline"), new(AssGradientSurface.PositionedAlpha, 1, "Positioned alpha mask")
        };
        surfaces.AddRange(Enumerable.Range(1, 10).Select(index => new SurfaceChoice(AssGradientSurface.Border, index, $"Outline {index}")));
        surfaces.AddRange(Enumerable.Range(1, 10).Select(index => new SurfaceChoice(AssGradientSurface.BoxBorder, index, $"Box border {index}")));
        _surfaces.ItemsSource = surfaces;
        _surfaces.SelectedIndex = 0;

        var form = new Grid { ColumnDefinitions = new("Auto,*"), RowDefinitions = new("Auto,Auto,Auto,Auto,Auto,Auto"), ColumnSpacing = 10, RowSpacing = 6 };
        void Row(int index, string label, Control input)
        {
            var caption = new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetRow(caption, index);
            Grid.SetRow(input, index);
            Grid.SetColumn(input, 1);
            form.Children.Add(caption);
            form.Children.Add(input);
        }
        Row(0, "Paint target", _surfaces);
        Row(1, "Format", _formats);
        Row(2, "Component", _alpha);
        Row(3, "Arguments", _arguments);
        Row(4, "Global slide width", _globalWidth);
        Row(5, "Target slide width", _targetWidth);
        var controls = new StackPanel { Spacing = 6, Children = { form } };
        var clear = new Button { Content = "Clear gradient" };
        var tools = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { _paint, clear } };
        controls.Children.Add(tools);
        var apply = new Button { Name = "GradientApply", Content = "Apply", MinWidth = 70 };
        var ok = new Button { Name = "GradientOk", Content = "OK", MinWidth = 70, IsDefault = true };
        var cancel = new Button { Content = "Cancel", MinWidth = 70, IsCancel = true };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8,
            Children = { apply, ok, cancel } };
        var footer = new Grid { ColumnDefinitions = new("*,Auto"), ColumnSpacing = 10 };
        Grid.SetColumn(buttons, 1);
        footer.Children.Add(_status);
        footer.Children.Add(buttons);
        var root = new Grid { Margin = new Thickness(12), RowDefinitions = new("Auto,*,Auto"), RowSpacing = 8 };
        root.Children.Add(controls);
        Grid.SetRow(_preview, 1);
        root.Children.Add(_preview);
        Grid.SetRow(footer, 2);
        root.Children.Add(footer);
        var names = new NameScope();
        NameScope.SetNameScope(this, names);
        foreach (var control in new Control[] { _surfaces, _formats, _alpha, _arguments, _globalWidth, _targetWidth, _preview, apply, ok })
            names.Register(control.Name!, control);
        names.Complete();
        Content = root;

        _surfaces.SelectionChanged += (_, _) => SelectTarget();
        _alpha.IsCheckedChanged += (_, _) => SelectTarget();
        _formats.SelectionChanged += (_, _) =>
        {
            if (_loading) return;
            _arguments.Text = DefaultArguments(Format, Target.Alpha);
            SavePaint();
        };
        _arguments.TextChanged += (_, _) => { if (!_loading) SavePaint(); };
        _globalWidth.TextChanged += (_, _) => { if (!_loading) SaveWidth("grds", _globalWidth.Text ?? ""); };
        _targetWidth.TextChanged += (_, _) => { if (!_loading) SaveWidth(AssGradientEditing.SlideName(Target), _targetWidth.Text ?? ""); };
        _paint.Click += async (_, _) =>
        {
            try { await EditStopsAsync(); }
            catch (Exception error) { _status.Text = error.Message; }
        };
        clear.Click += (_, _) => _arguments.Text = "()";
        apply.Click += (_, _) => Commit();
        ok.Click += (_, _) => { if (Commit()) Close(); };
        cancel.Click += (_, _) => Close();
        Closed += (_, _) => _preview.Dispose();
        SelectTarget();
    }

    private AssGradientValue? Existing(AssGradientTarget target) => AssGradientEditing.ReadInline(_base.Text, _base.SelectionStart, target);

    private void SelectTarget()
    {
        if (_loading || _surfaces.SelectedItem is not SurfaceChoice surface) return;
        _loading = true;
        try
        {
            _alpha.IsEnabled = surface.Surface is not (AssGradientSurface.WaitingOutline or AssGradientSurface.PositionedAlpha);
            if (!_alpha.IsEnabled) _alpha.IsChecked = surface.Surface == AssGradientSurface.PositionedAlpha;
            var target = Target;
            var formats = Enum.GetValues<AssGradientFormat>().Where(target.Supports).ToArray();
            var existing = Existing(target);
            var pending = _paints.GetValueOrDefault(target);
            _formats.ItemsSource = formats;
            _formats.SelectedItem = pending?.Format ?? existing?.Format ?? formats[0];
            _arguments.Text = pending?.Value ?? existing?.Arguments ?? "";
            var width = AssGradientEditing.SlideName(target);
            _globalWidth.Text = _widths.GetValueOrDefault("grds") ?? AssGradientEditing.ReadSlide(_base.Text, "grds");
            _targetWidth.Text = _widths.GetValueOrDefault(width) ?? AssGradientEditing.ReadSlide(_base.Text, width);
        }
        finally { _loading = false; }
        RefreshPreview();
    }

    private void SavePaint()
    {
        var value = _arguments.Text?.Trim() ?? "";
        var existing = Existing(Target);
        if (value.Length == 0 || existing is not null && value == existing.Arguments && Format == existing.Format)
            _paints.Remove(Target);
        else _paints[Target] = new(Format, value);
        RefreshPreview();
    }

    private void SaveWidth(string name, string value)
    {
        if (value.Trim() == AssGradientEditing.ReadSlide(_base.Text, name)) _widths.Remove(name);
        else _widths[name] = value;
        RefreshPreview();
    }

    private AssTextEdit Build()
    {
        var edit = _base;
        foreach (var (target, paint) in _paints)
            edit = AssGradientEditing.Apply(edit.Text, edit.SelectionStart, edit.SelectionEnd, target, paint.Format, paint.Value);
        foreach (var (name, width) in _widths) edit = AssGradientEditing.SetSlide(edit, name, width);
        return edit;
    }

    private void RefreshPreview()
    {
        _paint.Content = Format == AssGradientFormat.VSFilterMod ? "Edit corners…" : "Edit stops…";
        _paint.IsEnabled = Format != AssGradientFormat.Positioned;
        try
        {
            var edit = Build();
            _status.Text = "";
            _preview.Update(_request.Preview(edit.Text), _request.PreviewTime);
        }
        catch (ArgumentException error) { _status.Text = error.Message; }
    }

    private bool Commit()
    {
        try
        {
            var edit = Build();
            if (edit.Text != _base.Text && !_request.Apply(edit))
            { _status.Text = "The subtitle changed. Reopen the gradient editor."; return false; }
            _base = edit;
            _paints.Clear();
            _widths.Clear();
            SelectTarget();
            return true;
        }
        catch (ArgumentException error) { _status.Text = error.Message; return false; }
    }

    private static string DefaultArguments(AssGradientFormat format, bool alpha)
    {
        var paints = alpha ? "&H00&,&H80&" : "&H00C8FF&,&HFF8C40&";
        return format switch
        {
            AssGradientFormat.VSFilterMod => "(" + paints + "," + paints + ")",
            AssGradientFormat.Positioned => "(0,0,640,360,0," + paints + ")",
            _ => "(0," + paints + ")"
        };
    }

    private async Task EditStopsAsync()
    {
        var value = string.IsNullOrWhiteSpace(_arguments.Text) ? DefaultArguments(Format, Target.Alpha) : _arguments.Text;
        if (Format == AssGradientFormat.Mangetsu)
        {
            var isAlpha = Target.Alpha;
            string OpaqueStops(string args, string stop)
            {
                var fields = args.Trim('(', ')').Split(',');
                return "(" + fields[0] + "," + string.Join(',', fields.Skip(1).Select(field => field.TrimEnd().EndsWith('%') ? field : stop)) + ")";
            }
            var dialog = new StyleGradientPicker(new(255, 200, 0, 0), isAlpha ? OpaqueStops(value, "&HFFFFFF&") : value,
                isAlpha ? value : null, false, _request.RecentColorsPath);
            if (await dialog.ShowDialog<StyleGradientSelection?>(this) is { } result)
                _arguments.Text = isAlpha
                    ? result.Alpha ?? (result.Color is {} gradient ? OpaqueStops(gradient, "&H00&") : "()")
                    : result.Color ?? "()";
            return;
        }
        var parts = value.Trim('(', ')').Split(',');
        if (parts.Length != 4 || parts.Any(part => !AssColor.TryParse(part, out _)))
            throw new ArgumentException("Use exact arguments for expressions or named corners.");
        var grid = new Grid { ColumnDefinitions = new("*,*"), RowDefinitions = new("Auto,Auto"), ColumnSpacing = 6, RowSpacing = 6 };
        var alpha = Target.Alpha;
        var labels = new[] { "Top left", "Top right", "Bottom left", "Bottom right" };
        var accept = new Button { Content = "OK", IsDefault = true, HorizontalAlignment = HorizontalAlignment.Right };
        var panel = new StackPanel { Margin = new Thickness(10), Spacing = 8, Children = { grid, accept } };
        var corners = new Window { Title = "Gradient Corners", Width = 320, SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, Content = panel };
        for (var i = 0; i < parts.Length; i++)
        {
            var index = i;
            var button = new Button { Content = labels[i] + " · " + parts[i].Trim() };
            Grid.SetColumn(button, i % 2);
            Grid.SetRow(button, i / 2);
            grid.Children.Add(button);
            button.Click += async (_, _) =>
            {
                AssColor.TryParse(parts[index], out var initial);
                if (alpha) initial = new(255, 255, 255, initial.Red);
                if (await new AssColorDialog(initial, _request.RecentColorsPath).ShowDialog<AssColor?>(corners) is not { } color) return;
                parts[index] = alpha ? color.AlphaOverride : color.RgbOverride;
                button.Content = labels[index] + " · " + parts[index];
            };
        }
        accept.Click += (_, _) => corners.Close("(" + string.Join(',', parts) + ")");
        if (await corners.ShowDialog<string?>(this) is { } cornerArguments) _arguments.Text = cornerArguments;
    }
}
