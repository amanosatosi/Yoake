using System.Globalization;
using System.Xml;
using System.Xml.Linq;

namespace Yoake.Core.Automation;

internal static class AutomationSkinXml
{
    internal const int MaximumBytes = 256 * 1024;
    private static readonly XNamespace Svg = "http://www.w3.org/2000/svg";
    private static readonly XName SchemaHint = XName.Get("noNamespaceSchemaLocation", "http://www.w3.org/2001/XMLSchema-instance");
    private static readonly string[] States = ["normal", "hover", "pressed", "focused", "disabled", "open"];
    private static readonly HashSet<string> NumericAttributes = new(
        ["width", "height", "angle", "radius", "x", "y", "offset", "slant", "inset",
         "top", "right", "bottom", "left", "top_left", "top_right", "bottom_left", "bottom_right"],
        StringComparer.Ordinal);

    public static AutomationExternalSkin Read(Stream stream, string path, bool bundled, AutomationAppearanceReader styles)
    {
        using var reader = XmlReader.Create(stream, new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            MaxCharactersInDocument = MaximumBytes,
            IgnoreComments = true,
            IgnoreProcessingInstructions = true
        });
        var root = XDocument.Load(reader, LoadOptions.SetLineInfo).Root ?? throw new FormatException("Appearance XML is empty.");
        if (root.Name != "skin") throw Error(root, "Expected a <skin> root.");
        // Inline SVG may itself be nested. Bound both trees before serializing any artwork.
        if (root.Descendants().Any(element => element.Ancestors().Skip(31).Any()))
            throw Error(root, "Appearance XML exceeds 32 levels of nesting.");
        Attributes(root, "id name");
        var id = Required(root, "id");
        var name = Field(root, "name") ?? id;
        List<AutomationSkinTarget> targets = [];
        Dictionary<string, AutomationStyle> macros = new(StringComparer.Ordinal);
        Dictionary<string, AutomationStyle> submenus = new(StringComparer.Ordinal);
        AutomationStyle? global = null;
        foreach (var child in root.Elements())
        {
            switch (LocalName(child))
            {
                case "target":
                    if (targets.Count == 32) throw Error(child, "An appearance may have up to 32 targets.");
                    targets.Add(ReadTarget(child));
                    break;
                case "style":
                    if (global is not null) throw Error(child, "A skin may have one script-wide <style>.");
                    global = styles.ReadStyle(StyleFields(child));
                    break;
                case "macro":
                    AddScope(macros, child, "name");
                    break;
                case "submenu":
                    AddScope(submenus, child, "path");
                    break;
                default:
                    throw Error(child, $"Unknown skin element <{child.Name}>.");
            }
        }
        if (targets.Count == 0) throw Error(root, "Appearance requires at least one <target>.");
        if (targets.Count != 1 && targets.Any(target => target.IsGlobal))
            throw Error(root, "A global skin uses a single <target scope=\"global\"/>.");
        if (global is null && macros.Count == 0 && submenus.Count == 0) throw Error(root, "Appearance has no style definitions.");
        return new(id, name, path, bundled, targets, new(global, macros, submenus));

        void AddScope(Dictionary<string, AutomationStyle> scopes, XElement element, string key)
        {
            var scope = (string?)element.Attribute(key);
            if (scope is null || scope.Length > 512 || string.IsNullOrWhiteSpace(scope))
                throw Error(element, $"<{element.Name}> requires a valid '{key}'.");
            if (scopes.Count == 128 || scopes.ContainsKey(scope))
                throw Error(element, $"Duplicate or excessive <{element.Name}> appearance entries.");
            scopes.Add(scope, styles.ReadStyle(StyleFields(element, scopeAttribute: key)));
        }
    }

    private static AutomationSkinTarget ReadTarget(XElement element)
    {
        var attributes = Leaf(element, "scope package_id name author path macro");
        if (Field(element, "scope") is { } scope)
        {
            if (scope != "global" || attributes.Count != 1)
                throw Error(element, "Use <target scope=\"global\"/> by itself for a global skin.");
            return new(null, null, null, null, null) { IsGlobal = true };
        }
        var target = new AutomationSkinTarget(Field(element, "package_id"), Field(element, "name"), Field(element, "author"),
            Field(element, "path")?.Replace('\\', '/'), Field(element, "macro"));
        if (target.PackageId is null && target.Path is null && (target.Name is null || (target.Author is null && target.Macro is null)))
            throw Error(element, "A target needs a package ID, a path, or a name paired with an author or macro.");
        if (target.Path is { } path && !path.Contains('/') && target.Name is null && target.PackageId is null)
            throw Error(element, "Pair a bare filename with an additional script identifier.");
        return target;
    }

    private static Dictionary<string, object?> StyleFields(XElement element, bool states = true, bool themes = true, string? scopeAttribute = null)
    {
        var result = Attributes(element, "foreground background highlight edge_highlight", scopeAttribute);
        foreach (var child in element.Elements())
        {
            var name = LocalName(child);
            var value = name switch
            {
                "background" or "highlight" => Paint(child),
                "border" => Border(child),
                "icon" or "background_art" or "decoration" => Artwork(child),
                "geometry" => Leaf(child, "type radius top_left top_right bottom_left bottom_right"),
                "padding" => Leaf(child, "left top right bottom"),
                "shadow" or "glow" => Leaf(child, "color radius x y"),
                "submenu" => Submenu(child),
                "dialog" when states => Leaf(child, "background foreground input button border focus hover disabled accent"),
                "light" or "dark" when themes => StyleFields(child, themes: false),
                _ when states && States.Contains(name, StringComparer.Ordinal) => StyleFields(child, states: false, themes: false),
                _ => throw Error(child, $"Unknown appearance element <{child.Name}>.")
            };
            Set(result, name, value, child);
        }
        return result;
    }

    private static Dictionary<string, object?> Submenu(XElement element)
    {
        var result = Attributes(element, "width background arrow_color divider slant inset");
        foreach (var child in element.Elements())
        {
            var name = LocalName(child);
            var value = name switch
            {
                "background" => Paint(child),
                "decoration" => Artwork(child),
                _ => throw Error(child, $"Unknown submenu element <{child.Name}>.")
            };
            Set(result, name, value, child);
        }
        return result;
    }

    private static Dictionary<string, object?> Artwork(XElement element)
    {
        var result = Attributes(element, "file width height fit anchor");
        var children = element.Elements().Take(2).ToArray();
        if (children.Length == 0 && result.ContainsKey("file")) return result;
        if (children.Length != 1 || result.ContainsKey("file") || (children[0].Name != Svg + "svg" && children[0].Name != "svg"))
            throw Error(element, "Artwork requires a file attribute or a single nested <svg>.");
        result.Add("svg", children[0].ToString(SaveOptions.DisableFormatting));
        return result;
    }

    private static Dictionary<string, object?> Border(XElement element)
    {
        var paint = Attributes(element, "width type color colors angle");
        var result = new Dictionary<string, object?>(StringComparer.Ordinal);
        if (paint.Remove("width", out var width)) result.Add("width", width);
        if (paint.Count != 0 || element.HasElements) result.Add("paint", Paint(element, paint));
        return result;
    }

    private static Dictionary<string, object?> Paint(XElement element) => Paint(element, Attributes(element, "type color colors angle"));

    private static Dictionary<string, object?> Paint(XElement element, Dictionary<string, object?> result)
    {
        var stops = element.Elements().Take(9).ToArray();
        if (result.TryGetValue("colors", out var colors))
        {
            if (stops.Length != 0) throw Error(element, "Use either a colors attribute or <stop> elements.");
            result["colors"] = ((string)colors!).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        }
        else if (stops.Length > 0)
        {
            if (stops.Length > 8) throw Error(element, "A gradient may have up to eight stops.");
            result.Add("colors", stops.Select(stop => stop.Name == "stop" ? Leaf(stop, "color offset") :
                throw Error(stop, "Expected a <stop> element.")).ToArray());
        }
        if (result.ContainsKey("colors"))
        {
            if (result.ContainsKey("color") || Equals(result.GetValueOrDefault("type"), "solid"))
                throw Error(element, "A gradient takes colors or stops. A solid paint takes one color.");
            result.TryAdd("type", "linear-gradient");
        }
        return result;
    }

    private static Dictionary<string, object?> Leaf(XElement element, string attributes)
    {
        if (element.HasElements) throw Error(element, $"<{element.Name}> cannot contain child elements.");
        return Attributes(element, attributes);
    }

    private static Dictionary<string, object?> Attributes(XElement element, string allowed, string? scopeAttribute = null)
    {
        if (element.Nodes().OfType<XText>().Any(text => !string.IsNullOrWhiteSpace(text.Value)))
            throw Error(element, $"<{element.Name}> cannot contain text.");
        var names = allowed.Split(' ');
        var fields = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var attribute in element.Attributes())
        {
            if (attribute.IsNamespaceDeclaration || (element.Parent is null && attribute.Name == SchemaHint)) continue;
            var name = attribute.Name.LocalName;
            if (attribute.Name.Namespace == XNamespace.None && name == scopeAttribute) continue;
            if (attribute.Name.Namespace != XNamespace.None || !names.Contains(name, StringComparer.Ordinal))
                throw Error(attribute, $"Unknown attribute '{attribute.Name}' on <{element.Name}>.");
            var value = attribute.Value.Trim();
            if (NumericAttributes.Contains(name))
            {
                if (!double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) || !double.IsFinite(number))
                    throw Error(attribute, $"'{name}' must be a finite number.");
                fields.Add(name, number);
            }
            else fields.Add(name, value);
        }
        return fields;
    }

    private static string LocalName(XElement element) =>
        element.Name.Namespace == XNamespace.None ? element.Name.LocalName : throw Error(element, $"Unexpected XML namespace on <{element.Name}>.");

    private static string Required(XElement element, string name) =>
        Field(element, name) ?? throw Error(element, $"<{element.Name}> requires '{name}'.");

    private static string? Field(XElement element, string name)
    {
        var value = (string?)element.Attribute(name);
        if (value is null) return null;
        value = value.Trim();
        if (value.Length is 0 or > 512) throw Error(element, $"Invalid appearance '{name}'.");
        return value;
    }

    private static void Set(Dictionary<string, object?> fields, string name, object value, XElement element)
    {
        if (!fields.TryAdd(name, value)) throw Error(element, $"'{name}' is already set on <{element.Parent?.Name}>.");
    }

    private static FormatException Error(XObject node, string message) =>
        node is IXmlLineInfo line && line.HasLineInfo() ? new($"Line {line.LineNumber}, column {line.LinePosition}: {message}") : new(message);
}
