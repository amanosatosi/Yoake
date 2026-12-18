using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Yoake.Core.Commands;
using Yoake.Core.Hotkeys;
using Yoake.UI;
using Yoake.UI.Controls;
using Yoake.UI.ViewModels;
using KeyModifiers = Avalonia.Input.KeyModifiers;

namespace Yoake.App;

internal sealed class ContextHelpAcceptance(IClassicDesktopStyleApplicationLifetime desktop, MainWindow window,
    MainWindowViewModel model, StartupOptions options)
{
    private readonly Pointer _mouse = new(701, PointerType.Mouse, true);

    public void Start() => window.Loaded += async (_, _) =>
    {
        try
        {
            await Layout();
            options.MarkStartupVerified();
            options.BeginAcceptancePhase("contextual help controls and pointer routing", 30);
            await Verify();
            options.FinishVerification("PASS: packaged contextual help key repeat, introduction, cursor, click suppression, dismissal, current bindings, grid/audio/video hit testing, Settings and deactivation.");
            desktop.Shutdown(0);
        }
        catch (Exception error)
        {
            options.FinishVerification("FAIL: " + error);
            desktop.Shutdown(1);
        }
    };

    private async Task Verify()
    {
        var button = window.FindControl<Button>("NewDocumentTab")!;
        var oldCursor = button.Cursor;
        var count = model.Tabs.Count;
        KeyEvent(button, Key.F1);
        Move(button, Center(button));
        Require(button.Cursor?.ToString() == StandardCursorType.Help.ToString(), "Holding F1 must show the Help cursor.");
        for (var i = 0; i < 8; i++) KeyEvent(button, Key.F1);
        Require(Help(window).Length == 0, "Repeated F1 down events must not display a popup.");
        KeyEvent(button, Key.F1, up: true);
        Require(Help(window).Single().Contains("Hold F1 and left-click", StringComparison.Ordinal) && button.Cursor == oldCursor,
            "F1 alone must show one introduction and restore the control cursor.");
        KeyEvent(button, Key.F1, up: true);
        Require(Help(window).Length == 1, "An unmatched key up must not create another notification.");
        await Layout();
        var introduction = RequireVisibleCard(window, "ContextHelpIntroduction");
        Require(KeyEvent(button, Key.Escape) && Help(window).Length == 0, "Escape must dismiss the introduction.");
        Require(introduction.Parent is null && introduction.Child is null,
            "Closing the introduction must release its logical parent and content.");

        model.HotkeyProfile.Set(HotkeyContext.Default, CommandIds.SubtitleNew, ["Ctrl-Alt-K"]);
        KeyEvent(button, Key.F1);
        Require(Press(button, Center(button)), "F1 must suppress the button's left press.");
        KeyEvent(button, Key.F1, up: true);
        Require(Release(button, Center(button)), "The left release must stay suppressed after F1 is released.");
        await Layout();
        var cardPopup = RequireVisibleCard(window, "ContextHelpCard");
        var help = Help(window);
        Require(help.FirstOrDefault() == "New subtitle tab" && help.Any(text => text.Contains("Ctrl-Alt-K", StringComparison.Ordinal)) &&
            help.All(text => !text.Contains("Ctrl-N", StringComparison.Ordinal)) && model.Tabs.Count == count,
            "Button help must display the customized binding and leave the document count unchanged.");
        var grid = window.FindControl<Grid>("ColumnHeader")!;
        var row = window.GetVisualDescendants().OfType<Grid>().First(element => Equals(element.Tag, "SubtitleRow") && element.Bounds.Width > 0);
        Click(row, new Point(row.ColumnDefinitions[0].ActualWidth + 12, row.Bounds.Height / 2));
        Require(Help(window).Length == 0, "An outside click must dismiss the card.");
        Require(cardPopup.Parent is null && cardPopup.Child is null,
            "Closing the contextual card must release its logical parent and content.");
        var layer = row.Children.OfType<TextBlock>().Single(cell => Grid.GetColumn(cell) == 1);
        Inspect(layer, Center(layer), "Layer");
        var start = grid.Children.OfType<TextBlock>().Single(cell => Grid.GetColumn(cell) == 2);
        Inspect(start, Center(start), "Start");
        KeyEvent(grid, Key.Escape);

        var file = window.FindControl<MenuItem>("FileMenu")!;
        file.IsSubMenuOpen = true;
        await Layout();
        var newMenu = window.FindControl<MenuItem>("NewMenu")!;
        Inspect(newMenu, Center(newMenu), "New subtitle tab");
        Require(file.IsSubMenuOpen && model.Tabs.Count == count, "Inspecting a menu item must leave its menu open without invoking it.");
        KeyEvent(newMenu, Key.Escape);
        file.IsSubMenuOpen = false;

        options.BeginAcceptancePhase("contextual help media and Settings", 40);
        AcceptanceUiContract.SetMediaFixtureLayout(model.ActiveEditor!);
        Require(await model.OpenMediaAsync(Path.Combine(options.VerificationMedia!, "av.avi")), "Load packaged audio/video fixture.");
        await Layout();
        var audio = window.FindControl<AudioWaveformControl>("AudioDisplay")!;
        var overlay = window.FindControl<VisualOverlayControl>("VisualOverlay")!;
        Require(audio.IsEffectivelyVisible && overlay.IsEffectivelyVisible, "Audio and video must both be visible.");
        var time = model.CurrentTimeSeconds;
        Inspect(audio, new Point(audio.Bounds.Width / 2, 6), "Audio time ruler");
        Inspect(audio, Center(audio), "Audio display");
        Inspect(overlay, Center(overlay), "Crosshair");
        Require(time == model.CurrentTimeSeconds && !model.HasGesture, "Help must not seek media or start an edit gesture.");
        KeyEvent(overlay, Key.Escape);
        Require(Help(window).Length == 0, "Escape must dismiss the preview card.");

        window.Activate();
        await Layout();
        KeyEvent(button, Key.F1);
        Move(button, Center(button));
        var deactivated = false;
        window.Deactivated += (_, _) => deactivated = true;
        var opening = window.ShowOptionsAsync(model);
        var settings = window.OwnedWindows.OfType<OptionsWindow>().Single();
        try
        {
            await Layout();
            Require(deactivated && settings.IsActive, "Opening Settings must deactivate the main window.");
            var search = settings.GetVisualDescendants().OfType<TextBox>().Single(control => control.Name == "OptionsSearch");
            KeyEvent(search, Key.F1, up: true);
            Require(Help(settings).Length == 0 && button.Cursor == oldCursor, "Focus loss must clear the held key and cursor.");
            Inspect(search, Center(search), "Search settings");
            settings.SelectSettingsPage("Audio/Timing");
            await Layout();
            var nearest = settings.GetVisualDescendants().OfType<CheckBox>().Single(control => control.Name == "AudioDragNearestMarker");
            var initial = nearest.IsChecked;
            Inspect(nearest, new Point(14, nearest.Bounds.Height / 2), "Adjust the nearest marker");
            Require(nearest.IsChecked == initial, "Inspecting a setting must leave its value unchanged.");
            var apply = settings.GetVisualDescendants().OfType<Button>().Single(control => control.Name == "OptionsOk");
            Inspect(apply, Center(apply), "Save and close Settings");
            Require(settings.IsVisible, "Inspecting a dialog button must leave the dialog open.");
        }
        finally
        {
            settings.Close();
            await opening;
        }
    }

    private void Inspect(Control target, Point point, string title)
    {
        Require(KeyEvent(target, Key.F1), "Inspect could not start for " + title);
        Require(Press(target, point) && Release(target, point), "Inspect did not suppress both events for " + title);
        KeyEvent(target, Key.F1, up: true);
        var text = Help(TopLevel.GetTopLevel(target)!);
        Require(text.FirstOrDefault() == title, $"Expected help for {title}. Got {string.Join(" / ", text)}");
    }

    private static Avalonia.Controls.Primitives.Popup RequireVisibleCard(TopLevel root, string name)
    {
        var popup = root.OpenedPopups.Single(item => item.Child?.Name == name);
        var card = (Border)popup.Child!;
        Require(ReferenceEquals(popup.Parent, root), $"{name}: popup must have the active root as its logical parent.");
        Require(card.IsEffectivelyVisible && card.Bounds.Width > 0 && card.Bounds.Height > 0 &&
            TopLevel.GetTopLevel(card) is not null,
            $"{name}: help must actually be laid out in a visible popup, not just registered. " +
            $"Visible={card.IsEffectivelyVisible}; bounds={card.Bounds}; visual root={TopLevel.GetTopLevel(card)?.GetType().Name ?? "none"}.");
        return popup;
    }

    private static string[] Help(TopLevel root) => root.OpenedPopups
        .Select(popup => popup.Child)
        .Where(child => child?.Name is "ContextHelpCard" or "ContextHelpIntroduction")
        .OfType<Border>()
        .Select(border => (border.Child as ScrollViewer)?.Content)
        .OfType<StackPanel>()
        .SelectMany(panel => panel.Children.OfType<TextBlock>())
        .Select(block => block.Text ?? "").ToArray();

    private static Point Center(Control control) => new(control.Bounds.Width / 2, control.Bounds.Height / 2);
    private static async Task Layout() => await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);

    private static bool KeyEvent(Control target, Key key, bool up = false)
    {
        var args = new KeyEventArgs { RoutedEvent = up ? InputElement.KeyUpEvent : InputElement.KeyDownEvent, Key = key, Source = target };
        target.RaiseEvent(args);
        return args.Handled;
    }

    private void Click(Control target, Point point)
    {
        Press(target, point);
        Release(target, point);
    }

    private void Move(Control target, Point point)
    {
        var root = TopLevel.GetTopLevel(target)!;
        target.RaiseEvent(new PointerEventArgs(InputElement.PointerMovedEvent, target, _mouse, root,
            target.TranslatePoint(point, root)!.Value, 0, new(RawInputModifiers.None, PointerUpdateKind.Other), KeyModifiers.None));
    }

    private bool Press(Control target, Point point)
    {
        var root = TopLevel.GetTopLevel(target)!;
        var args = new PointerPressedEventArgs(target, _mouse, root, target.TranslatePoint(point, root)!.Value, 0,
            new(RawInputModifiers.LeftMouseButton, PointerUpdateKind.LeftButtonPressed), KeyModifiers.None);
        target.RaiseEvent(args);
        return args.Handled;
    }

    private bool Release(Control target, Point point)
    {
        var root = TopLevel.GetTopLevel(target)!;
        var args = new PointerReleasedEventArgs(target, _mouse, root, target.TranslatePoint(point, root)!.Value, 0,
            new(RawInputModifiers.None, PointerUpdateKind.LeftButtonReleased), KeyModifiers.None, MouseButton.Left);
        target.RaiseEvent(args);
        return args.Handled;
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
