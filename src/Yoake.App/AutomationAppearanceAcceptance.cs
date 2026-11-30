using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Yoake.Core.Commands;
using Yoake.Core.Logging;
using Yoake.UI;
using Yoake.UI.Controls;
using Yoake.UI.ViewModels;

namespace Yoake.App;

internal sealed class AutomationAppearanceAcceptance(IClassicDesktopStyleApplicationLifetime desktop, MainWindow window,
    MainWindowViewModel model, StartupOptions options)
{
    public void Start() => window.Loaded += async (_, _) =>
    {
        try
        {
            options.MarkStartupVerified();
            var deadline = Stopwatch.StartNew();
            while ((model.IsAutomationScanning || model.AutomationMacros.Count == 0) && deadline.Elapsed < TimeSpan.FromSeconds(25))
                await Task.Delay(15);
            Require(!model.IsAutomationScanning && model.AutomationMacros.Count > 0, "Packaged autoload did not produce Automation macros.");
            var menu = window.FindControl<MenuItem>("AutomationMacroMenu")!;
            var records = new List<string>();
            for (var iteration = 0; iteration < 6; iteration++)
            {
                var elapsed = Stopwatch.StartNew();
                menu.Open();
                await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Loaded);
                var styled = menu.Items.OfType<MenuItem>().First(item => item.Command is not null && item.Header as string is
                    not ("Automation Manager…" or "Rescan autoload" or "Customize Layout…"));
                Require(styled.GetVisualDescendants().OfType<TextBlock>().Any(), "The actual Automation popup did not realize its row.");
                records.Add(FormattableString.Invariant($"menu_open_{iteration}_ms={elapsed.Elapsed.TotalMilliseconds:F3}"));
                menu.Close();
                await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Loaded);
            }

            var report = options.VerificationReport!;
            var folder = Path.GetDirectoryName(report)!;
            records.Add(window.CaptureAutomationAppearanceVerification(folder));
            using var capture = new Avalonia.Media.Imaging.RenderTargetBitmap(new Avalonia.PixelSize(370, 200), new Avalonia.Vector(96, 96));
            var dialog = new AutomationDialog(new([new Yoake.Core.Automation.AutomationLine { ["class"] = "edit", ["name"] = "preview" }], null, null)
            {
                Appearance = new(new(Background: "#203530", Foreground: "#F6F9F5", Input: "#132722"),
                    new(Background: "#203530", Foreground: "#F6F9F5", Input: "#132722"))
            });
            var shown = dialog.ShowDialog(window);
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Loaded);
            Require(dialog.Background is ISolidColorBrush color && color.Color == Color.Parse("#203530"), "The invocation's dialog theme was not applied.");
            Require(window.Background is not ISolidColorBrush main || main.Color != Color.Parse("#203530"), "The script theme reached the main window.");
            capture.Render(dialog);
            capture.Save(Path.Combine(folder, "automation-dialog.png"), Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
            dialog.Close();
            await shown;
            var layout = model.Registry.InvokeAsync(CommandIds.AutomationLayout, new()).AsTask();
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Loaded);
            var editor = desktop.Windows.OfType<AutomationLayoutWindow>().Single();
            Require(editor.IsVisible, "The layout command did not open its native editor.");
            editor.Close();
            Require(await layout, "The layout command did not return after cancellation.");
            options.FinishVerification("PASS: packaged native Automation menu, built-in and external skin previews, scoped dialog coloring and layout entry point.\n" +
                string.Join('\n', records) + "\n");
            StartupDiagnostics.Complete();
            desktop.Shutdown(0);
        }
        catch (Exception error)
        {
            options.FinishVerification("FAIL\n" + error + "\n");
            desktop.Shutdown(1);
        }
    };

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
