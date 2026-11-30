using System.Globalization;
using AppearanceFields = System.Collections.Generic.IReadOnlyDictionary<string, object?>;

namespace Yoake.Core.Automation;

public enum AutomationPaintKind { Solid, Linear, Radial }
public enum AutomationArtworkFit { Contain, Stretch, Tile }
public enum AutomationArtworkAnchor { Left, Center, Right }
public enum AutomationVisualState { Normal, Hover, Pressed, Focused, Disabled, Open }

public sealed record AutomationColorStop(string Color, double Offset);
public sealed record AutomationPaint(AutomationPaintKind Kind, IReadOnlyList<AutomationColorStop> Stops, double Angle = 0)
{
    public static AutomationPaint Solid(string color) => new(AutomationPaintKind.Solid, [new(color, 0)]);
}
public sealed record AutomationBorder(AutomationPaint Paint, double Width);
public sealed record AutomationCorners(bool Chamfer, double TopLeft, double TopRight, double BottomRight, double BottomLeft)
{
    public static AutomationCorners Uniform(double size, bool chamfer = false) => new(chamfer, size, size, size, size);
}
public sealed record AutomationPadding(double Left = 0, double Top = 0, double Right = 0, double Bottom = 0);
public sealed record AutomationArtwork(AutomationSvg? Svg, double Width, double Height, AutomationArtworkFit Fit,
    AutomationArtworkAnchor Anchor, string? BuiltInImage = null);
public sealed record AutomationShadow(string Color, double Radius, double X, double Y);
public sealed record AutomationSubmenu(double? Width = null, AutomationPaint? Background = null, string? ArrowColor = null,
    string? Divider = null, double? Slant = null, double? Inset = null, AutomationArtwork? Decoration = null)
{
    public AutomationSubmenu Over(AutomationSubmenu? lower) => new(Width ?? lower?.Width, Background ?? lower?.Background,
        ArrowColor ?? lower?.ArrowColor, Divider ?? lower?.Divider, Slant ?? lower?.Slant, Inset ?? lower?.Inset, Decoration ?? lower?.Decoration);
}
public sealed record AutomationVisual(
    string? Foreground = null, AutomationPaint? Background = null, AutomationBorder? Border = null,
    AutomationCorners? Corners = null, AutomationPaint? Highlight = null, string? EdgeHighlight = null,
    AutomationShadow? Shadow = null, AutomationArtwork? Icon = null, AutomationArtwork? BackgroundArt = null,
    AutomationArtwork? Decoration = null, AutomationPadding? Padding = null, AutomationSubmenu? Submenu = null)
{
    public AutomationVisual Over(AutomationVisual? lower) => new(Foreground ?? lower?.Foreground, Background ?? lower?.Background,
        Border ?? lower?.Border, Corners ?? lower?.Corners, Highlight ?? lower?.Highlight, EdgeHighlight ?? lower?.EdgeHighlight,
        Shadow ?? lower?.Shadow, Icon ?? lower?.Icon, BackgroundArt ?? lower?.BackgroundArt, Decoration ?? lower?.Decoration,
        Padding ?? lower?.Padding, Submenu?.Over(lower?.Submenu) ?? lower?.Submenu);
}
public sealed record AutomationDialogColors(string? Background = null, string? Foreground = null, string? Input = null,
    string? Button = null, string? Border = null, string? Focus = null, string? Hover = null,
    string? Disabled = null, string? Accent = null)
{
    public AutomationDialogColors Over(AutomationDialogColors? lower) => new(Background ?? lower?.Background, Foreground ?? lower?.Foreground,
        Input ?? lower?.Input, Button ?? lower?.Button, Border ?? lower?.Border, Focus ?? lower?.Focus, Hover ?? lower?.Hover,
        Disabled ?? lower?.Disabled, Accent ?? lower?.Accent);
}
public sealed record AutomationDialogAppearance(AutomationDialogColors? Light, AutomationDialogColors? Dark);
public sealed record AutomationStyle(AutomationVisual Normal, IReadOnlyDictionary<AutomationVisualState, AutomationVisual>? States = null,
    AutomationDialogColors? Dialog = null, AutomationStyle? Light = null, AutomationStyle? Dark = null)
{
    private static readonly AutomationVisual EmptyVisual = new();
    private static readonly AutomationDialogColors EmptyDialog = new();
    internal bool HasAppearance => Normal != EmptyVisual || Dialog is not null && Dialog != EmptyDialog ||
        States?.Values.Any(visual => visual != EmptyVisual) == true || Light?.HasAppearance == true || Dark?.HasAppearance == true;

    public AutomationVisual Resolve(AutomationVisualState state, bool light)
    {
        var theme = light ? Light : Dark;
        var normal = theme?.Normal.Over(Normal) ?? Normal;
        var stateStyle = States?.GetValueOrDefault(state);
        var themedState = theme?.States?.GetValueOrDefault(state);
        return themedState?.Over(stateStyle?.Over(normal) ?? normal) ?? stateStyle?.Over(normal) ?? normal;
    }

    public AutomationDialogColors? ResolveDialog(bool light)
    {
        var theme = light ? Light : Dark;
        return theme?.Dialog?.Over(Dialog) ?? Dialog;
    }
}
public sealed record AutomationAppearance(AutomationStyle? Style, IReadOnlyDictionary<string, AutomationStyle> Macros,
    IReadOnlyDictionary<string, AutomationStyle> Submenus)
{
    public static AutomationAppearance Empty { get; } = new(null, new Dictionary<string, AutomationStyle>(), new Dictionary<string, AutomationStyle>());

    public bool AppliesTo(IAutomationScript script) => Style?.HasAppearance == true ||
        script.Macros.Any(macro => HasScope(macro.Name)) || script.Filters.Any(filter => HasScope(filter.Name));

    private bool HasScope(string path) => ForEntry(path, false).Any(style => style.HasAppearance);

    public IEnumerable<AutomationStyle> ForEntry(string path, bool submenu)
    {
        if (Style is not null) yield return Style;
        for (var i = path.IndexOf('/'); i >= 0; i = path.IndexOf('/', i + 1))
            if (Submenus.TryGetValue(path[..i], out var ancestor)) yield return ancestor;
        if ((submenu ? Submenus : Macros).TryGetValue(path, out var style)) yield return style;
    }
}

// Lua tables and external XML share validation and model construction.
public sealed class AutomationAppearanceReader(AutomationArtworkCache artwork, IReadOnlyList<string> assetDirectories)
{
    public AutomationStyle ReadStyle(object? value) => Style(Fields(value), true);

    private AutomationStyle Style(AppearanceFields value, bool variants)
    {
        var states = new Dictionary<AutomationVisualState, AutomationVisual>();
        foreach (var (name, state) in StateNames)
            if (value.TryGetValue(name, out var item)) states.Add(state, Visual(Fields(item), false));
        var normal = Visual(value, true);
        if (value.TryGetValue("normal", out var normalState)) normal = Visual(Fields(normalState), true).Over(normal);
        return new(normal, states, Read(value, "dialog", Dialog),
            variants ? Read(value, "light", item => Style(item, false)) : null,
            variants ? Read(value, "dark", item => Style(item, false)) : null);
    }

    private AutomationVisual Visual(AppearanceFields value, bool layout)
    {
        return new(Color(value, "foreground"), Paint(value, "background"), Read(value, "border", Border),
            Read(value, "geometry", Corners), Paint(value, "highlight"), Color(value, "edge_highlight"),
            Read(value, "shadow", Shadow) ?? Read(value, "glow", Shadow),
            Read(value, "icon", item => Artwork(item, 22, AutomationArtworkAnchor.Left)),
            Read(value, "background_art", item => Artwork(item, 96, AutomationArtworkAnchor.Center)),
            Read(value, "decoration", item => Artwork(item, 72, AutomationArtworkAnchor.Right)),
            layout ? Read(value, "padding", Padding) : null,
            Read(value, "submenu", item => Submenu(item, layout)));
    }

    private AutomationSubmenu Submenu(AppearanceFields item, bool layout)
    {
        return new(layout ? OptionalNumber(item, "width", 16, 128) : null, Paint(item, "background"), Color(item, "arrow_color"),
            Color(item, "divider"), OptionalNumber(item, "slant", 0, 16), OptionalNumber(item, "inset", 0, 8),
            Read(item, "decoration", value => Artwork(value, 28, AutomationArtworkAnchor.Center)));
    }

    private AutomationArtwork Artwork(AppearanceFields item, double width, AutomationArtworkAnchor anchor)
    {
        var inline = Text(item, "svg");
        var file = Text(item, "file");
        if ((inline is null) == (file is null)) throw new FormatException("Artwork requires exactly one of 'svg' or 'file'.");
        var fit = Text(item, "fit") switch
        {
            null or "contain" => AutomationArtworkFit.Contain,
            "stretch" => AutomationArtworkFit.Stretch,
            "tile" => AutomationArtworkFit.Tile,
            _ => throw new FormatException("Unknown artwork fit.")
        };
        anchor = Text(item, "anchor") switch
        {
            null => anchor,
            "left" => AutomationArtworkAnchor.Left,
            "center" => AutomationArtworkAnchor.Center,
            "right" => AutomationArtworkAnchor.Right,
            _ => throw new FormatException("Unknown artwork anchor.")
        };
        return new(inline is null ? artwork.Load(file!, assetDirectories) : artwork.Parse(inline),
            Number(item, "width", width, 4, 192), Number(item, "height", 22, 4, 56), fit, anchor);
    }

    private static AutomationDialogColors Dialog(AppearanceFields item)
    {
        return new(Color(item, "background"), Color(item, "foreground"), Color(item, "input"), Color(item, "button"),
            Color(item, "border"), Color(item, "focus"), Color(item, "hover"), Color(item, "disabled"), Color(item, "accent"));
    }

    private static AutomationPadding Padding(AppearanceFields item)
    {
        return new(Number(item, "left", 0, 0, 192), Number(item, "top", 0, 0, 12),
            Number(item, "right", 0, 0, 192), Number(item, "bottom", 0, 0, 12));
    }

    private static AutomationCorners Corners(AppearanceFields item)
    {
        var chamfer = Text(item, "type") switch
        {
            null or "round" or "rounded" => false,
            "chamfer" => true,
            _ => throw new FormatException("Unknown corner geometry.")
        };
        var radius = Number(item, "radius", 0, 0, 16);
        return new(chamfer, Number(item, "top_left", radius, 0, 16), Number(item, "top_right", radius, 0, 16),
            Number(item, "bottom_right", radius, 0, 16), Number(item, "bottom_left", radius, 0, 16));
    }

    private static AutomationBorder Border(AppearanceFields item)
    {
        var paint = Paint(item, "paint") ?? AutomationPaint.Solid(Color(item, "color") ?? "#00000000");
        return new(paint, Number(item, "width", 1, 0, 4));
    }

    private static AutomationShadow Shadow(AppearanceFields item)
    {
        return new(Color(item, "color") ?? "#55000000", Number(item, "radius", 3, 0, 8),
            Number(item, "x", 0, -4, 4), Number(item, "y", 0, -4, 4));
    }

    private static AutomationPaint? Paint(AppearanceFields value, string key)
    {
        if (!value.TryGetValue(key, out var raw)) return null;
        if (raw is string solid) return AutomationPaint.Solid(ValidateColor(solid));
        var item = Fields(raw);
        var kind = Text(item, "type") switch
        {
            "linear-gradient" => AutomationPaintKind.Linear,
            "radial-gradient" => AutomationPaintKind.Radial,
            null or "solid" => AutomationPaintKind.Solid,
            _ => throw new FormatException("Unknown paint type.")
        };
        if (kind == AutomationPaintKind.Solid) return AutomationPaint.Solid(Color(item, "color") ?? throw new FormatException("Solid paint requires a color."));
        if (!item.TryGetValue("colors", out var colors)) throw new FormatException("Gradient requires 'colors'.");
        var items = colors switch
        {
            IReadOnlyList<object?> list => list.Take(9).ToArray(),
            AppearanceFields indexed => indexed.Take(9)
                .OrderBy(p => int.TryParse(p.Key, NumberStyles.None, CultureInfo.InvariantCulture, out var index) ? index : int.MaxValue)
                .Select(p => p.Value).ToArray(),
            _ => throw new FormatException("Gradient colors must be a list.")
        };
        if (items.Length is < 2 or > 8) throw new FormatException("A gradient requires two to eight stops.");
        var stops = items.Select((stop, index) =>
        {
            var offset = (double)index / (items.Length - 1);
            if (stop is string color) return new AutomationColorStop(ValidateColor(color), offset);
            var fields = Fields(stop);
            return new AutomationColorStop(Color(fields, "color") ?? throw new FormatException("A stop requires a color."),
                Number(fields, "offset", offset, 0, 1));
        }).OrderBy(stop => stop.Offset).ToArray();
        return new(kind, stops, Number(item, "angle", 0, -360, 360));
    }

    internal static string ValidateColor(string color)
    {
        if (color.Length is not (7 or 9) || color[0] != '#' ||
            !uint.TryParse(color.AsSpan(1), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out _))
            throw new FormatException($"Invalid color '{color}'. Use #RRGGBB or #AARRGGBB.");
        return color;
    }

    private static string? Text(AppearanceFields item, string key) => item.TryGetValue(key, out var value)
        ? value as string ?? throw new FormatException($"'{key}' must be text.") : null;
    private static string? Color(AppearanceFields item, string key) => Text(item, key) is { } color ? ValidateColor(color) : null;
    private static AppearanceFields Fields(object? value) =>
        value as AppearanceFields ?? throw new FormatException("Appearance properties must be tables.");
    private static double Number(AppearanceFields item, string key, double fallback, double min, double max)
    {
        if (!item.TryGetValue(key, out var value)) return fallback;
        if (value is not double number || !double.IsFinite(number))
            throw new FormatException($"'{key}' must be a finite number.");
        return Math.Clamp(number, min, max);
    }
    private static T? Read<T>(AppearanceFields item, string key, Func<AppearanceFields, T> read) where T : class =>
        item.TryGetValue(key, out var child) ? read(Fields(child)) : null;
    private static double? OptionalNumber(AppearanceFields item, string key, double min, double max) =>
        item.ContainsKey(key) ? Number(item, key, 0, min, max) : null;
    private static readonly (string, AutomationVisualState)[] StateNames =
    [
        ("hover", AutomationVisualState.Hover), ("pressed", AutomationVisualState.Pressed),
        ("focused", AutomationVisualState.Focused), ("disabled", AutomationVisualState.Disabled), ("open", AutomationVisualState.Open)
    ];
}
