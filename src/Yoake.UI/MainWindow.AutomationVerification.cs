using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Yoake.Core.Automation;
using Yoake.UI.Controls;

namespace Yoake.UI;

public partial class MainWindow
{
    public string CaptureAutomationAppearanceVerification(string folder)
    {
        Directory.CreateDirectory(folder);
        var defaults = new StackPanel { Margin = new Thickness(10), Spacing = 5 };
        defaults.Children.Add(Line("Direct action", "Expandable submenu"));
        var preparation = Stopwatch.StartNew();
        foreach (var compatibility in Enum.GetValues<AutomationCompatibility>())
        {
            defaults.Children.Add(new TextBlock { Text = compatibility.DisplayName(), Foreground = Brushes.White, Margin = new Thickness(0, 5, 0, 0) });
            var direct = new AutomationMenuAppearance(compatibility, "Apply effect", false, null, null);
            var submenu = new AutomationMenuAppearance(compatibility, "Timing tools", true, null, null);
            foreach (var state in new[] { AutomationVisualState.Normal, AutomationVisualState.Hover })
                defaults.Children.Add(Line(new AutomationMenuRow("Apply effect", direct, false, true, previewState: state),
                    new AutomationMenuRow("Timing tools", submenu, true, true, previewState: state)));
        }

        var bundled = new StackPanel { Margin = new Thickness(10), Spacing = 8 };
        var skins = _model?.BundledAutomationSkins ?? [];
        if (skins.Count != 3) throw new InvalidOperationException($"Expected three packaged KFX skins; found {skins.Count}.");
        foreach (var skin in skins)
        {
            var title = skin.Id switch
            {
                "yoake.hex-engine" => "0x539's Templater",
                "yoake.acoustic-signature" => "Apply karaoke template (modded)",
                "yoake.emerald-alchemy" => "Kara Effector 3.6",
                _ => throw new InvalidOperationException($"Unexpected bundled skin '{skin.Id}'.")
            };
            var skinAppearance = new AutomationMenuAppearance(AutomationCompatibility.Aegisub322, title, false, null, skin.Appearance,
                error => throw new InvalidOperationException($"Could not prepare '{skin.Name}'.", error));
            bundled.Children.Add(new TextBlock { Text = skin.Name, Foreground = Brushes.White });
            bundled.Children.Add(new AutomationMenuRow(title, skinAppearance, false, true));
        }
        preparation.Stop();
        var layout = Stopwatch.StartNew();
        var defaultRoot = Layout(defaults, 750);
        var bundledRoot = Layout(bundled, 430);
        layout.Stop();
        foreach (var scale in new[] { 1d, 1.5 })
        {
            var percent = (int)(scale * 100);
            Save(defaultRoot, $"automation-defaults-{percent}.png", scale);
            Save(bundledRoot, $"automation-kfx-{percent}.png", scale);
        }
        return FormattableString.Invariant($"preview_resource_preparation_ms={preparation.Elapsed.TotalMilliseconds:F3}\npreview_layout_ms={layout.Elapsed.TotalMilliseconds:F3}");

        static Grid Line(object left, object right)
        {
            var columns = new Grid { ColumnDefinitions = new ColumnDefinitions("360,360"), ColumnSpacing = 10 };
            Add(left, 0); Add(right, 1);
            return columns;

            void Add(object value, int column)
            {
                var control = value as Control ?? new TextBlock { Text = (string)value, Foreground = Brushes.LightGray };
                Grid.SetColumn(control, column);
                columns.Children.Add(control);
            }
        }

        static Border Layout(Panel panel, double width)
        {
            var root = new Border { Child = panel, Background = new SolidColorBrush(Color.Parse("#242529")) };
            root.Measure(new Size(width, double.PositiveInfinity));
            root.Arrange(new Rect(0, 0, width, root.DesiredSize.Height));
            return root;
        }

        void Save(Control control, string name, double scale)
        {
            var size = control.Bounds.Size;
            using var bitmap = new RenderTargetBitmap(new PixelSize((int)Math.Ceiling(size.Width * scale), (int)Math.Ceiling(size.Height * scale)),
                new Vector(96 * scale, 96 * scale));
            bitmap.Render(control);
            bitmap.Save(Path.Combine(folder, name), PngBitmapEncoderOptions.Default);
        }
    }
}
