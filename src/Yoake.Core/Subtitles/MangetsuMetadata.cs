using System.Text;

namespace Yoake.Core.Subtitles;

public enum MangetsuMetadataKind { None, Style, Actor }

// Matches libassmod/mangetsu ass.c's initial metadata block. These are normal
// ASS comments: payloads, unknown tags and future columns remain opaque.
public static class MangetsuMetadata
{
    private static readonly char[] FieldSpaces=[' ','\t','\r','\n','\v','\f'];
    internal static string FieldStart(string value)=>value.TrimStart(FieldSpaces);
    // Mangetsu accepts exactly one optional brace pair for this reserved key.
    public static bool IsAppliedStylesTarget(string actor)=>FieldStart(actor) is "mangetsu-colorcode-applied-styles" or "{mangetsu-colorcode-applied-styles}";
    internal static string DefinitionName(string name)
    {
        var value=FieldStart(name).TrimStart('*');return value.Length==0?"Default":value;
    }
    internal static string ReferenceName(string name)
    {
        var value=FieldStart(name).TrimStart('*');return value.Equals("Default",StringComparison.OrdinalIgnoreCase)?"Default":value;
    }
    public static bool MatchesTarget(AssEvent line,MangetsuMetadataKind kind,string target)
    {
        if(kind==MangetsuMetadataKind.Style)return ReferenceName(line.Style)==DefinitionName(target);
        var value=FieldStart(line.Actor);var expected=FieldStart(target);
        return value==expected||IsAppliedStylesTarget(value)&&IsAppliedStylesTarget(expected);
    }
    public static MangetsuMetadataKind Kind(AssEvent line)
    {
        if (!line.IsComment) return MangetsuMetadataKind.None;
        var effect = line.Effect.AsSpan().Trim(FieldSpaces);
        if (effect.SequenceEqual("{mangetsu-colorcoding}") && FieldStart(line.Actor).Length > 0) return MangetsuMetadataKind.Actor;
        var kind = MangetsuMetadataKind.None;
        while (!effect.IsEmpty)
        {
            if (effect[0] == '{')
            {
                var edge = effect[1..].IndexOfAny('{', '}');
                if (edge < 0 || effect[edge + 1] != '}') return MangetsuMetadataKind.None;
                effect = effect[(edge + 2)..].TrimStart(FieldSpaces);
                continue;
            }
            var end = effect.IndexOfAny(" \t\r\n\v\f{}");
            if (end < 0) end = effect.Length;
            if (end == 0 || kind != MangetsuMetadataKind.None) return MangetsuMetadataKind.None;
            var token = effect[..end];
            if (token.SequenceEqual("mangetsu-style")) kind = MangetsuMetadataKind.Style;
            else if (token.SequenceEqual("mangetsu-colorcoding") && FieldStart(line.Actor).Length > 0) kind = MangetsuMetadataKind.Actor;
            else return MangetsuMetadataKind.None;
            effect = effect[end..].TrimStart(FieldSpaces);
        }
        return kind;
    }

    public static bool IsInherited(AssEvent line)
    {
        var effect = line.Effect.AsSpan();
        var depth = 0;
        for (var index = 0; index < effect.Length; index++)
        {
            if (effect[index] == '{')
            {
                if (depth == 0 && effect[index..].StartsWith("{uketsugu}", StringComparison.Ordinal)) return true;
                depth++;
            }
            else if (effect[index] == '}' && depth > 0) depth--;
        }
        return false;
    }
    public static AssEvent[] Initial(AssDocument document)=>document.Events.TakeWhile(e=>Kind(e)!=MangetsuMetadataKind.None).ToArray();

    public static HashSet<AssEvent> HiddenStyleEvents(AssDocument document) => document.Events
        .Select(line => (Line: line, Kind: Kind(line))).TakeWhile(entry => entry.Kind != MangetsuMetadataKind.None)
        .Where(entry => entry.Kind == MangetsuMetadataKind.Style).Select(entry => entry.Line).ToHashSet();

    internal static AssEvent ForRenderer(AssEvent line, MangetsuMetadataKind kind)
    {
        var identifier = kind switch { MangetsuMetadataKind.Style => "mangetsu-style", MangetsuMetadataKind.Actor => "mangetsu-colorcoding", _ => null };
        if (identifier is null || line.Effect == identifier) return line;
        var render = line.Clone();
        render.Effect = identifier;
        return render;
    }
    internal static string RenameResets(string text,IReadOnlyDictionary<string,string> names)
    {
        var result=new StringBuilder(text);
        foreach(var tag in AssSyntax.Tags(text).Reverse())
        {
            if(tag.Name!="r"||tag.BlockEnd>=text.Length)continue;
            var value=text.AsSpan(tag.ValueStart,tag.End-tag.ValueStart);var trimmed=value.Trim();
            if(!names.TryGetValue(trimmed.ToString(),out var replacement))continue;
            var start=tag.ValueStart+value.Length-value.TrimStart().Length;
            result.Remove(start,trimmed.Length).Insert(start,replacement);
        }
        return result.ToString();
    }
    internal static string RenameWhitelist(string text,IReadOnlyDictionary<string,string> names)
    {
        var result=new StringBuilder();var copied=0;
        for(var start=text.IndexOf('{');start>=0;start=text.IndexOf('{',copied))
        {
            var end=text.IndexOf('}',start+1);if(end<0)break;
            var name=text[(start+1)..end];
            result.Append(text,copied,start-copied+1).Append(names.GetValueOrDefault(name,name)).Append('}');copied=end+1;
        }
        return result.Append(text,copied,text.Length-copied).ToString();
    }
}

public sealed partial class SubtitleEditor
{
    private AssEvent[] PrepareStyleMetadata(AssDocument source,IReadOnlyDictionary<string,string> names)
    {
        var targets=new Dictionary<string,string>(StringComparer.Ordinal);
        var aliases=new Dictionary<string,string>(names,StringComparer.Ordinal);
        foreach(var (original,copy) in names)
        {
            targets[MangetsuMetadata.DefinitionName(original)]=copy;
            // Resets and actor whitelists address the renderer's style name,
            // which omits header stars. Keep raw aliases for opaque references.
            aliases[MangetsuMetadata.DefinitionName(original)]=MangetsuMetadata.DefinitionName(copy);
        }
        string? Resolve(string name)=>targets.GetValueOrDefault(MangetsuMetadata.ReferenceName(name));
        var metadata=MangetsuMetadata.Initial(source);
        var records=new List<AssEvent>();
        foreach(var line in metadata.Concat(source.Events.Where(MangetsuMetadata.IsInherited)).Distinct())
        {
            var kind=MangetsuMetadata.Kind(line);var target=Resolve(line.Style);
            if(kind==MangetsuMetadataKind.Style&&target is null)
            {
                // A selected-style transfer omits definitions intentionally not
                // selected, but unresolved/future metadata must survive intact.
                if(source.Styles.Any(style=>MangetsuMetadata.MatchesTarget(line,kind,style.Name)))continue;
                if(Document.Styles.Any(style=>MangetsuMetadata.MatchesTarget(line,kind,style.Name)))
                    throw new InvalidOperationException("Unresolved imported metadata would modify an existing destination style: "+line.Style);
            }
            var copy=line.Clone();if(target is not null)copy.Style=target;
            copy.Text=MangetsuMetadata.RenameResets(copy.Text,aliases);
            if(kind==MangetsuMetadataKind.Actor&&MangetsuMetadata.IsAppliedStylesTarget(copy.Actor))copy.Text=MangetsuMetadata.RenameWhitelist(copy.Text,aliases);
            records.Add(copy);
        }
        return records.OrderBy(e=>MangetsuMetadata.Kind(e) switch { MangetsuMetadataKind.Style=>0,MangetsuMetadataKind.Actor=>1,_=>2 }).ToArray();
    }
    private void InsertStyleMetadata(AssEvent[] imported)
    {
        if(imported.Length==0)return;
        var existing=SourceEvents().TakeWhile(e=>MangetsuMetadata.Kind(e)!=MangetsuMetadataKind.None).ToArray();
        var anchor=SourceEvents().Skip(existing.Length).FirstOrDefault();
        foreach(var line in imported.Where(e=>MangetsuMetadata.Kind(e)!=MangetsuMetadataKind.None))Document.Insert(line,anchor);
        NormalizeMetadataOrder();
        anchor=SourceEvents().SkipWhile(e=>MangetsuMetadata.Kind(e)!=MangetsuMetadataKind.None||MangetsuMetadata.IsInherited(e)).FirstOrDefault();
        foreach(var line in imported.Where(e=>MangetsuMetadata.Kind(e)==MangetsuMetadataKind.None))Document.Insert(line,anchor);
    }
    private AssEvent[] SourceEvents()=>Document.Source.Select(line=>line.Record).OfType<AssEvent>().ToArray();
    private void NormalizeMetadataOrder()
    {
        var initial=SourceEvents().TakeWhile(e=>MangetsuMetadata.Kind(e)!=MangetsuMetadataKind.None).ToHashSet();
        var positions=Document.Source.Select((line,index)=>(line,index)).Where(p=>p.line.Record is AssEvent e&&initial.Contains(e)).ToArray();
        var sorted=positions.Select(p=>p.line).OrderBy(line=>MangetsuMetadata.Kind((AssEvent)line.Record!)==MangetsuMetadataKind.Style?0:1).ToArray();
        for(var i=0;i<positions.Length;i++)Document.Source[positions[i].index]=sorted[i];
        Document.Restore(Document.Source.ToArray());
    }

    public void SetMangetsuMetadata(MangetsuMetadataKind kind,string target,string text)
    {
        if(kind is not (MangetsuMetadataKind.Style or MangetsuMetadataKind.Actor))throw new ArgumentException("Choose style or actor metadata.");
        if(string.IsNullOrWhiteSpace(target))throw new ArgumentException("Choose a style or enter an actor name.");
        if(kind==MangetsuMetadataKind.Style&&!Document.Styles.Any(s=>s.Name==target))throw new ArgumentException("Choose an existing style.");
        if(kind==MangetsuMetadataKind.Style&&MangetsuMetadata.ReferenceName(target)!=MangetsuMetadata.DefinitionName(target))
            throw new ArgumentException("This style name cannot target its renderer definition. Rename the style before editing its metadata.");
        var existing=MangetsuMetadata.Initial(Document).LastOrDefault(e=>MangetsuMetadata.Kind(e)==kind&&MangetsuMetadata.MatchesTarget(e,kind,target));
        if(existing is not null&&existing.Text==text)return;
        // Clone and validate before opening the structural transaction.
        var copy=existing?.Clone()??Document.NewEvent();copy.Prefix="Comment: ";
        copy.Style=kind==MangetsuMetadataKind.Style?target:Document.Styles.FirstOrDefault()?.Name??"Default";
        copy.Actor=kind==MangetsuMetadataKind.Actor?target:"";copy.Effect=kind==MangetsuMetadataKind.Style?"mangetsu-style":"mangetsu-colorcoding";copy.Text=text;
        if(existing is not null)
        {
            // Existing record identity is retained for active grid selection.
            using var transaction=Undo.BeginTransaction("Edit Mangetsu metadata");
            SetField(existing,"Text",copy.Text,"Edit Mangetsu metadata");transaction.Commit();return;
        }
        Structure("Add Mangetsu metadata",()=> { Document.Insert(copy,Document.Events.FirstOrDefault());NormalizeMetadataOrder(); });
    }
    public void RemoveMangetsuMetadata(MangetsuMetadataKind kind,string target)
    {
        var entries=MangetsuMetadata.Initial(Document).Where(e=>MangetsuMetadata.Kind(e)==kind&&MangetsuMetadata.MatchesTarget(e,kind,target)).ToArray();
        if(entries.Length==0)return;
        Structure("Remove Mangetsu metadata",()=> { foreach(var line in entries)Document.Remove(line); });
    }
}
