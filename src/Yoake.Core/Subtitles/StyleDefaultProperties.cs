using System.Globalization;

namespace Yoake.Core.Subtitles;

// Explicit source assignments. No guessed effective values for relative tags,
// inherited paint or aliases. Editing one property must not rewrite others.
public sealed record StyleDefaultProperty(string Tag,string Label,string Hint="",string[]? Choices=null);

public static class StyleDefaultProperties
{
    public static readonly string[] Pages=["Furigana","Vertical","Multi-border","Text alignment","Extended boxes","Gradient defaults"];
    public static readonly string[] WrapChoices=["Inherit script","Smart","End-of-line","No automatic wrap","Alternative smart"];
    public static StyleDefaultProperty[] Fields(string page,int layer=1) => page switch
    {
        "Furigana" => [new("furi","Furigana","",["Disabled","Enabled"]),new("furis","Reading scale (%)","Both axes"),new("furisx","Reading scale X (%)"),new("furisy","Reading scale Y (%)"),new("furifsp","Reading spacing"),new("furistyle","Reading style","",["Normal","Compatible normal","Manga X-fit"]),new("furim","Reading margins","(along, outward)"),new("furiap","Automatic reading gap","",["Disabled","Enabled"]),new("furiplaceauto","Outward placement","",["Disabled","Enabled"]),new("furichangepos","Reading clearance","",["Compact","Reserve block space","Strict interline"])],
        "Vertical" => [new("vert","Vertical layout","",["Disabled","Enabled"]),new("vtype","Unit policy","",["Automatic","CJK cells","Latin optical","Myanmar optical"]),new("vdir","Column direction","",["Automatic","Advance left","Advance right"]),new("vsp","Unit spacing"),new("vcolsp","Column spacing")],
        "Multi-border" => [new($"{layer}bs","Size (both axes)"),new($"{layer}bsx","Size X"),new($"{layer}bsy","Size Y"),new($"{layer}bc","Color","&HBBGGRR&"),new($"{layer}ba","Alpha","&HAA&"),new($"{layer}bblur","Blur (0–100)"),new($"{layer}bbe","Edge blur (0–127)"),new($"{layer}bsc","Waiting karaoke color","&HBBGGRR&")],
        "Text alignment" => [new("ta","Logical line alignment","ASS alignment 1–9")],
        "Extended boxes" => [new("box","Rectangular box","",["Disabled","Enabled"]),new("boxp","Padding","(left,right,top,bottom)"),new("boxpx","Horizontal padding","Number or (left,right)"),new("boxpy","Vertical padding","Number or (top,bottom)"),new("boxr","Corner radius"),new("bbs","Box border size")],
        "Gradient defaults" => [new("1grd","Primary color","(angle,colors...)"),new("2grd","Secondary color","(angle,colors...)"),new("3grd","Outline color","(angle,colors...)"),new("4grd","Shadow color","(angle,colors...)"),new("1gra","Primary alpha","(angle,alpha...)"),new("2gra","Secondary alpha","(angle,alpha...)"),new("3gra","Outline alpha","(angle,alpha...)"),new("4gra","Shadow alpha","(angle,alpha...)"),new($"{layer}bgrd","Border layer color","(angle,colors...)"),new($"{layer}bgra","Border layer alpha","(angle,alpha...)"),new("pgrd","Box color","(angle,colors...)")],
        _=>throw new ArgumentException("Unknown style defaults page.",nameof(page))
    };
    private static readonly HashSet<string> Known=Pages.SelectMany(page=>Enumerable.Range(1,10).SelectMany(layer=>Fields(page,layer))).Select(p=>p.Tag).Concat(Enumerable.Range(1,4).SelectMany(i=>new[]{i+"vc",i+"va"})).Concat(new[]{"vc","va","grd"}).Append("q").Append("furipos").ToHashSet(StringComparer.Ordinal);
    private static bool Gradient(string tag)=>tag.EndsWith("grd",StringComparison.Ordinal)||tag.EndsWith("gra",StringComparison.Ordinal)||tag.EndsWith("vc",StringComparison.Ordinal)||tag.EndsWith("va",StringComparison.Ordinal);
    public static AssEvent[] Records(AssDocument doc,string style)=>MangetsuMetadata.Initial(doc)
        .Where(e=>MangetsuMetadata.Kind(e)==MangetsuMetadataKind.Style&&MangetsuMetadata.MatchesTarget(e,MangetsuMetadataKind.Style,style)).ToArray();
    public static string? Read(AssDocument doc,string style,string tag)
    {
        var values=Records(doc,style).SelectMany(line=>AssSyntax.Tags(line.Text)
            .Where(t=>t.Name==tag&&t.BlockEnd<line.Text.Length)
            .Select(t=>line.Text[t.ValueStart..t.End].Trim()));
        return Gradient(tag)?values.FirstOrDefault():values.LastOrDefault();
    }
    public static void Validate(string tag,string value)
    {
        if(!Known.Contains(tag)||string.IsNullOrWhiteSpace(value)||value.IndexOfAny(['\\','{','}','\r','\n'])>=0)
            throw new ArgumentException("Invalid value for \\"+tag);
        var depth=0;foreach(var c in value){if(c=='(')depth++;else if(c==')'&&--depth<0)throw new ArgumentException("Unbalanced parameters for \\"+tag);}
        if(depth!=0)throw new ArgumentException("Unbalanced parameters for \\"+tag);
        if(Gradient(tag)&&!(value.StartsWith('(')&&value.EndsWith(')')))throw new ArgumentException("Gradient parameters must be enclosed in parentheses.");
        if(tag=="furim"&&!(value.StartsWith('(')&&value.EndsWith(')')))throw new ArgumentException("Reading margins must use (along,outward) or ().");
        if(tag=="q"&&(!int.TryParse(value,out var wrap)||wrap is <0 or >3))throw new ArgumentException("Invalid wrap mode.");
        if(tag=="ta"&&(!int.TryParse(value,out var align)||align is <1 or >9))throw new ArgumentException("Alignment must be 1–9.");
    }
    internal static bool IsGradient(string tag)=>Gradient(tag);
    internal static bool IsKnown(string tag)=>Known.Contains(tag);
    internal static string Rewrite(string source,IReadOnlyDictionary<string,string?> changes)
    {
        foreach(var tag in AssSyntax.Tags(source).Where(t=>t.BlockEnd<source.Length&&changes.ContainsKey(t.Name)).Reverse())
            source=source.Remove(tag.Start,tag.End-tag.Start);
        return source;
    }
}

public sealed partial class SubtitleEditor
{
    public void EditStyleDefaults(AssStyle style,IReadOnlyDictionary<string,string?> changes)
    {
        Require(style);if(changes.Count==0)return;
        foreach(var (tag,value) in changes)
        {
            if(!StyleDefaultProperties.IsKnown(tag))throw new ArgumentException("Unknown style default: "+tag);
            if(value is not null)StyleDefaultProperties.Validate(tag,value);
        }
        var records=StyleDefaultProperties.Records(Document,style.Name);
        string Tags(bool gradient)=>string.Concat(changes.Where(p=>p.Value is not null&&StyleDefaultProperties.IsGradient(p.Key)==gradient).Select(p=>"\\"+p.Key+p.Value));
        var first=Tags(true);var last=Tags(false);
        using var transaction=Undo.BeginTransaction("Edit style defaults");
        if(records.Length==0)
        {
            var tags=first+last;
            if(tags.Length>0)SetMangetsuMetadata(MangetsuMetadataKind.Style,style.Name,"{"+tags+"}");
        }
        else
        {
            for(var i=0;i<records.Length;i++)
            {
                var text=StyleDefaultProperties.Rewrite(records[i].Text,changes);
                if(i==0&&first.Length>0)text="{"+first+"}"+text;
                if(i==records.Length-1&&last.Length>0)
                {
                    // A separate record avoids swallowing new assignments in
                    // an incomplete hand-written override block.
                    if(text.Count(c=>c=='{')==text.Count(c=>c=='}'))text+="{"+last+"}";
                    else
                    {
                        var extra=records[i].Clone();extra.Text="{"+last+"}";
                        var anchor=Document.Events.SkipWhile(e=>!ReferenceEquals(e,records[i])).Skip(1).FirstOrDefault();
                        Structure("Add style defaults",()=>Document.Insert(extra,anchor));
                    }
                }
                SetField(records[i],"Text",text,"Edit style defaults");
            }
        }
        transaction.Commit();
    }
    public void CopyPreviewStyleDefaults(AssDocument source,string sourceName,string previewName)
    {
        var records=StyleDefaultProperties.Records(source,sourceName).Select(row=>{var copy=row.Clone();copy.Style=previewName;return copy;}).ToArray();
        if(records.Length>0)Structure("Preview style defaults",()=>InsertStyleMetadata(records));
    }
}
