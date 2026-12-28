using System.Globalization;

namespace Yoake.Core.Subtitles;

// The renderer owns font metrics, style metadata, expressions and inheritance.
// A missing/bare inline property must not be replaced by an approximate number.
public static class AssDecorationEditing
{
    private static readonly string[] Properties =
        ["le", "t", "y", "pad", "rnd", "c", "a", "grd", "bord", "bc", "ba", "shad", "blur", "sep", "layer"];

    public static bool IsProperty(string decoration, string name) =>
        (decoration is "u" or "s") && name.StartsWith(decoration, StringComparison.Ordinal) &&
        Properties.Contains(name[1..], StringComparer.Ordinal);

    public static Dictionary<string, string> ReadInline(string text, int position, string decoration)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var tag in AssSyntax.Tags(text))
        {
            if (tag.End > position) break;
            if (tag.Name == "r") { values.Clear(); continue; }
            if (!IsProperty(decoration, tag.Name)) continue;
            var value = text[tag.ValueStart..tag.End].Trim();
            if (value.Length == 0) values.Remove(tag.Name);
            else values[tag.Name] = value;
            if (tag.Name == decoration + "c") values.Remove(decoration + "grd");
        }
        return values;
    }

    public static AssTextEdit Apply(string text, int start, int end, string decoration,
        IReadOnlyDictionary<string, string> changes, AssStyle style, Func<string, AssStyle?>? resolve = null)
    {
        if (decoration is not ("u" or "s")) throw new ArgumentException("Unknown decoration.", nameof(decoration));
        if (changes.Count == 0) return new(text, start, end);
        var values = new Dictionary<string, string>(StringComparer.Ordinal) { [decoration] = "1" };
        foreach (var (name, value) in changes)
        {
            if (!IsProperty(decoration, name) || !IsValid(name[1..], value))
                throw new ArgumentException("Invalid decoration property: " + name, nameof(changes));
            values[name] = value;
        }
        return AssFormatting.Apply(text, start, end, values, style, resolve);
    }

    // The compact editor accepts literal script units and the documented
    // percentage/pair forms. Existing expressions are left alone unless edited.
    public static bool IsValid(string property, string value)
    {
        if (value.Length == 0) return true;
        if (value.Any(char.IsControl)) return false;
        static bool Number(string s, bool nonnegative = false) =>
            double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var n) &&
            double.IsFinite(n) && (!nonnegative || n >= 0);
        return property switch
        {
            "le" or "sep" => value is "0" or "1",
            "layer" => value is "0" or "1" or "2",
            "t" => Number(value.EndsWith('%') ? value[..^1] : value, true),
            "rnd" or "bord" or "blur" => Number(value, true),
            "y" or "shad" => Number(value),
            "pad" => Number(value) || value.StartsWith('(') && value.EndsWith(')') &&
                value[1..^1].Split(',') is { Length: 1 or 2 } parts && parts.All(p => Number(p)),
            "a" or "ba" => value.Length == 5 && value.StartsWith("&H", StringComparison.OrdinalIgnoreCase) &&
                value.EndsWith('&') && AssColor.TryParse(value, out _),
            "c" or "bc" => value.Length == 9 && value.StartsWith("&H", StringComparison.OrdinalIgnoreCase) &&
                value.EndsWith('&') && AssColor.TryParse(value, out _),
            _ => false
        };
    }
}
