using Yoake.Core.Media;
using Yoake.UI.Services;
using Yoake.UI.Commands;

namespace Yoake.UI.ViewModels;

public sealed record OpenEmbeddedSubtitlesRequest(string Path,ulong? TrackNumber=null,bool LoadMedia=true);
public sealed partial class MainWindowViewModel
{
    private void ReplaceEmbeddedDocument(Yoake.Core.Workspace.DocumentSession session,DocumentState previous,Yoake.Core.Subtitles.AssDocument document,string path,ulong number)
    {
        var id=session.Id;CaptureActiveDocumentView();CancelGesture();StopPlayback();CancelDelayedPreview();
        Interlocked.Increment(ref _seekGeneration);_editBurstDelay?.Cancel();
        previous.FrameExtraction?.Cancel();previous.Search.Cancellation?.Cancel();previous.SelectionCancellation?.Cancel();
        previous.Editing?.Cancel();previous.AudioExport?.Cancel();previous.Loading?.Cancel();previous.VideoLoading?.Cancel();previous.AudioLoading?.Cancel();previous.TimecodeLoading?.Cancel();previous.KeyframeLoading?.Cancel();
        ResetAudioAnalysis(previous);previous.AudioAnalysis.Dispose();
        SearchWindowCloseRequested?.Invoke(this,new(id));DrawingDocumentClosed?.Invoke(id);CloseAutomationDocument(id);
        session.Path=null;session.Title=Path.GetFileNameWithoutExtension(path)+$" — track {number}.ass";
        Draft=null;
        Attach(session,document);
        var state=_documents[id];state.UnsavedSource=true;state.ImportedContainerPath=Path.GetFullPath(path);
        state.Media=previous.Media;previous.Media=null;
        state.FrameTiming=previous.FrameTiming;state.ProviderFrameTiming=previous.ProviderFrameTiming;
        state.ExternalTimecodes=previous.ExternalTimecodes;state.TimecodePath=previous.TimecodePath;state.TimecodeLinkChanged=previous.TimecodeLinkChanged;
        state.ExternalKeyframes=previous.ExternalKeyframes;state.KeyframePath=previous.KeyframePath;state.KeyframeLinkChanged=previous.KeyframeLinkChanged;
        state.Waveform=previous.Waveform;state.AudioStart=previous.AudioStart;state.AudioSpan=previous.AudioSpan;
        state.VideoAspect=previous.VideoAspect;state.VideoView=previous.VideoView;state.HasOpenedVideo=previous.HasOpenedVideo;state.VideoProviderRevision=previous.VideoProviderRevision;
        state.MediaLinksChanged=previous.MediaLinksChanged;state.Time=CurrentTimeSeconds;
        SynchronizeActiveDocument();session.IsDirty=true;
    }
    private void RegisterEmbeddedSubtitleCommands()
    {
        _registry.Register(new(new("subtitle/open/video","Open subtitles from video…","Replace the active subtitle document with an embedded ASS or UTF-8 track","Subtitle"),async (invocation,token)=>
        {
            var request=invocation.Parameter as OpenEmbeddedSubtitlesRequest;
            if(request is null)
            {
                var path=VideoSourcePath;
                if(path is null||!File.Exists(path))path=Dialogs is {} dialogs?await dialogs.OpenVideoAsync():null;
                if(path is null)return;request=new(path);
            }
            var owner=_activeId;var original=ActiveEditor;
            using var cancellation=CancellationTokenSource.CreateLinkedTokenSource(token);
            _subtitleOpenCancellation=cancellation;OpeningSubtitleText=$"Reading subtitle tracks in {Path.GetFileName(request.Path)}…";
            OnPropertyChanged(nameof(OpeningSubtitleText));OpeningSubtitle=true;
            var published=false;var mediaWarning="";
            try
            {
                var tracks=await Task.Run(()=>MatroskaSubtitles.ReadTracks(request.Path,cancellation.Token),cancellation.Token);
                if(!tracks.Any(t=>t.Supported))throw new NotSupportedException("No supported subtitle tracks were found. Use an uncompressed Matroska ASS or UTF-8 track.");
                var number=request.TrackNumber;
                if(number is null)number=tracks.Length==1&&tracks[0].Supported?tracks[0].Number:Dialogs is {} chooser?await chooser.ChooseSubtitleTrackAsync(tracks,cancellation.Token):null;
                cancellation.Token.ThrowIfCancellationRequested();if(number is null)return;
                OpeningSubtitleText="Extracting embedded subtitles…";OnPropertyChanged(nameof(OpeningSubtitleText));
                var document=await Task.Run(()=>MatroskaSubtitles.Extract(request.Path,number.Value,cancellation.Token),cancellation.Token);
                cancellation.Token.ThrowIfCancellationRequested();
                if(_disposed||owner is not {} id||_activeId!=id||!ReferenceEquals(original,ActiveEditor)||
                    _workspace.ActiveDocument is not {} session||!_documents.TryGetValue(id,out var previous))return;
                bool Current()=>!_disposed&&_activeId==id&&ReferenceEquals(original,ActiveEditor);
                var dirty=session.IsDirty||previous.Editor.IsDirty||previous.UnsavedSource||Draft?.IsChanged==true||
                    previous.Karaoke.Values.Any(k=>k.Plan.Changed)||HasDrawingDraft?.Invoke(id)==true;
                if(dirty)
                {
                    var choice=Dialogs is {} dialogs?await dialogs.ConfirmEmbeddedReplaceAsync(session.Title):EmbeddedOpenChoice.Cancel;
                    cancellation.Token.ThrowIfCancellationRequested();if(!Current())return;
                    if(choice==EmbeddedOpenChoice.Cancel)return;
                    if(choice==EmbeddedOpenChoice.NewWindow)
                    {
                        await Dialogs!.OpenEmbeddedInNewWindowAsync(request with {TrackNumber=number});
                        SubtitleStatus="Opening embedded subtitles in a new window.";return;
                    }
                    if(choice==EmbeddedOpenChoice.Save)
                    {
                        if(HasDrawingDraft?.Invoke(id)==true||previous.Karaoke.Values.Any(k=>k.Plan.Changed))
                        {SubtitleStatus="Apply or revert pending drawing or karaoke edits before saving.";return;}
                        if(!await SaveAsync()||!Current())return;
                    }
                }
                cancellation.Token.ThrowIfCancellationRequested();if(!Current())return;
                var reuse=previous.Media?.VideoSourcePath is {} video&&SameMediaPath(video,request.Path);
                ReplaceEmbeddedDocument(session,previous,document,request.Path,number.Value);
                published=true;
                if(request.LoadMedia&&!reuse)
                {
                    OpeningSubtitleText="Opening episode video and audio…";OnPropertyChanged(nameof(OpeningSubtitleText));
                    _subtitleOpenMediaDocument=session.Id;
                    if(!await OpenMediaAsync(request.Path))mediaWarning=" Video/audio could not be opened; see the media status.";
                    cancellation.Token.ThrowIfCancellationRequested();
                }
                SubtitleStatus=$"Extracted {document.Events.Count} events. Save As to choose an ASS destination."+mediaWarning;
            }
            catch(OperationCanceledException) when(cancellation.IsCancellationRequested){SubtitleStatus=published?"Subtitles were extracted; media opening was canceled. Save As to retain the imported document.":"Subtitle extraction canceled.";}
            finally
            {
                _subtitleOpenMediaDocument=null;
                if(ReferenceEquals(_subtitleOpenCancellation,cancellation))_subtitleOpenCancellation=null;
                OpeningSubtitle=false;
            }
        },_=>!OpeningSubtitle));
        Actions["subtitle/open/video"]=new RegistryCommand(_registry,"subtitle/open/video",CurrentContext,hotkeys:()=>HotkeyProfile);
    }
}
