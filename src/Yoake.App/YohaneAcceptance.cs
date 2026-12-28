using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Yoake.Core.Subtitles;
using Yoake.Core.Yohane;
using Yoake.Native;
using Yoake.UI;
using Yoake.UI.ViewModels;

namespace Yoake.App;

internal sealed class YohaneAcceptance(IClassicDesktopStyleApplicationLifetime desktop, MainWindow window,
    MainWindowViewModel model, StartupOptions options)
{
    public void Start() => window.Loaded += async (_, _) =>
    {
        try
        {
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
            options.MarkStartupVerified();
            options.BeginAcceptancePhase("Yohane model setup", 30);
            await Verify();
            options.FinishVerification("PASS: local-only Yohane setup, missing and incomplete model discovery, packaged worker, staged Toshiki correction/commit/undo/discard, and native Mangetsu ruby pixels with one timing timeline. Inference was not run.");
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
        var profile = options.ProfileDirectory!;
        var data = Path.Combine(profile, "yohane");
        Require(File.Exists(Path.Combine(AppContext.BaseDirectory, "yohane", "worker.py")), "Package is missing the Yohane worker.");
        Require(!Directory.Exists(data), "Ordinary startup must not install or initialize Yohane.");
        var opening = model.Registry.InvokeAsync("audio/karaoke/automatic", new(model.ActiveDocumentId)).AsTask();
        var dialog = await Until(() => window.OwnedWindows.SingleOrDefault(item => item.Name == "YohaneAutomaticKaraoke" && item.IsVisible));
        Require(!Directory.Exists(data), "Opening Automatic K-Timing must not install or download anything.");

        // Exercise the real timestamp input, not only the ASS parser.
        var start = dialog.GetVisualDescendants().OfType<TextBox>().Single(item => item.Name == "YohaneAudioStart");
        start.Text = "0:01:05.00";
        start.SelectionStart = start.SelectionEnd = start.CaretIndex = 2;
        start.RaiseEvent(new TextInputEventArgs { RoutedEvent = InputElement.TextInputEvent, Source = start, Text = "2" });
        Require(start.Text == "0:21:05.00", "Typing a minute digit must overwrite rather than insert.");
        start.SelectionStart = start.SelectionEnd = start.CaretIndex = 2;
        start.RaiseEvent(new TextInputEventArgs { RoutedEvent = InputElement.TextInputEvent, Source = start, Text = "9" });
        Require(start.Text == "0:21:05.00", "Out-of-range minute tens must not produce invalid timestamps.");
        start.SelectionStart = start.SelectionEnd = start.CaretIndex = 3;
        start.RaiseEvent(new TextInputEventArgs { RoutedEvent = InputElement.TextInputEvent, Source = start, Text = "3" });
        Require(start.Text == "0:23:05.00", "Typing skips fixed separators.");
        Press(Button(dialog, "Model Setup…"));
        var setup = await Until(() => dialog.OwnedWindows.SingleOrDefault(item => item.Name == "YohaneModelSetup" && item.IsVisible));
        Require(!Directory.Exists(data), "Opening Model Setup must leave the profile untouched.");
        Press(Button(setup, "Manual download"));
        var copy = Button(setup, "Copy the link");
        var folder = Button(setup, "Go to the folder");
        Require(copy.IsEffectivelyVisible && folder.IsEffectivelyVisible && copy.GetVisualParent() == folder.GetVisualParent(),
            "Manual setup must show both file transfer actions side by side.");
        Press(Button(setup, "Check Again"));
        await Until(() => Status(setup).Contains("Missing config.json", StringComparison.Ordinal) ? setup : null);
        var manual = Path.Combine(profile, "manual-model");
        Directory.CreateDirectory(manual);
        File.WriteAllText(Path.Combine(manual, "config.json"), "{}");
        setup.GetVisualDescendants().OfType<TextBox>().Single(item => item.Name == "YohaneModelDirectory").Text = manual;
        Press(Button(setup, "Check Again"));
        await Until(() => Status(setup).Contains("incomplete", StringComparison.Ordinal) ? setup : null);
        Require(!Directory.Exists(Path.Combine(data, "runtime-1")) && !File.Exists(Path.Combine(manual, "model.safetensors")),
            "Checking missing or partial files must not download a runtime or model.");
        setup.Close();
        dialog.Close();
        Require(await opening, "Close Automatic K-Timing cleanly.");

        options.BeginAcceptancePhase("Yohane timing review and native render", 45);
        var script = Path.Combine(profile, "yohane-review.ass");
        File.WriteAllText(script, "[Script Info]\nScriptType: v4.00+\nPlayResX: 160\nPlayResY: 90\n" +
            "LayoutResX: 160\nLayoutResY: 90\n\n[Events]\nFormat: " + string.Join(',', AssDocument.EventFormat) + "\n" +
            "Dialogue: 0,0:00:00.00,0:00:00.65,Default,,0,0,0,,{\\future(x)}<思|おも>い\n" +
            "Dialogue: 0,0:00:00.70,0:00:01.35,Default,,0,0,0,,きゃん\n");
        Require(model.OpenSubtitle(script), "Open the contextual lyric fixture.");
        Require(await model.OpenMediaAsync(Path.Combine(options.VerificationMedia!, "av.avi")), "Open the packaged media fixture.");
        model.SetSelectedEvents(model.ActiveEditor!.Document.Events);
        var original = model.ActiveEditor.Document.Serialize();
        var quick = model.Registry.InvokeAsync("audio/karaoke/automatic/selected", new(model.ActiveDocumentId)).AsTask();
        var quickDialog = await Until(() => window.OwnedWindows.SingleOrDefault(item => item.Name == "YohaneAutomaticKaraoke" && item.IsVisible));
        await Until(() => Status(quickDialog).Contains("Install the local runtime", StringComparison.Ordinal) ? quickDialog : null);
        Require(!Directory.Exists(Path.Combine(data, "runtime-1")) && model.ActiveEditor.Document.Serialize() == original,
            "Quick alignment with missing runtime must fall back without downloading or editing the script.");
        quickDialog.Close();
        Require(await quick, "Quick alignment must close cleanly.");
        await window.VerifyAutomaticKaraokeReviewAsync();
        VerifyPixels();
    }

    private static void VerifyPixels()
    {
        // Latin shapes make the pixel assertion independent of optional
        // installed Japanese fonts. The same ruby parser renders any script.
        var lyrics = new YohaneLyrics(@" {\an7\pos(38,90)}<X|ab>Z");
        var timed = lyrics.Render(lyrics.Map(lyrics.Suggest()),
            [new(0,190,null),new(190,470,null),new(470,710,null)], 0);
        var script = """
            [Script Info]
            ScriptType: v4.00+
            PlayResX: 320
            PlayResY: 180
            [V4+ Styles]
            Format: Name, Fontname, Fontsize, PrimaryColour, SecondaryColour, OutlineColour, BackColour, Bold, Italic, Underline, StrikeOut, ScaleX, ScaleY, Spacing, Angle, BorderStyle, Outline, Shadow, Alignment, MarginL, MarginR, MarginV, Encoding
            Style: Default,Consolas,46,&H000000FF,&H00FF0000,&H00000000,&H00000000,0,0,0,0,100,100,0,0,1,0,0,7,0,0,0,1
            [Events]
            Format: Layer, Start, End, Style, Name, MarginL, MarginR, MarginV, Effect, Text
            """ + "\nDialogue: 0,0:00:00.00,0:00:00.71,Default,,0,0,0,," + timed.Text.TrimStart() + "\n";
        using var renderer = new MangetsuSubtitleRenderer(script, 320, 180);
        var first = renderer.RenderSubtitles(320, 180, .10).Pixels;
        var second = renderer.RenderSubtitles(320, 180, .30).Pixels;
        var before = renderer.RenderSubtitles(320, 180, .46).Pixels;
        var after = renderer.RenderSubtitles(320, 180, .49).Pixels;
        var last = renderer.RenderSubtitles(320, 180, .68).Pixels;
        Require(!first.SequenceEqual(second), "React to the second internal ruby duration in native Mangetsu.");
        Require(second.SequenceEqual(before) && !before.SequenceEqual(after) && after.SequenceEqual(last),
            "Following text must switch at 470 ms, with no duplicated base duration.");
    }

    private static Button Button(Window dialog, string label) => dialog.GetVisualDescendants().OfType<Button>()
        .Single(button => button.Content as string == label);
    private static string Status(Window dialog) => dialog.GetVisualDescendants().OfType<TextBlock>()
        .Single(text => text.Name == "YohaneStatus").Text ?? "";
    private static void Press(Button button) => button.RaiseEvent(new KeyEventArgs
        { Key = Key.Enter, RoutedEvent = InputElement.KeyDownEvent, Source = button });
    private static async Task<T> Until<T>(Func<T?> find) where T : class
    {
        for (var i = 0; i < 100; i++)
        {
            if (find() is { } result) return result;
            await Task.Delay(40);
        }
        throw new InvalidOperationException("A Yohane dialog or status was not published.");
    }
    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
