using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Yoake.Core.Settings;
using Yoake.Core.Subtitles;
using Yoake.UI.Controls;
using Yoake.UI.Services;

namespace Yoake.UI;

public sealed partial class OptionsWindow
{
    private bool _editDarkPalette;

    private void AddColorPreferences()
    {
        const string page = "Appearance/Colors";
        var variant = new ComboBox { Name = "OptionsColorScheme", ItemsSource = new[] { "Light", "Dark" }, SelectedIndex = 0 };
        Add(page, "Palette to edit", "Edit either palette independently. Change the active theme on the Themes page to see it applied.",
            variant, () => { }, () => { }, allowReset: false);
        variant.SelectionChanged += (_, _) => { _editDarkPalette = variant.SelectedIndex == 1; Reload(); };
        foreach (var group in ThemeColorCatalog.Roles.GroupBy(role => role.Group))
        {
            var roles = group.ToArray();
            var reset = new Button { Content = "Reset " + group.Key.ToLowerInvariant() };
            reset.Click += (_, _) =>
            {
                _draft = _draft with { ThemeColors = (_draft.ThemeColors ?? [])
                    .Where(entry => entry.Dark != _editDarkPalette || !roles.Any(role => role.Key == entry.Key)).ToArray() };
                Reload();
            };
            foreach (var role in roles)
            {
                var swatch = new Border { Width = 24, Height = 14, BorderBrush = Brushes.Gray, BorderThickness = new Thickness(1) };
                var code = new TextBlock { VerticalAlignment = VerticalAlignment.Center };
                var button = new Button { Name = "OptionsColor" + role.Key, HorizontalAlignment = HorizontalAlignment.Left,
                    Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 7, Children = { swatch, code } } };
                var resetColor = new Button { Content = "↶", MinWidth = 24, Padding = new Thickness(3), VerticalAlignment = VerticalAlignment.Center };
                ToolTip.SetTip(resetColor, "Reset " + role.Label);
                Avalonia.Automation.AutomationProperties.SetName(resetColor, "Reset " + role.Label);
                var editor = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, Children = { button, resetColor } };
                Register(button);
                Avalonia.Automation.AutomationProperties.SetName(button, "Change " + role.Label);
                void Reset()
                {
                    _draft = _draft with { ThemeColors = (_draft.ThemeColors ?? [])
                        .Where(entry => entry.Key != role.Key || entry.Dark != _editDarkPalette).ToArray() };
                }
                Color EffectiveColor() => (_draft.ThemeColors ?? []).FirstOrDefault(entry => entry.Dark == _editDarkPalette && entry.Key == role.Key) is { } entry
                    ? Color.Parse(entry.Color) : _model.DefaultSettingsColor(role, _editDarkPalette);
                void ReloadSwatch()
                {
                    var color = EffectiveColor();
                    swatch.Background = new SolidColorBrush(color);
                    code.Text = color.A == 255 ? $"#{color.R:X2}{color.G:X2}{color.B:X2}" : $"#{color.A:X2}{color.R:X2}{color.G:X2}{color.B:X2}";
                }
                resetColor.Click += (_, _) => { Reset(); ReloadSwatch(); PreviewAppearance(); };
                button.Click += async (_, _) =>
                {
                    try
                    {
                        var old = EffectiveColor();
                        if (await new AssColorDialog(new AssColor(old.R, old.G, old.B, (byte)(255 - old.A)), _model.RecentColorsPath)
                            .ShowDialog<AssColor?>(this) is not { } color || _closed) return;
                        var current = Color.FromArgb((byte)(255 - color.Transparency), color.Red, color.Green, color.Blue);
                        if (current == old) return;
                        Reset();
                        if (current != _model.DefaultSettingsColor(role, _editDarkPalette))
                            _draft = _draft with { ThemeColors = (_draft.ThemeColors ?? [])
                                .Append(new ThemeColorPreference(role.Key, _editDarkPalette, $"#{current.A:X2}{current.R:X2}{current.G:X2}{current.B:X2}")).ToArray() };
                        ReloadSwatch();
                        PreviewAppearance();
                    }
                    catch (Exception error) { _model.Registry.ReportFailure("settings/colors", error); _status.Text = error.Message; }
                };
                void ResetBoth()
                { _draft = _draft with { ThemeColors = (_draft.ThemeColors ?? []).Where(entry => entry.Key != role.Key).ToArray() }; }
                Add(page, role.Label, "Customize the " + group.Key.ToLowerInvariant() + " color in the selected palette.",
                    editor, ReloadSwatch, ResetBoth, sectionName: group.Key, focusTarget: button);
            }
            Add(page, "Section defaults", "Reset the selected palette's " + group.Key.ToLowerInvariant() + " colors.", reset,
                () => { }, () => { }, sectionName: group.Key);
        }
    }
}
