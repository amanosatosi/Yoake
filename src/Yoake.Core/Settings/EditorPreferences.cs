namespace Yoake.Core.Settings;

public enum LinkedFilePolicy { Always, Never, Ask }
public enum StartupDocumentMode { NewDocument, ReopenLastSubtitle, RestoreWorkspace }
// Append Set to preserve the serialized values of existing profiles.
public enum ScriptResolutionMismatchMode { Never, Ask, Resample, Set }
public enum MissingLayoutResolutionMode { Never, Ask, SetFromVideo, SetFromScript }
public enum LayoutResolutionMismatchMode { Never, AspectRatioChanges, Always }

public sealed record EditorPreferences
{
    public LinkedFilePolicy LinkedFiles { get; init; } = LinkedFilePolicy.Always;
    public StartupDocumentMode StartupDocument { get; init; }
    public bool SaveProjectView { get; init; } = true;
    public bool AutoOpenVideoAudio { get; init; } = true;
    public int VideoFrameCacheMiB { get; init; } = 64;
    public int RecentFilesLimit { get; init; } = 12;
    public int FindReplaceHistoryLimit { get; init; } = 12;
    public int UndoLimit { get; init; }
    public Guid? NewDocumentStyleCatalog { get; init; }
    public string DefaultSubtitleStyle { get; init; } = "Main";
    public bool GridFocusOnClick { get; init; }
    public bool HighlightCurrentFrame { get; init; } = true;
    public bool ShowFoldMarkers { get; init; } = true;
    public string HiddenTagPlaceholder { get; init; } = "";
    public bool SyntaxHighlighting { get; init; } = true;
    public bool ShiftEnterSoftBreak { get; init; }
    public bool BreaksInsideOverrides { get; init; } = true;
    public bool CompactMotionData { get; init; } = true;
    public bool AudioCurrentFrameRange { get; init; }
    public bool AudioPreviousFrameRange { get; init; }
    public bool DialogTimeChanger { get; init; } = true;
    public bool AudioDragNearestMarker { get; init; }
    public int VisualHandleSize { get; init; } = 8;
    public int ToolbarIconSize { get; init; } = 16;
    public string? ScreenshotDirectory { get; init; }
    public bool AutomaticBackup { get; init; }
    public string? BackupDirectory { get; init; }
    public int DefaultScriptWidth { get; init; } = 1280;
    public int DefaultScriptHeight { get; init; } = 720;
    public bool UseFirstVideoResolution { get; init; } = true;
    public ScriptResolutionMismatchMode ScriptResolutionMismatch { get; init; } = ScriptResolutionMismatchMode.Ask;
    public MissingLayoutResolutionMode MissingLayoutResolution { get; init; } = MissingLayoutResolutionMode.Ask;
    public LayoutResolutionMismatchMode LayoutResolutionMismatch { get; init; } = LayoutResolutionMismatchMode.AspectRatioChanges;
    public CharacterCounterPreferences CharacterCounter { get; init; } = new();
    public FontAreaPreferences EditFont { get; init; } = new();
    public FontAreaPreferences GridFont { get; init; } = new();
    public FontAreaPreferences OriginalFont { get; init; } = new();

    public EditorPreferences Normalize() => this with
    {
        LinkedFiles = Enum.IsDefined(LinkedFiles) ? LinkedFiles : LinkedFilePolicy.Always,
        StartupDocument = Enum.IsDefined(StartupDocument) ? StartupDocument : StartupDocumentMode.NewDocument,
        ScriptResolutionMismatch = Enum.IsDefined(ScriptResolutionMismatch) ? ScriptResolutionMismatch : ScriptResolutionMismatchMode.Ask,
        MissingLayoutResolution = Enum.IsDefined(MissingLayoutResolution) ? MissingLayoutResolution : MissingLayoutResolutionMode.Ask,
        LayoutResolutionMismatch = Enum.IsDefined(LayoutResolutionMismatch) ? LayoutResolutionMismatch : LayoutResolutionMismatchMode.AspectRatioChanges,
        RecentFilesLimit = Math.Clamp(RecentFilesLimit, 0, 100), FindReplaceHistoryLimit = Math.Clamp(FindReplaceHistoryLimit, 0, 100),
        UndoLimit = Math.Clamp(UndoLimit, 0, 10000),
        VideoFrameCacheMiB = Math.Clamp(VideoFrameCacheMiB, 0, 1024),
        DefaultSubtitleStyle = string.IsNullOrWhiteSpace(DefaultSubtitleStyle) || DefaultSubtitleStyle.IndexOfAny([',','\r','\n']) >= 0
            ? "Main" : DefaultSubtitleStyle.Trim(),
        HiddenTagPlaceholder = HiddenTagPlaceholder is { Length: <= 16 } placeholder && !placeholder.Any(char.IsControl) ? placeholder : "",
        ScreenshotDirectory = Clean(ScreenshotDirectory), BackupDirectory = Clean(BackupDirectory),
        VisualHandleSize = VisualHandleSize is >=4 and <=24 ? VisualHandleSize : 8,
        ToolbarIconSize = ToolbarIconSize is >=12 and <=28 ? ToolbarIconSize : 16,
        DefaultScriptWidth = DefaultScriptWidth is >=1 and <=16384 ? DefaultScriptWidth : 1280,
        DefaultScriptHeight = DefaultScriptHeight is >=1 and <=16384 ? DefaultScriptHeight : 720,
        CharacterCounter = (CharacterCounter ?? new()).Normalize(), EditFont = (EditFont ?? new()).Normalize(),
        GridFont = (GridFont ?? new()).Normalize(), OriginalFont = (OriginalFont ?? new()).Normalize()
    };

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}

public sealed record FontAreaPreferences(string? Family = null, int Size = 0)
{
    public FontAreaPreferences Normalize() => new(string.IsNullOrWhiteSpace(Family) ? null : Family.Trim(), Size is >=8 and <=48 ? Size : 0);
}

public sealed record CharacterCounterPreferences(int MaxLineLength = 0, int WarningCps = 0, int ErrorCps = 0,
    bool IgnoreWhitespace = false, bool IgnorePunctuation = false)
{
    public CharacterCounterPreferences Normalize() => new(Math.Clamp(MaxLineLength,0,999), Math.Clamp(WarningCps,0,999),
        Math.Clamp(ErrorCps,0,999), IgnoreWhitespace, IgnorePunctuation);
}

public sealed record SettingsWindowState(string Page = "General", double Width = 820, double Height = 580)
{
    public SettingsWindowState Normalize() => new(Page is { Length: >0 and <=120 } ? Page : "General",
        double.IsFinite(Width) ? Math.Clamp(Width,620,2000) : 820,
        double.IsFinite(Height) ? Math.Clamp(Height,360,1600) : 580);
}

public sealed record ThemeColorPreference(string Key, bool Dark, string Color)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsValid => Key is { Length: >0 and <=80 } && Color is { Length: 9 } &&
        Color[0] == '#' && Color.Skip(1).All(Uri.IsHexDigit);
}
