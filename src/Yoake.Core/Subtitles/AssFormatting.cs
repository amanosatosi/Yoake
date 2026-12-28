using System.Globalization;

namespace Yoake.Core.Subtitles;

public sealed record AssTextEdit(string Text, int SelectionStart, int SelectionEnd);
public static class AssFormatting
{
    private static readonly Dictionary<string, string> StyleFields = new(StringComparer.Ordinal)
    { ["b"]="Bold",["i"]="Italic",["u"]="Underline",["s"]="StrikeOut",["fn"]="Fontname",["fs"]="Fontsize",
      ["1c"]="PrimaryColour",["2c"]="SecondaryColour",["3c"]="OutlineColour",["4c"]="BackColour" };

    public static Dictionary<string,string> State(string text, int position, AssStyle style, Func<string,AssStyle?>? resolve = null)
    {
        var defaults = Defaults(style);
        var state = new Dictionary<string,string>(defaults,StringComparer.Ordinal);
        foreach (var tag in AssSyntax.Tags(text))
        {
            if (tag.End > position) break;
            var value = text[tag.ValueStart..tag.End].Trim(); var name = tag.Name == "c" ? "1c" : tag.Name;
            if (name == "r") { defaults = Defaults(resolve?.Invoke(value) ?? style); state = new(defaults,StringComparer.Ordinal); continue; }
            if (name == "fs")
            {
                // Mangetsu's nonnegative numeric domain treats signed / ~signed
                // operands as deltas. Restore resolved size, not a second delta.
                var operand=value.StartsWith('~')?value[1..]:value;
                if(double.TryParse(operand,NumberStyles.Float,CultureInfo.InvariantCulture,out var size)&&double.IsFinite(size))
                {
                    if((value.StartsWith('+')||value.StartsWith('-')||value.StartsWith('~'))&&double.TryParse(state.GetValueOrDefault("fs"),NumberStyles.Float,CultureInfo.InvariantCulture,out var current))size+=current;
                    state[name]=size>0&&double.IsFinite(size)?size.ToString("R",CultureInfo.InvariantCulture):defaults.GetValueOrDefault(name,"");
                }
                else state[name]=defaults.GetValueOrDefault(name,"");
            }
            else if (name == "alpha") { foreach (var a in new[]{"1a","2a","3a","4a"}) state[a] = value.Length>0?value:defaults.GetValueOrDefault(a,""); }
            else if (state.ContainsKey(name)) state[name] = value.Length>0?value:defaults.GetValueOrDefault(name,"");
        }
        return state;
    }
    private static Dictionary<string,string> Defaults(AssStyle style)
    {
        var state = new Dictionary<string,string>(StringComparer.Ordinal);
        foreach (var field in StyleFields)
        {
            var value = style.Get(field.Value);
            if (field.Key is "b" or "i" or "u" or "s") value = value == "0" || value.Length == 0 ? "0" : "1";
            if (field.Key.EndsWith('c') && AssColor.TryParse(value, out var color))
            { state[field.Key] = color.RgbOverride; state[field.Key[..1] + "a"] = color.AlphaOverride; }
            else state[field.Key] = value;
        }
        return state;
    }
    public static AssTextEdit Toggle(string text, int start, int end, string tag, AssStyle style, Func<string,AssStyle?>? resolve = null)
    {
        var boundary = Boundary(text, Math.Min(start,end), start==end);
        var state = State(text,boundary,style,resolve);
        var enabled = !int.TryParse(state.GetValueOrDefault(tag), out var value) || value != 0;
        return Apply(text,start,end,new Dictionary<string,string>{{tag,enabled?"0":"1"}},style,resolve);
    }
    // Transfer the active visible range across selected lines, independently of
    // their override-block lengths. Offsets are UTF-16, then expanded to actual
    // grapheme boundaries by SourceSelection; opaque/drawing blocks stay intact.
    public static (int Start,int End) VisibleSelection(string source,int start,int end)
    {
        var projection=new SubtitleSearchProjection(source,true);
        int Offset(int index)
        {
            var offset=0;
            while(offset<projection.Text.Length&&projection.SourceIndex(offset)<index)offset++;
            return offset;
        }
        return (Offset(Boundary(source,Math.Min(start,end),start==end)),Offset(Boundary(source,Math.Max(start,end),true)));
    }
    public static (int Start,int End) SourceSelection(string source,int start,int end)
    {
        var projection=new SubtitleSearchProjection(source,true);
        var from=Math.Clamp(start,0,projection.Text.Length);var to=Math.Clamp(end,from,projection.Text.Length);
        var left=projection.SourceIndex(from);
        var right=left+projection.SourceLength(from,to-from);
        return (Boundary(source,left,start==end),Boundary(source,right,true));
    }
    public static AssTextEdit Apply(string text, int start, int end, IReadOnlyDictionary<string,string> values, AssStyle style, Func<string,AssStyle?>? resolve = null)
    {
        var hasSelection = start != end;
        var left = Boundary(text, Math.Min(start,end), start==end);
        var right = hasSelection ? Boundary(text,Math.Max(start,end),true) : left;
        if (!hasSelection && values.Count > 0)
        {
            // Edit only the override block touching this caret, never a tag
            // across visible text, a hard break or an unrelated scope.
            var block = AssTextOperations.Blocks(text).LastOrDefault(b => b.Closed && b.End == left);
            if (block.End > 0 && text.AsSpan(block.Start).StartsWith(@"{\") &&
                !text.AsSpan(block.Start,block.End-block.Start).Contains(@"\N",StringComparison.Ordinal))
            {
                var tags=AssSyntax.Tags(text).Where(t=>t.Start>block.Start&&t.End<block.End).ToArray();
                var reset=tags.LastOrDefault(t=>t.Name=="r").End;
                var patches=new List<(int Start,int End,string Value)>();
                var append="";
                foreach(var pair in values)
                {
                    var matches=tags.Where(t=>t.Start>=reset&&(t.Name==pair.Key||pair.Key=="1c"&&t.Name=="c")).ToArray();
                    if(matches.Length==0){append+="\\"+pair.Key+pair.Value;continue;}
                    var last=matches[^1];var endValue=last.End;
                    while(endValue>last.ValueStart&&char.IsWhiteSpace(text[endValue-1]))endValue--;
                    patches.Add((last.ValueStart,endValue,pair.Value));
                    foreach(var duplicate in matches.SkipLast(1))patches.Add((duplicate.Start,duplicate.End,""));
                }
                if(append.Length>0)patches.Add((block.End-1,block.End-1,append));
                var caret=left;
                foreach(var patch in patches.OrderByDescending(p=>p.Start)){text=text[..patch.Start]+patch.Value+text[patch.End..];caret+=patch.Value.Length-(patch.End-patch.Start);}
                return new(text,caret,caret);
            }
        }
        var restore = State(text,right,style,resolve);
        var prefix = Block(values);
        var restored = values.Keys.ToDictionary(k=>k,k=>restore.GetValueOrDefault(k,""));
        // Decoration properties are not ordinary ASS style fields. Restore the
        // exact preceding inline values, or a bare tag for the active style.
        if (hasSelection)
            foreach (var decoration in new[] { "u", "s" })
            {
                var old = AssDecorationEditing.ReadInline(text, right, decoration);
                foreach (var key in values.Keys.Where(k => AssDecorationEditing.IsProperty(decoration, k)))
                    restored[key] = old.GetValueOrDefault(key, "");
                // A solid fill clears an attached gradient. Restore its previous
                // gradient *after* restoring the color, if there was one.
                if (values.ContainsKey(decoration+"c") && old.TryGetValue(decoration+"grd", out var gradient))
                    restored[decoration+"grd"] = gradient;
            }
        var suffix = hasSelection ? Block(restored) : "";
        var selected = text[left..right];
        // Existing static overrides in the selection must not cancel the chosen
        // formatting. Splice only these parameters; unknown tags stay byte exact.
        foreach (var tag in AssSyntax.Tags(selected).Reverse())
        {
            var name = tag.Name == "c" ? "1c" : tag.Name;
            if (values.TryGetValue(name,out var value)) selected = selected[..tag.ValueStart] + value + selected[tag.End..];
            else if ((name is "ugrd" or "sgrd") && values.TryGetValue(name[..1]+"c", out var solid))
                selected = selected[..tag.End] + "\\" + name[..1] + "c" + solid + selected[tag.End..];
            else if (tag.Name is "r" or "alpha")
            {
                // A global alpha must keep affecting the other three channels.
                // Reassert only the requested channel after it, leaving it intact.
                var reapplied=tag.Name=="r"?values:values.Where(p=>p.Key is "1a" or "2a" or "3a" or "4a");
                selected = selected[..tag.End] + string.Concat(reapplied.Select(p=>"\\"+p.Key+p.Value)) + selected[tag.End..];
            }
        }
        var result = text[..left] + prefix + selected + suffix + text[right..];
        return new(result,left+prefix.Length,left+prefix.Length+selected.Length);
    }

    public static AssTextEdit ApplyColor(string text, int start, int end, int channel, AssColor color,
        AssStyle style, Func<string, AssStyle?>? resolve = null)
    {
        var rgb = channel + "c";
        var alpha = channel + "a";
        var state=State(text,Boundary(text,Math.Min(start,end),true),style,resolve);
        var values=new Dictionary<string,string>();
        if(!AssColor.TryParse(state.GetValueOrDefault(rgb),out var previousRgb) || previousRgb.Red!=color.Red || previousRgb.Green!=color.Green || previousRgb.Blue!=color.Blue) values[rgb]=color.RgbOverride;
        if(!AssColor.TryParse(state.GetValueOrDefault(alpha),out var previousAlpha) || previousAlpha.Red!=color.Transparency) values[alpha]=color.AlphaOverride;
        if(values.Count==0)return new(text,start,end);
        var first = Math.Min(start, end);
        var last = Math.Max(start, end);
        var block = AssTextOperations.Blocks(text).FirstOrDefault(block => block.Closed &&
            block.Start < first && (first == last ? last <= block.End : last < block.End));
        if (block.End == 0) return Apply(text, start, end, values, style, resolve);

        // A hard break inside an override block separates two placement scopes.
        var left = block.Start + 1;
        var right = block.End - 1;
        var tags = AssSyntax.TagsInRange(text, left, right, block.Start, right).ToArray();
        if (tags.Length == 0) return Apply(text, start, end, values, style, resolve);
        foreach (var divider in tags.Where(tag => text.AsSpan(tag.Start).StartsWith("\\N", StringComparison.Ordinal)))
        {
            if (divider.Start >= last) { right = divider.Start; break; }
            left = divider.Start + 2;
        }
        var patches = new List<(int Start, int End, string Value)>();
        var insert = "";
        foreach (var (name, value) in values)
        {
            var candidate = tags.LastOrDefault(tag => tag.Start >= left && tag.End <= right && (tag.Name == "r" ||
                tag.Name == name || (name == "1c" && tag.Name == "c") || (name == alpha && tag.Name == "alpha")));
            if (candidate.Name is null || candidate.Name == "r" || candidate.Name == "alpha")
            {
                insert += "\\" + name + value;
                continue;
            }
            var valueStart = candidate.ValueStart;
            var valueEnd = candidate.End;
            while (valueStart < valueEnd && char.IsWhiteSpace(text[valueStart])) valueStart++;
            while (valueEnd > valueStart && char.IsWhiteSpace(text[valueEnd - 1])) valueEnd--;
            patches.Add((valueStart, valueEnd, value));
        }
        if (insert.Length > 0) patches.Insert(0, (right, right, insert));
        var caret = Math.Clamp(last, block.Start + 1, block.End);
        foreach (var patch in patches.OrderByDescending(patch => patch.Start))
        {
            text = text[..patch.Start] + patch.Value + text[patch.End..];
            if (caret >= patch.End) caret += patch.Value.Length - (patch.End - patch.Start);
            else if (caret > patch.Start) caret = patch.Start + patch.Value.Length;
        }
        return new(text, caret, caret);
    }
    public static AssTextEdit Reset(string text, int start, int end, AssStyle style, Func<string,AssStyle?>? resolve = null)
    {
        var left=Boundary(text,Math.Min(start,end),start==end); var right=start==end?left:Boundary(text,Math.Max(start,end),true);
        var suffix=start==end?"":Block(State(text,right,style,resolve));
        return new(text[..left]+"{\\r}"+text[left..right]+suffix+text[right..],left+4,left+4+right-left);
    }
    private static string Block(IEnumerable<KeyValuePair<string,string>> values) => "{"+string.Concat(values.Select(p=>"\\"+p.Key+p.Value))+"}";
    public static int Boundary(string text, int position, bool forward)
    {
        position=Math.Clamp(position,0,text.Length);
        var boundaries=StringInfo.ParseCombiningCharacters(text);
        if(position<text.Length && !boundaries.Contains(position)) position=forward?boundaries.FirstOrDefault(i=>i>position,text.Length):boundaries.LastOrDefault(i=>i<position);
        foreach (var block in AssTextOperations.Blocks(text))
            if (position > block.Start && (block.Closed ? position < block.End : position <= block.End))
                return forward && block.Closed ? block.End : block.Start;
        if(position>0&&position<text.Length&&text[position-1]=='\\'&&text[position] is 'N' or 'n' or 'h') position+=forward?1:-1;
        return position;
    }
}
