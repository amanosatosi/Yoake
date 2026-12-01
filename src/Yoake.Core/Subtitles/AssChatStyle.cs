using System.Globalization;

namespace Yoake.Core.Subtitles;

public sealed record ChatBubbleStyle(AssColor Text, AssColor Name, AssColor Background, AssColor Border,
    double BorderWidth, AssColor Outline, double OutlineWidth);

public sealed record ChatAppearance(AssColor Panel, AssColor? HeaderText, AssColor? HeaderBackground,
    ChatBubbleStyle Left, ChatBubbleStyle Right, int ReadMark, int ReadDelay)
{
    private bool DarkPanel => Panel.Red * 299 + Panel.Green * 587 + Panel.Blue * 114 < 128000;
    public AssColor EffectiveHeaderText => HeaderText ?? (DarkPanel ? default : new(255, 255, 255, 0));
    public AssColor EffectiveHeaderBackground => HeaderBackground ?? (DarkPanel ? new(255, 255, 255, 0) : default);
    public ChatAppearance Swap() => this with { Left = Right, Right = Left };
}

public static class AssChatStyle
{
    private static readonly string[] Names = ["4c", "4a", "msgtitlec", "msgtitlegbc", "msgleft", "msgright", "readmark", "readtime"];

    public static ChatAppearance Defaults(AssStyle? style = null)
    {
        AssColor Read(string field, AssColor fallback) => AssColor.TryParse(style?.Get(field), out var color) ? color : fallback;
        var text = Read("PrimaryColour", new(255, 255, 255, 0));
        var name = Read("SecondaryColour", new(255, 0, 0, 0));
        var fill = Read("OutlineColour", new(0, 0, 0, 0));
        var panel = Read("BackColour", new(0, 0, 0, 0));
        // A new chat has no text outline. A supplied subtitle style is only
        // used to resolve existing inherited paint, so Apply can replace it.
        var width = TryWidth(style?.Get("Outline"), out var outlineWidth) ? outlineWidth : 0;
        var side = new ChatBubbleStyle(text, name, fill, fill, 0, fill, width);
        return new(panel, null, null, side, side, 0, 0);
    }

    // Exact Toshi-ban DefaultChatPalette RGB values (not ASS BGR order).
    public static ChatAppearance DefaultPalette()
    {
        var ink=new AssColor(0,0,0,0);
        var gray=new AssColor(229,231,235,0);
        var green=new AssColor(179,230,167,0);
        return new(new AssColor(50,120,200,0),null,null,
            new(ink,ink,gray,gray,0,gray,0),new(ink,ink,green,green,0,green,0),0,0);
    }

    public static ChatAppearance Read(string source, ChatAppearance defaults)
    {
        var tags = AssSyntax.Tags(source).Where(tag => tag.BlockEnd < source.Length).ToArray();
        var prefixEnd = PrefixEnd(source);
        var left = defaults.Left;
        var right = defaults.Right;
        foreach (var tag in tags.TakeWhile(tag => tag.Start < prefixEnd))
        {
            var value = source[tag.ValueStart..tag.End].Trim();
            left = ReadPaint(left, tag.Name, value);
            right = ReadPaint(right, tag.Name, value);
        }
        var result = defaults with { Left = left, Right = right };
        var explicitMark = false;
        foreach (var tag in tags)
        {
            var value = source[tag.ValueStart..tag.End].Trim();
            switch (tag.Name)
            {
                case "4c" when tag.Start < prefixEnd:
                    if (value.Length == 0) result = result with { Panel = defaults.Panel with { Transparency = result.Panel.Transparency } };
                    else result = result with { Panel = ReadRgb(value, result.Panel) };
                    break;
                case "4a" when tag.Start < prefixEnd:
                    result = result with { Panel = value.Length == 0 ? result.Panel with { Transparency = defaults.Panel.Transparency } : ReadAlpha(value, result.Panel) };
                    break;
                case "alpha" when tag.Start < prefixEnd: result = result with { Panel = ReadAlpha(value, result.Panel) }; break;
                case "2c": result = result with { HeaderText = value.Length == 0 ? defaults.Left.Name with { Transparency = 0 } : ReadHeader(value, result.HeaderText) }; break;
                case "msgtitlec": result = result with { HeaderText = value.Length == 0 ? null : ReadHeader(value, result.HeaderText) }; break;
                case "msgtitlegbc": result = result with { HeaderBackground = value.Length == 0 ? null : ReadHeader(value, result.HeaderBackground) }; break;
                case "msgleft":
                    if (value == "()") result = result with { Left = left };
                    else if (TryBubble(value, out var parsedLeft)) result = result with { Left = parsedLeft };
                    break;
                case "msgright":
                    if (value == "()") result = result with { Right = right };
                    else if (TryBubble(value, out var parsedRight)) result = result with { Right = parsedRight };
                    break;
                case "readmark" when TryUnsigned(value, 2, out var mark): result = result with { ReadMark = mark }; explicitMark = true; break;
                case "readtime" when TryUnsigned(value, int.MaxValue, out var delay):
                    result = result with { ReadDelay = delay, ReadMark = explicitMark ? result.ReadMark : 2 }; break;
            }
        }
        return result;
    }

    private static ChatBubbleStyle ReadPaint(ChatBubbleStyle bubble, string name, string value) => name switch
    {
        "c" or "1c" => bubble with { Text = ReadRgb(value, bubble.Text) }, "1a" => bubble with { Text = ReadAlpha(value, bubble.Text) },
        "2c" => bubble with { Name = ReadRgb(value, bubble.Name) }, "2a" => bubble with { Name = ReadAlpha(value, bubble.Name) },
        "3c" or "bubc" => bubble with { Background = ReadRgb(value, bubble.Background) },
        "3a" or "buba" => bubble with { Background = ReadAlpha(value, bubble.Background) },
        "bubbc" => bubble with { Border = ReadRgb(value, bubble.Border) }, "bubba" => bubble with { Border = ReadAlpha(value, bubble.Border) },
        "bubbs" when TryWidth(value, out var border) => bubble with { BorderWidth = border },
        "bc" => bubble with { Outline = ReadRgb(value, bubble.Outline) }, "ba" => bubble with { Outline = ReadAlpha(value, bubble.Outline) },
        "bs" or "bord" when TryWidth(value, out var outline) => bubble with { OutlineWidth = outline },
        "alpha" => bubble with { Text = ReadAlpha(value, bubble.Text), Name = ReadAlpha(value, bubble.Name),
            Background = ReadAlpha(value, bubble.Background), Outline = ReadAlpha(value, bubble.Outline) },
        _ => bubble
    };

    public static AssTextEdit Apply(AssTextEdit source, ChatAppearance original, ChatAppearance appearance)
    {
        var before = Values(original);
        var after = Values(appearance);
        var changes = Names.Select((name, index) => (name, index)).Where(pair => before[pair.index] != after[pair.index])
            .ToDictionary(pair => pair.name, pair => after[pair.index], StringComparer.Ordinal);
        if (changes.Count == 0) return source;
        if (changes.ContainsKey("readtime") && appearance.ReadMark == 0) changes["readmark"] = "0";
        var text = source.Text;
        var endOfPrefix = PrefixEnd(text);
        var tags = AssSyntax.Tags(text).Where(tag => tag.BlockEnd < text.Length).ToArray();
        var edits = tags.Where(tag => changes.ContainsKey(tag.Name) &&
            (tag.Name is not ("4c" or "4a") || tag.Start < endOfPrefix)).Select(tag =>
            {
                var end = tag.End;
                while (end > tag.ValueStart && char.IsWhiteSpace(text[end - 1])) end--;
                return (tag.Start, End: end, Value: "");
            }).ToList();
        // Keep the band's effective source order, including ordinary \2c and
        // \alpha in consecutive leading override blocks.
        var insertion = endOfPrefix > 0 ? endOfPrefix - 1 : 0;
        if (changes.TryGetValue("msgtitlec", out var title) && tags.LastOrDefault(tag => tag.Name == "2c") is { Name: not null } alias && alias.BlockEnd > insertion)
        {
            changes.Remove("msgtitlec");
            edits.Add((alias.BlockEnd, alias.BlockEnd, @"\msgtitlec" + title));
        }
        if (changes.Count > 0)
        {
            var addition = string.Concat(Names.Where(changes.ContainsKey).Select(name => "\\" + name + changes[name]));
            edits.Add((insertion, insertion, endOfPrefix > 0 ? addition : "{" + addition + "}"));
        }
        var first = source.SelectionStart;
        var last = source.SelectionEnd;
        foreach (var edit in edits.OrderByDescending(edit => edit.Start))
        {
            text = text[..edit.Start] + edit.Value + text[edit.End..];
            first = Map(first, edit.Start, edit.End, edit.Value.Length);
            last = Map(last, edit.Start, edit.End, edit.Value.Length);
        }
        return new(text, first, last);
    }

    private static int Map(int position, int start, int end, int length) => position < start ? position :
        position < end ? start + Math.Min(length, position - start) : position + length - (end - start);

    private static int PrefixEnd(string source)
    {
        var end = 0;
        while (end < source.Length && source[end] == '{')
        {
            var next = source.IndexOf('}', end + 1);
            if (next < 0) break;
            end = next + 1;
        }
        return end;
    }

    public static string SerializePreset(ChatAppearance appearance)
    {
        var values = Values(appearance with { HeaderText = appearance.EffectiveHeaderText,
            HeaderBackground = appearance.EffectiveHeaderBackground });
        return "{" + string.Concat(Names.Zip(values).Select(tag => "\\" + tag.First + tag.Second)) + "}";
    }

    public static bool TryReadPreset(string source, out ChatAppearance appearance)
    {
        appearance = Defaults();
        var tags = AssSyntax.Tags(source).ToArray();
        if (tags.Length != Names.Length || tags.Any(tag => tag.BlockStart != 0 || tag.BlockEnd != source.Length - 1) ||
            !tags.Select(tag => tag.Name).SequenceEqual(Names)) return false;
        appearance = Read(source, appearance);
        return SerializePreset(appearance) == source;
    }

    private static string[] Values(ChatAppearance appearance) => [appearance.Panel.RgbOverride, appearance.Panel.AlphaOverride,
        appearance.HeaderText?.RgbOverride ?? "", appearance.HeaderBackground?.RgbOverride ?? "", Bubble(appearance.Left), Bubble(appearance.Right),
        Math.Clamp(appearance.ReadMark, 0, 2).ToString(CultureInfo.InvariantCulture), Math.Max(0, appearance.ReadDelay).ToString(CultureInfo.InvariantCulture)];

    private static string Bubble(ChatBubbleStyle style) => "(" + string.Join(',', style.Text.RgbOverride, style.Text.AlphaOverride,
        style.Name.RgbOverride, style.Name.AlphaOverride, style.Background.RgbOverride, style.Background.AlphaOverride,
        style.Border.RgbOverride, style.Border.AlphaOverride, FormatWidth(style.BorderWidth),
        style.Outline.RgbOverride, style.Outline.AlphaOverride, FormatWidth(style.OutlineWidth)) + ")";

    public static bool TryBubble(string value, out ChatBubbleStyle result)
    {
        result = null!;
        if (value.Length < 2 || value[0] != '(' || value[^1] != ')') return false;
        var fields = value[1..^1].Split(',', StringSplitOptions.TrimEntries);
        if (fields.Length != 12 || !TryPaint(fields[0], fields[1], out var text) || !TryPaint(fields[2], fields[3], out var name) ||
            !TryPaint(fields[4], fields[5], out var background) || !TryPaint(fields[6], fields[7], out var border) ||
            !TryWidth(fields[8], out var borderWidth) || !TryPaint(fields[9], fields[10], out var outline) ||
            !TryWidth(fields[11], out var outlineWidth)) return false;
        result = new(text, name, background, border, borderWidth, outline, outlineWidth);
        return true;
    }

    private static bool TryPaint(string rgb, string alpha, out AssColor color)
    {
        if (!TryRgb(rgb, out color) || !TryAlpha(alpha, out var opacity)) return false;
        color = color with { Transparency = opacity };
        return true;
    }

    private static AssColor ReadRgb(string value, AssColor original) => TryRgb(value, out var color) ? color with { Transparency = original.Transparency } : original;
    private static AssColor? ReadHeader(string value, AssColor? original) => TryRgb(value, out var color) ? color : original;
    private static AssColor ReadAlpha(string value, AssColor original) => TryAlpha(value, out var alpha) ? original with { Transparency = alpha } : original;
    private static bool TryRgb(string value, out AssColor color)
    {
        value = value.ToLowerInvariant() switch { "$white" or "$siro" or "$shiro" => "ffffff", "$black" or "$kuro" => "000000", _ => value };
        var hex = HexDigits(value);
        color = default;
        return hex.Length is >= 1 and <= 6 && AssColor.TryParse("&H" + hex, out color);
    }
    private static bool TryAlpha(string source, out byte alpha) => source.StartsWith('$') ?
        byte.TryParse(source.AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture, out alpha) :
        byte.TryParse(HexDigits(source), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out alpha);
    private static string HexDigits(string value) => value.TrimStart('&', 'H', 'h').TrimEnd('&');
    private static bool TryUnsigned(string value, int max, out int number) =>
        int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out number) && number <= max;
    private static bool TryWidth(string? value, out double width)
    {
        if (!double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out width) || !double.IsFinite(width)) return false;
        width = Math.Clamp(width, 0, 10000);
        return true;
    }
    private static string FormatWidth(double width) => Math.Clamp(width, 0, 10000).ToString("0.###############", CultureInfo.InvariantCulture);
}
