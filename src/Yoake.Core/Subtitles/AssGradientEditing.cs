using System.Globalization;

namespace Yoake.Core.Subtitles;

public enum AssGradientFormat { Mangetsu, VSFilterMod, Positioned }
public enum AssGradientSurface { Text, Border, BoxBorder, WaitingOutline, PositionedAlpha }

public readonly record struct AssGradientTarget(AssGradientSurface Surface, int Index, bool Alpha)
{
    public bool Supports(AssGradientFormat format) => format switch
    {
        AssGradientFormat.Mangetsu => Surface != AssGradientSurface.PositionedAlpha,
        AssGradientFormat.VSFilterMod => Surface != AssGradientSurface.PositionedAlpha &&
            (Surface != AssGradientSurface.Text || Index <= 4),
        AssGradientFormat.Positioned => Surface == AssGradientSurface.PositionedAlpha ||
            !Alpha && Surface is AssGradientSurface.Text or AssGradientSurface.Border,
        _ => false
    };

    public string Tag(AssGradientFormat format)
    {
        if (!Supports(format)) throw new ArgumentException("This gradient format does not support the selected paint target.");
        var index = Index.ToString(CultureInfo.InvariantCulture);
        return Surface switch
        {
            AssGradientSurface.PositionedAlpha => "pgrdalpha",
            AssGradientSurface.WaitingOutline => format == AssGradientFormat.Mangetsu ? "3sgrd" : "3svc",
            AssGradientSurface.Border or AssGradientSurface.BoxBorder => index + (Surface == AssGradientSurface.Border ? "b" : "bb") +
                (format switch { AssGradientFormat.Positioned => "pgrd", AssGradientFormat.VSFilterMod => Alpha ? "va" : "vc", _ => Alpha ? "ga" : "grd" }),
            _ => index + (format switch { AssGradientFormat.Positioned => "pgrd", AssGradientFormat.VSFilterMod => Alpha ? "va" : "vc", _ => Alpha ? "gra" : "grd" })
        };
    }

    public string SolidTag => Surface switch
    {
        AssGradientSurface.PositionedAlpha => "",
        AssGradientSurface.WaitingOutline => "3sc",
        AssGradientSurface.Border => Index.ToString(CultureInfo.InvariantCulture) + (Alpha ? "ba" : "bc"),
        AssGradientSurface.BoxBorder => Index.ToString(CultureInfo.InvariantCulture) + (Alpha ? "bba" : "bbc"),
        _ => Index.ToString(CultureInfo.InvariantCulture) + (Alpha ? "a" : "c")
    };

    internal IEnumerable<string> GradientNames(AssGradientFormat format)
    {
        if (!Supports(format)) yield break;
        var canonical = Tag(format);
        yield return canonical;
        if (Surface == AssGradientSurface.Text && Index == 1)
        {
            if (format == AssGradientFormat.Mangetsu && !Alpha) yield return "grd";
            if (format is AssGradientFormat.Positioned or AssGradientFormat.VSFilterMod) yield return canonical[1..];
        }
        if (Surface == AssGradientSurface.Border && Index == 1)
        {
            yield return format switch
            {
                AssGradientFormat.Mangetsu => Alpha ? "3gra" : "3grd",
                AssGradientFormat.VSFilterMod => Alpha ? "3va" : "3vc",
                _ => "3pgrd"
            };
        }
        if (Surface == AssGradientSurface.BoxBorder && Index == 1) yield return canonical[1..];
    }
}

public sealed record AssGradientValue(AssGradientFormat Format, string Arguments, string Tag);

public static class AssGradientEditing
{
    private static readonly AssGradientFormat[] Formats = Enum.GetValues<AssGradientFormat>();
    internal static readonly string[] SlideNames = BuildSlideNames().ToArray();

    private static IEnumerable<string> BuildSlideNames()
    {
        for (var i = 1; i <= 10; i++)
            foreach (var name in new[] { "bgrds", "bgas", "bvcs", "bvas", "bpgrds", "bbgrds", "bbgas", "bbvcs", "bbvas" })
                yield return i.ToString(CultureInfo.InvariantCulture) + name;
        for (var i = 1; i <= 5; i++)
            foreach (var name in new[] { "grds", "gras", "pgrds", "vcs", "vas" })
                yield return i.ToString(CultureInfo.InvariantCulture) + name;
        foreach (var name in new[] { "pgrds", "vcs", "vas", "pgrdalphas", "3sgrds", "3svcs", "bbgrds", "bbgas", "bbvcs", "bbvas" })
            yield return name;
    }

    public static AssGradientValue? ReadInline(string source, int caret, AssGradientTarget target)
    {
        var at = AssFormatting.Boundary(source, caret, true);
        var tag = Effective(source, at, target);
        return tag is { } existing ? ReadGradient(source, existing, target) : null;
    }

    public static AssGradientValue? ReadStyle(IEnumerable<string> sources, AssGradientTarget target)
    {
        foreach (var source in sources)
            foreach (var tag in AssSyntax.Tags(source))
                if (ReadGradient(source, tag, target) is { } value)
                    return value;
        return null;
    }

    public static AssTextEdit Apply(string source, int start, int end, AssGradientTarget target, AssGradientFormat format, string arguments)
    {
        var name = target.Tag(format);
        arguments = arguments.Trim();
        if (arguments != "()" && !ValidArguments(arguments, format, target.Alpha))
            throw new ArgumentException("Enter valid gradient arguments for the selected format.");
        return ApplyPaint(source,start,end,target,name,arguments,"\\"+name+"()");
    }

    public static string? ReadSolid(string source,int caret,AssGradientTarget target)
    {
        var at=AssFormatting.Boundary(source,caret,true);
        var tag=Effective(source,at,target);
        return tag is {} existing&&IsSolid(existing.Name,target)?source[existing.ValueStart..existing.End].Trim():null;
    }

    public static AssTextEdit ApplySolid(string source,int start,int end,AssGradientTarget target,AssColor color)
    {
        var name=target.SolidTag;
        if(name.Length==0||target.Alpha&&target.Surface==AssGradientSurface.WaitingOutline)
            throw new ArgumentException("This target has no solid paint component.");
        return ApplyPaint(source,start,end,target,name,target.Alpha?color.AlphaOverride:color.RgbOverride,"\\"+name);
    }

    private static AssTextEdit ApplyPaint(string source,int start,int end,AssGradientTarget target,string name,string arguments,string fallback)
    {
        var left = AssFormatting.Boundary(source, Math.Min(start, end), true);
        var right = AssFormatting.Boundary(source, Math.Max(start, end), false);
        var tag = "\\" + name + arguments;
        if (start == end || left >= right)
        {
            if (Effective(source, left, target) is { } existing && ReadGradient(source, existing, target) is not null)
                return Replace(new(source, start, end), existing.Start, existing.End, tag);
            return Replace(new(source, left, left), left, left, "{" + tag + "}");
        }

        var prior = Effective(source, right, target);
        var restored = prior is { } previous ? source[previous.Start..previous.End] : fallback;
        if (prior?.Name == "alpha" && target.Alpha && target.SolidTag.Length > 0)
            restored = "\\" + target.SolidTag + source[prior.Value.ValueStart..prior.Value.End];
        var edit = new AssTextEdit(source, left, right);
        if (right < source.Length) edit = Replace(edit, right, right, "{" + restored + "}", moveAtInsertion: false);
        foreach (var existing in AssSyntax.Tags(source).Where(current => current.Start >= left && current.End <= right &&
                     (current.Name == "r" || Affects(current.Name, target))).Reverse())
            edit = Replace(edit, existing.End, existing.End, tag);
        return Replace(edit, left, left, "{" + tag + "}");
    }

    public static string SlideName(AssGradientTarget target) => target.Tag(target.Surface == AssGradientSurface.PositionedAlpha
        ? AssGradientFormat.Positioned : AssGradientFormat.Mangetsu) + "s";

    public static string ReadSlide(string source, string name)
    {
        var found = LeadingSlide(source, name).LastOrDefault();
        return found.Name is null ? "" : found.Name.EndsWith("off", StringComparison.Ordinal) ? "off" : source[found.ValueStart..found.End].Trim();
    }

    public static AssTextEdit SetSlide(AssTextEdit edit, string name, string value)
    {
        if (name != "grds" && !SlideNames.Contains(name, StringComparer.Ordinal))
            throw new ArgumentException("Unknown gradient slide target.");
        value = value.Trim();
        if (value is not ("" or "off" or "()") && (!double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var width)
            || !double.IsFinite(width) || width < 0) && !Expression(value))
            throw new ArgumentException("Slide width must be nonnegative, off, an expression, or empty to inherit.");
        if (ReadSlide(edit.Text, name) == value) return edit;
        var tags = LeadingSlide(edit.Text, name).ToArray();
        foreach (var tag in tags.Reverse()) edit = Replace(edit, tag.Start, tag.End, "");
        if (value.Length == 0) return edit;
        var instruction = "\\" + name + value;
        if (edit.Text.StartsWith('{') && edit.Text.IndexOf('}') >= 0) return Replace(edit, 1, 1, instruction);
        return Replace(edit, 0, 0, "{" + instruction + "}");
    }

    private static IEnumerable<AssSyntaxTagSpan> LeadingSlide(string source, string name)
    {
        var end = 0;
        foreach (var block in AssTextOperations.Blocks(source))
        {
            if (!block.Closed || block.Start != end) break;
            end = block.End;
        }
        return AssSyntax.Tags(source).Where(tag => tag.Start < end && (tag.Name == name || tag.Name == name + "off"));
    }

    private static AssSyntaxTagSpan? Effective(string source, int stop, AssGradientTarget target)
    {
        AssSyntaxTagSpan? result = null;
        foreach (var tag in AssSyntax.Tags(source))
        {
            if (tag.Start >= stop) break;
            if (tag.Name == "r") result = null;
            else if (IsSolid(tag.Name, target)) result = tag;
            else if (ReadGradient(source, tag, target) is not null) result = tag;
            else if (Affects(tag.Name, target) && source[tag.ValueStart..tag.End].Trim() is "()" or "0") result = null;
        }
        return result;
    }

    private static bool IsSolid(string name, AssGradientTarget target) =>
        name == target.SolidTag && name.Length != 0 || target.Alpha && name == "alpha" && target.Surface != AssGradientSurface.PositionedAlpha ||
        target.Surface == AssGradientSurface.Text && target.Index == 1 && !target.Alpha && name == "c" ||
        target.Surface == AssGradientSurface.Border && target.Index == 1 && name == (target.Alpha ? "3a" : "3c") ||
        target.Surface == AssGradientSurface.BoxBorder && target.Index == 1 && name == (target.Alpha ? "bba" : "bbc");

    private static bool Affects(string name, AssGradientTarget target) =>
        IsSolid(name, target) || Formats.Any(format => target.GradientNames(format).Contains(name, StringComparer.Ordinal));

    private static AssGradientValue? ReadGradient(string source, AssSyntaxTagSpan tag, AssGradientTarget target)
    {
        if (tag.BlockEnd >= source.Length) return null;
        foreach (var format in Formats)
        {
            if (!target.GradientNames(format).Contains(tag.Name, StringComparer.Ordinal)) continue;
            var arguments = source[tag.ValueStart..tag.End].Trim();
            if (ValidArguments(arguments, format, target.Alpha)) return new(format, arguments, tag.Name);
        }
        return null;
    }

    private static bool ValidArguments(string source, AssGradientFormat format, bool alpha)
    {
        if (source.Length < 3 || source[0] != '(' || source[^1] != ')' || source.IndexOfAny(['\\', '{', '}', '\r', '\n']) >= 0) return false;
        var start = 1;
        var depth = 0;
        var parts = new List<string>();
        for (var i = 1; i < source.Length - 1; i++)
        {
            if (source[i] == '(') depth++;
            else if (source[i] == ')' && --depth < 0) return false;
            else if (source[i] == ',' && depth == 0) { parts.Add(source[start..i].Trim()); start = i + 1; }
        }
        if (depth != 0) return false;
        parts.Add(source[start..^1].Trim());
        bool Paint(string part) => alpha ? ValidAlpha(part) :
            part is "$white" or "$shiro" or "$siro" or "$black" or "$kuro" || AssColor.TryParse(part, out _);
        if (format == AssGradientFormat.VSFilterMod) return parts.Count == 4 && parts.All(Paint);
        var angle = format == AssGradientFormat.Positioned ? 4 : 0;
        if (parts.Count < angle + 3 || !parts.Take(angle + 1).All(Number)) return false;
        return parts.Skip(angle + 1).All(value => Paint(value) || value.EndsWith('%') && Number(value[..^1])) &&
            Paint(parts[angle + 1]) && Paint(parts[^1]);
    }

    private static bool Number(string value) => Expression(value) ||
        double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) && double.IsFinite(number);

    private static bool ValidAlpha(string value)
    {
        if (value.StartsWith('$'))
        {
            if (value.Length == 1) return false;
            var number = 0;
            for (var i = 1; i < value.Length; i += char.IsSurrogatePair(value, i) ? 2 : 1)
            {
                var digit = CharUnicodeInfo.GetDecimalDigitValue(value, i);
                if (digit < 0 || (number = number * 10 + digit) > 255) return false;
            }
            return true;
        }
        if (value.StartsWith("&H", StringComparison.OrdinalIgnoreCase)) value = value[2..].TrimEnd('&');
        return byte.TryParse(value, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out _);
    }

    private static bool Expression(string value) => value.Length > 2 && value.Contains('$') &&
        value.All(character => char.IsAsciiLetterOrDigit(character) || "$_+-.*/%() \t".Contains(character));

    private static AssTextEdit Replace(AssTextEdit edit, int start, int end, string text, bool moveAtInsertion = true)
    {
        int Map(int position) => position < start || !moveAtInsertion && position == start ? position :
            position < end ? start : position + text.Length - (end - start);
        return new(edit.Text[..start] + text + edit.Text[end..], Map(edit.SelectionStart), Map(edit.SelectionEnd));
    }
}
