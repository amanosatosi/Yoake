using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Yoake.Core.Subtitles;
using Yoake.Native;
using Yoake.UI;
using Yoake.UI.ViewModels;

namespace Yoake.App;

internal sealed class DrawingAcceptance(IClassicDesktopStyleApplicationLifetime desktop, MainWindow window,
    MainWindowViewModel model, StartupOptions options)
{
    private const string Paint = @"{\an7\pos(10,10)\draw1\bord0\shad0\c&H0000FF&}m 0 0 l 110 0 110 90 0 90{\c&HFF0000&\3c&H00FF00&\bord4}m 0 0 l 110 0 110 90 0 90 hm 20 20 hl 46 20 46 65 20 65 km 63 20 kl 89 20 89 65 63 65{\draw0}";
    private readonly List<string> _measurements = ["operation,samples,p50_ms,p95_ms,p99_ms,equivalent_fps,allocated_bytes"];
    private string _stage = "starting";
    private const string InitialPath = "m 0 0 l 110 0 110 90 0 90";

    public void Start() => window.Opened += async (_, _) =>
    {
        options.MarkStartupVerified();
        try
        {
            await VerifyAsync().WaitAsync(TimeSpan.FromSeconds(90));
            options.FinishVerification("PASS: overlay layout isolation, node and Bézier handle drags, local undo/redo, source recovery, document switching, exact document undo, live themes, and native Mangetsu component-local subtraction.");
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
        await Layout();
        var output = Path.GetDirectoryName(options.VerificationReport!)!;
        using var process = Process.GetCurrentProcess();
        Record("process_start_to_first_closed_overlay_layout", [(DateTime.UtcNow - process.StartTime.ToUniversalTime()).TotalMilliseconds], null);
        Directory.CreateDirectory(output);
        var fixture = Path.Combine(output, "drawing.ass");
        var other = Path.Combine(output, "other.ass");
        File.WriteAllText(fixture, Script(Paint, 160, 90));
        File.WriteAllText(other, Script("Other subtitle", 160, 90));
        _stage = "opening the video fixture";
        Require(model.OpenSubtitle(fixture), "Open the modern drawing fixture.");
        model.SelectedEvent = model.ActiveEditor!.Document.Events[0];
        Require(await model.OpenMediaAsync(Path.Combine(options.VerificationMedia!, "av.avi")) && model.VideoFrame is not null,
            "Open the packaged video fixture and its Mangetsu preview.");
        await Layout();
        _stage = "comparing overlay layout";
        var regions = new[] { "SubtitleGridRegion", "VideoCanvasHost", "AudioRegion", "EventEditorRegion" };
        Rect[] LayoutBounds() => regions.Select(region =>
        {
            var item = window.FindControl<Control>(region)!;
            return new Rect(item.TranslatePoint(default, window) ?? default, item.Bounds.Size);
        }).ToArray();
        var initialLayout = LayoutBounds();
        var open = new List<double>();
        var close = new List<double>();
        for (var i = 0; i < 4; i++)
        {
            var watch = Stopwatch.StartNew();
            await Run("workspace"); await Layout(); open.Add(watch.Elapsed.TotalMilliseconds);
            Require(initialLayout.SequenceEqual(LayoutBounds()), "Opening the overlay changed existing workspace positions or sizes.");
            watch.Restart();
            await Run("workspace"); await Layout(); close.Add(watch.Elapsed.TotalMilliseconds);
            Require(initialLayout.SequenceEqual(LayoutBounds()), "Closing the overlay changed the layout.");
        }
        Record("overlay_open_layout", open, null);
        Record("overlay_close_layout", close, null);
        await Run("workspace"); await Layout();
        await Run("source"); await Layout();
        var overlay = Find<Border>("DrawingWorkspace");
        var canvas = Find<Control>("DrawingCanvas");
        var source = Find<TextBox>("DrawingSource");
        Require(Find<ComboBox>("DrawingFormat").SelectedItem?.ToString() == "Modern",
            "Selecting an existing Mangetsu drawing must identify the correct format.");
        var overlayOrigin = overlay.TranslatePoint(default, window) ?? throw new InvalidOperationException("Overlay has no visual root.");
        var gridOrigin = window.FindControl<Border>("SubtitleGridRegion")!.TranslatePoint(default, window) ?? default;
        Require(overlayOrigin.Y >= gridOrigin.Y, "The overlay must remain within the subtitle grid’s workspace row.");
        Require(canvas.Bounds.Width > 100 && canvas.Bounds.Height > 70, "Drawing canvas must remain usable with source open.");
        Require(source.Text!.Contains(InitialPath, StringComparison.Ordinal), "The selected event did not open as a drawing group.");
        var original = model.ActiveEditor.Document.Serialize();

        await Run("reset");
        await Run("node");
        var beforeInitialDrag = model.PreviewRevision;
        Drag(canvas, new Point(26, 28), new Point(37, 38), null);
        Require(source.Text!.StartsWith("m 11 10", StringComparison.Ordinal), "Dragging an anchor must update ASS coordinates.");
        var moved = source.Text;
        await Run("undo");
        Require(source.Text!.StartsWith(InitialPath, StringComparison.Ordinal), "One drawing undo must revert a complete drag.");
        await Run("redo");
        Require(source.Text == moved, "Redo restores the final pointer position.");
        _stage = "waiting for the live Mangetsu preview";
        // The preceding local history checks run on one UI tick. Allow their
        // coalesced final state to render before beginning the timed trials.
        await AwaitVideo(beforeInitialDrag, @"\shad0\c&H0000FF&}m 11 10");
        var preview = new List<double>();
        for (var sample = 0; sample < 5; sample++)
        {
            var beforeUndo = model.PreviewRevision;
            await Run("undo");
            await AwaitVideo(beforeUndo, @"\shad0\c&H0000FF&}m 0 0 l 110 0");
            var beforeDrag = model.PreviewRevision;
            Drag(canvas, new Point(26, 28), new Point(37, 38), null);
            var watch = Stopwatch.StartNew();
            await AwaitVideo(beforeDrag, @"\shad0\c&H0000FF&}m 11 10");
            preview.Add(watch.Elapsed.TotalMilliseconds);
        }
        Record("final_pointer_to_mangetsu_video_160x90", preview, null);
        source.Text = "m 0";
        await Task.Delay(240);
        Require(model.ActiveEditor.Document.Serialize() == original, "Incomplete ASS must leave the event untouched.");
        await Run("undo");
        Require(source.Text == moved, "Recover the last valid geometry from incomplete source.");
        Require(model.OpenSubtitle(other), "Open a second subtitle tab.");
        await Layout();
        Require(source.Text != moved, "An unrelated tab must not display another event's draft.");
        Require(model.OpenSubtitle(fixture), "Return to the original subtitle tab.");
        await Layout();
        Require(source.Text == moved, "Switching tabs must retain the pending draft.");
        await Run("apply");
        Require(model.SelectedEvent!.Text.Contains("m 11 10", StringComparison.Ordinal), "Apply must publish the staged geometry.");
        Require(model.ActiveEditor.Undo.Undo() && model.ActiveEditor.Document.Serialize() == original,
            "Document undo must restore the event text and fields exactly.");

        _stage = "capturing theme screenshots";
        await Run("revert");
        await Run("fit");
        foreach (var (theme, name) in new[] { (ThemeVariant.Dark, "dark"), (ThemeVariant.Light, "light") })
        {
            window.RequestedThemeVariant = theme;
            await Layout();
            Require(overlay.ActualThemeVariant == theme, "The overlay did not follow the live window theme.");
            using var capture = Bitmap(window);
            capture.Render(window);
            capture.Save(Path.Combine(output, $"drawing-workspace-{name}.png"));
        }

        await Run("reset");
        _stage = "benchmarking pointer and canvas updates";
        foreach (var count in new[] { 100, 1000, 10000 })
        {
            source.Text = "m 0 0 l " + string.Join(' ', Enumerable.Range(1, count).Select(i => $"{25 + i % 240} {20 + i % 80}"));
            await Task.Delay(240);
            BenchmarkDrag(canvas, $"node_drag_{count}", new(26, 28), new(50, 51));
        }
        source.Text = "m 0 0 b 20 30 60 70 100 20 l 110 80";
        await Task.Delay(240);
        BenchmarkDrag(canvas, "bezier_handle_drag", new(46, 58), new(70, 66));
        Require(source.Text!.Contains("b 44 38 60 70 100 20", StringComparison.Ordinal), "A Bézier handle drag must leave the opposite control and endpoint fixed.");
        await Run("revert");
        await Run("workspace");
        _stage = "testing and benchmarking the native renderer";
        VerifyPixels();
        await Task.Run(MeasureNativePreview);
        File.WriteAllLines(Path.Combine(output, "drawing-benchmarks.csv"), _measurements);
    }

    private async Task AwaitVideo(long previousRevision, string source)
    {
        var deadline = Stopwatch.StartNew();
        while (deadline.Elapsed < TimeSpan.FromSeconds(5))
        {
            var revision = model.PreviewRevision;
            if (revision > previousRevision && model.PreviewSource()?.Contains(source, StringComparison.Ordinal) == true &&
                model.DisplayedPreviewRevision == revision && model.VideoFrame is not null) return;
            await Task.Delay(8);
        }
        throw new InvalidOperationException($"Mangetsu did not display the current drawing preview. " +
            $"Previous revision {previousRevision}, requested {model.PreviewRevision}, displayed {model.DisplayedPreviewRevision}. " +
            $"Expected {source}, match: {model.PreviewSource()?.Contains(source, StringComparison.Ordinal)}, frame: {model.VideoFrame is not null}.");
    }

    private async Task Run(string id) => Require(await model.Registry.InvokeAsync("drawing/" + id, new(model.ActiveDocumentId)),
        "Drawing command failed: " + id);

    private T Find<T>(string name) where T : Control => window.GetVisualDescendants().OfType<T>().Single(control => control.Name == name);
    private static async Task Layout() => await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
    private static RenderTargetBitmap Bitmap(Control control) =>
        new(new PixelSize(Math.Max(1, (int)control.Bounds.Width), Math.Max(1, (int)control.Bounds.Height)), new Vector(96, 96));

    private void BenchmarkDrag(Control canvas, string operation, Point from, Point to)
    {
        var timings = new List<double>();
        using var bitmap = Bitmap(canvas);
        bitmap.Render(canvas);
        var allocated = GC.GetAllocatedBytesForCurrentThread();
        Drag(canvas, from, to, move =>
        {
            var timer = Stopwatch.StartNew();
            move();
            bitmap.Render(canvas);
            timings.Add(timer.Elapsed.TotalMilliseconds);
        });
        Record(operation, timings, GC.GetAllocatedBytesForCurrentThread() - allocated);
    }

    private void Drag(Control canvas, Point from, Point to, Action<Action>? measure)
    {
        var pointer = new Pointer(800, PointerType.Mouse, true);
        Point Root(Point point) => canvas.TranslatePoint(point, window) ?? throw new InvalidOperationException("Canvas is detached.");
        canvas.RaiseEvent(new PointerPressedEventArgs(canvas, pointer, window, Root(from), 0,
            new(RawInputModifiers.LeftMouseButton, PointerUpdateKind.LeftButtonPressed), KeyModifiers.None));
        for (var frame = 1; frame <= 40; frame++)
        {
            var point = from + (to - from) * (frame / 40.0);
            void Move() => canvas.RaiseEvent(new PointerEventArgs(InputElement.PointerMovedEvent, canvas, pointer, window, Root(point), 0,
                new(RawInputModifiers.LeftMouseButton, PointerUpdateKind.Other), KeyModifiers.None));
            if (measure is null) Move(); else measure(Move);
        }
        canvas.RaiseEvent(new PointerReleasedEventArgs(canvas, pointer, window, Root(to), 0,
            new(RawInputModifiers.None, PointerUpdateKind.LeftButtonReleased), KeyModifiers.None, MouseButton.Left));
    }

    private static void VerifyPixels()
    {
        using var renderer = new MangetsuSubtitleRenderer(Script(Paint), 320, 180);
        var frame = renderer.RenderSubtitles(320, 180, .5);
        byte Channel(int x, int y, int channel) => frame.Pixels[y * frame.Stride + x * 4 + channel];
        Require(Channel(20, 50, 0) > 180, "The second component must paint blue over the first red component.");
        Require(Channel(45, 50, 2) > 180 && Channel(85, 50, 2) > 180,
            "Neither kind of subtraction may remove the earlier red component.");
        Require(Channel(31, 50, 1) > 180, "The geometry hole must generate a green inner outline.");
        Require(Channel(74, 50, 2) > 180 && Channel(74, 50, 1) < 25, "Pixel knockout must erase the outline without adding an inner edge.");
    }

    private void MeasureNativePreview()
    {
        foreach (var (width, height) in new[] { (1920, 1080), (3840, 2160) })
        {
            using var renderer = new MangetsuSubtitleRenderer(Script(Paint), width, height);
            renderer.RenderSubtitles(width, height, .5);
            var measures = new List<double>();
            var allocated = GC.GetAllocatedBytesForCurrentThread();
            for (var i = 0; i < 12; i++)
            {
                var timer = Stopwatch.StartNew();
                renderer.UpdateTrack(Script(Paint.Replace("110 90", $"{110 + i} 90", StringComparison.Ordinal)));
                renderer.RenderSubtitles(width, height, .5);
                measures.Add(timer.Elapsed.TotalMilliseconds);
            }
            Record($"mangetsu_track_and_render_{height}p", measures, GC.GetAllocatedBytesForCurrentThread() - allocated);
        }
    }

    private void Record(string label, List<double> samples, long? allocated)
    {
        samples.Sort();
        double Percentile(double percentile) => samples[Math.Max(0, (int)Math.Ceiling(samples.Count * percentile) - 1)];
        _measurements.Add(FormattableString.Invariant($"{label},{samples.Count},{Percentile(.5):F3},{Percentile(.95):F3},{Percentile(.99):F3},{1000 / Math.Max(.001, samples.Average()):F1},{allocated}"));
    }

    private static string Script(string text, int width = 320, int height = 180) =>
        AssDocument.CreateEmpty().Serialize().Replace("PlayResX: 1920", $"PlayResX: {width}", StringComparison.Ordinal)
            .Replace("PlayResY: 1080", $"PlayResY: {height}\r\nLayoutResX: {width}\r\nLayoutResY: {height}", StringComparison.Ordinal)
        + "Dialogue: 0,0:00:00.00,0:00:02.00,Default,Drawing fixture,0,0,0,," + text + "\r\n";

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
