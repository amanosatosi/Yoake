using Yoake.Core.Audio;
using Yoake.Core.Commands;
using Yoake.Core.Subtitles;
using Yoake.Core.Yohane;
using Yoake.UI.Commands;

namespace Yoake.UI.ViewModels;

internal sealed record YohaneEditorLine(AssEvent Event, string[] Fields, string Text, long? Start, long? End);
internal sealed record YohaneEditorSession(Guid Document, SubtitleEditor Editor, YohaneEditorLine[] Lines,
    long AudioDuration, AudioClipInterval? SuggestedRange, Func<bool> IsCurrent,
    Action<string, AudioClipInterval, CancellationToken>? ExportAudio);
internal sealed record YohaneGeneration(YohaneTimedLine[] Lines, double InferenceSeconds, double AudioSeconds, bool ExistingRows);

public sealed partial class MainWindowViewModel
{
    private string YohaneDataDirectory => Path.Combine(_paths.Local, "yohane");
    internal string YohaneModelDirectory
    {
        get
        {
            var current = Path.Combine(YohaneDataDirectory, "model");
            if (_settings.YohaneModelDirectory is { } configured)
            {
                try { return _paths.ResolvePersistent(configured, YohaneDataDirectory); }
                catch (ArgumentException) when (_paths.IsPortable) { return current; }
            }
            var legacy = Path.Combine(_paths.User, "yohane", "model");
            return !Directory.Exists(current) && Directory.Exists(legacy) ? legacy : current;
        }
    }
    internal YohaneDevice PreferredYohaneDevice => _settings.YohaneUseCuda ? YohaneDevice.NvidiaCuda : YohaneDevice.Cpu;
    internal void SaveYohaneDevice(YohaneDevice device)
    {
        if (device == PreferredYohaneDevice) return;
        var settings = _settings with { YohaneUseCuda = device == YohaneDevice.NvidiaCuda };
        _settingsStore.Save(settings);
        _settings = settings;
    }
    internal YohaneRuntime CreateYohaneRuntime() =>
        new(YohaneDataDirectory, Path.Combine(AppContext.BaseDirectory, "yohane", "worker.py"));

    internal string SaveYohaneLocation(string value)
    {
        if (string.IsNullOrWhiteSpace(value)) throw new ArgumentException("Choose a local model folder.");
        var path = _paths.ResolvePersistent(value, YohaneDataDirectory);
        if (path == YohaneModelDirectory) return path;
        var settings = _settings with { YohaneModelDirectory = _paths.IsPortable ? Path.GetRelativePath(YohaneDataDirectory, path) : path };
        _settingsStore.Save(settings);
        _settings = settings;
        return path;
    }

    private bool HasAutomaticKaraoke => KaraokeState?.Karaoke.Values.Any(entry => entry.AutomaticSource is not null) == true;

    private void RegisterAutomaticKaraokeCommands()
    {
        void Register(string id, string label, Func<CancellationToken, ValueTask> action, Func<bool> available)
        {
            _registry.Register(new(new(id, label, label, "Audio"), (_, token) => action(token),
                context => _activeId is not null && (context.DocumentId is null || context.DocumentId == _activeId) &&
                    !HasGesture && !HasEditOperation && available()));
            Actions[id] = new RegistryCommand(_registry, id, CurrentContext, hotkeys: () => HotkeyProfile);
        }
        Register("audio/karaoke/automatic", "Automatic Japanese K-Timing…", async token =>
        {
            if (Dialogs is { } dialogs) await dialogs.ShowAutomaticKaraokeAsync(this, token);
        }, () => Dialogs is not null);
        Register("audio/karaoke/automatic/selected", "Automatic K-Timing", async token =>
        {
            if (Dialogs is { } dialogs) await dialogs.ShowSelectedAutomaticKaraokeAsync(this, token);
        }, () => Dialogs is not null && HasAudio && Draft?.IsChanged != true && !HasAutomaticKaraoke &&
            (SelectedEvents.Any(line => !line.IsComment) || SelectedEvents.Count == 0 && SelectedEvent is { IsComment: false }));
        Register("karaoke/automatic/apply", "Commit Automatic K-Timing", token =>
        {
            CommitAutomaticKaraoke(token);
            return ValueTask.CompletedTask;
        }, () => HasAutomaticKaraoke);
        Register("karaoke/automatic/discard", "Discard Automatic K-Timing Review", _ =>
        {
            var state = KaraokeState!;
            var resetActive = SelectedEvent is { } selected && state.Karaoke.GetValueOrDefault(selected)?.AutomaticSource is not null;
            foreach (var line in state.Karaoke.Where(pair => pair.Value.AutomaticSource is not null).Select(pair => pair.Key).ToArray())
                state.Karaoke.Remove(line);
            if (resetActive)
            {
                EnsureKaraokeSafe();
                if (KaraokePlan is { Changed: true } proposed)
                    ReplaceKaraoke(ToshikiTimingPlan.Restore(proposed.Capture(0) with { Changed = false }));
            }
            state.DraftRevision++;
            state.KaraokeStatus = "Automatic review discarded.";
            if (_workspace.ActiveDocument is { } document)
                document.IsDirty = state.Editor.IsDirty || Draft?.IsChanged == true || state.UnsavedSource ||
                    state.Karaoke.Values.Any(entry => entry.Plan.Changed);
            NotifyKaraoke();
            return ValueTask.CompletedTask;
        }, () => HasAutomaticKaraoke);
    }

    internal YohaneEditorSession CaptureYohaneSession()
    {
        var id = _activeId ?? throw new InvalidOperationException("Open a subtitle tab first.");
        var state = _documents[id];
        var editor = state.Editor;
        var selected = SelectedEvents.ToHashSet();
        if (selected.Count == 0 && SelectedEvent is { } current) selected.Add(current);
        var lines = editor.Document.Events.Where(line => selected.Contains(line) && !line.IsComment)
            .Select(line => new YohaneEditorLine(line, KaraokeFields(line), line.Text, line.StartMilliseconds, line.EndMilliseconds)).ToArray();
        var audio = state.Media?.AudioProvider;
        var info = audio?.Info;
        var duration = info is { SampleRate: > 0 } format ? (long)Math.Floor(format.AudioSamples * 1000.0 / format.SampleRate) : 0;
        var primary = PrimaryAudioRange;
        Action<string, AudioClipInterval, CancellationToken>? export =
            audio is null ? null : (path, interval, token) => audio.SaveAudioClip(path, interval, token);
        return new(id, editor, lines, duration, primary,
            () => _activeId == id && ReferenceEquals(KaraokeState, state) && ReferenceEquals(state.Media?.AudioProvider, audio), export);
    }

    internal async Task<YohaneGeneration> GenerateYohaneAsync(YohaneEditorSession session, YohaneModel files,
        YohaneRuntime runtime, YohaneDevice device, string folder, YohaneLyrics[] lyrics, YohaneReading[][] readings,
        bool existingRows, bool refine, bool replace, AudioClipInterval range,
        IProgress<string> progress, CancellationToken token)
    {
        CheckYohaneSession(session, existingRows, requireCleanDraft: false);
        var export = session.ExportAudio ?? throw new InvalidOperationException("Open audio or a video with audio before aligning.");
        if (lyrics.Length == 0 || lyrics.Length != readings.Length || existingRows && lyrics.Length != session.Lines.Length)
            throw new ArgumentException("Choose the subtitle events or paste one lyric per line.");
        if (existingRows && !replace && lyrics.Any(line => line.HasExistingTiming))
            throw new ArgumentException("Some events already have karaoke timing. Select Replace existing karaoke to change them.");

        var intervals = GetYohaneIntervals(session, refine, range);

        var generated = await Task.Run(async () =>
        {
            var morae = lyrics.Select((line, index) => line.Map(readings[index])).ToArray();
            progress.Report("Verifying the local model files…");
            if (await files.CheckAsync(folder, token).ConfigureAwait(false) is { } error)
                throw new InvalidDataException(error + " Open Model Setup to install or check the model.");
            if (!runtime.IsInstalled(device))
                throw new InvalidOperationException("Install the local runtime for the selected device before aligning.");
            var temporary = Directory.CreateTempSubdirectory("yoake-yohane-");
            try
            {
                var clips = new YohaneClip[intervals.Length];
                for (var i = 0; i < intervals.Length; i++)
                {
                    token.ThrowIfCancellationRequested();
                    progress.Report($"Decoding audio interval {i + 1} of {intervals.Length}…");
                    var wav = Path.Combine(temporary.FullName, $"{i}.wav");
                    export(wav, intervals[i], token);
                    YohaneMora[][] inputs = refine ? [morae[i]] : morae;
                    clips[i] = new(wav, inputs.Select(line => line.Select(unit => unit.Tokens).ToArray()).ToArray());
                }
                var alignment = await runtime.AlignAsync(device, folder, clips, progress, token).ConfigureAwait(false);
                if (alignment.Clips.Length != clips.Length || alignment.Clips.Where((clip, i) => clip.Length != clips[i].Lines.Length).Any())
                    throw new InvalidDataException("Yohane returned an unexpected number of lines.");
                var output = new YohaneTimedLine[lyrics.Length];
                for (var i = 0; i < output.Length; i++)
                {
                    token.ThrowIfCancellationRequested();
                    var interval = intervals[refine ? i : 0];
                    var durations = alignment.Clips[refine ? i : 0][refine ? 0 : i];
                    output[i] = lyrics[i].Render(morae[i], durations, interval.StartMilliseconds,
                        refine ? interval.StartMilliseconds : null, refine ? interval.EndMilliseconds : null);
                }
                var audioSeconds = intervals.Sum(interval => interval.EndMilliseconds - interval.StartMilliseconds) / 1000d;
                return new YohaneGeneration(output, alignment.InferenceSeconds, audioSeconds, existingRows);
            }
            finally
            {
                try { temporary.Delete(recursive: true); }
                catch (IOException cleanupError) { _registry.ReportFailure("karaoke/automatic/cleanup", cleanupError); }
                catch (UnauthorizedAccessException cleanupError) { _registry.ReportFailure("karaoke/automatic/cleanup", cleanupError); }
            }
        }, token);
        token.ThrowIfCancellationRequested();
        CheckYohaneSession(session, existingRows, requireCleanDraft: false);
        return generated;
    }

    internal static AudioClipInterval[] GetYohaneIntervals(YohaneEditorSession session, bool refine, AudioClipInterval range)
    {
        var intervals = refine ? session.Lines.Select(line => new AudioClipInterval(
            line.Start ?? -1, line.End ?? -1)).ToArray() : [range];
        if (intervals.Any(interval => interval.StartMilliseconds < 0 ||
            interval.EndMilliseconds <= interval.StartMilliseconds || interval.EndMilliseconds > session.AudioDuration))
            throw new ArgumentException("Choose valid audio bounds within the loaded source. Untimed lines need Generate line and syllable timing.");
        if (intervals.Any(interval => interval.EndMilliseconds - interval.StartMilliseconds > 180000))
            throw new ArgumentException(refine
                ? "A selected event is longer than three minutes. Shorten its timing or choose a smaller lyric range."
                : "The selected audio range is longer than three minutes. Set Start and End to the song section you want to align. For lyrics with existing line timings, use Refine within existing event times.");
        return intervals;
    }

    private void CheckYohaneSession(YohaneEditorSession session, bool existingRows, bool requireCleanDraft)
    {
        if (_disposed || !session.IsCurrent() || !ReferenceEquals(ActiveEditor, session.Editor))
            throw new InvalidOperationException("The subtitle tab or audio source changed. Reopen Automatic K-Timing for that source.");
        if (!existingRows && !requireCleanDraft) return;
        if (HasGesture || HasEditOperation || requireCleanDraft && Draft?.IsChanged == true)
            throw new InvalidOperationException("Finish the current edit before reviewing automatic timings.");
        if (existingRows && session.Lines.Any(line => !session.Editor.Document.Events.Contains(line.Event) ||
            !line.Fields.SequenceEqual(KaraokeFields(line.Event)) || AudioTiming?.Get(line.Event) is not null))
            throw new InvalidOperationException("A selected line or its pending timing changed. Commit or cancel pending edits and generate the timings again.");
    }

    internal void ReviewYohane(YohaneEditorSession session, YohaneGeneration generation, CancellationToken token)
    {
        CheckYohaneSession(session, generation.ExistingRows, requireCleanDraft: true);
        var state = KaraokeState!;
        if (state.Karaoke.Values.Any(entry => entry.Plan.Changed))
            throw new InvalidOperationException("Commit or cancel the previous Toshiki review before starting another.");
        var plans = generation.Lines.Select(result =>
        {
            var initial = new ToshikiTimingPlan(result.Text, result.Start, result.End, autoCut: false);
            return ToshikiTimingPlan.Restore(initial.Capture(0) with { Changed = true });
        }).ToArray();
        token.ThrowIfCancellationRequested();
        if (generation.ExistingRows)
        {
            if (plans.Length != session.Lines.Length) throw new InvalidDataException("Timing results do not match the selected rows.");
            for (var i = 0; i < plans.Length; i++)
            {
                var target = session.Lines[i];
                state.Karaoke[target.Event] = new(plans[i], target.Fields, target.Text);
            }
            SelectedEvent = session.Lines[0].Event;
        }
        else
        {
            // Pasted lyrics have no existing event to preview. The user confirms
            // insertion in the review dialog; all new events share one undo step.
            AssEvent? first = null;
            using (session.Editor.BeginUpdate())
            using (var transaction = session.Editor.Undo.BeginTransaction("Insert automatic karaoke lyrics"))
            {
                var after = SelectedEvent;
                foreach (var result in generation.Lines)
                {
                    token.ThrowIfCancellationRequested();
                    after = after is null ? session.Editor.Insert(null, true, result.Start) :
                        session.Editor.InsertAtVideoTime(after, true, result.Start, result.End - result.Start);
                    session.Editor.SetTiming(after, result.Start, result.End);
                    session.Editor.SetField(after, "Text", result.Text, "Insert automatic karaoke lyrics");
                    first ??= after;
                }
                token.ThrowIfCancellationRequested();
                transaction.Commit();
            }
            SelectedEvent = first;
        }
        state.KaraokeEnabled = true;
        EnsureKaraokeSafe();
        state.DraftRevision++;
        if (_workspace.ActiveDocument is { } document) document.IsDirty = true;
        state.KaraokeStatus = generation.ExistingRows
            ? "Review generated boundaries in Toshiki. Commit Automatic K-Timing applies the whole batch."
            : "Timed lyrics inserted. Review their boundaries in Toshiki.";
        EnsureVideoAudioViewForTiming();
        NotifyKaraoke();
    }

    private void EnsureVideoAudioViewForTiming()
    {
        if (!ShowAudio && HasAudio)
            Actions[_media?.HasVideo == true ? CommandIds.ViewAudioVideo : CommandIds.ViewAudio].Execute(null);
    }

    private void CommitAutomaticKaraoke(CancellationToken token)
    {
        var state = KaraokeState ?? throw new InvalidOperationException("Open the reviewed subtitle tab.");
        var batch = state.Karaoke.Where(pair => pair.Value.AutomaticSource is not null).ToArray();
        if (batch.Length == 0) return;
        if (Draft?.IsChanged == true || batch.Any(pair => !KaraokeOwns(pair.Key, pair.Value) ||
            !state.Editor.Document.Events.Contains(pair.Key) || AudioTiming?.Get(pair.Key) is not null))
            throw new InvalidOperationException("The source or pending timing changed during review. Discard the automatic review and generate again.");
        _publishingKaraoke = true;
        try
        {
            using (state.Editor.BeginUpdate())
            using (var transaction = state.Editor.Undo.BeginTransaction("Automatic Japanese K-Timing"))
            {
                foreach (var (line, entry) in batch)
                {
                    token.ThrowIfCancellationRequested();
                    state.Editor.SetField(line, "Start", KaraokeTime(entry.Plan.Start, line.Start), "Automatic Japanese K-Timing");
                    state.Editor.SetField(line, "End", KaraokeTime(entry.Plan.End, line.End), "Automatic Japanese K-Timing");
                    state.Editor.SetField(line, "Text", entry.Plan.PreviewText, "Automatic Japanese K-Timing");
                }
                token.ThrowIfCancellationRequested();
                transaction.Commit();
            }
            foreach (var (line, _) in batch) state.Karaoke.Remove(line);
            ReloadDraft();
            EnsureKaraokeSafe();
        }
        finally { _publishingKaraoke = false; }
        state.KaraokeStatus = "Automatic K-Timing committed. One Undo restores the batch.";
        NotifyKaraoke();
    }
}
