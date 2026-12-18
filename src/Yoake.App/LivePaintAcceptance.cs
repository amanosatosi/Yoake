using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Yoake.Core.Commands;
using Yoake.Core.Media;
using Yoake.Core.Subtitles;
using Yoake.UI;
using Yoake.UI.Commands;
using Yoake.UI.Controls;
using Yoake.UI.ViewModels;

namespace Yoake.App;

internal sealed class LivePaintAcceptance(IClassicDesktopStyleApplicationLifetime desktop, MainWindow window,
    MainWindowViewModel model, StartupOptions options)
{
    private string _stage = "starting";

    public void Start() => window.Opened += async (_, _) =>
    {
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
        options.MarkStartupVerified();
        try
        {
            await VerifyAsync().WaitAsync(TimeSpan.FromSeconds(75));
            options.FinishVerification("PASS: packaged live color in edit box, grid and video pixels, all channels and alpha, Escape and one-step undo/redo, raw Apply checkpoint, and nested Mangetsu and VSFilterMod gradient previews and cancellation.");
            desktop.Shutdown(0);
        }
        catch (Exception error)
        {
            options.FinishVerification($"FAIL: {_stage}: {error}");
            desktop.Shutdown(1);
        }
    };

    private async Task VerifyAsync()
    {
        _stage = "open fixture and render original subtitle";
        var output = Path.GetDirectoryName(options.VerificationReport!)!;
        var path = Path.Combine(output, "live-paint.ass");
        const string original = @"{\an5\pos(192,144)\fs38\bord0\shad0\1c&HFFFFFF&}LIVE 日本語\Nမြန်မာ";
        var fixture = AssDocument.CreateEmpty();
        new SubtitleEditor(fixture).SetScriptInfo(new Dictionary<string, string> { ["PlayResX"] = "384", ["PlayResY"] = "288" });
        File.WriteAllText(path, fixture.Serialize() + "Dialogue: 0,0:00:00.00,0:00:05.00,Default,,0,0,0,," + original + "\n");
        Require(model.OpenSubtitle(path), "Open the live paint fixture.");
        var dummy = new DummyVideoOptions { Width = 640, Height = 480, FrameCount = 120, Color = new(24, 24, 24, 0) };
        Require(await model.Registry.InvokeAsync("video/open/dummy", new(model.ActiveDocumentId), dummy), "Open video.");
        await model.SeekPlaybackAsync(0);
        await Wait(() => model.VideoFrame is not null && model.DisplayedPreviewRevision == model.PreviewRevision,
            "The initial subtitle frame did not render.");
        Require(Pixels(model.VideoFrame!, (r, g, b) => r > 210 && g > 210 && b > 210) > 30, "The original subtitle is visibly white.");
        var editor = window.FindControl<AssTextBox>("SubtitleText")!;
        var line = model.SelectedEvent!;
        var source = model.ActiveEditor!.Document.Serialize();
        int caret = original.IndexOf("LIVE", StringComparison.Ordinal);
        void SelectCaret(int offset)
        {
            editor.CaretIndex = editor.SelectionStart = editor.SelectionEnd = editor.DisplayIndex(offset);
        }
        SelectCaret(caret);
        _stage = "primary color live preview";
        var edit = Invoke(CommandIds.FormatPrimary);
        var dialog = await Picker(window);
        var exact = Find<TextBox>(dialog, "AssHex");
        Require(exact.Focus(), "The color dialog owns keyboard focus.");
        exact.Text = "&H000000FF";
        await Wait(() => editor.SourceText.Contains(@"\1c&H0000FF&", StringComparison.Ordinal) &&
            line.DisplayText.Contains(@"\1c&H0000FF&", StringComparison.Ordinal) &&
            model.VideoFrame is { } frame && model.DisplayedPreviewRevision == model.PreviewRevision &&
            Pixels(frame, (r, g, b) => r > 150 && g < 80 && b < 80) > 30,
            "Red text must be visible in the edit box, grid and video before OK.");
        Require(dialog.IsVisible && dialog.FocusManager?.GetFocusedElement() == exact, "Live color retains dialog focus.");
        Require(model.ActiveEditor.Document.Serialize() == source, "The document still holds the accepted source.");
        model.VideoFrame!.Save(Path.Combine(output, "red-video-before-ok.png"));
        Capture(dialog, Path.Combine(output, "primary-picker-before-ok.png"));
        foreach (var value in new[] { "&H2000FF00", "&H20FF0000", "&H400000FF" })
        {
            exact.Text = value;
            await Layout();
            Require(editor.SourceText.Split(@"\1c", StringSplitOptions.None).Length == 2, "The picker replaces the same primary override.");
        }
        Require(editor.SourceText.Contains(@"\1a&H40&", StringComparison.Ordinal), "The subtitle previews ASS alpha.");
        _stage = "accept primary color and verify undo/redo";
        PressColor(dialog, "color/accept");
        Require(await edit.WaitAsync(TimeSpan.FromSeconds(15)), "Accept the live color.");
        var accepted = line.Text;
        Require(await Invoke(CommandIds.EditUndo) && line.Text == original, "Undo rolls back the full picker session.");
        Require(await Invoke(CommandIds.EditRedo) && line.Text == accepted, "Redo restores the final color and alpha.");
        Require(await Invoke(CommandIds.EditUndo), "Restore the white fixture for cancellation checks.");
        await Layout();
        foreach (var (command, channel) in new[] { (CommandIds.FormatSecondary, 2), (CommandIds.FormatOutline, 3), (CommandIds.FormatShadow, 4) })
        {
            _stage = $"channel {channel} live preview and Escape cancellation";
            SelectCaret(caret);
            edit = Invoke(command);
            dialog = await Picker(window);
            var hex = Find<TextBox>(dialog, "AssHex");
            hex.Text = "&H22775533";
            await Layout();
            Require(editor.SourceText.Contains($"\\{channel}c&H775533&", StringComparison.Ordinal) &&
                line.DisplayText.Contains($"\\{channel}a&H22&", StringComparison.Ordinal), $"Channel {channel} previews RGB and alpha.");
            hex.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape, Source = hex });
            Require(await edit.WaitAsync(TimeSpan.FromSeconds(15)) && editor.SourceText == original && model.ActiveEditor.Undo.CanRedo, "Escape restores text and preserves redo.");
        }
        _stage = "raw Color Control Center Apply checkpoint";
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        model.TextCursor = model.TextSelectionStart = model.TextSelectionEnd = original.Length;
        SelectCaret(original.Length);
        await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.ApplicationIdle);
        await Wait(() => model.TextCursor == original.Length && model.TextSelectionStart == original.Length &&
            model.TextSelectionEnd == original.Length && editor.SourceIndex(editor.CaretIndex) == original.Length,
            () => $"Raw insertion selection must settle at the fixture end before opening Color Control Center; actual caret/start/end={model.TextCursor}/{model.TextSelectionStart}/{model.TextSelectionEnd}, editor source index={editor.SourceIndex(editor.CaretIndex)}, editor source='{editor.SourceText}', draft='{model.Draft?.Text}'.");
        var rawOpeningCaret = model.TextCursor;
        var rawOpeningStart = model.TextSelectionStart;
        var rawOpeningEnd = model.TextSelectionEnd;
        var rawOpeningSource = editor.SourceText;
        edit = Invoke("edit/color/control_center");
        dialog = await Picker(window);
        exact = Find<TextBox>(dialog, "AssHex");
        Require(dialog.Title == "Color Control Center", "Use the raw insertion mode of Color Control Center.");
        var rawColor = "&H000000FF";
        exact.Text = rawColor;
        await Layout();
        var rawDiagnostics = $"Opening source='{rawOpeningSource}'; caret/start/end={rawOpeningCaret}/{rawOpeningStart}/{rawOpeningEnd}; chosen='{rawColor}'; AssHex visible={exact.IsEffectivelyVisible}; editor='{editor.SourceText}'; draft='{model.Draft?.Text}'.";
        Require(exact.IsEffectivelyVisible, "Raw ASS color input must be visible. " + rawDiagnostics);
        Require(editor.SourceText == original + "&H0000FF&", "Raw insertion previews exactly one color value. " + rawDiagnostics);
        Press(dialog.FindControl<Button>("GradientApply")!);
        exact.Text = "&H0000FF00";
        await Layout();
        Require(editor.SourceText == original + "&H00FF00&", "Raw preview replaces the value accepted by Apply.");
        dialog.Close();
        Require(await edit.WaitAsync(TimeSpan.FromSeconds(15)) && editor.SourceText == original + "&H0000FF&", "Closing restores the Apply checkpoint.");
        Require(await Invoke(CommandIds.EditUndo) && line.Text == original, "Undo raw insertion.");
        await Layout();

        foreach (var (shortcut, formatTag) in new[] { ("color/gradient", @"\1grd("), ("color/vsfilter-gradient", @"\1vc(") })
        {
            _stage = formatTag == @"\1grd(" ? "Mangetsu gradient nested color preview and cancel" : "VSFilterMod corner gradient nested preview and cancel";
            SelectCaret(caret);
            edit = Invoke(CommandIds.FormatPrimary);
            dialog = await Picker(window);
            PressColor(dialog, shortcut);
            await Wait(() => dialog.OwnedWindows.Any(), "The color shortcut must open its gradient format.");
            var stops = dialog.OwnedWindows.Single();
            Press(stops.GetVisualDescendants().OfType<Button>().Single(button =>
                formatTag == @"\1grd(" ? Equals(button.Content, "Color / alpha…") : button.Name == "CornerSlot1"));
            var nested = await Picker(stops);
            Find<TextBox>(nested, "AssHex").Text = "&H200000FF";
            await Wait(() => editor.SourceText.Contains(formatTag, StringComparison.Ordinal) &&
                editor.SourceText.Contains("&H0000FF&", StringComparison.Ordinal) &&
                model.DisplayedPreviewRevision == model.PreviewRevision, "Nested gradient color must reach the editor and video during editing.");
            Capture(stops, Path.Combine(output, formatTag == @"\1grd(" ? "live-mangetsu-stops.png" : "live-vsfiltermod-corners.png"));
            PressColor(nested, "color/cancel");
            await Wait(() => !stops.OwnedWindows.Any(), "Cancel closes the nested color window.");
            await Wait(() => !editor.SourceText.Contains("&H0000FF&", StringComparison.Ordinal),
                "Nested Cancel rolls back its color.");
            stops.Close();
            dialog.Close();
            Require(await edit.WaitAsync(TimeSpan.FromSeconds(15)) && line.Text == original && editor.SourceText == original, "Gradient Cancel restores exact accepted text.");
        }
    }

    private async Task<bool> Invoke(string command) => await model.Registry.InvokeAsync(command, new(model.ActiveDocumentId))
        .AsTask().WaitAsync(TimeSpan.FromSeconds(15));
    private static async Task<AssColorDialog> Picker(Window owner)
    {
        await Wait(() => owner.OwnedWindows.OfType<AssColorDialog>().Any(picker => picker.IsVisible), "Open the native color picker.");
        await Layout();
        return owner.OwnedWindows.OfType<AssColorDialog>().Single();
    }
    private static T Find<T>(Window owner, string name) where T : Control =>
        owner.GetVisualDescendants().OfType<T>().Single(control => control.Name == name);
    private static void PressColor(Window owner, string command)
    {
        var button = owner.GetVisualDescendants().OfType<Button>()
            .Single(candidate => candidate.Command is RegistryCommand registry && registry.CommandId == command);
        Require(button.Focus(), $"Command button {command} accepts keyboard focus.");
        button.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter, Source = button });
    }
    private static void Press(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    private static async Task Layout() => await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
    private static Task Wait(Func<bool> condition, string failure) => Wait(condition, () => failure);
    private static async Task Wait(Func<bool> condition, Func<string> failure)
    {
        for (var i = 0; i < 500; i++)
        {
            if (condition()) return;
            await Task.Delay(16);
        }
        throw new InvalidOperationException(failure());
    }
    private static int Pixels(WriteableBitmap bitmap, Func<byte, byte, byte, bool> match)
    {
        using var buffer = bitmap.Lock();
        var row = new byte[buffer.Size.Width * 4];
        var count = 0;
        for (var y = 0; y < buffer.Size.Height; y++)
        {
            Marshal.Copy(buffer.Address + y * buffer.RowBytes, row, 0, row.Length);
            for (var x = 0; x < row.Length; x += 4)
                if (match(row[x + 2], row[x + 1], row[x])) count++;
        }
        return count;
    }
    private static void Capture(Window window, string path)
    {
        var size = window.ClientSize;
        using var bitmap = new RenderTargetBitmap(new PixelSize((int)Math.Ceiling(size.Width), (int)Math.Ceiling(size.Height)), new Vector(96, 96));
        bitmap.Render(window);
        bitmap.Save(path);
    }
    private static void Require(bool condition, string failure)
    {
        if (!condition) throw new InvalidOperationException(failure);
    }
}
