using System.Globalization;
using Yoake.Core.Settings;
using Yoake.Core.Subtitles;

namespace Yoake.UI.ViewModels;

public sealed partial class MainWindowViewModel
{
    private async Task ReconcileVideoResolutionAsync(Guid owner, DocumentState state, CancellationToken token)
    {
        if (state.Media?.VideoProvider is not { } provider) return;
        var first = !state.HasOpenedVideo;
        state.HasOpenedVideo = true;
        var preferences = UserPreferences;
        var initialize = first && preferences.UseFirstVideoResolution && state.PlaceholderBaseline is not null &&
            _workspace.Documents.Any(session => session.Id == owner && session.Path is null);
        if (!initialize && preferences.ScriptResolutionMismatch == ScriptResolutionMismatchMode.Never &&
            preferences.MissingLayoutResolution == MissingLayoutResolutionMode.Never &&
            preferences.LayoutResolutionMismatch == LayoutResolutionMismatchMode.Never) return;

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
        var video = (Width: native.Width, Height: native.Height);
        if (video.Width <= 0 || video.Height <= 0) return;
        var script = ResampleGeometry.ReadResolution(document.GetScriptInfo("PlayResX"), document.GetScriptInfo("PlayResY"));
        var layout = ReadLayout(document);
        var info = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            var resample = false;
            if (initialize) WriteResolution(info, "PlayRes", video);
            else if (script != video)
                resample = preferences.ScriptResolutionMismatch == ScriptResolutionMismatchMode.Resample ||
                    preferences.ScriptResolutionMismatch == ScriptResolutionMismatchMode.Ask && Dialogs is { } scriptDialog &&
                    await scriptDialog.ConfirmVideoResolutionAsync("Script resolution",
                        $"Resample the script from {Format(script)} to the video’s {Format(video)}?", "Resample", token);
            if (!Current()) return;

            (int Width, int Height)? targetLayout = null;
            if (layout is null)
            {
                targetLayout = preferences.MissingLayoutResolution switch
                {
                    MissingLayoutResolutionMode.SetFromVideo => video,
                    MissingLayoutResolutionMode.SetFromScript => initialize || resample ? video : script,
                    MissingLayoutResolutionMode.Ask when Dialogs is { } missingLayoutDialog &&
                        await missingLayoutDialog.ConfirmVideoResolutionAsync("Missing layout resolution",
                            $"Set the script’s layout resolution to {Format(video)}?", "Set layout resolution", token) => video,
                    _ => null
                };
            }
            else if (layout.Value != video && Dialogs is { } layoutMismatchDialog &&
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
                var options = new ResampleOptions(script.Width, script.Height, video.Width, video.Height);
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
