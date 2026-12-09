using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Yoake.Core.Settings;
using Yoake.UI.Services;

namespace Yoake.UI.Controls;

internal sealed class AegisubInheritanceWindow : Window
{
    private readonly ComboBox _sources = new() { PlaceholderText = "Choose a detected copy or browse below", HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly TextBox _installation = new() { Watermark = "Installation or portable folder" };
    private readonly TextBox _configuration = new() { Watermark = "Configuration folder containing config.json" };
    private readonly CheckBox _replace = new() { Content = "Replace the mapped Yoake preferences after backing them up" };
    private readonly CheckBox _activate = new() { Content = "Allow the imported scripts to run on the next launch", IsEnabled = false };
    private readonly ListBox _report = new() { Name = "InheritanceReport" };
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap };
    private readonly Button _preview = new() { Content = "Preview import", IsDefault = true };
    private readonly Button _apply = new() { Content = "Import", IsEnabled = false };
    private readonly Button _cancel = new() { Content = "Close" };
    private readonly StackPanel _inputs = new() { Spacing = 5 };
    private readonly Dictionary<InheritanceCategory, CheckBox> _categories = [];
    private CancellationTokenSource? _operation;
    private InheritancePlan? _plan;

    public AegisubInheritanceWindow(ApplicationPaths paths, AppSettings preferences, IReadOnlySet<string> commands,
        IReadOnlyList<string> autoload, IReadOnlyList<string> includes, IReadOnlyList<string> bases)
    {
        Title = "Aegisub Inheritance";
        Name = "AegisubInheritance";
        Width = 760; Height = 570; MinWidth = 550; MinHeight = 430;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        this.Bind(BackgroundProperty, this.GetResourceObservable("AppBackgroundBrush"));
        var categories = new WrapPanel { Orientation = Orientation.Horizontal };
        foreach (var (category, label) in new[]
        {
            (InheritanceCategory.Scripts, "Automation scripts"), (InheritanceCategory.Libraries, "Libraries and resources"),
            (InheritanceCategory.ScriptSettings, "Script settings and presets"), (InheritanceCategory.DependencyControl, "DependencyControl"),
            (InheritanceCategory.Options, "Application options"), (InheritanceCategory.Hotkeys, "Keyboard shortcuts"),
            (InheritanceCategory.Styles, "Style catalogs"), (InheritanceCategory.Appearance, "Fonts and colors"),
            (InheritanceCategory.Recent, "Recent files")
        })
        {
            var choice = new CheckBox { Content = label, Margin = new Thickness(0, 0, 10, 0), IsChecked = true };
            choice.IsCheckedChanged += (_, _) => Invalidate();
            categories.Children.Add(choice);
            _categories.Add(category, choice);
        }
        _inputs.Children.Add(_sources);
        _inputs.Children.Add(FolderRow(_installation, "Choose Aegisub installation"));
        _inputs.Children.Add(FolderRow(_configuration, "Choose Aegisub configuration"));
        _inputs.Children.Add(categories);
        _inputs.Children.Add(_replace);
        var root = new Grid { RowDefinitions = new("Auto,*,Auto,Auto"), Margin = new Thickness(10), RowSpacing = 7 };
        root.Children.Add(_inputs);
        Grid.SetRow(_report, 1); root.Children.Add(_report);
        Grid.SetRow(_status, 2); root.Children.Add(_status);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5, HorizontalAlignment = HorizontalAlignment.Right };
        buttons.Children.Add(_preview); buttons.Children.Add(_apply); buttons.Children.Add(_cancel);
        var footer = new StackPanel { Spacing = 4, Children = { _activate, buttons } };
        Grid.SetRow(footer, 3); root.Children.Add(footer);
        Content = root;

        _sources.SelectionChanged += (_, _) =>
        {
            if (_sources.SelectedItem is not AegisubSource source) return;
            _installation.Text = source.Installation;
            _configuration.Text = source.Configuration;
        };
        _installation.TextChanging += (_, _) => Invalidate();
        _configuration.TextChanging += (_, _) => Invalidate();
        _replace.IsCheckedChanged += (_, _) => Invalidate();
        _cancel.Click += (_, _) =>
        {
            if (_operation is { } work) work.Cancel();
            else Close();
        };
        Closing += (_, args) =>
        {
            if (_operation is not { } work) return;
            args.Cancel = true;
            work.Cancel();
        };
        Opened += async (_, _) => await RunAsync("Looking for Aegisub copies…", async token =>
        {
            var found = await Task.Run(() => AegisubDiscovery.Find(token), token);
            _sources.ItemsSource = found;
            if (found.Count == 1) _sources.SelectedIndex = 0;
            _status.Text = found.Count == 0 ? "Browse for your Aegisub folders to begin." : "Choose a source and review the proposed changes.";
        });
        _preview.Click += async (_, _) =>
        {
            Invalidate();
            if (string.IsNullOrWhiteSpace(_installation.Text) || string.IsNullOrWhiteSpace(_configuration.Text))
            {
                _status.Text = "Choose both folders. For a portable copy, select the same folder twice.";
                return;
            }
            var source = new AegisubSource(_installation.Text.Trim(), _configuration.Text.Trim(), "Selected source");
            var selected = _categories.Where(pair => pair.Value.IsChecked == true)
                .Aggregate((InheritanceCategory)0, (value, pair) => value | pair.Key);
            var replace = _replace.IsChecked == true;
            await RunAsync("Preparing import preview…", async token =>
            {
                _plan = await Task.Run(() => AegisubInheritance.Preview(source, paths, preferences, selected,
                    commands, autoload, includes, bases, replace, token), token);
                _report.ItemsSource = _plan.Report;
                _status.Text = $"{_plan.Files.Count} files to write. Review the changes before importing.";
            });
        };
        _apply.Click += async (_, _) =>
        {
            if (_plan is not { } plan) return;
            var activate = _activate.IsChecked == true;
            await RunAsync("Copying selected data…", async token =>
            {
                var backup = await Task.Run(() => AegisubInheritance.ApplyAsync(plan, paths, activate, token), token);
                AppliedPreferences = activate ? plan.ActivatedPreferences : plan.Preferences;
                _status.Text = $"Imported {plan.Files.Count} files. Restart Yoake to use the imported preferences."
                    + (backup is null ? "" : $" Backup folder: {backup}");
                _plan = null;
                _completed = true;
            });
        };
    }

    public AppSettings? AppliedPreferences { get; private set; }
    private bool _completed;

    private void Invalidate()
    {
        _plan = null;
        _apply.IsEnabled = false;
        _activate.IsChecked = _activate.IsEnabled = false;
        _report.ItemsSource = null;
    }

    private async Task RunAsync(string message, Func<CancellationToken, Task> operation)
    {
        using var cancellation = new CancellationTokenSource();
        _operation = cancellation;
        _inputs.IsEnabled = _preview.IsEnabled = _apply.IsEnabled = _activate.IsEnabled = false;
        _cancel.Content = "Cancel";
        _status.Text = message;
        try { await operation(cancellation.Token); }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { _status.Text = "Canceled."; }
        catch (Exception error) { _status.Text = error.Message; }
        finally
        {
            _operation = null;
            _inputs.IsEnabled = _preview.IsEnabled = !_completed;
            _activate.IsEnabled = _plan?.HasScripts == true;
            _apply.IsEnabled = _plan is { } plan && (plan.Files.Count > 0 || plan.SettingsChanged || plan.HasScripts);
            _cancel.Content = "Close";
        }
    }

    private Grid FolderRow(TextBox textbox, string title)
    {
        var browse = new Button { Content = "Browse…" };
        browse.Click += async (_, _) =>
        {
            try
            {
                var folders = await StorageProvider.OpenFolderPickerAsync(new() { Title = title });
                if (folders.FirstOrDefault()?.TryGetLocalPath() is { } path) textbox.Text = path;
            }
            catch (Exception error) { _status.Text = error.Message; }
        };
        var row = new Grid { ColumnDefinitions = new("*,Auto"), ColumnSpacing = 5 };
        row.Children.Add(textbox);
        Grid.SetColumn(browse, 1); row.Children.Add(browse);
        return row;
    }
}
