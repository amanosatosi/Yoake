using System.Globalization;
using Yoake.Core.Settings;
using Yoake.Core.Subtitles;

namespace Yoake.UI.ViewModels;

public sealed partial class MainWindowViewModel
{
    private int _lastPlayResChoice = 0;
    private int _lastMissingLayoutChoice = 1;
    private async Task ReconcileVideoResolutionAsync(Guid owner, DocumentState state, CancellationToken token)
    {
        if (state.Media?.VideoProvider is not { } provider) return;
        state.HasOpenedVideo = true;
        var preferences = UserPreferences;

        var editor = state.Editor;
        var document = editor.Document;
        var sourceRevision = document.Revision;
        var draftRevision = state.DraftRevision;
        bool Current() => !token.IsCancellationRequested && !_disposed && _activeId == owner &&
            _documents.TryGetValue(owner, out var current) && ReferenceEquals(current, state) &&
            ReferenceEquals(state.Media?.VideoProvider, provider) && document.Revision == sourceRevision &&
            draftRevision == state.DraftRevision && Draft?.IsChanged != true && !HasGesture &&
            !state.Karaoke.Values.Any(entry => entry.Plan.Changed);
        if (!Current()) return;
        var native = provider.SourceInfo;
        if (native.Width <= 0 || native.Height <= 0) return;
        var encodedAspect = (double)native.Width / native.Height;
        var dar = provider.DisplayAspectRatio;
        if (!double.IsFinite(dar) || dar <= 0) dar = encodedAspect;
        // PlayRes matching in Aegisub 3.2.2 uses the decoded storage size,
        // not a display-aspect-corrected size. LayoutRes remains independent.
        var storage = (Width: native.Width, Height: native.Height);
        var video = (Width: (int)Math.Round(native.Width * Math.Max(1, dar / encodedAspect), MidpointRounding.AwayFromZero),
            Height: (int)Math.Round(native.Height * Math.Max(1, encodedAspect / dar), MidpointRounding.AwayFromZero));
        if (video.Width <= 0 || video.Height <= 0) return;
        var rawX = document.GetScriptInfo("PlayResX");
        var rawY = document.GetScriptInfo("PlayResY");
        var hasX = int.TryParse(rawX, out var x) && x > 0;
        var hasY = int.TryParse(rawY, out var y) && y > 0;
        var script = ResampleGeometry.ReadResolution(rawX, rawY);
        var decision = VideoScriptResolution.Decide(hasX ? x : 0, hasY ? y : 0, storage,
            provider.IsDummy, preferences.ScriptResolutionMismatch);
        var layout = ReadLayout(document);
        var info = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            var resample = decision == VideoScriptResolutionAction.Resample;
            var set = decision is VideoScriptResolutionAction.Initialize or VideoScriptResolutionAction.Set;
            var aspect = ResampleAspect.Stretch;
            if (decision == VideoScriptResolutionAction.Ask && Dialogs is { } scriptDialog)
            {
                var changed = VideoScriptResolution.AspectChanged(script, storage);
                string[] choices = changed
                    ? ["Leave resolution as it is", "Set to video resolution (headers only)", "Resample script (stretch)", "Resample script (add borders)", "Resample script (remove borders)"]
                    : ["Leave resolution as it is", "Set to video resolution (headers only)", "Resample script"];
                var choice = await scriptDialog.ChooseVideoResolutionAsync("Resolution mismatch",
                    $"Video resolution: {Format(storage)}\nScript resolution: {Format(script)}",
                    choices, Math.Clamp(_lastPlayResChoice, 0, choices.Length - 1), token);
                if (choice >= 0 && choice < choices.Length)
                {
                    _lastPlayResChoice = choice;
                    set = choice == 1;
                    resample = choice >= 2;
                    if (resample) aspect = (ResampleAspect)(choice - 2);
                }
            }
            if (set) WriteResolution(info, "PlayRes", storage);
            if (!Current()) return;

            (int Width, int Height)? targetLayout = null;
            if (!provider.IsDummy && layout is null)
            {
                var effectiveScript = set || resample ? storage : script;
                switch (preferences.MissingLayoutResolution)
                {
                    case MissingLayoutResolutionMode.SetFromVideo: targetLayout = video; break;
                    case MissingLayoutResolutionMode.SetFromScript: targetLayout = effectiveScript; break;
                    case MissingLayoutResolutionMode.Ask when Dialogs is { } missingLayoutDialog:
                        var choice = await missingLayoutDialog.ChooseVideoResolutionAsync("Missing layout resolution",
                            "Choose a layout resolution for this subtitle script.",
                            ["Leave LayoutRes unset", $"Use video resolution ({Format(video)})", $"Use script resolution ({Format(effectiveScript)})"],
                            _lastMissingLayoutChoice, token);
                        if (choice is >= 0 and <= 2) _lastMissingLayoutChoice = choice;
                        targetLayout = choice switch { 1 => video, 2 => effectiveScript, _ => null };
                        break;
                }
            }
            else if (!provider.IsDummy && layout is not null && layout.Value != video && Dialogs is { } layoutMismatchDialog &&
                (preferences.LayoutResolutionMismatch == LayoutResolutionMismatchMode.Always ||
                 preferences.LayoutResolutionMismatch == LayoutResolutionMismatchMode.AspectRatioChanges && AspectChanged(layout.Value, video)) &&
                await layoutMismatchDialog.ConfirmVideoResolutionAsync("Layout resolution mismatch",
                    $"Change the stored layout resolution from {Format(layout.Value)} to the video’s {Format(video)}?",
                    "Change layout resolution", token))
                targetLayout = video;
            if (!Current()) return;
            if (targetLayout is { } target) WriteResolution(info, "LayoutRes", target);

            if (resample)
            {
                var snapshot = editor.CaptureResample();
                var options = new ResampleOptions(script.Width, script.Height, storage.Width, storage.Height, aspect);
                ResamplePlan? plan = null;
                var job = _jobs.Run("Match subtitle resolution to video", cancellation =>
                {
                    plan = snapshot.Calculate(options, cancellation);
                    return Task.CompletedTask;
                }, token);
                await job.Completion;
                if (!Current()) return;
                if (plan!.Warnings.Count > 0)
                {
                    SubtitleStatus = $"Resolution retained. {plan.Warnings.Count} subtitle fields or tags require review before resampling.";
                    return;
                }
                editor.ApplyResample(plan, token, info);
            }
            else if (info.Count > 0) editor.SetScriptInfo(info);
            if (resample || info.Count > 0)
            {
                OnPropertyChanged(nameof(ScriptResolution));
                SubtitleStatus = "Updated subtitle resolution. Undo restores the prior script.";
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or OverflowException)
        { _registry.ReportFailure("video/resolution", error); }
    }

    private static (int Width, int Height)? ReadLayout(AssDocument document) =>
        int.TryParse(document.GetScriptInfo("LayoutResX"), out var width) && width > 0 &&
        int.TryParse(document.GetScriptInfo("LayoutResY"), out var height) && height > 0 ? (width, height) : null;

    private static bool AspectChanged((int Width, int Height) layout, (int Width, int Height) video) =>
        Math.Abs((double)layout.Width * video.Height / (video.Width * (double)layout.Height) - 1) > .01;

    private static string Format((int Width, int Height) size) => $"{size.Width}×{size.Height}";

    private static void WriteResolution(Dictionary<string, string> values, string property, (int Width, int Height) size)
    {
        values[property + "X"] = size.Width.ToString(CultureInfo.InvariantCulture);
        values[property + "Y"] = size.Height.ToString(CultureInfo.InvariantCulture);
    }
}
