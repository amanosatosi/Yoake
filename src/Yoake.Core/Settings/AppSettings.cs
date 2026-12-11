using System.Text.Json;
using System.Text.Json.Serialization;
using Yoake.Core.Hotkeys;
using Yoake.Core.Subtitles;

namespace Yoake.Core.Settings;

public enum AudioRangeMoveModifier { Control, Alt, ControlShift, AltShift }

public enum ThemePreference
{
    System,
    Light,
    Dark,
}

public enum WorkspaceViewMode
{
    Default,
    Audio,
    Video,
    AudioVideo,
}

public enum AudioInactiveLineMode { None, Previous, PreviousAndNext, All }

public enum SpectrumQualityMode { Regular, Better, High, Insane }
public enum SpectrumFrequencyMode { Linear, Extended, Medium, Compressed, Logarithmic }
public enum VideoScrollAction { Resize, ResizeReversed, Zoom, ZoomReversed, Pan, PanSwapped, None }

public sealed record AppSettings
{
    public EditorPreferences? EditorPreferences { get; init; }
    public SettingsWindowState? SettingsWindow { get; init; }
    public ThemeColorPreference[]? ThemeColors { get; init; }
    public string[]? FindHistory { get; init; }
    public string[]? ReplaceHistory { get; init; }
    public SubtitlePostprocessOptions? PostprocessPreferences { get; init; }
    public string? UiFontFamily { get; init; }
    public double? UiFontSize { get; init; }
    public bool? KaraokeAutoCut { get; init; }
    public string? YohaneModelDirectory { get; init; }
    public bool YohaneUseCuda { get; init; }
    public double[] GridColumnWidths { get; init; } = [40,65,48,92,92,110,100,90];
    public string[] RecentFiles { get; init; } = [];
    public string[]? RecentKeyframes {get;init;}
    public string[]? RecentTimecodes {get;init;}
    public string[]? RecentVideo {get;init;}
    public string[]? RecentAudio {get;init;}
    public int SchemaVersion { get; init; } = 1;
    public ThemePreference Theme { get; init; } = ThemePreference.System;
    public WorkspaceViewMode ViewMode { get; init; } = WorkspaceViewMode.Default;
    public HotkeyOverride[]? HotkeyOverrides { get; init; }
    public bool AudioStopHotkeysMigrated {get;init;}
    public bool GlobalTimingHotkeys { get; init; }
    public bool? ToolbarVisible { get; init; }
    public GridTagDisplayMode? GridTagDisplay { get; init; }
    public bool GridShowLineBreaks { get; init; }
    public bool ShowMangetsuMetadata { get; init; }
    public SubtitleSearchPreferences? SearchPreferences {get;init;}
    public SubtitleSelectionOptions? SelectionPreferences {get;init;}
    public bool? VideoAutoSeek {get;init;}
    public bool VideoOverscan { get; init; }
    public bool ShowOriginal { get; init; }
    public bool? BetterView { get; init; }
    public bool FoldEditorTags { get; init; }
    public bool? AutosaveEnabled { get; init; }
    public int? AutosaveIntervalSeconds { get; init; }
    public string? RecoveryDirectory { get; init; }
    public PasteOverFields? PasteOverFields { get; init; }
    public Yoake.Core.Media.DummyVideoOptions? LastDummyVideo { get; init; }
    public int? VideoFastJumpStep {get;init;}
    public bool ForceDefaultVideoZoom { get; init; }
    public int VideoDefaultZoomEighths { get; init; } = 8;
    public SubtitleShiftPreferences? ShiftPreferences {get;init;}
    public SubtitleShiftHistoryEntry[]? ShiftHistory {get;init;}
    public double MainSplitRatio { get; init; } = 0.5;
    public double GridHeight { get; init; } = 230;
    public double[]? CompactGridColumnWidths {get;init;}
    public double[]? GridColumnWidthOverrides {get;init;}
    public double? PlaybackVolume {get;init;}
    public bool PlaybackMuted {get;init;}
    public double? AudioDisplayHeight {get;init;}
    public bool DrawingWorkspaceVisible { get; init; }
    public double DrawingWorkspaceWidth { get; init; } = 650;
    public double DrawingWorkspaceHeight { get; init; } = 330;
    public double? AudioIntensity {get;init;}
    public double? AudioWindowSeconds {get;init;}
    public bool AudioVolumeLinked {get;init;}
    public bool? AudioSpectrum {get;init;}
    public bool? AudioWheelZoom {get;init;}
    public bool? AudioLockScroll {get;init;}
    public bool? AudioAutoFocus {get;init;}
    public int? AudioMarkerSensitivity {get;init;}
    public int? AudioBoundaryThickness {get;init;}
    public AudioInactiveLineMode? AudioInactiveLines {get;init;}
    public bool? AudioInactiveComments {get;init;}
    public bool? AudioDialogueKeyframes {get;init;}
    public bool? AudioKaraokeKeyframes {get;init;}
    public bool? AudioCursorTime {get;init;}
    public bool? AudioVideoPosition {get;init;}
    public bool? AudioSecondsBoundaries {get;init;}
    public int? AudioLabelSize {get;init;}
    public bool? AudioSnap {get;init;}
    public int? AudioSnapDistance {get;init;}
    public string? AudioLabelFont {get;init;}
    public SpectrumQualityMode? SpectrumQuality {get;init;}
    public SpectrumFrequencyMode? SpectrumFrequency {get;init;}
    public int? SpectrumCacheMiB {get;init;}
    public bool? VideoSliderKeyframes {get;init;}
    public bool? VideoVisualAutohide {get;init;}
    public VideoScrollAction? VideoScroll {get;init;}
    public VideoScrollAction? VideoCtrlScroll {get;init;}
    public VideoScrollAction? VideoShiftScroll {get;init;}
    public bool? AudioAutoScroll {get;init;}
    public bool? AudioAutoCommit {get;init;}
    public bool? AudioAutoNext {get;init;}
    public AudioRangeMoveModifier AudioRangeMoveGesture { get; init; }
    public bool DialogTimeAutoPreview { get; init; } = true;
    public bool JoinNextAutoPreview { get; init; } = true;
    public int? AudioDefaultDuration {get;init;}
    public int? AudioLeadIn {get;init;}
    public int? AudioLeadOut {get;init;}
    public double[]? StyleSplitWeights {get;init;}
    public double[]? StylePaneWeights {get;init;}
    public double[]? StyleWindowSize {get;init;}
    public string[]? AutomationAutoloadDirectories { get; init; }
    public string[]? AutomationIncludeDirectories { get; init; }
    public string[]? AutomationBaseDirectories { get; init; }
    public Yoake.Core.Automation.AutomationWorkspacePreferences? AutomationWorkspace { get; init; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? FutureSettings { get; set; }

    // Source-generated construction of init-only properties can supply null/zero
    // for absent JSON members instead of retaining their C# field initializers.
    // Validate at the persistence boundary, and also for in-memory callers.
    public AppSettings Normalize(Action<string>? report = null)
    {
        var defaults = new AppSettings();
        var widths = (double[])defaults.GridColumnWidths.Clone();
        if (GridColumnWidths is { } input)
            for (var i = 0; i < Math.Min(input.Length, widths.Length); i++)
                if (double.IsFinite(input[i]) && input[i] > 0) widths[i] = Math.Clamp(input[i], 24, 600);
        if (GridColumnWidths is null || !GridColumnWidths.SequenceEqual(widths))
            report?.Invoke("GridColumnWidths normalized: expected eight finite widths between 24 and 600.");
        var preferences=(EditorPreferences??new()).Normalize();
        var recent = (RecentFiles ?? []).Where(p => !string.IsNullOrWhiteSpace(p))
            .Distinct(StringComparer.OrdinalIgnoreCase).Take(preferences.RecentFilesLimit).ToArray();
        if (RecentFiles is null || !RecentFiles.SequenceEqual(recent))
            report?.Invoke("RecentFiles normalized: removed null/empty, duplicate or excess entries.");
        var theme = Theme is >= ThemePreference.System and <= ThemePreference.Dark ? Theme : defaults.Theme;
        var viewMode = ViewMode is >= WorkspaceViewMode.Default and <= WorkspaceViewMode.AudioVideo ? ViewMode : WorkspaceViewMode.Default;
        if (viewMode != ViewMode) report?.Invoke("Unknown workspace view mode normalized to Default.");
        var ratio = double.IsFinite(MainSplitRatio) && MainSplitRatio > 0 && MainSplitRatio < 1 ? Math.Clamp(MainSplitRatio, 0.1, 0.9) : defaults.MainSplitRatio;
        var height = double.IsFinite(GridHeight) && GridHeight > 0 ? Math.Clamp(GridHeight, 100, 2000) : defaults.GridHeight;
        if (theme != Theme || ratio != MainSplitRatio || height != GridHeight)
            report?.Invoke("Invalid theme or workspace dimensions normalized.");
        return this with { EditorPreferences=preferences,SettingsWindow=(SettingsWindow??new()).Normalize(),
            FindHistory=NormalizeSearchHistory(FindHistory, preferences.FindReplaceHistoryLimit),
            ReplaceHistory=NormalizeSearchHistory(ReplaceHistory, preferences.FindReplaceHistoryLimit),
            ThemeColors=(ThemeColors??[]).Where(color => color?.IsValid == true).DistinctBy(color => (color.Key, color.Dark)).Take(256).ToArray(),
            PostprocessPreferences=PostprocessPreferences?.Normalize(), UiFontFamily=string.IsNullOrWhiteSpace(UiFontFamily)?null:UiFontFamily.Trim(), UiFontSize=UiFontSize is {} fontSize && double.IsFinite(fontSize) && fontSize >= 9 && fontSize <= 24 ? fontSize : null, GridColumnWidths = widths, RecentFiles = recent, RecentKeyframes=(NormalizePaths(RecentKeyframes)??[]).Take(preferences.RecentFilesLimit).ToArray(), RecentTimecodes=(NormalizePaths(RecentTimecodes)??[]).Take(preferences.RecentFilesLimit).ToArray(), RecentVideo=(NormalizePaths(RecentVideo)??[]).Take(preferences.RecentFilesLimit).ToArray(), RecentAudio=(NormalizePaths(RecentAudio)??[]).Take(preferences.RecentFilesLimit).ToArray(), Theme = theme, ViewMode = viewMode,
            HotkeyOverrides=HotkeyProfile.Normalize((AudioStopHotkeysMigrated?HotkeyOverrides:AegisubHotkeyDefaults.MigrateAudioStopOverrides(HotkeyOverrides))?.Where(h=>h is not null&&h.CommandId!="tool/assdraw"&&h.CommandId!="settings/assdraw/path").ToArray(), report),
            FutureSettings=FutureSettings?.Where(p=>!p.Key.Equals("assDrawExecutable",StringComparison.OrdinalIgnoreCase)).ToDictionary(p=>p.Key,p=>p.Value),
            AudioStopHotkeysMigrated=true,
            ToolbarVisible=ToolbarVisible??true,
            AutosaveEnabled=AutosaveEnabled??true,
            AutosaveIntervalSeconds=AutosaveIntervalSeconds is >=1 and <=86400?AutosaveIntervalSeconds:60,
            RecoveryDirectory=NormalizeRecoveryDirectory(RecoveryDirectory,report),
            GridTagDisplay=GridTagDisplay is {} tags&&Enum.IsDefined(tags)?tags:GridTagDisplayMode.Simplified,
            SearchPreferences=SearchPreferences?.Normalize()??new SubtitleSearchPreferences(),
            SelectionPreferences=SelectionPreferences?.Normalize()??new SubtitleSelectionOptions(),
            VideoAutoSeek=VideoAutoSeek??true,VideoFastJumpStep=VideoFastJumpStep is >=1 and <=1000000?VideoFastJumpStep:10,
            VideoDefaultZoomEighths=VideoDefaultZoomEighths is >=1 and <=24?VideoDefaultZoomEighths:8,
            ShiftPreferences=ShiftPreferences?.Normalize()??new SubtitleShiftPreferences(),
            ShiftHistory=(ShiftHistory??[]).Where(entry=>entry is not null&&entry.Preferences is not null&&entry.Document is {Length:<=512}&&entry.Rows is {Length:<=4096}).Take(50).Select(entry=>entry with{Preferences=entry.Preferences.Normalize()}).ToArray(),
            AutomationAutoloadDirectories=NormalizeAutomationPaths(AutomationAutoloadDirectories),
            AutomationIncludeDirectories=NormalizeAutomationPaths(AutomationIncludeDirectories),
            AutomationBaseDirectories=NormalizeAutomationPaths(AutomationBaseDirectories),
            GridColumnWidthOverrides=GridColumnWidthOverrides is {Length:10} overrides&&overrides.All(w=>double.IsFinite(w)&&(w==0||w>=24&&w<=600))?overrides:null,
            AutomationWorkspace=AutomationWorkspace?.Normalize(),
            CompactGridColumnWidths=CompactGridColumnWidths is {Length:7} compact&&compact.All(w=>double.IsFinite(w)&&w>=24&&w<=600)?compact:null,
            StyleSplitWeights=StyleSplitWeights is {Length:3} split&&split.All(w=>double.IsFinite(w)&&w>0)?split.Select(w=>Math.Clamp(w,0.1,10)).ToArray():null,
            StyleWindowSize=StyleWindowSize is {Length:2} size&&size.All(v=>double.IsFinite(v)&&v>0)?size.Select(v=>Math.Clamp(v,100,10000)).ToArray():null,
            StylePaneWeights=StylePaneWeights is {Length:3} panes&&panes.All(w=>double.IsFinite(w)&&w>0)?panes.Select(w=>Math.Clamp(w,0.1,10)).ToArray():null,
            PlaybackVolume=PlaybackVolume is {} volume&&double.IsFinite(volume)?Math.Clamp(volume,0,1):0.8,
            AudioDisplayHeight=AudioDisplayHeight is {} audioHeight&&double.IsFinite(audioHeight)?Math.Clamp(audioHeight,160,1000):180,
            DrawingWorkspaceWidth=double.IsFinite(DrawingWorkspaceWidth)?Math.Clamp(DrawingWorkspaceWidth,280,2400):650,
            DrawingWorkspaceHeight=double.IsFinite(DrawingWorkspaceHeight)?Math.Clamp(DrawingWorkspaceHeight,190,1800):330,
            AudioIntensity=AudioIntensity is {} intensity&&double.IsFinite(intensity)?Math.Clamp(intensity,0.008,8):1,
            AudioWindowSeconds=AudioWindowSeconds is {} audioSpan&&double.IsFinite(audioSpan)?Math.Clamp(audioSpan,0.02,3600):20,
            AudioSpectrum=AudioSpectrum??false,AudioAutoScroll=AudioAutoScroll??true,
            AudioWheelZoom=AudioWheelZoom??false,
            AudioLockScroll=AudioLockScroll??false,
            AudioAutoFocus=AudioAutoFocus??false,
            AudioMarkerSensitivity=AudioMarkerSensitivity is >=1 and <=15?AudioMarkerSensitivity:8,
            AudioBoundaryThickness=AudioBoundaryThickness is >=1 and <=5?AudioBoundaryThickness:2,
            AudioInactiveLines=AudioInactiveLines is {} inactiveMode&&Enum.IsDefined(inactiveMode)?inactiveMode:AudioInactiveLineMode.Previous,
            AudioInactiveComments=AudioInactiveComments??true,
            AudioDialogueKeyframes=AudioDialogueKeyframes??true,
            AudioKaraokeKeyframes=AudioKaraokeKeyframes??true,
            AudioCursorTime=AudioCursorTime??true,
            AudioVideoPosition=AudioVideoPosition??true,
            AudioSecondsBoundaries=AudioSecondsBoundaries??true,
            AudioLabelSize=AudioLabelSize is >=9 and <=48?AudioLabelSize:9,
            AudioSnap=AudioSnap??false,
            AudioSnapDistance=AudioSnapDistance is >=0 and <=25?AudioSnapDistance:8,
            AudioLabelFont=string.IsNullOrWhiteSpace(AudioLabelFont)?"Verdana":AudioLabelFont.Trim(),
            SpectrumQuality=SpectrumQuality is {} valueSpectrumQuality&&Enum.IsDefined(valueSpectrumQuality)?valueSpectrumQuality:SpectrumQualityMode.Better,
            SpectrumFrequency=SpectrumFrequency is {} valueSpectrumFrequency&&Enum.IsDefined(valueSpectrumFrequency)?valueSpectrumFrequency:SpectrumFrequencyMode.Linear,
            SpectrumCacheMiB=SpectrumCacheMiB is >=2 and <=1024?SpectrumCacheMiB:128,
            VideoSliderKeyframes=VideoSliderKeyframes??true,
            VideoVisualAutohide=VideoVisualAutohide??false,
            VideoScroll=VideoScroll is {} valueVideoScroll&&Enum.IsDefined(valueVideoScroll)?valueVideoScroll:VideoScrollAction.Resize,
            VideoCtrlScroll=VideoCtrlScroll is {} valueVideoCtrlScroll&&Enum.IsDefined(valueVideoCtrlScroll)?valueVideoCtrlScroll:VideoScrollAction.Zoom,
            VideoShiftScroll=VideoShiftScroll is {} valueVideoShiftScroll&&Enum.IsDefined(valueVideoShiftScroll)?valueVideoShiftScroll:VideoScrollAction.Resize,
            AudioAutoCommit=AudioAutoCommit??false,AudioAutoNext=AudioAutoNext??true,
            AudioRangeMoveGesture=Enum.IsDefined(AudioRangeMoveGesture)?AudioRangeMoveGesture:AudioRangeMoveModifier.Control,
            AudioDefaultDuration=AudioDefaultDuration is >=10 and <=600000?AudioDefaultDuration:3000,
            AudioLeadIn=AudioLeadIn is >=0 and <=60000?AudioLeadIn:100,
            AudioLeadOut=AudioLeadOut is >=0 and <=60000?AudioLeadOut:350,
            MainSplitRatio = ratio, GridHeight = height, SchemaVersion = SchemaVersion > 0 ? SchemaVersion : defaults.SchemaVersion };
    }
    private static string[]? NormalizeAutomationPaths(string[]? paths) => paths is null ? null :
        NormalizePaths(Yoake.Core.Automation.AutomationPathResolver.SplitSearchPaths(paths.Where(path => path is not null)).ToArray());
    private static string[]? NormalizePaths(string[]? paths) => paths?.Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => p.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    private static string[] NormalizeSearchHistory(string[]? entries, int limit) =>
        (entries ?? []).Where(entry => entry is { Length: >0 and <=4096 }).Distinct(StringComparer.Ordinal).Take(limit).ToArray();
    private static string? NormalizeRecoveryDirectory(string? path,Action<string>? report)
    {
        if(string.IsNullOrWhiteSpace(path))return null;
        try{_ = System.IO.Path.GetFullPath(path);return path;}
        catch(Exception error)when(error is ArgumentException or NotSupportedException or System.IO.PathTooLongException)
        {report?.Invoke("Invalid recovery directory; using this profile's default recovery directory.");return null;}
    }
}

[JsonSourceGenerationOptions(WriteIndented = true, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals)]
[JsonSerializable(typeof(AppSettings))]
[JsonSerializable(typeof(EditorPreferences))]
[JsonSerializable(typeof(SettingsWindowState))]
[JsonSerializable(typeof(ThemeColorPreference[]))]
[JsonSerializable(typeof(SubtitlePostprocessOptions))]
[JsonSerializable(typeof(Yoake.Core.Media.DummyVideoOptions))]
[JsonSerializable(typeof(HotkeyOverride))]
[JsonSerializable(typeof(SubtitleSearchPreferences))]
[JsonSerializable(typeof(SubtitleSelectionOptions))]
[JsonSerializable(typeof(SubtitleShiftPreferences))]
[JsonSerializable(typeof(SubtitleShiftHistoryEntry))]
[JsonSerializable(typeof(Yoake.Core.Automation.AutomationWorkspacePreferences))]
internal partial class SettingsJsonContext : JsonSerializerContext
{
}
