using Yoake.Core.Media;
using Yoake.Core.Audio;
using Yoake.Core.Settings;

namespace Yoake.UI.ViewModels;

public sealed partial class MainWindowViewModel
{
    public int? ProjectScrollRow=>VisualState is {HasProjectScroll:true} state?state.GridScrollRow:null;
    public async Task RestoreProjectVideoAsync(Guid? owner)
    {
        if(owner is not {} id||_activeId!=id||!_documents.TryGetValue(id,out var state)||
            state.PendingProjectView is not {} view||_media?.HasVideo!=true)return;
        state.PendingProjectView=null;
        if(view.Aspect is {} aspect)
        {
            // Aegisub's default aspect uses the provider's display aspect
            // (including sample aspect ratio), not necessarily storage width.
            state.VideoAspect=aspect.Kind==VideoAspectKind.Default?InitialVideoAspect(_media.VideoProvider):aspect;
            OnPropertyChanged(nameof(VideoAspectRatio));
        }
        var zoom = _settings.ForceDefaultVideoZoom ? _settings.VideoDefaultZoomEighths * .125 : view.VideoZoom;
        if (zoom is { } effectiveZoom)
        {
            state.VideoView.SetWindowZoom(effectiveZoom);
            VideoWindowZoomRequested?.Invoke(this,EventArgs.Empty);
        }
        NotifyVideoPresentation();
        if(view.VideoPosition is {} frame&&FrameTimes.Count>0)
            await SeekFrameAsync(frame);
        if(_activeId==id)OnPropertyChanged(nameof(ProjectScrollRow));
    }
    private static IEnumerable<string> ProjectAssetReferences(Yoake.Core.Subtitles.AssDocument document,string? subtitlePath)
    {
        var links = SubtitleMediaLinks.Read(document,subtitlePath ?? "Untitled.ass");
        return new[] { links.Video,links.Audio,links.Timecodes,links.Keyframes }
            .Where(path=>path is not null && !path.StartsWith("?dummy:",StringComparison.OrdinalIgnoreCase)&&!SyntheticAudio.TryParse(path,out _)).Select(path=>path!);
    }
    private async Task OpenAssociatedMediaAsync(string subtitlePath,Guid owner,CancellationToken token)
    {
        if (UserPreferences.LinkedFiles == LinkedFilePolicy.Never || !_documents.TryGetValue(owner,out var state)) return;
        var links = SubtitleMediaLinks.Read(state.Editor.Document,subtitlePath);
        bool Current() => !_disposed && _activeId == owner && _documents.TryGetValue(owner,out var live) && ReferenceEquals(live,state);
        var inferred = !links.VideoSpecified && !links.AudioSpecified ? FindSiblingMedia(subtitlePath) : null;
        if (UserPreferences.LinkedFiles == LinkedFilePolicy.Ask)
        {
            var files = new[] { links.Video, links.Audio, links.Timecodes, links.Keyframes, inferred }
                .OfType<string>().Where(path => path.StartsWith("?dummy:", StringComparison.OrdinalIgnoreCase) || SyntheticAudio.TryParse(path,out _) || File.Exists(path))
                .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            if (files.Length == 0 || Dialogs is null || !await Dialogs.ConfirmLinkedFilesAsync(files, token)) return;
            token.ThrowIfCancellationRequested();
        }
        async Task OpenAudio(string path)
        {
            if (!Current()) return;
            var opened = await OpenMediaTrackAsync(path,false,token,audioTrackIndex:links.AudioStream);
            token.ThrowIfCancellationRequested();
            if (!opened && links.AudioStream is not null && Current())
            {
                // A remux can change stream numbering. Keep the project usable
                // when the recorded stream disappears, and report the fallback.
                if (await OpenMediaTrackAsync(path,false,token)) SubtitleStatus = "The saved audio stream could not be opened; using the first available stream.";
            }
        }
        if (!Current()) return;
        OpeningSubtitleText = $"Opening associated media for {Path.GetFileName(subtitlePath)}…";
        OnPropertyChanged(nameof(OpeningSubtitleText));
        foreach (var (command,path) in new[] { ("timecode/open",links.Timecodes),("keyframe/open",links.Keyframes) })
        {
            if (!Current()) return;
            token.ThrowIfCancellationRequested();
            if (path is not null && File.Exists(path)) await _registry.InvokeAsync(command,new(owner),path,token);
        }
        if (!Current()) return;
        if (links.Video is {} video && (video.StartsWith("?dummy:",StringComparison.OrdinalIgnoreCase) || File.Exists(video)))
        {
            var combined = !video.StartsWith("?dummy:",StringComparison.OrdinalIgnoreCase) &&
                (!links.AudioSpecified && UserPreferences.AutoOpenVideoAudio ||
                links.Audio is {} combinedAudio && SameMediaPath(video,combinedAudio));
            if (combined)
            {
                var opened = await OpenMediaAsync(video,links.AudioStream,token);
                token.ThrowIfCancellationRequested();
                if (!opened && links.AudioStream is not null && Current() && await OpenMediaAsync(video,parent:token))
                    SubtitleStatus = "The saved audio stream could not be opened; using the first available stream.";
            }
            else
            {
                await OpenMediaTrackAsync(video,true,token,openEmbeddedAudio:false);
                token.ThrowIfCancellationRequested();
                if (Current() && links.Audio is {} separateAudio && (SyntheticAudio.TryParse(separateAudio,out _)||File.Exists(separateAudio))) await OpenAudio(separateAudio);
            }
        }
        else if (links.Audio is {} audio && (SyntheticAudio.TryParse(audio,out _)||File.Exists(audio))) await OpenAudio(audio);
        else if (inferred is not null)
        {
            if (UserPreferences.AutoOpenVideoAudio) await OpenMediaAsync(inferred,parent:token);
            else await OpenMediaTrackAsync(inferred, true, token, openEmbeddedAudio: false);
        }
    }
}
