using Yoake.Core.Settings;
using Yoake.Core.Hotkeys;

namespace Yoake.UI.ViewModels;

// The dialog owns its draft. Only changed preferences are merged: MRUs, layout,
// document state and preferences changed elsewhere while it is open survive.
public sealed partial class MainWindowViewModel
{
    private bool _publishingOptions;
    public bool AudioSnap=>_settings.AudioSnap??false;
    public int AudioSnapDistance=>_settings.AudioSnapDistance??8;
    public string AudioLabelFont=>_settings.AudioLabelFont??"Verdana";
    public SpectrumQualityMode SpectrumQuality=>_settings.SpectrumQuality??SpectrumQualityMode.Better;
    public SpectrumFrequencyMode SpectrumFrequency=>_settings.SpectrumFrequency??SpectrumFrequencyMode.Linear;
    public int SpectrumCacheMiB=>_settings.SpectrumCacheMiB??128;
    public bool VideoSliderKeyframes=>_settings.VideoSliderKeyframes??true;
    public bool VideoVisualAutohide=>_settings.VideoVisualAutohide??false;
    public VideoScrollAction VideoScroll=>_settings.VideoScroll??VideoScrollAction.Resize;
    public VideoScrollAction VideoCtrlScroll=>_settings.VideoCtrlScroll??VideoScrollAction.Zoom;
    public VideoScrollAction VideoShiftScroll=>_settings.VideoShiftScroll??VideoScrollAction.Resize;
    public bool AudioWheelZoom=>_settings.AudioWheelZoom??false;
    public bool AudioLockScroll=>_settings.AudioLockScroll??false;
    public bool AudioAutoFocus=>_settings.AudioAutoFocus??false;
    public int AudioMarkerSensitivity=>_settings.AudioMarkerSensitivity??8;
    public int AudioBoundaryThickness=>_settings.AudioBoundaryThickness??2;
    public AudioInactiveLineMode AudioInactiveLines=>_settings.AudioInactiveLines??AudioInactiveLineMode.Previous;
    public bool AudioInactiveComments=>_settings.AudioInactiveComments??true;
    public bool AudioDialogueKeyframes=>_settings.AudioDialogueKeyframes??true;
    public bool AudioKaraokeKeyframes=>_settings.AudioKaraokeKeyframes??true;
    public bool AudioCursorTime=>_settings.AudioCursorTime??true;
    public bool AudioVideoPosition=>_settings.AudioVideoPosition??true;
    public bool AudioSecondsBoundaries=>_settings.AudioSecondsBoundaries??true;
    public int AudioLabelSize=>_settings.AudioLabelSize??9;
    public AppSettings CaptureOptions() => _settings.Normalize();

    public async Task<string?> ApplyOptionsAsync(AppSettings baseline, AppSettings edited, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (_disposed) throw new ObjectDisposedException(nameof(MainWindowViewModel));
        static T Pick<T>(T before, T after, T current) => EqualityComparer<T>.Default.Equals(before, after) ? current : after;
        if(baseline.RecoveryDirectory!=edited.RecoveryDirectory&&!string.IsNullOrWhiteSpace(edited.RecoveryDirectory))
        {
            var recovery = _paths.ResolvePersistent(edited.RecoveryDirectory, _paths.User);
            if (_paths.IsPortable) edited = edited with { RecoveryDirectory = Path.GetRelativePath(_paths.User, recovery) };
        }
        if((edited.AutomationAutoloadDirectories??[]).Concat(edited.AutomationIncludeDirectories??[]).Concat(edited.AutomationBaseDirectories??[])
            .Any(path=>path is null||path.Contains('\0')))
            throw new ArgumentException("Automation paths must not contain null characters.");
        var currentSkin = AutomationPreferences.GlobalSkin;
        var baselineSkin = baseline.AutomationWorkspace?.GlobalSkin ?? DefaultAutomationPreferences.GlobalSkin;
        var editedSkin = edited.AutomationWorkspace?.GlobalSkin ?? DefaultAutomationPreferences.GlobalSkin;
        var nextSkin = new Yoake.Core.Automation.AutomationGlobalSkinPreferences(
            Pick(baselineSkin.Mode, editedSkin.Mode, currentSkin.Mode),
            Pick(baselineSkin.SkinId, editedSkin.SkinId, currentSkin.SkinId),
            Pick(baselineSkin.ApplyToDialogs, editedSkin.ApplyToDialogs, currentSkin.ApplyToDialogs)).Normalize();
        var candidate = (_settings with
        {
            EditorPreferences=Pick(baseline.EditorPreferences, edited.EditorPreferences, _settings.EditorPreferences),
            ThemeColors=Pick(baseline.ThemeColors, edited.ThemeColors, _settings.ThemeColors),
            ShowMangetsuMetadata=Pick(baseline.ShowMangetsuMetadata, edited.ShowMangetsuMetadata, _settings.ShowMangetsuMetadata),
            UiFontFamily=Pick(baseline.UiFontFamily, edited.UiFontFamily, _settings.UiFontFamily),
            UiFontSize=Pick(baseline.UiFontSize, edited.UiFontSize, _settings.UiFontSize),
            Theme=Pick(baseline.Theme, edited.Theme, _settings.Theme),
            ToolbarVisible=Pick(baseline.ToolbarVisible, edited.ToolbarVisible, _settings.ToolbarVisible),
            BetterView=Pick(baseline.BetterView, edited.BetterView, _settings.BetterView),
            ShowOriginal=Pick(baseline.ShowOriginal, edited.ShowOriginal, _settings.ShowOriginal),
            GridTagDisplay=Pick(baseline.GridTagDisplay, edited.GridTagDisplay, _settings.GridTagDisplay),
            GridShowLineBreaks=Pick(baseline.GridShowLineBreaks, edited.GridShowLineBreaks, _settings.GridShowLineBreaks),
            AudioSpectrum=Pick(baseline.AudioSpectrum, edited.AudioSpectrum, _settings.AudioSpectrum),
            AudioSnap=Pick(baseline.AudioSnap,edited.AudioSnap,_settings.AudioSnap),
            AudioSnapDistance=Pick(baseline.AudioSnapDistance,edited.AudioSnapDistance,_settings.AudioSnapDistance),
            AudioLabelFont=Pick(baseline.AudioLabelFont,edited.AudioLabelFont,_settings.AudioLabelFont),
            SpectrumQuality=Pick(baseline.SpectrumQuality,edited.SpectrumQuality,_settings.SpectrumQuality),
            SpectrumFrequency=Pick(baseline.SpectrumFrequency,edited.SpectrumFrequency,_settings.SpectrumFrequency),
            SpectrumCacheMiB=Pick(baseline.SpectrumCacheMiB,edited.SpectrumCacheMiB,_settings.SpectrumCacheMiB),
            VideoSliderKeyframes=Pick(baseline.VideoSliderKeyframes,edited.VideoSliderKeyframes,_settings.VideoSliderKeyframes),
            VideoVisualAutohide=Pick(baseline.VideoVisualAutohide,edited.VideoVisualAutohide,_settings.VideoVisualAutohide),
            VideoScroll=Pick(baseline.VideoScroll,edited.VideoScroll,_settings.VideoScroll),
            VideoCtrlScroll=Pick(baseline.VideoCtrlScroll,edited.VideoCtrlScroll,_settings.VideoCtrlScroll),
            VideoShiftScroll=Pick(baseline.VideoShiftScroll,edited.VideoShiftScroll,_settings.VideoShiftScroll),
            AudioWheelZoom=Pick(baseline.AudioWheelZoom,edited.AudioWheelZoom,_settings.AudioWheelZoom),
            AudioLockScroll=Pick(baseline.AudioLockScroll,edited.AudioLockScroll,_settings.AudioLockScroll),
            AudioAutoFocus=Pick(baseline.AudioAutoFocus,edited.AudioAutoFocus,_settings.AudioAutoFocus),
            AudioMarkerSensitivity=Pick(baseline.AudioMarkerSensitivity,edited.AudioMarkerSensitivity,_settings.AudioMarkerSensitivity),
            AudioBoundaryThickness=Pick(baseline.AudioBoundaryThickness,edited.AudioBoundaryThickness,_settings.AudioBoundaryThickness),
            AudioInactiveLines=Pick(baseline.AudioInactiveLines,edited.AudioInactiveLines,_settings.AudioInactiveLines),
            AudioInactiveComments=Pick(baseline.AudioInactiveComments,edited.AudioInactiveComments,_settings.AudioInactiveComments),
            AudioDialogueKeyframes=Pick(baseline.AudioDialogueKeyframes,edited.AudioDialogueKeyframes,_settings.AudioDialogueKeyframes),
            AudioKaraokeKeyframes=Pick(baseline.AudioKaraokeKeyframes,edited.AudioKaraokeKeyframes,_settings.AudioKaraokeKeyframes),
            AudioCursorTime=Pick(baseline.AudioCursorTime,edited.AudioCursorTime,_settings.AudioCursorTime),
            AudioVideoPosition=Pick(baseline.AudioVideoPosition,edited.AudioVideoPosition,_settings.AudioVideoPosition),
            AudioSecondsBoundaries=Pick(baseline.AudioSecondsBoundaries,edited.AudioSecondsBoundaries,_settings.AudioSecondsBoundaries),
            AudioLabelSize=Pick(baseline.AudioLabelSize,edited.AudioLabelSize,_settings.AudioLabelSize),
            AudioAutoScroll=Pick(baseline.AudioAutoScroll, edited.AudioAutoScroll, _settings.AudioAutoScroll),
            AudioVolumeLinked=Pick(baseline.AudioVolumeLinked, edited.AudioVolumeLinked, _settings.AudioVolumeLinked),
            PlaybackMuted=Pick(baseline.PlaybackMuted, edited.PlaybackMuted, _settings.PlaybackMuted),
            KaraokeAutoCut=Pick(baseline.KaraokeAutoCut, edited.KaraokeAutoCut, _settings.KaraokeAutoCut),
            AudioAutoCommit=Pick(baseline.AudioAutoCommit, edited.AudioAutoCommit, _settings.AudioAutoCommit),
            AudioAutoNext=Pick(baseline.AudioAutoNext, edited.AudioAutoNext, _settings.AudioAutoNext),
            AudioRangeMoveGesture=Pick(baseline.AudioRangeMoveGesture, edited.AudioRangeMoveGesture, _settings.AudioRangeMoveGesture),
            DialogTimeAutoPreview=Pick(baseline.DialogTimeAutoPreview, edited.DialogTimeAutoPreview, _settings.DialogTimeAutoPreview),
            JoinNextAutoPreview=Pick(baseline.JoinNextAutoPreview, edited.JoinNextAutoPreview, _settings.JoinNextAutoPreview),
            AudioDefaultDuration=Pick(baseline.AudioDefaultDuration, edited.AudioDefaultDuration, _settings.AudioDefaultDuration),
            AudioLeadIn=Pick(baseline.AudioLeadIn, edited.AudioLeadIn, _settings.AudioLeadIn),
            AudioLeadOut=Pick(baseline.AudioLeadOut, edited.AudioLeadOut, _settings.AudioLeadOut),
            VideoAutoSeek=Pick(baseline.VideoAutoSeek, edited.VideoAutoSeek, _settings.VideoAutoSeek),
            VideoOverscan=Pick(baseline.VideoOverscan, edited.VideoOverscan, _settings.VideoOverscan),
            VideoFastJumpStep=Pick(baseline.VideoFastJumpStep, edited.VideoFastJumpStep, _settings.VideoFastJumpStep),
            ForceDefaultVideoZoom=Pick(baseline.ForceDefaultVideoZoom, edited.ForceDefaultVideoZoom, _settings.ForceDefaultVideoZoom),
            VideoDefaultZoomEighths=Pick(baseline.VideoDefaultZoomEighths, edited.VideoDefaultZoomEighths, _settings.VideoDefaultZoomEighths),
            AutosaveEnabled=Pick(baseline.AutosaveEnabled, edited.AutosaveEnabled, _settings.AutosaveEnabled),
            AutosaveIntervalSeconds=Pick(baseline.AutosaveIntervalSeconds, edited.AutosaveIntervalSeconds, _settings.AutosaveIntervalSeconds),
            RecoveryDirectory=Pick(baseline.RecoveryDirectory, edited.RecoveryDirectory, _settings.RecoveryDirectory),
            GlobalTimingHotkeys=Pick(baseline.GlobalTimingHotkeys, edited.GlobalTimingHotkeys, _settings.GlobalTimingHotkeys),
            HotkeyOverrides=Pick(baseline.HotkeyOverrides, edited.HotkeyOverrides, _settings.HotkeyOverrides),
            AutomationAutoloadDirectories=Pick(baseline.AutomationAutoloadDirectories, edited.AutomationAutoloadDirectories, _settings.AutomationAutoloadDirectories),
            AutomationIncludeDirectories=Pick(baseline.AutomationIncludeDirectories, edited.AutomationIncludeDirectories, _settings.AutomationIncludeDirectories),
            AutomationBaseDirectories=Pick(baseline.AutomationBaseDirectories, edited.AutomationBaseDirectories, _settings.AutomationBaseDirectories),
            AutomationWorkspace = nextSkin == currentSkin ? _settings.AutomationWorkspace : AutomationPreferences with { GlobalSkin = nextSkin }
        }).Normalize();
        if(candidate.AudioVolumeLinked)candidate=candidate with {PlaybackVolume=Yoake.Core.Audio.AudioViewportMath.LinkedVolume(candidate.AudioIntensity??1)};
        // Validate before writing or publishing any preference.
        var profile = new HotkeyProfile(AegisubHotkeyDefaults.ForYoake(), candidate.HotkeyOverrides);
        var recoveryDirectory = ResolveRecoveryDirectory(candidate.RecoveryDirectory);
        var pathsChanged = !AutomationAutoloadDirectories.SequenceEqual(candidate.AutomationAutoloadDirectories ?? DefaultAutomationAutoloadDirectories)
            || !AutomationIncludeDirectories.SequenceEqual(candidate.AutomationIncludeDirectories ?? DefaultAutomationIncludeDirectories)
            || !AutomationBaseDirectories.SequenceEqual(candidate.AutomationBaseDirectories ?? DefaultAutomationBaseDirectories);
        var recoveryChanged = AutosaveEnabled != candidate.AutosaveEnabled || AutosaveIntervalSeconds != candidate.AutosaveIntervalSeconds || RecoveryDirectory != recoveryDirectory;
        if (candidate.EditorPreferences?.BackupDirectory is { } backup) _ = ProfilePath(backup);
        if (candidate.EditorPreferences?.ScreenshotDirectory is { } screenshots) _ = ProfilePath(screenshots);
        var previous = _settings;
        _settingsStore.Save(candidate); // Atomic disk replace succeeds before any live state changes.
        _settings = candidate;
        if (nextSkin != currentSkin)
        {
            OnPropertyChanged(nameof(AutomationPreferences));
            OnPropertyChanged(nameof(AutomationMacros));
        }
        if (previous.PlaybackVolume != candidate.PlaybackVolume || previous.PlaybackMuted != candidate.PlaybackMuted)
            _audioPlayer?.SetVolume(PlaybackVolume,PlaybackMuted);
        if (!HotkeyProfile.SameOverrides(previous.HotkeyOverrides, profile.Overrides))
        {
            _publishingOptions = true;
            try { HotkeyProfile.ReplaceOverrides(profile.Overrides); }
            finally { _publishingOptions = false; }
        }
        PreviewOptions(candidate);
        if (previous.EditorPreferences?.UndoLimit != UserPreferences.UndoLimit)
            foreach (var state in _documents.Values) state.Editor.Undo.SetHistoryLimit(UserPreferences.UndoLimit);
        if (previous.ShowMangetsuMetadata != candidate.ShowMangetsuMetadata) UpdateMetadataVisibility();
        if (previous.EditorPreferences?.RecentFilesLimit != UserPreferences.RecentFilesLimit)
            foreach (var property in new[] { nameof(RecentFiles), nameof(RecentKeyframeItems), nameof(RecentTimecodeItems), nameof(RecentAudioItems), nameof(RecentVideoItems) })
                OnPropertyChanged(property);
        if (previous.EditorPreferences != candidate.EditorPreferences)
        {
            foreach (var property in new[] { nameof(GridFocusOnClick), nameof(HighlightCurrentFrame), nameof(ShowFoldMarkers), nameof(HiddenTagPlaceholder),
                nameof(SyntaxHighlighting), nameof(EditorBreakShortcutTip), nameof(BreaksInsideOverrides), nameof(CompactMotionData), nameof(AudioCurrentFrameRange), nameof(AudioPreviousFrameRange),
                nameof(VisualHandleSize), nameof(ToolbarIconSize), nameof(ExpandMotionData), nameof(GridCompactMotion),
                nameof(DialogTimeChangerEnabled), nameof(AudioDragNearestMarker) }) OnPropertyChanged(property);
            UpdateCharacterCounter();
        }
        if (recoveryChanged)
        {
            foreach (var id in _documents.Keys) InvalidateRecovery(id);
            _recoveryStore = new(recoveryDirectory);
            ConfigureRecoveryTimer();
            OnPropertyChanged(nameof(AutosaveEnabled));
            OnPropertyChanged(nameof(AutosaveIntervalSeconds));
            OnPropertyChanged(nameof(RecoveryDirectory));
        }
        void Changed<T>(T before, T after, params string[] properties)
        {
            if (EqualityComparer<T>.Default.Equals(before, after)) return;
            foreach (var name in properties) OnPropertyChanged(name);
        }
        Changed(previous.UiFontFamily, candidate.UiFontFamily, nameof(UiFontFamily));
        Changed(previous.UiFontSize, candidate.UiFontSize, nameof(UiFontSize));
        Changed(previous.ToolbarVisible, candidate.ToolbarVisible, nameof(ToolbarVisible), nameof(ToolbarRowHeight));
        Changed(previous.BetterView, candidate.BetterView, nameof(BetterView), nameof(GridCompactMotion), nameof(EditorDisplayMode));
        Changed(previous.ShowOriginal, candidate.ShowOriginal, nameof(ShowOriginal));
        Changed(previous.GridTagDisplay, candidate.GridTagDisplay, nameof(GridTagDisplay));
        Changed(previous.GridShowLineBreaks, candidate.GridShowLineBreaks, nameof(GridShowLineBreaks));
        Changed(previous.AudioSpectrum, candidate.AudioSpectrum, nameof(IsAudioSpectrum), nameof(AudioDisplayModeIndex));
        Changed(previous.AudioAutoScroll, candidate.AudioAutoScroll, nameof(AudioAutoScroll));
        Changed(previous.AudioAutoCommit, candidate.AudioAutoCommit, nameof(AudioAutoCommit));
        Changed(previous.AudioAutoNext, candidate.AudioAutoNext, nameof(AudioAutoNext));
        Changed(previous.AudioDefaultDuration, candidate.AudioDefaultDuration, nameof(AudioTimingDefaultDuration));
        Changed(previous.AudioVolumeLinked, candidate.AudioVolumeLinked, nameof(AudioVolumeLinked), nameof(IsVolumeIndependent));
        Changed(previous.PlaybackVolume, candidate.PlaybackVolume, nameof(PlaybackVolume));
        Changed(previous.PlaybackMuted, candidate.PlaybackMuted, nameof(PlaybackMuted));
        Changed(previous.KaraokeAutoCut, candidate.KaraokeAutoCut, nameof(KaraokeAutoCut));
        Changed(previous.AudioSnap, candidate.AudioSnap, nameof(AudioSnap));
        Changed(previous.AudioSnapDistance, candidate.AudioSnapDistance, nameof(AudioSnapDistance));
        Changed(previous.AudioLabelFont, candidate.AudioLabelFont, nameof(AudioLabelFont));
        Changed(previous.AudioLabelSize, candidate.AudioLabelSize, nameof(AudioLabelSize));
        Changed(previous.SpectrumQuality, candidate.SpectrumQuality, nameof(SpectrumQuality));
        Changed(previous.SpectrumFrequency, candidate.SpectrumFrequency, nameof(SpectrumFrequency));
        Changed(previous.SpectrumCacheMiB, candidate.SpectrumCacheMiB, nameof(SpectrumCacheMiB));
        Changed(previous.VideoSliderKeyframes, candidate.VideoSliderKeyframes, nameof(VideoSliderKeyframes));
        Changed(previous.VideoVisualAutohide, candidate.VideoVisualAutohide, nameof(VideoVisualAutohide));
        Changed(previous.VideoScroll, candidate.VideoScroll, nameof(VideoScroll));
        Changed(previous.VideoCtrlScroll, candidate.VideoCtrlScroll, nameof(VideoCtrlScroll));
        Changed(previous.VideoShiftScroll, candidate.VideoShiftScroll, nameof(VideoShiftScroll));
        Changed(previous.AudioWheelZoom, candidate.AudioWheelZoom, nameof(AudioWheelZoom));
        Changed(previous.AudioLockScroll, candidate.AudioLockScroll, nameof(AudioLockScroll));
        Changed(previous.AudioAutoFocus, candidate.AudioAutoFocus, nameof(AudioAutoFocus));
        Changed(previous.AudioMarkerSensitivity, candidate.AudioMarkerSensitivity, nameof(AudioMarkerSensitivity));
        Changed(previous.AudioBoundaryThickness, candidate.AudioBoundaryThickness, nameof(AudioBoundaryThickness));
        Changed(previous.AudioInactiveLines, candidate.AudioInactiveLines, nameof(AudioInactiveLines));
        Changed(previous.AudioInactiveComments, candidate.AudioInactiveComments, nameof(AudioInactiveComments));
        Changed(previous.AudioDialogueKeyframes, candidate.AudioDialogueKeyframes, nameof(AudioDialogueKeyframes));
        Changed(previous.AudioKaraokeKeyframes, candidate.AudioKaraokeKeyframes, nameof(AudioKaraokeKeyframes));
        Changed(previous.AudioCursorTime, candidate.AudioCursorTime, nameof(AudioCursorTime));
        Changed(previous.AudioVideoPosition, candidate.AudioVideoPosition, nameof(AudioVideoPosition));
        Changed(previous.AudioSecondsBoundaries, candidate.AudioSecondsBoundaries, nameof(AudioSecondsBoundaries));
        Changed(previous.AudioLeadIn, candidate.AudioLeadIn, nameof(AudioTimingLeadIn));
        Changed(previous.AudioLeadOut, candidate.AudioLeadOut, nameof(AudioTimingLeadOut));
        Changed(previous.VideoAutoSeek, candidate.VideoAutoSeek, nameof(VideoAutoSeek));
        Changed(previous.VideoOverscan, candidate.VideoOverscan, nameof(ShowVideoOverscan));
        Changed(previous.VideoFastJumpStep, candidate.VideoFastJumpStep, nameof(VideoFastJumpStep));
        Changed(previous.GlobalTimingHotkeys, candidate.GlobalTimingHotkeys, nameof(GlobalTimingHotkeys));
        _registry.NotifyStateChanged();
        if (pathsChanged)
        {
            OnPropertyChanged(nameof(AutomationAutoloadDirectories));
            OnPropertyChanged(nameof(AutomationIncludeDirectories));
            OnPropertyChanged(nameof(AutomationBaseDirectories));
            _automationReferenceState.Clear();
            try
            {
                await RescanAutomationAsync(token);
                foreach (var id in _documents.Keys.ToArray()) await SynchronizeDocumentAutomationAsync(id, token);
                foreach (var item in _automationEntries.Where(e => e.DocumentId is not null).ToArray()) await ReloadAutomationScriptAsync(item, token);
            }
            catch(Exception error) when(error is IOException or UnauthorizedAccessException or ArgumentException or OperationCanceledException)
            {
                return "Settings saved. Automation reload could not finish: "+error.Message;
            }
        }
        return null;
    }
}
