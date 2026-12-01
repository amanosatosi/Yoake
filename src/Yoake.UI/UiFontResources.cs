using Avalonia;
using Avalonia.Media;
using Avalonia.Controls;
using Yoake.Core.Settings;

namespace Yoake.UI;

// Interface typography only. Subtitle styles and renderer font selection are independent.
public static class UiFontResources
{
    public static void Apply(string? family, double? size, EditorPreferences? preferences = null)
    {
        if (Application.Current is not { } app) return;
        static FontFamily Resolve(string? name, FontFamily fallback)
        {
            if (string.IsNullOrWhiteSpace(name)) return fallback;
            try { return new(name); }
            catch (Exception error) when (error is ArgumentException or FormatException) { return fallback; }
        }
        var actualFamily = Resolve(family, FontFamily.Default);
        app.Resources["YoakeUiFontFamily"] = actualFamily;
        var actualSize = size is {} value && double.IsFinite(value) ? Math.Clamp(value, 9, 24) : 12d;
        app.Resources["YoakeUiFontSize"] = actualSize;
        double AreaSize(FontAreaPreferences? area, double fallback) => area?.Size is >=8 and <=48 ? area.Size : fallback;
        app.Resources["YoakeUiEditorFontFamily"] = Resolve(preferences?.EditFont.Family, actualFamily);
        app.Resources["YoakeUiEditorFontSize"] = AreaSize(preferences?.EditFont, actualSize * 14 / 12);
        app.Resources["YoakeUiOriginalFontFamily"] = Resolve(preferences?.OriginalFont.Family, actualFamily);
        app.Resources["YoakeUiOriginalFontSize"] = AreaSize(preferences?.OriginalFont, actualSize * 14 / 12);
        app.Resources["YoakeUiGridFontFamily"] = Resolve(preferences?.GridFont.Family, actualFamily);
        var gridSize = AreaSize(preferences?.GridFont, actualSize);
        app.Resources["YoakeUiGridFontSize"] = gridSize;
        app.Resources["YoakeUiGridFontSizeSmall"] = gridSize * 11 / 12;
        app.Resources["YoakeUiGridRowHeight"] = Math.Max(26, Math.Ceiling(gridSize * 1.8));
        app.Resources["YoakeUiFontSizeSmall"] = actualSize * 11 / 12;
        app.Resources["YoakeUiFontSizeTiny"] = actualSize * 10 / 12;
        app.Resources["YoakeUiCompactButtonHeight"] = Math.Max(24,Math.Ceiling(actualSize*1.6));
        app.Resources["YoakeUiRowHeight"] = Math.Max(26, Math.Ceiling(actualSize * 1.8));
        app.Resources["YoakeUiTabContentHeight"] = Math.Max(30, Math.Ceiling(actualSize * 1.8));
        app.Resources["YoakeUiGridHeaderHeight"] = new GridLength(Math.Max(24, Math.Ceiling(actualSize * 1.8)));
        app.Resources["YoakeUiTimeFieldWidth"] = new GridLength(96*actualSize/12);
        app.Resources["YoakeUiDurationFieldWidth"] = new GridLength(72*actualSize/12);
        var metadataScale=Math.Clamp(actualSize/12,1,1.5);
        app.Resources["YoakeUiStyleGroupWidth"] = 240*metadataScale;
        app.Resources["YoakeUiOtherGroupWidth"] = 336*metadataScale;
    }
}
