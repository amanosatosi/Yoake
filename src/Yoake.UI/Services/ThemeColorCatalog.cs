using Avalonia.Media;

namespace Yoake.UI.Services;

internal sealed record ThemeColorRole(string Group, string Label, string Key, string? Fallback = null);

internal static class ThemeColorCatalog
{
    public static readonly ThemeColorRole[] Roles =
    [
        new("Audio display", "Playback cursor", "AudioPlaybackCursorBrush", "#FFFFFFFF"),
        new("Audio display", "Current video frame", "AudioCurrentFrameBrush", "#304A95DE"),
        new("Audio display", "Previous video frame", "AudioPreviousFrameBrush", "#28499085"),
        new("Audio display", "Start boundary", "AudioStartBoundaryBrush", "#FFF5AD62"),
        new("Audio display", "End boundary", "AudioEndBoundaryBrush", "#FF0064FF"),
        new("Audio display", "Inactive boundaries", "AudioInactiveBoundaryBrush", "#FFBEBEBE"),
        new("Audio display", "Inactive timing region", "AudioInactiveRangeBrush", "#503F4653"),
        new("Audio display", "Other selected timing region", "AudioSelectedRangeBrush", "#80526BD5"),
        new("Audio display", "Syllable boundaries", "AudioSyllableBoundaryBrush", "#FFFFD700"),
        new("Audio display", "Seconds boundaries", "AudioSecondBoundaryBrush", "#3C8291AF"),
        new("Audio display", "Waveform", "AudioWaveformBrush", "#FF32CD32"),
        new("Syntax highlighting", "Background", "SubtitleEditorBackgroundBrush"),
        new("Syntax highlighting", "Normal text", "AssSyntaxText"),
        new("Syntax highlighting", "Brackets", "AssSyntaxBrace"),
        new("Syntax highlighting", "Override tags", "AssSyntaxTag"),
        new("Syntax highlighting", "Mangetsu tags", "AssSyntaxMangetsuTag"),
        new("Syntax highlighting", "Parameters", "AssSyntaxParameter"),
        new("Syntax highlighting", "Numbers", "AssSyntaxNumber"),
        new("Syntax highlighting", "Color values", "AssSyntaxColor"),
        new("Syntax highlighting", "Line breaks and escapes", "AssSyntaxEscape"),
        new("Syntax highlighting", "Slashes and separators", "AssSyntaxSeparator"),
        new("Syntax highlighting", "Drawing commands", "AssSyntaxDrawing"),
        new("Syntax highlighting", "Unknown syntax", "AssSyntaxUnknown"),
        new("Syntax highlighting", "Karaoke tags", "AssSyntaxKaraoke"),
        new("Syntax highlighting", "Furigana delimiters", "AssSyntaxFurigana"),
        new("Subtitle grid", "Dialogue background", "SubtitleGridRowBrush"),
        new("Subtitle grid", "Comment background", "SubtitleGridCommentBrush"),
        new("Subtitle grid", "Current frame background", "SubtitleGridInFrameBrush"),
        new("Subtitle grid", "Header background", "SubtitleGridHeaderBrush"),
        new("Subtitle grid", "Open fold", "SubtitleGridOpenFoldBrush", "#00000000"),
        new("Subtitle grid", "Closed fold", "SubtitleGridClosedFoldBrush", "#304489BF"),
        new("Subtitle grid", "CPS warning", "SubtitleCpsWarningBrush", "#FFB65B15"),
        new("Subtitle grid", "CPS error", "SubtitleCpsErrorBrush", "#FFC43D47"),
        new("Visual tools", "Primary lines and handles", "VisualToolPrimaryBrush"),
        new("Visual tools", "Secondary lines and handles", "VisualToolDetailBrush"),
        new("Visual tools", "Selected and hovered handles", "VisualToolWarningBrush"),
        new("Visual tools", "Shaded area", "VisualToolShadeBrush", "#69000000"),
        new("Toolbar icons", "Foreground", "IconForegroundBrush"),
        new("Toolbar icons", "Accent", "IconAccentBrush")
    ];

    public static Color FallbackColor(ThemeColorRole role) => role.Fallback is { } color ? Color.Parse(color) : Colors.Transparent;
}
