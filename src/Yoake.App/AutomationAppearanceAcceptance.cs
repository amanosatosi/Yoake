using System.Diagnostics;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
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
            await VerifyScriptDialog(folder);
            await VerifyLayout(menu, folder);
            options.FinishVerification("PASS: packaged native Automation menu, built-in and external skin previews, scoped Lua dialog coloring and layout apply/cancel.\n" +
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

    private async Task VerifyScriptDialog(string folder)
    {
        var document = model.Tabs.Single(tab => tab.IsActive).Id;
        var path = Path.Combine(folder, "appearance-preview.lua");
        File.WriteAllText(path, """
            script_name = 'Appearance acceptance'
            if yoake and yoake.menu then
              assert(yoake.menu.set_style({
                dialog = { background = '#203530', foreground = '#F6F9F5', input = '#132722',
                  border = '#537C72', focus = '#94CBBA' }
              }))
            end
            aegisub.register_macro('Appearance acceptance dialog', '', function()
              local ok, values = aegisub.dialog.display({
                { class='label', label='Timing preset', x=0, y=0 },
                { class='edit', name='name', text='Opening chorus', x=1, y=0 },
                { class='label', label='Lead-in (ms)', x=0, y=1 },
                { class='intedit', name='lead', value=120, min=0, max=500, x=1, y=1 },
                { class='checkbox', name='follow', label='Follow selection', value=true, width=2, x=0, y=2 }
              })
              assert(ok == false and values.name == 'Opening chorus' and values.lead == 120 and values.follow)
            end)
            """);
        var script = await model.LoadAutomationScriptAsync(path, document);
        Require(script.Error is null, "The appearance acceptance script failed to load: " + script.Error);
        var macro = model.AutomationMacros.Single(entry => entry.Name == "Appearance acceptance dialog");
        var running = model.Registry.InvokeAsync(macro.CommandId, new(document)).AsTask();
        var timer = Stopwatch.StartNew();
        AutomationDialog? dialog = null;
        while (dialog is null && !running.IsCompleted && timer.Elapsed < TimeSpan.FromSeconds(10))
        {
            await Task.Delay(15);
            dialog = desktop.Windows.OfType<AutomationDialog>().FirstOrDefault(candidate => candidate.IsVisible && candidate.Bounds.Height > 0);
        }
        Require(dialog is not null, "The styled Lua dialog did not open.");
        if (dialog is not null)
        {
            Require(dialog.Background is ISolidColorBrush color && color.Color == Color.Parse("#203530"), "The invocation's dialog theme was not applied.");
            Require(window.Background is not ISolidColorBrush main || main.Color != Color.Parse("#203530"), "The script theme reached the main window.");
            Require(dialog.Resources["ButtonForeground"] is ISolidColorBrush buttonText && buttonText.Color.R > 210,
                "The button text must remain light over a dark dialog surface.");
            var follow = Named<CheckBox>(dialog, "AutomationControl_follow");
            Require(follow.IsChecked == true && follow.Foreground is ISolidColorBrush checkText && checkText.Color.R > 210,
                "The checked label must remain light over the same dark dialog surface.");
            Capture(dialog, Path.Combine(folder, "automation-dialog.png"));
            Click(Button(dialog, "Cancel"));
        }
        Require(await running, "The styled Lua dialog did not return the expected cancellation values.");
    }

    private async Task VerifyLayout(MenuItem menu, string folder)
    {
        var stage = "opening the layout editor for cancellation";
        try
        {
            var initialLayout = model.AutomationPreferences.Layout;
            var existingEditors = desktop.Windows.OfType<AutomationLayoutWindow>().ToHashSet();
            var edit = model.Registry.InvokeAsync(CommandIds.AutomationLayout, new()).AsTask();
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Loaded);
            var first = desktop.Windows.OfType<AutomationLayoutWindow>()
                .Single(window => window.IsVisible && !existingEditors.Contains(window));
            Named<TextBox>(first, "AutomationLayoutGroupName").Text = "Cancelled group";
            Click(AutomationButton(first, "AutomationLayoutNewGroup"));
            Click(AutomationButton(first, "AutomationLayoutCancel"));
            Require(await edit && ReferenceEquals(initialLayout, model.AutomationPreferences.Layout), "Cancel must discard the layout draft.");

            const string groupName = "Karaoke Effects · Preview";
            stage = "opening the layout editor for apply";
            existingEditors = desktop.Windows.OfType<AutomationLayoutWindow>().ToHashSet();
            edit = model.Registry.InvokeAsync(CommandIds.AutomationLayout, new()).AsTask();
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Loaded);
            var editor = desktop.Windows.OfType<AutomationLayoutWindow>()
                .Single(window => window.IsVisible && !existingEditors.Contains(window));
            Named<TextBox>(editor, "AutomationLayoutGroupName").Text = groupName;
            Click(AutomationButton(editor, "AutomationLayoutNewGroup"));
            var list = Named<ListBox>(editor, "AutomationLayoutRows");
            list.SelectedItem = list.Items.OfType<ListBoxItem>().First(item => AutomationProperties.GetName(item) == "Apply karaoke template");
            var destinations = Named<ComboBox>(editor, "AutomationLayoutDestinations");
            destinations.SelectedItem = destinations.Items.Cast<object>().Single(item => Equals(item.ToString(), groupName));
            Click(AutomationButton(editor, "AutomationLayoutMove"));
            if (list.SelectedItem is { } selection) list.ScrollIntoView(selection);
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Loaded);
            Capture(editor, Path.Combine(folder, "automation-layout.png"));
            stage = "applying the layout draft";
            Click(AutomationButton(editor, "AutomationLayoutApply"));
            Require(await edit, "The layout command did not return after applying the draft.");
            var group = menu.Items.OfType<MenuItem>().Single(item => Equals(item.Header, groupName));
            Require(group.Items.OfType<MenuItem>().Any(item => Equals(item.Header, "Apply karaoke template") && item.Command is not null),
                "The layout must move the real macro command into the selected group.");
        }
        catch (Exception error)
        {
            throw new InvalidOperationException($"Layout acceptance failed while {stage}.", error);
        }
    }

    private static Button Button(Control root, string label) =>
        root.GetVisualDescendants().OfType<Button>().Single(button => Equals(button.Content, label));

    private static Button AutomationButton(Control root, string name) =>
        root.GetVisualDescendants().OfType<Button>().Single(button => button.Name == name);

    private static T Named<T>(Control root, string name) where T : Control =>
        root.GetVisualDescendants().OfType<T>().Single(control => control.Name == name);

    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));

    private static void Capture(Control control, string path)
    {
        var size = control.Bounds.Size;
        using var capture = new RenderTargetBitmap(new PixelSize((int)Math.Ceiling(size.Width), (int)Math.Ceiling(size.Height)), new Vector(96, 96));
        capture.Render(control);
        capture.Save(path, PngBitmapEncoderOptions.Default);
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
