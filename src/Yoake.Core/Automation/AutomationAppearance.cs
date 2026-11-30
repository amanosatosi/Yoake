using System.Globalization;
using System.Text.Json;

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

    public IEnumerable<AutomationStyle> ForEntry(string path, bool submenu)
    {
        if (Style is not null) yield return Style;
        for (var i = path.IndexOf('/'); i >= 0; i = path.IndexOf('/', i + 1))
            if (Submenus.TryGetValue(path[..i], out var ancestor)) yield return ancestor;
        if ((submenu ? Submenus : Macros).TryGetValue(path, out var style)) yield return style;
    }
}

// Both the Lua transport and declarative JSON pass through this reader.
public sealed class AutomationAppearanceReader(AutomationArtworkCache artwork, IReadOnlyList<string> assetDirectories)
{
    public AutomationAppearance Read(JsonElement value)
    {
        Object(value);
        return new(Optional(value, "style", item => Style(item, true)), Scoped("macros"), Scoped("submenus"));

        Dictionary<string, AutomationStyle> Scoped(string name)
        {
            var result = new Dictionary<string, AutomationStyle>(StringComparer.Ordinal);
            if (!value.TryGetProperty(name, out var scope)) return result;
            Object(scope);
            foreach (var property in scope.EnumerateObject())
            {
                if (result.Count >= 128 || string.IsNullOrWhiteSpace(property.Name) || property.Name.Length > 512)
                    throw new FormatException($"Invalid or excessive '{name}' appearance entries.");
                result.Add(property.Name, Style(property.Value, true));
            }
            return result;
        }
    }

    public AutomationStyle ReadStyle(JsonElement value) => Style(value, true);

    private AutomationStyle Style(JsonElement value, bool variants)
    {
        Object(value);
        var states = new Dictionary<AutomationVisualState, AutomationVisual>();
        foreach (var (name, state) in StateNames)
            if (value.TryGetProperty(name, out var item)) states.Add(state, Visual(item, false));
        var normal = Visual(value, true);
        if (value.TryGetProperty("normal", out var normalState)) normal = Visual(normalState, true).Over(normal);
        return new(normal, states, Optional(value, "dialog", Dialog),
            variants ? Optional(value, "light", item => Style(item, false)) : null,
            variants ? Optional(value, "dark", item => Style(item, false)) : null);
    }

    private AutomationVisual Visual(JsonElement value, bool layout)
    {
        Object(value);
        return new(Color(value, "foreground"), Optional(value, "background", Paint), Optional(value, "border", Border),
            Optional(value, "geometry", Corners), Optional(value, "highlight", Paint), Color(value, "edge_highlight"),
            Optional(value, "shadow", Shadow) ?? Optional(value, "glow", Shadow),
            Optional(value, "icon", item => Artwork(item, 22, AutomationArtworkAnchor.Left)),
            Optional(value, "background_art", item => Artwork(item, 96, AutomationArtworkAnchor.Center)),
            Optional(value, "decoration", item => Artwork(item, 72, AutomationArtworkAnchor.Right)),
            layout ? Optional(value, "padding", Padding) : null,
            Optional(value, "submenu", item => Submenu(item, layout)));
    }

    private AutomationSubmenu Submenu(JsonElement item, bool layout)
    {
        Object(item);
        return new(layout ? OptionalNumber(item, "width", 16, 128) : null, Optional(item, "background", Paint), Color(item, "arrow_color"),
            Color(item, "divider"), OptionalNumber(item, "slant", 0, 16), OptionalNumber(item, "inset", 0, 8),
            Optional(item, "decoration", value => Artwork(value, 28, AutomationArtworkAnchor.Center)));
    }

    private AutomationArtwork Artwork(JsonElement item, double width, AutomationArtworkAnchor anchor)
    {
        Object(item);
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

    private static AutomationDialogColors Dialog(JsonElement item)
    {
        Object(item);
        return new(Color(item, "background"), Color(item, "foreground"), Color(item, "input"), Color(item, "button"),
            Color(item, "border"), Color(item, "focus"), Color(item, "hover"), Color(item, "disabled"), Color(item, "accent"));
    }

    private static AutomationPadding Padding(JsonElement item)
    {
        Object(item);
        return new(Number(item, "left", 0, 0, 192), Number(item, "top", 0, 0, 12),
            Number(item, "right", 0, 0, 192), Number(item, "bottom", 0, 0, 12));
    }

    private static AutomationCorners Corners(JsonElement item)
    {
        Object(item);
        var chamfer = Text(item, "type") switch
        {
            null or "round" => false,
            "chamfer" => true,
            _ => throw new FormatException("Unknown corner geometry.")
        };
        var radius = Number(item, "radius", 0, 0, 16);
        return new(chamfer, Number(item, "top_left", radius, 0, 16), Number(item, "top_right", radius, 0, 16),
            Number(item, "bottom_right", radius, 0, 16), Number(item, "bottom_left", radius, 0, 16));
    }

    private static AutomationBorder Border(JsonElement item)
    {
        Object(item);
        var paint = Optional(item, "paint", Paint) ?? AutomationPaint.Solid(Color(item, "color") ?? "#00000000");
        return new(paint, Number(item, "width", 1, 0, 4));
    }

    private static AutomationShadow Shadow(JsonElement item)
    {
        Object(item);
        return new(Color(item, "color") ?? "#55000000", Number(item, "radius", 3, 0, 8),
            Number(item, "x", 0, -4, 4), Number(item, "y", 0, -4, 4));
    }

    private static AutomationPaint Paint(JsonElement item)
    {
        if (item.ValueKind == JsonValueKind.String) return AutomationPaint.Solid(ValidateColor(item.GetString()!));
        Object(item);
        var kind = Text(item, "type") switch
        {
            "linear-gradient" => AutomationPaintKind.Linear,
            "radial-gradient" => AutomationPaintKind.Radial,
            null or "solid" => AutomationPaintKind.Solid,
            _ => throw new FormatException("Unknown paint type.")
        };
        if (kind == AutomationPaintKind.Solid) return AutomationPaint.Solid(Color(item, "color") ?? throw new FormatException("Solid paint requires a color."));
        if (!item.TryGetProperty("colors", out var colors)) throw new FormatException("Gradient requires 'colors'.");
        var items = colors.ValueKind switch
        {
            JsonValueKind.Array => colors.EnumerateArray().Take(9).ToArray(),
            JsonValueKind.Object => colors.EnumerateObject().Take(9).OrderBy(p => int.TryParse(p.Name, out var index) ? index : int.MaxValue).Select(p => p.Value).ToArray(),
            _ => throw new FormatException("Gradient colors must be a list.")
        };
        if (items.Length is < 2 or > 8) throw new FormatException("A gradient requires two to eight stops.");
        var stops = items.Select((stop, index) => stop.ValueKind == JsonValueKind.String
            ? new AutomationColorStop(ValidateColor(stop.GetString()!), (double)index / (items.Length - 1))
            : new AutomationColorStop(Color(stop, "color") ?? throw new FormatException("A stop requires a color."),
                Number(stop, "offset", (double)index / (items.Length - 1), 0, 1))).OrderBy(stop => stop.Offset).ToArray();
        return new(kind, stops, Number(item, "angle", 0, -360, 360));
    }

    internal static string ValidateColor(string color)
    {
        if (color.Length is not (7 or 9) || color[0] != '#' ||
            !uint.TryParse(color.AsSpan(1), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out _))
            throw new FormatException($"Invalid color '{color}'. Use #RRGGBB or #AARRGGBB.");
        return color;
    }

    internal static string? Text(JsonElement item, string key) => item.TryGetProperty(key, out var value)
        ? value.ValueKind == JsonValueKind.String ? value.GetString() : throw new FormatException($"'{key}' must be text.") : null;
    private static string? Color(JsonElement item, string key) => Text(item, key) is { } color ? ValidateColor(color) : null;
    private static void Object(JsonElement item)
    {
        if (item.ValueKind != JsonValueKind.Object) throw new FormatException("Appearance properties must be objects.");
    }
    private static double Number(JsonElement item, string key, double fallback, double min, double max)
    {
        if (!item.TryGetProperty(key, out var value)) return fallback;
        if (value.ValueKind != JsonValueKind.Number || !value.TryGetDouble(out var number) || !double.IsFinite(number))
            throw new FormatException($"'{key}' must be a finite number.");
        return Math.Clamp(number, min, max);
    }
    private static T? Optional<T>(JsonElement item, string key, Func<JsonElement, T> read) where T : class =>
        item.TryGetProperty(key, out var child) ? read(child) : null;
    private static double? OptionalNumber(JsonElement item, string key, double min, double max) =>
        item.TryGetProperty(key, out _) ? Number(item, key, 0, min, max) : null;
    private static readonly (string, AutomationVisualState)[] StateNames =
    [
        ("hover", AutomationVisualState.Hover), ("pressed", AutomationVisualState.Pressed),
        ("focused", AutomationVisualState.Focused), ("disabled", AutomationVisualState.Disabled), ("open", AutomationVisualState.Open)
    ];
}
