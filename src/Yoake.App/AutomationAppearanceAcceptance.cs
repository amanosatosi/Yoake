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
using Yoake.Core.Automation;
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
            await VerifyGlobalSkins(menu, folder);
            options.FinishVerification("PASS: packaged native Automation menu, skin previews, scoped dialog coloring, layout apply/cancel and watched global skins.\n" +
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

    private async Task VerifyScriptDialog(string folder, string background = "#203530", string capture = "automation-dialog.png")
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
            Require(dialog.Background is ISolidColorBrush color && color.Color == Color.Parse(background), "The invocation's dialog theme was not applied.");
            Require(window.Background is not ISolidColorBrush main || main.Color != Color.Parse(background), "The script theme reached the main window.");
            Require(dialog.Resources["ButtonForeground"] is ISolidColorBrush buttonText && buttonText.Color.R > 210,
                "The button text must remain light over a dark dialog surface.");
            var follow = Named<CheckBox>(dialog, "AutomationControl_follow");
            Require(follow.IsChecked == true && follow.Foreground is ISolidColorBrush checkText && checkText.Color.R > 210,
                "The checked label must remain light over the same dark dialog surface.");
            Capture(dialog, Path.Combine(folder, capture));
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

    private async Task VerifyGlobalSkins(MenuItem menu, string folder)
    {
        const string id = "yoake.global-acceptance";
        const string name = "Global Acceptance";
        var original = Path.Combine(model.AutomationAppearanceDirectory, "acceptance-global.xml");
        var renamed = Path.Combine(model.AutomationAppearanceDirectory, "acceptance-global-renamed.xml");
        var before = model.AutomationPreferences.GlobalSkin;

        async Task<(OptionsWindow Window, Task<bool> Command)> OpenOptions()
        {
            var command = model.Registry.InvokeAsync(CommandIds.AppOptions, new()).AsTask();
            await Until(() => desktop.Windows.OfType<OptionsWindow>().Any(candidate => candidate.IsVisible), "Settings did not open.");
            var settings = desktop.Windows.OfType<OptionsWindow>().Single(candidate => candidate.IsVisible);
            settings.FindControl<ListBox>("OptionsCategories")!.SelectedItem = "Automation Appearance";
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Loaded);
            return (settings, command);
        }

        static void Select(OptionsWindow settings, string control, string label)
        {
            var choices = settings.FindControl<ComboBox>(control)!;
            choices.SelectedItem = choices.Items.Cast<object>().Single(item => item.ToString() == label);
        }

        string Skin(string foreground) => $"""
            <skin id="{id}" name="{name}"><target scope="global"/>
                <style foreground="{foreground}" background="#334264">
                    <hover background="#334264"/>
                    <dialog background="#202D47" input="#182238" foreground="#F7FAFF"/>
                </style>
            </skin>
            """;

        async Task CheckMenuColor(string expected)
        {
            menu.Open();
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Loaded);
            var action = menu.Items.OfType<MenuItem>().Single(item => Equals(item.Header, "Appearance acceptance dialog"));
            Require(action.Command is not null && action.GetVisualDescendants().OfType<TextBlock>().Any(label =>
                label.Text == "Appearance acceptance dialog" && label.Foreground is ISolidColorBrush brush && brush.Color == Color.Parse(expected)),
                "The Automation action did not use the selected global skin.");
            menu.Close();
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Loaded);
        }

        var (settings, command) = await OpenOptions();
        Directory.CreateDirectory(model.AutomationAppearanceDirectory);
        File.WriteAllText(original, Skin("#E1FEF9"));
        var selections = settings.FindControl<ComboBox>("AutomationGlobalSkinSelection")!;
        await Until(() => selections.Items.Cast<object>().Any(item => item.ToString() == name), "Settings did not discover the copied XML skin.");
        Select(settings, "AutomationGlobalSkinSelection", name);
        Select(settings, "AutomationGlobalSkinMode", "Override All");
        settings.FindControl<CheckBox>("AutomationGlobalSkinDialogs")!.IsChecked = true;
        Require(settings.FindControl<StackPanel>("AutomationGlobalSkinPreview")!.Children.Count == 2, "The selected skin was not previewed.");
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Loaded);
        Capture(settings, Path.Combine(folder, "automation-global-settings.png"));
        Click(settings.FindControl<Button>("OptionsCancel")!);
        Require(await command && model.AutomationPreferences.GlobalSkin == before, "Cancel changed the active global skin preferences.");

        (settings, command) = await OpenOptions();
        Select(settings, "AutomationGlobalSkinSelection", name);
        Select(settings, "AutomationGlobalSkinMode", "Override All");
        await Apply(dialogs: false);
        Click(settings.FindControl<Button>("OptionsCancel")!);
        Require(await command, "Settings did not close after Apply.");
        await CheckMenuColor("#E1FEF9");
        await VerifyScriptDialog(folder, capture: "automation-global-dialog-opt-out.png");

        (settings, command) = await OpenOptions();
        settings.FindControl<CheckBox>("AutomationGlobalSkinDialogs")!.IsChecked = true;
        await Apply(dialogs: true);
        Click(settings.FindControl<Button>("OptionsCancel")!);
        Require(await command, "Settings did not close after applying dialog colors.");
        await VerifyScriptDialog(folder, "#202D47", "automation-global-dialog.png");

        File.Move(original, renamed);
        await Until(() => model.GlobalAutomationSkins.Any(skin => skin.Id == id && skin.Path == renamed), "Renaming the selected skin did not refresh the catalog.");
        File.WriteAllText(renamed, Skin("#FBE1E5"));
        await Until(() => model.GlobalAutomationSkins.Any(skin => skin.Id == id && skin.Appearance.Style?.Normal.Foreground == "#FBE1E5"),
            "Editing the selected skin did not refresh the catalog.");
        await CheckMenuColor("#FBE1E5");
        File.Delete(renamed);
        await Until(() => model.GlobalAutomationSkins.All(skin => skin.Id != id), "Deleting the selected skin did not refresh the catalog.");
        Require(model.AutomationPreferences.GlobalSkin.SkinId == id, "A missing skin changed the saved stable ID.");
        await VerifyScriptDialog(folder, capture: "automation-global-dialog-fallback.png");

        async Task Apply(bool dialogs)
        {
            Click(settings.FindControl<Button>("OptionsApply")!);
            await Until(() => settings.IsEnabled && model.AutomationPreferences.GlobalSkin ==
                new AutomationGlobalSkinPreferences(AutomationGlobalSkinMode.OverrideAll, id, dialogs), "Apply did not save the global appearance preferences.");
        }
    }

    private static async Task Until(Func<bool> condition, string message)
    {
        var elapsed = Stopwatch.StartNew();
        while (!condition() && elapsed.Elapsed < TimeSpan.FromSeconds(10)) await Task.Delay(15);
        Require(condition(), message);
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
