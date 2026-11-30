using Avalonia.Platform;
using Yoake.Core.Automation;

namespace Yoake.UI.Controls;

internal static class AutomationMenuDefaults
{
    private static readonly AutomationPadding ReferencePadding = new(36, 3, 12, 3);
    private static readonly Lazy<AutomationStyle> Native = new(() =>
    {
        using var stream = AssetLoader.Open(new Uri("avares://Yoake.UI/Assets/yoake-logo.svg"));
        using var reader = new StreamReader(stream);
        var logo = new AutomationArtwork(new AutomationArtworkCache().Parse(reader.ReadToEnd()), 24, 24,
            AutomationArtworkFit.Contain, AutomationArtworkAnchor.Left);
        return Create(
            new("#F4F0F4", Gradient("#382C24", "#272E38"), new(Gradient("#EFA35C", "#65BCE9"), 1),
                AutomationCorners.Uniform(4.5), Icon: logo, Padding: ReferencePadding,
                Submenu: new(34, ArrowColor: "#EFA35C", Divider: "#6665BCE9")),
            new(Background: Gradient("#483325", "#2D3B49"), Border: new(Gradient("#FFB779", "#83CDF1"), 1),
                Submenu: new(ArrowColor: "#FFC48D", Divider: "#A665BCE9")));
    });

    private static readonly AutomationStyle Legacy = Create(
        new("#F4F0F4", Gradient("#243D65", "#252B40", "#40262E", .48),
            new(Gradient("#5299ED", "#796984", "#CA4A62", .5), 1), AutomationCorners.Uniform(6, true),
            Shine("#30FFFFFF", "#0AFFFFFF"), "#1FFFFFFF",
            Icon: new(null, 22, 22, AutomationArtworkFit.Contain, AutomationArtworkAnchor.Left, "aegisub-3.2.2.png"),
            Padding: ReferencePadding,
            Submenu: new(34, AutomationPaint.Solid("#3BD3637D"), "#F1B6C6", Slant: 8, Inset: 1)),
        new(Background: Gradient("#304B73", "#2D3249", "#53303B", .48),
            Border: new(Gradient("#70B1FA", "#8B7495", "#EC627B", .5), 1),
            Highlight: Shine("#3BFFFFFF", "#0FFFFFFF"),
            Submenu: new(Background: AutomationPaint.Solid("#4DD3637D"), ArrowColor: "#F7C8D4")));

    private static readonly AutomationStyle Modern = Create(
        new("#F4F0F4", AutomationPaint.Solid("#572B33"), Corners: AutomationCorners.Uniform(2.5), Padding: ReferencePadding,
            Submenu: new(34, AutomationPaint.Solid("#793A45"), "#EDBDC7")),
        new(Background: AutomationPaint.Solid("#68333C"),
            Submenu: new(Background: AutomationPaint.Solid("#8D4653"), ArrowColor: "#F9D6DD")));

    public static AutomationStyle For(AutomationCompatibility compatibility) => compatibility switch
    {
        AutomationCompatibility.Aegisub35 => Modern,
        AutomationCompatibility.YoakeNative => Native.Value,
        _ => Legacy
    };

    private static AutomationStyle Create(AutomationVisual normal, AutomationVisual hover) =>
        new(normal, new Dictionary<AutomationVisualState, AutomationVisual>
        {
            [AutomationVisualState.Hover] = hover,
            [AutomationVisualState.Open] = hover,
            [AutomationVisualState.Focused] = hover,
            [AutomationVisualState.Pressed] = hover
        });

    private static AutomationPaint Gradient(string first, string last) =>
        new(AutomationPaintKind.Linear, [new(first, 0), new(last, 1)]);

    private static AutomationPaint Gradient(string first, string middle, string last, double midpoint) =>
        new(AutomationPaintKind.Linear, [new(first, 0), new(middle, midpoint), new(last, 1)]);

    private static AutomationPaint Shine(string first, string middle) =>
        new(AutomationPaintKind.Linear, [new(first, 0), new(middle, .48), new("#29000000", .49), new("#00000000", 1)], 90);
}
