using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Styling;
using Avalonia.VisualTree;
using Yoake.Core.Automation;

namespace Yoake.UI.Controls;

internal static class AutomationDialogStyling
{
    public static void Attach(Control scope, AutomationDialogAppearance? appearance, Action<IBrush?> setBackground)
    {
        if (appearance is null) return;
        List<string> installed = [];
        scope.ActualThemeVariantChanged += (_, _) => Apply();
        scope.AttachedToVisualTree += (_, _) => Apply();
        Apply();

        void Apply()
        {
            foreach (var key in installed) scope.Resources.Remove(key);
            installed.Clear();
            scope.ClearValue(TextElement.ForegroundProperty);
            setBackground(null);
            if (scope.GetPlatformSettings()?.GetColorValues().ContrastPreference == ColorContrastPreference.High)
                return;
            var light = scope.ActualThemeVariant == ThemeVariant.Light;
            var colors = light ? appearance.Light : appearance.Dark;
            if (colors is null) return;
            var fallback = light ? Colors.White : Color.Parse("#202329");
            var surface = colors.Background is { } surfaceColor ? Color.Parse(surfaceColor) : fallback;
            var foreground = Foreground(colors.Background);
            if (colors.Background is { } background) setBackground(new SolidColorBrush(Color.Parse(background)));
            if (colors.Background is not null || colors.Foreground is not null)
            {
                scope.SetValue(TextElement.ForegroundProperty, foreground);
                var disabled = new SolidColorBrush(foreground.Color, .65);
                foreach (var state in new[] { "Unchecked", "Checked", "Indeterminate" })
                {
                    var key = "CheckBoxForeground" + state;
                    SetBrush(foreground, key, key + "PointerOver", key + "Pressed");
                    SetBrush(disabled, key + "Disabled");
                }
            }

            Set(colors.Input, "TextControlBackground", "TextControlBackgroundFocused", "ComboBoxBackground", "ComboBoxDropDownBackground",
                "NumericUpDownBackground", "CheckBoxCheckBackgroundFillUnchecked");
            if (colors.Foreground is not null || colors.Input is not null || colors.Background is not null)
                SetBrush(Foreground(colors.Input), "TextControlForeground", "TextControlForegroundFocused", "TextControlForegroundPointerOver",
                    "ComboBoxForeground", "NumericUpDownForeground");
            Set(colors.Button, "ButtonBackground", "ButtonBackgroundPressed");
            if (colors.Foreground is not null || colors.Button is not null || colors.Background is not null)
                SetBrush(Foreground(colors.Button), "ButtonForeground", "ButtonForegroundPressed");
            Set(colors.Border, "TextControlBorderBrush", "TextControlBorderBrushPointerOver", "ButtonBorderBrush", "ButtonBorderBrushPointerOver",
                "ComboBoxBorderBrush", "NumericUpDownBorderBrush", "CheckBoxCheckBackgroundStrokeUnchecked");
            Set(colors.Focus, "TextControlBorderBrushFocused", "ComboBoxBorderBrushFocused", "SystemControlFocusVisualPrimaryBrush");
            Set(colors.Hover, "ButtonBackgroundPointerOver", "TextControlBackgroundPointerOver", "ComboBoxBackgroundPointerOver",
                "CheckBoxCheckBackgroundFillUncheckedPointerOver");
            if (colors.Foreground is not null || colors.Hover is not null || colors.Background is not null)
            {
                SetBrush(Foreground(colors.Hover ?? colors.Button), "ButtonForegroundPointerOver");
                SetBrush(Foreground(colors.Hover ?? colors.Input), "ComboBoxForegroundPointerOver", "TextControlForegroundPointerOver");
            }
            Set(colors.Disabled, "ButtonBackgroundDisabled", "TextControlBackgroundDisabled", "ComboBoxBackgroundDisabled",
                "CheckBoxCheckBackgroundFillUncheckedDisabled");
            Set(colors.Accent, "TextControlSelectionHighlightColor", "CheckBoxCheckBackgroundFillChecked", "SliderTrackValueFill",
                "SliderThumbBackground", "AccentButtonBackground");
            if (colors.Accent is not null) SetBrush(Foreground(colors.Accent), "AccentButtonForeground");

            SolidColorBrush Foreground(string? background) => AutomationMenuDrawing.LegibleForeground(
                colors.Foreground ?? (light ? "#202329" : "#F4F0F4"),
                background is { } color ? AutomationPaint.Solid(color) : null, surface);
        }

        void Set(string? value, params string[] keys)
        {
            if (value is not null) SetBrush(new SolidColorBrush(Color.Parse(value)), keys);
        }

        void SetBrush(IBrush brush, params string[] keys)
        {
            foreach (var key in keys)
            {
                scope.Resources[key] = brush;
                installed.Add(key);
            }
        }
    }
}
