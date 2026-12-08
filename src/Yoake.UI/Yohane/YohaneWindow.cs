using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Yoake.Core.Audio;
using Yoake.Core.Subtitles;
using Yoake.Core.Yohane;
using Yoake.UI.ViewModels;
using Yoake.UI.Controls;

namespace Yoake.UI.Yohane;

internal sealed class YohaneWindow : YohaneDialog
{
    private sealed record ReadingEditor(YohaneReading Reading, TextBox Editor);

    private readonly MainWindowViewModel _model;
    private readonly YohaneEditorSession _session;
    private readonly YohaneRuntime _runtime;
    private readonly YohaneModel _files = new();
    private readonly ComboBox _source = Topic(new ComboBox
    {
        ItemsSource = new[] { "Selected subtitle events", "Pasted lyrics" }, Name = "YohaneLyricSource"
    }, "yohane/source");
    private readonly ComboBox _mode = Topic(new ComboBox
    {
        ItemsSource = new[] { "Refine within existing event times", "Generate both line and syllable times" },
        SelectedIndex = 0, Name = "YohaneTimingMode"
    }, "yohane/mode");
    private readonly ComboBox _device = Topic(new ComboBox
    {
        ItemsSource = new[] { "CPU", "NVIDIA CUDA" }, SelectedIndex = 0, Name = "YohaneDevice"
    }, "yohane/device");
    private readonly CheckBox _replace = Topic(new CheckBox
    {
        Content = "Replace existing karaoke tags", Name = "YohaneReplaceTiming"
    }, "yohane/replace");
    private readonly TextBox _raw = Topic(new TextBox
    {
        Name = "YohanePastedLyrics", AcceptsReturn = true, TextWrapping = TextWrapping.Wrap,
        MinHeight = 58, MaxHeight = 110, Watermark = "Paste one Japanese lyric per line"
    }, "yohane/lyrics");
    private readonly AssTimeBox _start = Topic(new AssTimeBox { Width = 95, Name = "YohaneAudioStart" }, "yohane/range");
    private readonly AssTimeBox _end = Topic(new AssTimeBox { Width = 95, Name = "YohaneAudioEnd" }, "yohane/range");
    private readonly StackPanel _form = new() { Spacing = 7 };
    private readonly StackPanel _readings = Topic(new StackPanel { Spacing = 5 }, "yohane/readings");
    private readonly TextBox _results = Topic(new TextBox
    {
        Name = "YohaneTimingResults", IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap,
        MinHeight = 80, Watermark = "Generated line times and model scores will appear here."
    }, "yohane/results");
    private readonly TextBlock _sourceSummary = new() { TextWrapping = TextWrapping.Wrap };
    private readonly Button _review;
    private YohaneLyrics[]? _prepared;
    private ReadingEditor[][]? _editableReadings;
    private YohaneGeneration? _generation;
    private YohaneDevice Device => _device.SelectedIndex == 1 ? YohaneDevice.NvidiaCuda : YohaneDevice.Cpu;
    private bool UseEvents => _source.SelectedIndex == 0;
    private bool Refine => UseEvents && _mode.SelectedIndex == 0;

    public YohaneWindow(MainWindowViewModel model, CancellationToken token, bool quick = false) : base(model, token)
    {
        _model = model;
        _session = model.CaptureYohaneSession();
        _runtime = model.CreateYohaneRuntime();
        _device.SelectedIndex = model.PreferredYohaneDevice == YohaneDevice.NvidiaCuda ? 1 : 0;
        Name = "YohaneAutomaticKaraoke";
        Title = "Automatic Japanese K-Timing";
        Width = 800;
        Height = 610;
        MinWidth = 665;
        MinHeight = 490;
        Topic(this, "audio/karaoke/automatic");
        _source.SelectedIndex = _session.Lines.Length == 0 ? 1 : 0;
        var range = _session.SuggestedRange ?? new AudioClipInterval(0, Math.Min(180000, _session.AudioDuration));
        if (_session.Lines.Length > 1 && _session.Lines.All(line => line.Start.HasValue && line.End > line.Start))
            range = new(_session.Lines.Min(line => line.Start!.Value), _session.Lines.Max(line => line.End!.Value));
        SetRange(range);

        var modelSetup = Action("yohane/model", "Model Setup…", ct => OpenModelSetupAsync(null, ct));
        var runtime = Action("yohane/runtime/install", "Install Runtime…", InstallRuntimeAsync, () => YohaneRuntime.IsSupported);
        _form.Children.Add(Row(_source, _mode));
        _form.Children.Add(_sourceSummary);
        _form.Children.Add(_replace);
        _form.Children.Add(_raw);
        _form.Children.Add(Row(Text("Audio from"), _start, Text("to"), _end,
            Action("yohane/use-audio-selection", "Use audio selection", _ =>
            {
                if (_session.SuggestedRange is { } selection) SetRange(selection);
                return Task.CompletedTask;
            }, () => !Refine && _session.SuggestedRange.HasValue, background: false)));
        _form.Children.Add(Row(Text("Device"), _device, modelSetup, runtime));

        var prepare = Action("yohane/prepare", "Prepare Readings", PrepareAsync, () => !UseEvents || _session.Lines.Length > 0);
        var generate = Action("yohane/generate", "Generate Timings", GenerateAsync,
            () => _prepared is not null && _session.ExportAudio is not null);
        _review = Action("yohane/review", "Review in Toshiki", ct =>
        {
            _model.ReviewYohane(_session, _generation ?? throw new InvalidOperationException("Generate timings first."), ct);
            CompleteAndClose();
            return Task.CompletedTask;
        }, () => _generation is not null, background: false);
        var close = new Button { Content = "Close", IsCancel = true };
        close.Click += (_, _) => Close();
        generate.Classes.Add("accent");
        _form.Children.Add(Row(prepare, generate, _review));

        var tabs = new TabControl
        {
            Name = "YohaneReviewTabs",
            Items =
            {
                new TabItem { Header = "Readings", Content = new ScrollViewer { Content = _readings } },
                new TabItem { Header = "Generated timings", Content = _results }
            }
        };
        var root = new Grid { RowDefinitions = new("Auto,*,Auto"), RowSpacing = 9, Margin = new Thickness(12) };
        root.Children.Add(_form);
        Grid.SetRow(tabs, 1);
        root.Children.Add(tabs);
        var footer = new StackPanel { Spacing = 6, Children = { Progress, Status, ErrorDetails, Row(CancelButton(), close) } };
        Grid.SetRow(footer, 2);
        root.Children.Add(footer);
        Content = root;
        _source.SelectionChanged += (_, _) => UpdateSource();
        _mode.SelectionChanged += (_, _) => UpdateSource();
        _raw.TextChanged += (_, _) => InvalidateReadings();
        _start.TextChanged += (_, _) => InvalidateResult();
        _end.TextChanged += (_, _) => InvalidateResult();
        _replace.IsCheckedChanged += (_, _) => InvalidateResult();
        _device.SelectionChanged += (_, _) =>
        {
            try { _model.SaveYohaneDevice(Device); }
            catch (Exception error) { _model.Registry.ReportFailure("yohane/device", error); Status.Text = error.Message; }
            Refresh();
        };
        GeneratePreview = text =>
        {
            _results.Text = text;
            tabs.SelectedIndex = 1;
        };
        UpdateSource();
        Status.Text = _session.ExportAudio is null
            ? "Open audio or a video with an audio track before generating timings. Setup is available now."
            : "Prepare readings, verify how the lyrics should be sung, then generate timings.";

        if (quick)
        {
            Topic(this, "audio/karaoke/automatic/selected");
            _form.IsVisible = tabs.IsVisible = false;
            MinWidth = 420;
            MinHeight = 180;
            Width = 510;
            Height = 220;
            Status.Text = "Preparing selected lyrics for automatic K-timing…";
            var started = false;
            Opened += async (_, _) =>
            {
                if (started) return;
                started = true;
                await RunOperation("audio/karaoke/automatic/selected", QuickAlignAsync);
                if (Finished) return;
                MinWidth = 665;
                MinHeight = 490;
                Width = 800;
                Height = 610;
                _form.IsVisible = tabs.IsVisible = true;
            };
        }
    }

    private async Task QuickAlignAsync(CancellationToken token)
    {
        if (!Refine || _session.Lines.Length == 0 || _session.ExportAudio is null)
        {
            Status.Text = "Select timed Japanese dialogue events and open their audio first.";
            return;
        }
        MainWindowViewModel.GetYohaneIntervals(_session, true, default);
        if (!_runtime.IsInstalled(Device))
        {
            Status.Text = "Install the local runtime for the selected device first.";
            return;
        }
        Status.Text = "Preparing Japanese readings…";
        await PrepareAsync(token);
        if (_prepared!.Any(line => line.HasExistingTiming))
        {
            Status.Text = "Some selected lines already have karaoke timing. Choose Replace existing karaoke tags only if you want to overwrite it.";
            return;
        }
        var readings = CaptureReadings();
        for (var i = 0; i < _prepared.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            try { _prepared[i].Map(readings[i]); }
            catch (ArgumentException error)
            {
                Status.Text = $"Line {i + 1}: {error.Message} Correct the reading, then Generate Timings.";
                return;
            }
        }
        await GenerateAsync(token);
        token.ThrowIfCancellationRequested();
        if (_generation is null) return;
        _model.ReviewYohane(_session, _generation, token);
        CompleteAndClose();
    }

    private YohaneReading[][] CaptureReadings() => _editableReadings!.Select(line =>
        line.Select(field => field.Reading with { Text = field.Editor.Text ?? "" }).ToArray()).ToArray();

    private Action<string> GeneratePreview { get; }

    private void UpdateSource()
    {
        _raw.IsVisible = !UseEvents;
        _mode.IsEnabled = UseEvents;
        _replace.IsVisible = UseEvents;
        _start.IsEnabled = _end.IsEnabled = !Refine;
        _sourceSummary.Text = UseEvents ? $"{_session.Lines.Length} selected dialogue event(s). " +
            (Refine ? "Each event keeps its current start and end." : "Review generated starts and ends before committing.") :
            "Lyrics will be inserted as new events after your review.";
        InvalidateReadings();
    }

    private void SetRange(AudioClipInterval interval)
    {
        _start.Text = AssTime.Format(interval.StartMilliseconds);
        _end.Text = AssTime.Format(interval.EndMilliseconds);
    }

    private void InvalidateReadings()
    {
        _prepared = null;
        _editableReadings = null;
        _readings.Children.Clear();
        InvalidateResult();
    }

    private void InvalidateResult()
    {
        _generation = null;
        _results.Text = "";
        _review.Content = "Review in Toshiki";
        Refresh();
    }

    private async Task OpenModelSetupAsync(string? issue, CancellationToken ct)
    {
        await new YohaneModelWindow(_model, _files, issue, ct).ShowDialog(this);
    }

    private async Task InstallRuntimeAsync(CancellationToken token)
    {
        var device = Device;
        if (!await ApproveAsync(this, "Install the optional Yohane runtime",
            "Download Python 3.13 and uv, PyTorch, TorchAudio, Transformers, and the Sudachi reading dictionary. " +
            (device == YohaneDevice.NvidiaCuda ? "The NVIDIA packages may require several GB and a compatible driver." :
                "The CPU packages require several hundred MB, depending on the runtime cache.") +
            $"\n\nSources: GitHub, PyPI and download.pytorch.org.\nDestination: {_runtime.RuntimeDirectory}\n\n" +
            "The runtime install does not download the karaoke model or vocal separation models.", "Install runtime")) return;
        token.ThrowIfCancellationRequested();
        var progress = new Progress<string>(message => { if (Busy && !Finished) Status.Text = message; });
        var info = await Task.Run(() => _runtime.InstallAsync(device, progress, token), token);
        Status.Text = device == YohaneDevice.NvidiaCuda && !info.CudaAvailable
            ? "CUDA packages are installed. PyTorch could not access a compatible NVIDIA device. Check your GPU and driver before aligning with CUDA."
            : "Runtime ready. Prepare readings or select Model Setup.";
    }

    private async Task PrepareAsync(CancellationToken token)
    {
        var useEvents = UseEvents;
        var device = Device;
        var source = useEvents ? _session.Lines.Select(line => line.Text).ToArray() :
            (_raw.Text ?? "").ReplaceLineEndings("\n").Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Where(line => !string.IsNullOrWhiteSpace(line)).ToArray();
        if (source.Length == 0 || source.Any(line => line.Length > 16000))
            throw new ArgumentException("Select Japanese subtitle events or paste lyrics under 16,000 characters per line.");
        var parsed = await Task.Run(() => source.Select(line =>
        {
            token.ThrowIfCancellationRequested();
            return new YohaneLyrics(line);
        }).ToArray(), token);
        if (parsed.Any(line => line.Parts.Count == 0))
            throw new ArgumentException("Each lyric line needs a spoken reading. Remove empty or punctuation-only lyric lines.");
        var surfaces = parsed.SelectMany(line => line.Parts).Select(part => part.IsFurigana ? "" : part.Surface).ToArray();
        var suggestions = _runtime.IsInstalled(device) ? await _runtime.ReadingsAsync(device, surfaces, token) : null;
        if (suggestions is not null && suggestions.Length != surfaces.Length)
            throw new InvalidDataException("The reading worker returned an incomplete result.");
        token.ThrowIfCancellationRequested();
        _readings.Children.Clear();
        var next = 0;
        var editors = new List<ReadingEditor[]>();
        for (var i = 0; i < parsed.Length; i++)
        {
            var line = parsed[i];
            _readings.Children.Add(new TextBlock { Text = $"{i + 1}. {source[i]}", TextWrapping = TextWrapping.Wrap,
                FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 6, 0, 0) });
            var readings = line.Suggest(suggestions?[next..(next + line.Parts.Count)]);
            next += line.Parts.Count;
            var fields = new List<ReadingEditor>();
            foreach (var reading in readings)
            {
                var part = line.Parts[reading.Part];
                var editor = Topic(new TextBox
                {
                    Text = reading.Text,
                    IsReadOnly = part.IsFurigana,
                    Watermark = "Enter the kana pronunciation",
                    MinWidth = 110
                }, part.IsFurigana ? "yohane/furigana" : "yohane/readings");
                editor.TextChanged += (_, _) => InvalidateResult();
                var label = Text(part.Surface[reading.Start..reading.End]);
                label.VerticalAlignment = VerticalAlignment.Center;
                _readings.Children.Add(Row(label, editor));
                fields.Add(new(reading, editor));
            }
            editors.Add(fields.ToArray());
        }
        _prepared = parsed;
        _editableReadings = editors.ToArray();
        InvalidateResult();
        Status.Text = suggestions is null
            ? "Kana is ready to review. Install the runtime for suggested kanji readings and inference."
            : "Review dictionary readings before generating. Mangetsu readings are taken directly from the source.";
    }

    private async Task GenerateAsync(CancellationToken token)
    {
        var prepared = _prepared ?? throw new InvalidOperationException("Prepare readings before generating.");
        var device = Device;
        var modelPath = _model.YohaneModelDirectory;
        var refine = Refine;
        var range = default(AudioClipInterval);
        if (!refine)
        {
            if (!AssTime.TryParse(_start.Text ?? "", out var left) || !AssTime.TryParse(_end.Text ?? "", out var right))
                throw new ArgumentException("Enter audio bounds in ASS time format, such as 0:01:15.50.");
            range = new(left, right);
        }
        Status.Text = "Checking installed model files…";
        if (await Task.Run(() => _files.CheckAsync(modelPath, token), token) is { } issue)
        {
            await OpenModelSetupAsync(issue, token);
            Status.Text = "Select Generate Timings when the model is ready.";
            return;
        }
        if (!_runtime.IsInstalled(device))
        {
            Status.Text = "Install the local runtime for the selected device first.";
            return;
        }
        var readings = CaptureReadings();
        var progress = new Progress<string>(message => { if (Busy && !Finished) Status.Text = message; });
        var watch = System.Diagnostics.Stopwatch.StartNew();
        _generation = await _model.GenerateYohaneAsync(_session, _files, _runtime, device, modelPath,
            prepared, readings, UseEvents, refine, _replace.IsChecked == true, range, progress, token);
        token.ThrowIfCancellationRequested();
        _review.Content = _generation.ExistingRows ? "Review in Toshiki" : "Insert and Review in Toshiki";
        GeneratePreview(string.Join("\n", _generation.Lines.Select((line, index) =>
            $"{index + 1}. {AssTime.Format(line.Start)} → {AssTime.Format(line.End)}" +
            (line.MinimumTokenProbability is double score ? $"  ·  Lowest token score {score:P0}" +
                (score < .2 ? "  ·  Check alignment" : "") : "") + "\n    " + line.Text)));
        Status.Text = $"Aligned {_generation.AudioSeconds:F1} s of audio. Model and CTC {_generation.InferenceSeconds:F1} s; " +
            $"total {watch.Elapsed.TotalSeconds:F1} s. Audition and adjust boundaries in Toshiki.";
    }

    protected override void OnOperationStateChanged()
    {
        _form.IsEnabled = !Busy;
        _readings.IsEnabled = !Busy;
    }
}
