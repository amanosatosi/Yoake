using Yoake.Core.Media;
using Yoake.Core.Subtitles;

namespace Yoake.UI.ViewModels;

public sealed partial class MainWindowViewModel
{
    private AssEvent[] CaptureBatchTargets(AssEvent active)
    {
        if(MangetsuMetadata.Kind(active)!=MangetsuMetadataKind.None||MangetsuMetadata.IsInherited(active))return [active];
        return Selection().Append(active).Where(line=>MangetsuMetadata.Kind(line)==MangetsuMetadataKind.None&&
            !MangetsuMetadata.IsInherited(line)).Distinct().ToArray();
    }
    public void TouchDraftField(string fieldName, string? propertyName = null)
    {
        if (Draft is not { } draft || SelectedEvent is null) return;
        var targets = draft.BatchTargets ?? CaptureBatchTargets(draft.Line);
        if (targets.Length <= 1) return;
        draft.BatchTargets = targets;
        draft.Touch(fieldName, propertyName ?? fieldName);
    }
    private Dictionary<AssEvent,IReadOnlyDictionary<string,string>> BuildBatchValues(EventEditDraft draft)
    {
        var active=draft.Line;
        var targets=draft.BatchTargets??[active];
        var changed=draft.Values.Where(pair=>active.Get(pair.Key)!=pair.Value||draft.IsTouched(pair.Key)).ToArray();
        var result=new Dictionary<AssEvent,IReadOnlyDictionary<string,string>>();
        foreach(var line in targets)
        {
            if(!Events.Contains(line))continue;
            if(ReferenceEquals(line,active)){result[line]=draft.Values;continue;}
            var values=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
            foreach(var pair in changed)
                if(line.FieldNames.Contains(pair.Key,StringComparer.OrdinalIgnoreCase))values[pair.Key]=pair.Value;
            // Duration is relative to the destination's start, not the active
            // row's end. Explicit start/end clamp the opposite endpoint.
            if(values.ContainsKey("Start")||values.ContainsKey("End"))
            {
                var a=values.GetValueOrDefault("Start",line.Start);
                var b=values.GetValueOrDefault("End",line.End);
                if(AssTime.TryParse(a,out var start)&&AssTime.TryParse(b,out var end))
                {
                    if(draft.DurationFrames is {} frames&&CanShiftByFrames)
                    {
                        var timing=ActiveFrameTiming();
                        var last=checked(timing.FrameAtMilliseconds(start,FrameTimeKind.Start)+frames-1);
                        values["End"]=AssTime.Format(timing.SubtitleBoundary(last,FrameTimeKind.End));
                    }
                    else if(draft.DurationMilliseconds is {} duration)values["End"]=AssTime.Format(checked(start+duration));
                    else if(end<start)
                    {
                        if(values.ContainsKey("Start")&&!values.ContainsKey("End"))values["End"]=a;
                        else if(values.ContainsKey("End")&&!values.ContainsKey("Start"))values["Start"]=b;
                    }
                }
            }
            if(values.Count>0)result[line]=values;
        }
        return result;
    }
    private Dictionary<AssEvent,IReadOnlyDictionary<string,string>>? BatchPreviewValues()
    {
        if(Draft is not {IsChanged:true} draft||draft.BatchTargets?.Length is not >1)return null;
        var values=BuildBatchValues(draft);values.Remove(draft.Line);return values;
    }
    private void UpdateBatchPreview(EventEditDraft draft)
    {
        if(draft.BatchTargets?.Length is not >1)return;
        var values=BuildBatchValues(draft);
        foreach(var line in draft.BatchTargets)
            if(!ReferenceEquals(line,draft.Line))line.ShowDraft(values.GetValueOrDefault(line));
    }
    private static void ClearBatchPreview(EventEditDraft draft)
    {
        if(draft.BatchTargets is {} targets)
            foreach(var line in targets)if(!ReferenceEquals(line,draft.Line))line.ShowDraft(null);
    }
    private void CommitEditBoxDraft(SubtitleEditor editor,EventEditDraft draft)
    {
        if(draft.BatchTargets?.Length is not >1){editor.EditEvent(draft.Line,draft.Values);return;}
        var values=BuildBatchValues(draft);
        // Validate every row before mutating any. One undo restores the batch.
        foreach(var pair in values)SubtitleEditor.ValidateEventDraftValues(pair.Key,pair.Value);
        var mutated=values.Where(pair=>pair.Value.Any(kv=>pair.Key.Get(kv.Key)!=kv.Value)).ToArray();
        if(mutated.Length==0)return;
        using var update=editor.BeginUpdate();
        using var transaction=editor.Undo.BeginTransaction("Edit selected subtitles");
        foreach(var pair in mutated)editor.EditEvent(pair.Key,pair.Value);
        transaction.Commit();
    }
}
