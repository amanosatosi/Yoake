using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Yoake.Core.Automation;
using Yoake.Core.Commands;
using Yoake.Core.Settings;
using Yoake.UI.Controls;
using Yoake.UI.ViewModels;

namespace Yoake.UI;

public sealed partial class OptionsWindow
{
    private sealed record GlobalSkinModeChoice(AutomationGlobalSkinMode Value, string Label)
    {
        public override string ToString() => Label;
    }
    private sealed record GlobalSkinChoice(string? Id, string Label, AutomationExternalSkin? Skin = null)
    {
        public override string ToString() => Label;
    }

    private void AddAutomationAppearanceSettings(AppSettings defaults)
    {
        const string category = "Automation/Script Appearance";
        var defaultSkin = defaults.AutomationWorkspace?.GlobalSkin ?? new();
        AutomationGlobalSkinPreferences DraftSkin() => _draft.AutomationWorkspace?.GlobalSkin ?? defaultSkin;
        void Edit(AutomationGlobalSkinPreferences skin)
        {
            if (DraftSkin() == skin) return;
            _draft = _draft with { AutomationWorkspace = (_draft.AutomationWorkspace ?? new()) with { GlobalSkin = skin } };
        }

        var modes = new GlobalSkinModeChoice[]
        {
            new(AutomationGlobalSkinMode.Disabled, "Disabled"), new(AutomationGlobalSkinMode.OverrideAll, "Override All"),
            new(AutomationGlobalSkinMode.UnskinnedOnly, "Unskinned Only")
        };
        var mode = new ComboBox { Name = "AutomationGlobalSkinMode", ItemsSource = modes, HorizontalAlignment = HorizontalAlignment.Stretch };
        Add(category, "Global skin application mode",
            "Override All applies the skin to every script. Unskinned Only preserves applicable script skins.",
            mode, () => mode.SelectedItem = modes.First(choice => choice.Value == DraftSkin().Mode),
            () => Edit(DraftSkin() with { Mode = defaultSkin.Mode }));
        mode.SelectionChanged += (_, _) =>
        {
            if (!_loading && mode.SelectedItem is GlobalSkinModeChoice choice) Edit(DraftSkin() with { Mode = choice.Value });
        };

        var selection = new ComboBox { Name = "AutomationGlobalSkinSelection", HorizontalAlignment = HorizontalAlignment.Stretch, MaxDropDownHeight = 320 };
        var preview = new StackPanel { Name = "AutomationGlobalSkinPreview", Spacing = 2, Margin = new Thickness(0, 2) };
        var folder = new Button
        {
            Name = "AutomationOpenAppearances", Content = "Open appearances folder", Command = _model.Actions[CommandIds.AutomationOpenAppearances]
        };
        ToolTip.SetTip(folder, _model.AutomationAppearanceDirectory);
        var refresh = new Button { Name = "AutomationRefreshSkins", Content = "Refresh skins", Command = _model.Actions[CommandIds.AutomationRescanSkins] };
        Register(folder);
        Register(refresh);
        var actions = new WrapPanel();
        folder.Margin = refresh.Margin = new Thickness(0, 0, 6, 4);
        actions.Children.Add(folder);
        actions.Children.Add(refresh);
        var loadingChoices = false;

        void Preview()
        {
            preview.Children.Clear();
            if (selection.SelectedItem is not GlobalSkinChoice { Skin: { } skin })
            {
                var message = DraftSkin().SkinId is not null ? "The selected skin is unavailable. Ordinary appearances are in use."
                    : _model.GlobalAutomationSkins.Count == 0 ? "Copy a global skin XML file into the appearances folder."
                    : "Select a global skin to preview it.";
                preview.Children.Add(new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap });
                return;
            }

            void Row(string path, string label, bool submenu, AutomationVisualState state)
            {
                var appearance = new AutomationMenuAppearance(AutomationCompatibility.Aegisub322, path, submenu, null, null,
                    error => _model.ReportAutomationAppearanceError(skin.Path, error), skin.Appearance);
                preview.Children.Add(new AutomationMenuRow(label, appearance, submenu, true, previewState: state));
            }
            var macro = skin.Appearance.Macros.Keys.FirstOrDefault() ?? "Run Automation macro";
            var submenu = skin.Appearance.Submenus.Keys.FirstOrDefault() ?? "Automation tools";
            Row(macro, macro[(macro.LastIndexOf('/') + 1)..], false, AutomationVisualState.Normal);
            Row(submenu, submenu[(submenu.LastIndexOf('/') + 1)..], true, AutomationVisualState.Hover);
        }
        void RefreshChoices()
        {
            var selected = DraftSkin().SkinId;
            var choices = new List<GlobalSkinChoice> { new(null, "None") };
            choices.AddRange(_model.GlobalAutomationSkins.Select(skin => new GlobalSkinChoice(skin.Id, skin.Name, skin)));
            if (selected is not null && !choices.Any(choice => choice.Id == selected))
                choices.Add(new(selected, "Selected skin unavailable"));
            loadingChoices = true;
            try
            {
                selection.ItemsSource = choices;
                selection.SelectedItem = choices.First(choice => choice.Id == selected);
            }
            finally { loadingChoices = false; }
            Preview();
        }
        Add(category, "Global skin", "Choose a skin by its stable ID. Settings are saved with Apply or OK.",
            selection, RefreshChoices, () => Edit(DraftSkin() with { SkinId = defaultSkin.SkinId }));
        selection.SelectionChanged += (_, _) =>
        {
            if (loadingChoices || _loading || selection.SelectedItem is not GlobalSkinChoice choice) return;
            Edit(DraftSkin() with { SkinId = choice.Id });
            Preview();
        };

        Toggle(category, "Apply global skin to Automation dialogs", "Use the selected mode for dialogs and export filter settings.",
            "AutomationGlobalSkinDialogs", settings => settings.AutomationWorkspace?.GlobalSkin.ApplyToDialogs == true,
            (settings, value) => settings with
            {
                AutomationWorkspace = (settings.AutomationWorkspace ?? new()) with
                {
                    GlobalSkin = (settings.AutomationWorkspace?.GlobalSkin ?? defaultSkin) with { ApplyToDialogs = value }
                }
            }, defaults);
        Add(category, "Skin preview", "Preview the selected skin on a normal action and a hovered submenu.", preview, () => { }, () => { }, fullWidth: true);
        Add(category, "Appearance files", "The list refreshes when a skin is added, changed or removed.", actions, () => { }, () => { }, fullWidth: true);
        void SettingsCatalogChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs change)
        {
            if (change.PropertyName == nameof(MainWindowViewModel.GlobalAutomationSkins)) RefreshChoices();
        }
        _model.PropertyChanged += SettingsCatalogChanged;
        Closed += (_, _) => _model.PropertyChanged -= SettingsCatalogChanged;
    }
}
