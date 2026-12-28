using Yoake.Core.Subtitles;

namespace Yoake.UI.Services;

public enum UnsavedChoice { Cancel, Discard, Save }
public enum EmbeddedOpenChoice { Cancel, Discard, Save, NewWindow }
public interface IEditorDialogs
{
    Task ShowMotionTrackingAsync(Yoake.UI.ViewModels.MainWindowViewModel model, CancellationToken token) => throw new NotSupportedException("Motion tracking is unavailable.");
    Task ShowResampleAsync(Yoake.UI.ViewModels.MainWindowViewModel model,Guid id,CancellationToken token)=>throw new NotSupportedException("Resolution resampling is unavailable.");
    Task ShowFontManagerAsync(Yoake.UI.Fonts.FontCatalogService catalog, Yoake.Core.Subtitles.AssDocument? document,
        CancellationToken token) => Task.CompletedTask;
    Task ShowFontCollectorAsync(Yoake.UI.ViewModels.MainWindowViewModel model,Guid id,CancellationToken token)=>throw new NotSupportedException("Fonts Collector is unavailable.");
    Task ShowAttachmentsAsync(Yoake.UI.ViewModels.MainWindowViewModel model,Guid id,CancellationToken token)=>throw new NotSupportedException("Attachment manager is unavailable.");
    Task<bool> ConfirmAttachmentOverwriteAsync(string path,CancellationToken token)=>Task.FromResult(false);
    Task ShowRecoveryAsync(Yoake.UI.ViewModels.MainWindowViewModel model,CancellationToken token)=>throw new NotSupportedException("Recovery manager is unavailable.");
    Task<bool> ConfirmRecoveryDiscardAsync(string name,CancellationToken token)=>Task.FromResult(false);
    Task SetVideoDetachedAsync(bool detached, CancellationToken token) => throw new NotSupportedException("Detached Video is unavailable.");
    Task ShowMangetsuMetadataAsync(Yoake.UI.ViewModels.MainWindowViewModel model,Guid owner,CancellationToken token)=>throw new NotSupportedException("Mangetsu metadata is unavailable.");
    Task ShowAssistantAsync(Yoake.UI.ViewModels.MainWindowViewModel model,Guid owner,Yoake.UI.ViewModels.EditorAssistantMode mode,CancellationToken token)=>throw new NotSupportedException("Assistants are unavailable.");
    Task ShowOptionsAsync(Yoake.UI.ViewModels.MainWindowViewModel model) => throw new NotSupportedException("Options are unavailable.");
    Task ShowAutomaticKaraokeAsync(Yoake.UI.ViewModels.MainWindowViewModel model, CancellationToken token) =>
        throw new NotSupportedException("Automatic K-Timing is unavailable.");
    Task ShowSelectedAutomaticKaraokeAsync(Yoake.UI.ViewModels.MainWindowViewModel model, CancellationToken token) =>
        throw new NotSupportedException("Selected-line Automatic K-Timing is unavailable.");
    Task ShowLogAsync(string path)=>throw new NotSupportedException("Log window is unavailable.");
    Task<string?> OpenAutomationScriptAsync() => Task.FromResult<string?>(null);
    Task ShowAutomationManagerAsync(Yoake.UI.ViewModels.MainWindowViewModel model) => Task.CompletedTask;
    Task OpenAutomationAppearanceDirectoryAsync(DirectoryInfo directory) => Task.CompletedTask;
    Task<Yoake.Core.Automation.AutomationMenuLayout?> ShowAutomationLayoutAsync(Yoake.UI.ViewModels.MainWindowViewModel model) =>
        Task.FromResult<Yoake.Core.Automation.AutomationMenuLayout?>(null);
    Task<AutomationSearchPaths?> EditAutomationPathsAsync(IReadOnlyList<string> autoload, IReadOnlyList<string> includes) => Task.FromResult<AutomationSearchPaths?>(null);
    Task<Yoake.Core.Automation.AutomationDialogResult> ShowAutomationDialogAsync(Yoake.Core.Automation.AutomationDialogRequest request, CancellationToken cancellationToken) => throw new NotSupportedException("Automation dialogs are unavailable.");
    IAutomationProgressSession? BeginAutomationProgress(string title) => null;
    Task<IReadOnlyList<string>?> ShowAutomationFileDialogAsync(Yoake.Core.Automation.AutomationFileDialogRequest request, CancellationToken token) => throw new NotSupportedException("Automation file dialogs are unavailable.");
    Task<AutomationExportChoice?> ShowAutomationExportAsync(IReadOnlyList<AutomationExportOption> options, IReadOnlyList<string> selected, string encoding, CancellationToken token) => throw new NotSupportedException("Automation export is unavailable.");
    Task<FuriganaReading?> ChooseFuriganaAsync(string source,int start,int end,CancellationToken token=default)=>Task.FromResult<FuriganaReading?>(null);
    Task<string?> ChooseBracketPairAsync(CancellationToken token) => Task.FromResult<string?>(null);
    Task<int?> ChooseLogicalAlignmentAsync(int explicitValue, int inherited, CancellationToken token) => Task.FromResult<int?>(null);
    void PreviewAlignmentDirection(AlignmentDirections direction, Yoake.Core.Hotkeys.KeyModifiers modifiers) { }
    Task<FontChoice?> ChooseFontAsync(string family,string size,CancellationToken token=default)=>Task.FromResult<FontChoice?>(null);
    Task<AssColor?> ChooseColorAsync(AssColor color,CancellationToken token=default)=>Task.FromResult<AssColor?>(null);
    Task<AssColor?> ChooseLiveColorAsync(ColorEditorRequest request, CancellationToken token) =>
        ChooseColorAsync(request.Initial, token);
    Task ShowGradientEditorAsync(GradientEditorRequest request, CancellationToken token) => Task.CompletedTask;
    Task ShowChatStyleEditorAsync(ChatStyleEditorRequest request, CancellationToken token) => Task.CompletedTask;
    Task<ulong?> ChooseSubtitleTrackAsync(IReadOnlyList<Yoake.Core.Media.MatroskaSubtitleTrack> tracks,CancellationToken token=default)=>Task.FromResult<ulong?>(null);
    Task<int?> ChooseAudioTrackAsync(IReadOnlyList<Yoake.Core.Media.AudioTrackInfo> tracks,int? current,CancellationToken token=default)=>Task.FromResult<int?>(null);
    Task<int?> ChooseSubtitleEncodingAsync()=>Task.FromResult<int?>(null);
    int? GetSubtitleGridScrollRow()=>null;
    Task<string?> OpenSubtitleAsync();
    Task<string?> OpenMediaAsync();
    Task<string?> OpenVideoAsync()=>Task.FromResult<string?>(null);
    Task<string?> OpenAudioAsync()=>Task.FromResult<string?>(null);
    Task<Yoake.UI.ViewModels.VideoJumpRequest?> ShowVideoJumpAsync(Yoake.UI.ViewModels.MainWindowViewModel model)=>Task.FromResult<Yoake.UI.ViewModels.VideoJumpRequest?>(null);
    Task<string?> OpenKeyframesAsync()=>Task.FromResult<string?>(null);
    Task<string?> OpenTimecodesAsync()=>Task.FromResult<string?>(null);
    Task<string?> SaveTimecodesAsync(string suggestedName)=>Task.FromResult<string?>(null);
    Task<string?> SaveKeyframesAsync(string suggestedName)=>Task.FromResult<string?>(null);
    Task<string?> SaveAudioClipAsync(string suggestedName)=>Task.FromResult<string?>(null);
    Task<string?> SaveSubtitleAsync(string suggestedName);
    Task<UnsavedChoice> ConfirmUnsavedAsync(string title);
    Task<EmbeddedOpenChoice> ConfirmEmbeddedReplaceAsync(string title)=>Task.FromResult(EmbeddedOpenChoice.Cancel);
    Task OpenEmbeddedInNewWindowAsync(Yoake.UI.ViewModels.OpenEmbeddedSubtitlesRequest request)=>throw new NotSupportedException("Opening a separate window is unavailable.");
    Task<bool> ConfirmRevertAsync();
    Task<bool> ConfirmLinkedFilesAsync(IReadOnlyList<string> paths,CancellationToken token) => Task.FromResult(false);
    async Task<int> ChooseVideoResolutionAsync(string title, string message, string[] choices, int initial, CancellationToken token)
        => await ConfirmVideoResolutionAsync(title, message, choices[Math.Clamp(initial, 0, choices.Length - 1)], token) ? Math.Clamp(initial, 0, choices.Length - 1) : -1;
    Task<bool> ConfirmVideoResolutionAsync(string title,string message,string accept,CancellationToken token) => Task.FromResult(false);
    Task<string?> ReadClipboardAsync();
    Task<PasteOverFields?> ShowPasteOverAsync(PasteOverFields initial,CancellationToken token=default)=>Task.FromResult<PasteOverFields?>(null);
    Task WriteClipboardAsync(string text);
    Task WriteFrameClipboardAsync(Yoake.Native.DecodedVideoFrame image, Func<bool> isCurrent, CancellationToken token) => throw new NotSupportedException("Image clipboard is unavailable.");
    Task<Yoake.Core.Media.DummyVideoOptions?> ShowDummyVideoAsync(Yoake.Core.Media.DummyVideoOptions initial) => Task.FromResult<Yoake.Core.Media.DummyVideoOptions?>(null);
    Task<string?> ShowCustomAspectAsync(double current) => Task.FromResult<string?>(null);
    Task ShowVideoDetailsAsync(Yoake.UI.ViewModels.VideoDetails details) => throw new NotSupportedException("Video details are unavailable.");
    Task ShowStylesAsync(Yoake.Core.Subtitles.SubtitleEditor editor);
    Task ShowScriptInfoAsync(Yoake.Core.Subtitles.SubtitleEditor editor);
    Task ShowFindAsync(Yoake.UI.ViewModels.MainWindowViewModel model);
    Task ShowFindAsync(Yoake.UI.ViewModels.MainWindowViewModel model,bool focusReplacement)=>ShowFindAsync(model);
    Task ShowKanjiTimingAsync(Yoake.UI.ViewModels.MainWindowViewModel model,Guid owner,CancellationToken token)=>throw new NotSupportedException("Kanji Timing Copier is unavailable.");
    Task ShowPostprocessAsync(Yoake.UI.ViewModels.MainWindowViewModel model,Guid owner,CancellationToken token)=>throw new NotSupportedException("Timing Postprocessor is unavailable.");
    Task ShowShiftTimesAsync(Yoake.UI.ViewModels.MainWindowViewModel model)=>throw new NotSupportedException("Shift Times is unavailable.");
    Task ShowAudioTimingOptionsAsync(Yoake.UI.ViewModels.MainWindowViewModel model)=>throw new NotSupportedException("Audio timing options are unavailable.");
    Task ShowSelectLinesAsync(Yoake.UI.ViewModels.MainWindowViewModel model)=>throw new NotSupportedException("Select Lines is unavailable.");
}
public interface IAutomationProgressSession
{
    CancellationToken CancellationToken { get; }
    void Report(double? percent, string? task, string? title);
    void Log(string message, int level);
    void Complete(Exception? failure);
}
public sealed record FontChoice(string Family,string Size);
