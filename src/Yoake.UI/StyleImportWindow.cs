using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Yoake.Core.Commands;
using Yoake.Core.Subtitles;
using Yoake.UI.Commands;

namespace Yoake.UI;

internal sealed class StyleImportWindow : Window
{
    private sealed record Row(StyleImportEntry Entry, CheckBox Include, ComboBox? Resolution, TextBox? Rename);
    private readonly List<Row> _rows = [];
    private readonly CommandRegistry _commands = new();
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap };

    public StyleImportWindow(StyleImportSession session, bool compareResolution)
    {
        Name = "StyleImportDialog";
        Title = "Import Styles";
        Width = 590; Height = 450; MinWidth = 470; MinHeight = 290;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        this.Bind(BackgroundProperty, this.GetResourceObservable("AppBackgroundBrush"));
        _status.Bind(TextBlock.ForegroundProperty, this.GetResourceObservable("VisualToolWarningBrush"));
        _commands.CommandFailed += (_, error) => _status.Text = error.Exception.Message;
        var header = new StackPanel { Spacing = 5 };
        if (compareResolution && session.SourceResolution != session.DestinationResolution)
        {
            var warning = new TextBlock { Name = "StyleImportResolutionWarning", TextWrapping = TextWrapping.Wrap,
                Text = $"Resolution mismatch. The source is {Size(session.SourceResolution)} and this script is {Size(session.DestinationResolution)}. Imported values retain their source size." };
            warning.Bind(TextBlock.ForegroundProperty, this.GetResourceObservable("VisualToolWarningBrush"));
            header.Children.Add(warning);
        }
        if (session.Entries.Any(entry => entry.ReferencedByInheritedEvent))
            header.Children.Add(new TextBlock { Text = "Styles used by inherited events are included. Choose Skip to keep an existing definition.", TextWrapping = TextWrapping.Wrap });

        var list = new StackPanel { Spacing = 4 };
        foreach (var entry in session.Entries)
        {
            var include = new CheckBox { Content = entry.Source.Name, IsChecked = true, IsEnabled = !entry.ReferencedByInheritedEvent };
            if (entry.ReferencedByInheritedEvent) ToolTip.SetTip(include, "Referenced by an inherited event");
            var layout = new Grid { ColumnDefinitions = new("*,150,*"), ColumnSpacing = 6 };
            layout.Children.Add(include);
            ComboBox? resolution = null;
            TextBox? rename = null;
            if (entry.Existing is not null)
            {
                resolution = new ComboBox { ItemsSource = new[] { "Choose a decision", "Replace", "Skip", "Keep both / rename" }, SelectedIndex = 0,
                    HorizontalAlignment = HorizontalAlignment.Stretch };
                rename = new TextBox { PlaceholderText = "New name (optional)", IsVisible = false };
                AutomationProperties.SetName(resolution, "Conflict for " + entry.Source.Name);
                AutomationProperties.SetName(rename, "Imported name for " + entry.Source.Name);
                var selector = resolution;
                var nameField = rename;
                void ShowDecision()
                {
                    selector.IsEnabled = include.IsChecked == true;
                    nameField.IsVisible = include.IsChecked == true && selector.SelectedIndex == 3;
                }
                include.IsCheckedChanged += (_, _) => ShowDecision();
                selector.SelectionChanged += (_, _) => ShowDecision();
                Grid.SetColumn(selector, 1); layout.Children.Add(selector);
                Grid.SetColumn(nameField, 2); layout.Children.Add(nameField);
            }
            _rows.Add(new(entry, include, resolution, rename));
            list.Children.Add(layout);
        }

        var replaceAll = Action("styles/import/replace-all", "Replace All", () =>
        {
            foreach (var row in _rows.Where(row => row.Include.IsChecked == true && row.Resolution is not null))
                row.Resolution!.SelectedIndex = 1;
        });
        replaceAll.Name = "StyleImportReplaceAll";
        replaceAll.IsVisible = _rows.Any(row => row.Resolution is not null);
        var accept = Action("styles/import/confirm", "Import", Confirm);
        accept.Name = "StyleImportConfirm"; accept.IsDefault = true;
        var cancel = Action("styles/import/cancel", "Cancel", () => Close(null));
        cancel.Name = "StyleImportCancel"; cancel.IsCancel = true;
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { replaceAll, accept, cancel } };
        var footer = new Grid { ColumnDefinitions = new("*,Auto"), ColumnSpacing = 6 };
        footer.Children.Add(_status); Grid.SetColumn(buttons, 1); footer.Children.Add(buttons);
        var scroll = new ScrollViewer { Content = list };
        var root = new Grid { Margin = new Thickness(10), RowDefinitions = new("Auto,*,Auto"), RowSpacing = 7 };
        root.Children.Add(header); Grid.SetRow(scroll, 1); root.Children.Add(scroll); Grid.SetRow(footer, 2); root.Children.Add(footer);
        Content = root;
    }

    private static string Size((int Width, int Height) size) => $"{size.Width} × {size.Height}";

    private Button Action(string id, string label, Action execute)
    {
        _commands.Register(new AppCommand(new(id, label, label, "Style import"), (_, token) =>
        { token.ThrowIfCancellationRequested(); _status.Text = ""; execute(); return ValueTask.CompletedTask; }));
        return new Button { Content = label, Command = new RegistryCommand(_commands, id, () => new()) };
    }

    private void Confirm()
    {
        var selected = _rows.Where(row => row.Include.IsChecked == true).ToArray();
        if (selected.Length == 0) { _status.Text = "Select a style to import."; return; }
        if (selected.FirstOrDefault(row => row.Resolution?.SelectedIndex == 0) is { } unresolved)
        { _status.Text = "Choose a decision for " + unresolved.Entry.Source.Name + "."; unresolved.Resolution!.Focus(); return; }
        Close(selected.Select(row => new StyleImportChoice(row.Entry.Source, row.Resolution?.SelectedIndex switch
        { 1 => StyleConflictAction.Replace, 2 => StyleConflictAction.Skip, 3 => StyleConflictAction.KeepBoth, _ => StyleConflictAction.Add },
            row.Rename?.Text)).ToArray());
    }
}
