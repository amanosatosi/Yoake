using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Yoake.Core.Automation;
using Yoake.Core.Commands;
using Yoake.UI.Commands;
using Yoake.UI.ViewModels;

namespace Yoake.UI.Controls;

public sealed class AutomationManagerWindow : Window
{
    private sealed record Choice<T>(string Name, T Value)
    {
        public override string ToString() => Name;
    }

    public AutomationManagerWindow(MainWindowViewModel model)
    {
        Name = "AutomationManager"; Title = "Automation Manager"; Width = 760; Height = 560; MinWidth = 580; MinHeight = 440;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var grid = new Grid { RowDefinitions = new RowDefinitions("Auto,2*,Auto,*,Auto,Auto"), Margin = new Thickness(10), RowSpacing = 6 };
        grid.Children.Add(new TextBlock { Text = "Autoload scripts and scripts attached to this document" });
        var list = new ListBox { Name = "AutomationScriptList", ItemsSource = model.AutomationScripts };
        Grid.SetRow(list, 1); grid.Children.Add(list);
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5 };
        var add = new Button { Content = "Add…", Command = model.Actions[CommandIds.AutomationLoad] };
        var reload = new Button { Content = "Reload", Command = model.Actions[CommandIds.AutomationReload] };
        var remove = new Button { Content = "Remove", Command = model.Actions[CommandIds.AutomationRemove] };
        var rescan = new Button { Content = "Rescan autoload", Command = model.Actions[CommandIds.AutomationRescan] };
        var paths = new Button { Content = "Search paths…", Command = model.Actions[CommandIds.AutomationPaths] };
        actions.Children.Add(add); actions.Children.Add(reload); actions.Children.Add(remove); actions.Children.Add(rescan); actions.Children.Add(paths);
        Grid.SetRow(actions, 2); grid.Children.Add(actions);
        var details = new TextBox { Name = "AutomationScriptDetails", IsReadOnly = true, AcceptsReturn = true, TextWrapping = Avalonia.Media.TextWrapping.Wrap };
        Grid.SetRow(details, 3); grid.Children.Add(details);
        var appearance = new StackPanel { Spacing = 4 };
        var selectedOptions = new WrapPanel();
        var engines = new[] { new Choice<AutomationCompatibility?>("Automatic", null) }.Concat(Enum.GetValues<AutomationCompatibility>()
            .Select(value => new Choice<AutomationCompatibility?>(value.DisplayName(), value))).ToArray();
        var engine = new ComboBox { Name = "AutomationCompatibility", ItemsSource = engines, MinWidth = 132 };
        var setEngine = new Button { Content = "Set compatibility", Command = model.Actions[CommandIds.AutomationCompatibility] };
        var skin = new ComboBox { Name = "AutomationSkinSelection", MinWidth = 150, MaxWidth = 250 };
        var setSkin = new Button { Content = "Set skin", Command = model.Actions[CommandIds.AutomationSkin] };
        AddRow(selectedOptions, engine, setEngine, skin, setSkin);
        var flags = new WrapPanel();
        var embedded = new CheckBox { Content = "Embedded skins" };
        var external = new CheckBox { Content = "External skins" };
        var decorations = new CheckBox { Content = "Decorative artwork" };
        var compact = new CheckBox { Content = "Compact menu" };
        var apply = new Button { Content = "Apply", Command = model.Actions[CommandIds.AutomationAppearanceOptions] };
        var reloadSkins = new Button { Content = "Reload skins", Command = model.Actions[CommandIds.AutomationRescanSkins] };
        AddRow(flags, embedded, external, decorations, compact, apply, reloadSkins);
        Grid.SetRow(appearance, 4); grid.Children.Add(appearance);
        void AddRow(Panel row, params Control[] controls)
        {
            foreach (var control in controls)
            {
                control.Margin = new Thickness(0, 0, 4, 0);
                row.Children.Add(control);
            }
            appearance.Children.Add(row);
        }
        void FillPreferences()
        {
            var preferences = model.AutomationPreferences;
            embedded.IsChecked = preferences.EmbeddedSkins;
            external.IsChecked = preferences.ExternalSkins;
            decorations.IsChecked = preferences.Decorations;
            compact.IsChecked = preferences.Compact;
            SetOptions();
        }
        void SetOptions()
        {
            var value = new AutomationAppearanceOptions(embedded.IsChecked == true, external.IsChecked == true,
                decorations.IsChecked == true, compact.IsChecked == true);
            apply.CommandParameter = value;
            var saved = model.AutomationPreferences;
            apply.IsEnabled = value != new AutomationAppearanceOptions(saved.EmbeddedSkins, saved.ExternalSkins, saved.Decorations, saved.Compact);
        }
        foreach (var check in new[] { embedded, external, decorations, compact }) check.IsCheckedChanged += (_, _) => SetOptions();

        void SetScriptParameters()
        {
            var item = list.SelectedItem as AutomationScriptItem;
            var compatibility = engine.SelectedItem as Choice<AutomationCompatibility?>;
            var skinChoice = skin.SelectedItem as Choice<string?>;
            setEngine.CommandParameter = item is null || compatibility is null ? null : new AutomationCompatibilityChoice(item, compatibility.Value);
            setSkin.CommandParameter = item is null || skinChoice is null ? null : new AutomationSkinChoice(item, skinChoice.Value);
            setEngine.IsEnabled = item is not null && !item.Loading && compatibility is not null && compatibility.Value != model.CompatibilityOverride(item);
            setSkin.IsEnabled = item?.Script is not null && skinChoice is not null && skinChoice.Value != model.SelectedAutomationSkin(item);
        }
        (AutomationScriptItem? Item, string? Status, string? SelectedSkin, AutomationCompatibility? Engine, long Revision)? shown = null;
        void ShowSelection()
        {
            var item = list.SelectedItem as AutomationScriptItem;
            var selectedSkin = item is null ? null : model.SelectedAutomationSkin(item);
            var selectedEngine = item is null ? null : model.CompatibilityOverride(item);
            var current = (item, item?.Status, selectedSkin, selectedEngine, model.AutomationAppearanceRevision);
            if (shown == current) return;
            shown = current;
            reload.CommandParameter = item; remove.CommandParameter = item;
            reload.IsEnabled = item is not null; remove.IsEnabled = item?.DocumentId is not null;
            details.Text = item is null ? $"Application · {model.AutomationBaseDirectory}\nUser · {model.AutomationUserDirectory}\nExternal skins · {model.AutomationAppearanceDirectory}"
                : $"{item.Name} {item.Version}\n{item.Author}\n{item.Path}\n{item.Scope} · {item.Status}\n{item.Script?.Compatibility.DisplayName()}\n\n{item.Description}";
            engine.IsEnabled = item is not null && !item.Loading;
            engine.SelectedItem = engines.First(choice => choice.Value == selectedEngine);
            var options = new List<Choice<string?>> { new("Automatic", null), new("Compatibility default", "") };
            if (item is not null)
                options.AddRange(model.AvailableAutomationSkins(item).Select(candidate => new Choice<string?>(candidate.Name, candidate.Id)));
            if (selectedSkin is not null && !options.Any(option => option.Value == selectedSkin)) options.Add(new($"Unavailable · {selectedSkin}", selectedSkin));
            skin.ItemsSource = options;
            skin.SelectedItem = options.First(option => option.Value == selectedSkin);
            skin.IsEnabled = item?.Script is not null;
            SetScriptParameters();
        }
        list.SelectionChanged += (_, _) => ShowSelection();
        engine.SelectionChanged += (_, _) => SetScriptParameters();
        skin.SelectionChanged += (_, _) => SetScriptParameters();
        void Update(object? sender, PropertyChangedEventArgs args)
        {
            if (args.PropertyName == nameof(MainWindowViewModel.AutomationPreferences)) { FillPreferences(); return; }
            if (args.PropertyName != nameof(MainWindowViewModel.AutomationScripts)) return;
            var selected = list.SelectedItem as AutomationScriptItem;
            var scripts = model.AutomationScripts;
            if (list.ItemsSource is not IEnumerable<AutomationScriptItem> previous || !previous.SequenceEqual(scripts))
            {
                list.ItemsSource = scripts;
                if (selected is not null && scripts.Contains(selected)) list.SelectedItem = selected;
            }
            ShowSelection();
        }
        model.PropertyChanged += Update; Closed += (_, _) => model.PropertyChanged -= Update;
        var close = new Button { Content = "Close", IsCancel = true, HorizontalAlignment = HorizontalAlignment.Right, MinWidth = 80 };
        close.Click += (_, _) => Close(); Grid.SetRow(close, 5); grid.Children.Add(close);
        Content = grid; FillPreferences(); ShowSelection();
    }
}
