using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace Yoake.Core.Automation;

public sealed record AutomationSvgShape(string Path, AutomationPaint? Fill, AutomationPaint? Stroke, double StrokeWidth,
    bool EvenOdd, bool Round, double TranslateX, double TranslateY, double ScaleX, double ScaleY);
public sealed record AutomationSvg(double X, double Y, double Width, double Height, IReadOnlyList<AutomationSvgShape> Shapes);

public sealed partial class AutomationArtworkCache
{
    private const int MaxCharacters = 32768;
    private const int MaxShapes = 128;
    private readonly Dictionary<string, AutomationSvg> _parsed = new(StringComparer.Ordinal);
    private readonly object _gate = new();

    public AutomationSvg Parse(string source)
    {
        if (source.Length > MaxCharacters) throw new FormatException("SVG exceeds 32,768 characters.");
        lock (_gate)
            if (_parsed.TryGetValue(source, out var hit)) return hit;
        var svg = ParseCore(source);
        lock (_gate)
        {
            if (_parsed.TryGetValue(source, out var hit)) return hit;
            if (_parsed.Count >= 192) _parsed.Remove(_parsed.Keys.First());
            _parsed.Add(source, svg);
        }
        return svg;
    }

    public AutomationSvg Load(string relative, IReadOnlyList<string> directories)
    {
        var segments = relative.Split(['/', '\\']);
        if (segments.Length > 16 || relative.Length > 260 || !relative.EndsWith(".svg", StringComparison.OrdinalIgnoreCase) ||
            segments.Any(segment => segment.Length == 0 || segment is "." or ".." || segment.TrimEnd(' ', '.') != segment ||
                segment.IndexOfAny([':', '\0', '*', '?', '"', '<', '>', '|']) >= 0))
            throw new FormatException("SVG file must be a relative .svg path inside an appearance or include directory.");
        foreach (var root in directories)
        {
            var path = root;
            foreach (var segment in segments)
            {
                path = Path.Combine(path, segment);
                try
                {
                    if (File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
                        throw new FormatException($"SVG asset '{relative}' crosses a symbolic link.");
                }
                catch (FileNotFoundException) { break; }
                catch (DirectoryNotFoundException) { break; }
            }
            if (path != Path.Combine(root, Path.Combine(segments)) || !File.Exists(path)) continue;
            using var stream = File.OpenRead(path);
            if (stream.Length > MaxCharacters * 4) throw new FormatException($"SVG asset '{relative}' exceeds 128 KiB.");
            using var reader = new StreamReader(stream);
            var buffer = new char[MaxCharacters + 1];
            return Parse(new string(buffer, 0, reader.ReadBlock(buffer, 0, buffer.Length)));
        }
        throw new FileNotFoundException($"Appearance SVG '{relative}' was not found.", relative);
    }

    private static AutomationSvg ParseCore(string source)
    {
        using var text = new StringReader(source);
        using var reader = XmlReader.Create(text, new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = MaxCharacters
        });
        var root = XDocument.Load(reader).Root ?? throw new FormatException("SVG is empty.");
        var elements = root.DescendantsAndSelf().Take(257).ToArray();
        if (elements.Length > 256 || root.Name.LocalName != "svg") throw new FormatException("SVG requires a root and at most 256 elements.");
        foreach (var element in elements)
        {
            if (element.Name.NamespaceName is not ("" or "http://www.w3.org/2000/svg") ||
                element.Name.LocalName is not ("svg" or "g" or "defs" or "title" or "desc" or "path" or "circle" or
                    "ellipse" or "rect" or "line" or "polygon" or "polyline" or "linearGradient" or "radialGradient" or "stop") ||
                element.Ancestors().Take(17).Count() > 16)
                throw new FormatException($"Unsupported SVG element '{element.Name}'.");
            foreach (var attribute in element.Attributes().Where(a => !a.IsNamespaceDeclaration))
            {
                if (attribute.Name.NamespaceName.Length != 0 || attribute.Name.LocalName is not
                    ("viewBox" or "width" or "height" or "x" or "y" or "rx" or "ry" or "cx" or "cy" or "r" or
                    "x1" or "y1" or "x2" or "y2" or "id" or "offset" or "stop-color" or "stop-opacity" or "fill" or
                    "fill-rule" or "fill-opacity" or "stroke" or "stroke-opacity" or "stroke-width" or "stroke-linejoin" or
                    "stroke-linecap" or "opacity" or "d" or "points" or "transform"))
                    throw new FormatException($"Unsupported SVG attribute '{attribute.Name}'.");
            }
        }
        var bounds = Attr(root, "viewBox") is { } viewBox ? Numbers(viewBox) :
            [0, 0, Number(root, "width", 24), Number(root, "height", 24)];
        if (bounds.Length != 4 || bounds[2] < 1 || bounds[3] < 1) throw new FormatException("Invalid SVG viewBox.");
        var gradients = new Dictionary<string, AutomationPaint>(StringComparer.Ordinal);
        foreach (var gradient in elements.Where(e => e.Name.LocalName is "linearGradient" or "radialGradient"))
        {
            var id = Attr(gradient, "id");
            var stops = gradient.Elements().Select(stop =>
            {
                if (stop.Name.LocalName != "stop") throw new FormatException("Gradient children must be stops.");
                return new AutomationColorStop(SvgColor(Attr(stop, "stop-color") ?? "#000000", Number(stop, "stop-opacity", 1)),
                    Math.Clamp(Decimal(Attr(stop, "offset") ?? "0"), 0, 1));
            }).OrderBy(stop => stop.Offset).ToArray();
            if (string.IsNullOrEmpty(id) || stops.Length is < 2 or > 8 || gradients.ContainsKey(id))
                throw new FormatException("SVG gradients need a unique ID and two to eight stops.");
            var dx = Number(gradient, "x2", 1) - Number(gradient, "x1");
            var dy = Number(gradient, "y2") - Number(gradient, "y1");
            gradients.Add(id, new(gradient.Name.LocalName == "linearGradient" ? AutomationPaintKind.Linear : AutomationPaintKind.Radial,
                stops, Math.Atan2(dy, dx) * 180 / Math.PI));
        }
        List<AutomationSvgShape> shapes = [];
        var pathBudget = 4096;
        Walk(root, "#000000", "none", 1, 1, 1, 1, false, false, (0, 0, 1, 1));
        if (shapes.Count == 0) throw new FormatException("SVG contains no supported artwork.");
        return new(bounds[0], bounds[1], bounds[2], bounds[3], shapes.AsReadOnly());

        void Walk(XElement element, string fill, string stroke, double opacity, double fillOpacity, double strokeOpacity,
            double strokeWidth, bool evenOdd, bool round, (double X, double Y, double Sx, double Sy) transform)
        {
            var kind = element.Name.LocalName;
            if (kind is "defs" or "title" or "desc") return;
            opacity *= Math.Clamp(Number(element, "opacity", 1), 0, 1);
            fill = Attr(element, "fill") ?? fill;
            stroke = Attr(element, "stroke") ?? stroke;
            fillOpacity = Number(element, "fill-opacity", fillOpacity);
            strokeOpacity = Number(element, "stroke-opacity", strokeOpacity);
            strokeWidth = Math.Clamp(Number(element, "stroke-width", strokeWidth), 0, 32);
            evenOdd = Attr(element, "fill-rule") is { } rule ? rule == "evenodd" : evenOdd;
            round = Attr(element, "stroke-linecap") is { } cap ? cap == "round" : round;
            transform = SvgTransform(Attr(element, "transform"), transform);
            if (kind is "svg" or "g")
            {
                foreach (var child in element.Elements())
                    Walk(child, fill, stroke, opacity, fillOpacity, strokeOpacity, strokeWidth, evenOdd, round, transform);
                return;
            }

            var path = ShapePath(element);
            var numeric = NumberToken().Matches(path);
            pathBudget -= numeric.Count;
            if (shapes.Count == MaxShapes || pathBudget < 0 || !ValidPath(path) ||
                numeric.Any(n => !double.TryParse(n.ValueSpan, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) || Math.Abs(v) > 8192))
                throw new FormatException("SVG path is invalid or exceeds the artwork complexity limits.");
            shapes.Add(new(path, MakePaint(fill, opacity * fillOpacity), MakePaint(stroke, opacity * strokeOpacity), strokeWidth, evenOdd, round,
                transform.X, transform.Y, transform.Sx, transform.Sy));
        }

        AutomationPaint? MakePaint(string value, double opacity)
        {
            if (value == "none") return null;
            if (value.StartsWith("url(#", StringComparison.Ordinal) && value.EndsWith(')') &&
                gradients.TryGetValue(value[5..^1], out var gradient))
                return gradient with { Stops = gradient.Stops.Select(stop => stop with { Color = SvgColor(stop.Color, opacity, argb: true) }).ToArray() };
            return AutomationPaint.Solid(SvgColor(value, opacity));
        }
    }

    private static bool ValidPath(string path)
    {
        if (!PathToken().IsMatch(path)) return false;
        var command = '\0';
        var count = 0;
        var arity = 0;
        var end = 0;
        foreach (Match token in PathPart().Matches(path))
        {
            if (path.AsSpan(end, token.Index - end).IndexOfAnyExcept(" ,\t\r\n") >= 0) return false;
            end = token.Index + token.Length;
            if (token.Length == 1 && char.IsAsciiLetter(token.ValueSpan[0]))
            {
                if (arity > 0 && (count == 0 || count % arity != 0)) return false;
                command = char.ToUpperInvariant(token.ValueSpan[0]);
                arity = command switch { 'H' or 'V' => 1, 'M' or 'L' or 'T' => 2, 'Q' or 'S' => 4, 'C' => 6, 'A' => 7, _ => 0 };
                count = 0;
            }
            else
            {
                if (arity == 0 || command == 'A' && (count % 7 is 3 or 4) && token.Value is not ("0" or "1")) return false;
                count++;
            }
        }
        return (arity == 0 || count > 0 && count % arity == 0) && path.AsSpan(end).IndexOfAnyExcept(" ,\t\r\n") < 0;
    }

    private static string ShapePath(XElement e)
    {
        double N(string key, double fallback = 0) => Number(e, key, fallback);
        var x = N("x"); var y = N("y");
        switch (e.Name.LocalName)
        {
            case "path": return Attr(e, "d") ?? "";
            case "line": return FormattableString.Invariant($"M{N("x1")} {N("y1")} L{N("x2")} {N("y2")}");
            case "polygon":
            case "polyline":
                var points = Numbers(Attr(e, "points") ?? "");
                if (points.Length < 4 || points.Length % 2 != 0) throw new FormatException("Invalid SVG points.");
                return "M" + string.Join(" ", points.Select(n => n.ToString(CultureInfo.InvariantCulture))) + (e.Name.LocalName == "polygon" ? " Z" : "");
            case "circle":
            case "ellipse":
                var cx = N("cx"); var cy = N("cy"); var rx = N("rx", N("r")); var ry = N("ry", N("r"));
                if (rx <= 0 || ry <= 0) throw new FormatException("SVG ellipse radii must be positive.");
                return FormattableString.Invariant($"M{cx - rx} {cy} A{rx} {ry} 0 1 0 {cx + rx} {cy} A{rx} {ry} 0 1 0 {cx - rx} {cy} Z");
            case "rect":
                var w = N("width"); var h = N("height");
                if (w <= 0 || h <= 0) throw new FormatException("SVG rectangles require positive dimensions.");
                var dx = Math.Clamp(N("rx", N("ry")), 0, w / 2); var dy = Math.Clamp(N("ry", dx), 0, h / 2);
                var r = x + w; var b = y + h;
                if (dx == 0 || dy == 0) return FormattableString.Invariant($"M{x} {y} H{r} V{b} H{x} Z");
                return FormattableString.Invariant($"M{x + dx} {y} H{r - dx} Q{r} {y} {r} {y + dy} V{b - dy} Q{r} {b} {r - dx} {b} H{x + dx} Q{x} {b} {x} {b - dy} V{y + dy} Q{x} {y} {x + dx} {y} Z");
            default: throw new FormatException($"Unsupported SVG shape '{e.Name.LocalName}'.");
        }
    }

    private static (double X, double Y, double Sx, double Sy) SvgTransform(string? value, (double X, double Y, double Sx, double Sy) t)
    {
        if (value is null) return t;
        while ((value = value.TrimStart(' ', ',', '\t', '\r', '\n')).Length > 0)
        {
            var open = value.IndexOf('('); var close = value.IndexOf(')');
            if (open < 0 || close <= open) throw new FormatException("Invalid SVG transform.");
            var numbers = Numbers(value[(open + 1)..close]);
            if (numbers.Length is < 1 or > 2) throw new FormatException("SVG transforms take one or two numbers.");
            t = value[..open].Trim() switch
            {
                "translate" => (t.X + numbers[0] * t.Sx, t.Y + (numbers.Length == 2 ? numbers[1] : 0) * t.Sy, t.Sx, t.Sy),
                "scale" => (t.X, t.Y, t.Sx * numbers[0], t.Sy * numbers[^1]),
                _ => throw new FormatException("SVG artwork supports translate and scale transforms.")
            };
            if (Math.Abs(t.X) > 8192 || Math.Abs(t.Y) > 8192 || Math.Abs(t.Sx) > 64 || Math.Abs(t.Sy) > 64 || t.Sx == 0 || t.Sy == 0)
                throw new FormatException("SVG transform is out of range.");
            value = value[(close + 1)..];
        }
        return t;
    }

    private static string SvgColor(string value, double opacity, bool argb = false)
    {
        if (value == "white") value = "#FFFFFF";
        if (value == "black") value = "#000000";
        if (value.Length == 4 && value[0] == '#') value = $"#{value[1]}{value[1]}{value[2]}{value[2]}{value[3]}{value[3]}";
        AutomationAppearanceReader.ValidateColor(value);
        var alpha = 255;
        if (value.Length == 9)
        {
            alpha = int.Parse(argb ? value.AsSpan(1, 2) : value.AsSpan(7, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            value = argb ? "#" + value[3..] : value[..7];
        }
        return $"#{(int)Math.Round(alpha * Math.Clamp(opacity, 0, 1)):X2}{value[1..]}";
    }

    private static string? Attr(XElement element, string name) => (string?)element.Attribute(name);
    private static double Number(XElement element, string name, double fallback = 0) =>
        Attr(element, name) is { } value ? Decimal(value) : fallback;
    private static double[] Numbers(string value) => value.Split([' ', ',', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries).Select(Decimal).ToArray();
    private static double Decimal(string value)
    {
        value = value.Trim();
        var percent = value.EndsWith('%');
        if (!double.TryParse(percent ? value.AsSpan(0, value.Length - 1) : value.AsSpan(), NumberStyles.Float, CultureInfo.InvariantCulture, out var result) ||
            !double.IsFinite(result) || Math.Abs(result) > 8192) throw new FormatException("Invalid or oversized SVG coordinate.");
        return percent ? result / 100 : result;
    }

    [GeneratedRegex(@"[-+]?(?:[0-9]*\.)?[0-9]+(?:[eE][-+]?[0-9]+)?", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)]
    private static partial Regex NumberToken();
    [GeneratedRegex(@"\A\s*[Mm][MmLlHhVvCcSsQqTtAaZz0-9eE+.,\-\s]+\z", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)]
    private static partial Regex PathToken();
    [GeneratedRegex(@"[MmLlHhVvCcSsQqTtAaZz]|[-+]?(?:[0-9]+(?:\.[0-9]*)?|\.[0-9]+)(?:[eE][-+]?[0-9]+)?", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)]
    private static partial Regex PathPart();
}
