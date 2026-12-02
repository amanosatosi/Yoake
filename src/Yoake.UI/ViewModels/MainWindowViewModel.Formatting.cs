using Yoake.Core.Commands;
using Yoake.Core.Subtitles;
using Yoake.UI.Services;

namespace Yoake.UI.ViewModels;

public sealed partial class MainWindowViewModel
{
    private sealed record TextPosition(int Caret, int Start, int End);
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<AssEvent, TextPosition> _textPositions = new();
    private AssEvent? _textPositionLine;
    private void RestoreTextPosition()
    {
        if (_textPositionLine is {} previous)
        {
            _textPositions.Remove(previous);
            _textPositions.Add(previous, new(TextCursor, TextSelectionStart, TextSelectionEnd));
        }
        _textPositionLine = SelectedEvent;
        var position = SelectedEvent is {} line && _textPositions.TryGetValue(line, out var saved) ? saved : new TextPosition(0, 0, 0);
        var length = Draft?.Text.Length ?? 0;
        TextCursor = Math.Clamp(position.Caret, 0, length);
        TextSelectionStart = Math.Clamp(position.Start, 0, length);
        TextSelectionEnd = Math.Clamp(position.End, 0, length);
        SearchSelectionApplied?.Invoke(this, EventArgs.Empty);
    }
    private int _textSelectionStart, _textSelectionEnd;
    public int TextSelectionStart {get=>_textSelectionStart;set{if(_textSelectionStart==value)return;var selected=_textSelectionStart!=_textSelectionEnd;_textSelectionStart=value;RefreshFormatting();RefreshInlineSelection(selected);}}
    public int TextSelectionEnd {get=>_textSelectionEnd;set{if(_textSelectionEnd==value)return;var selected=_textSelectionStart!=_textSelectionEnd;_textSelectionEnd=value;RefreshFormatting();RefreshInlineSelection(selected);}}
    public AssFormattingState Formatting {get;private set;} = AssFormattingState.Empty;
    private void RefreshFormatting()
    {
        Formatting=Draft is null||ActiveEditor is null?AssFormattingState.Empty:AssFormattingState.Read(Draft.Text,TextSelectionStart,TextSelectionEnd,FormattingStyle,ResolveFormatStyle);
        OnPropertyChanged(nameof(Formatting));
    }
    private Dictionary<string,string> CaretFormatState()=>AssFormatting.State(Draft!.Text,
        AssFormatting.Boundary(Draft.Text,Math.Min(TextSelectionStart,TextSelectionEnd),TextSelectionStart==TextSelectionEnd),FormattingStyle,ResolveFormatStyle);
    public event EventHandler? TextFormattingApplied;
    public double[] StyleSplitWeights=>_settings.StylePaneWeights??[1,1,3.4];
    public string RecentColorsPath=>Path.Combine(Path.GetDirectoryName(_settingsStore.Path)!,"recent-colors.txt");
    public string StyleLibraryPath=>Path.Combine(Path.GetDirectoryName(_settingsStore.Path)!,"style-library.json");
    private AssStyle FormattingStyle=>ActiveEditor!.Document.Styles.FirstOrDefault(s=>s.Name==(Draft?.Style??SelectedEvent?.Style))??ActiveEditor.Document.Styles.FirstOrDefault()??AssDocument.CreateEmpty().Styles[0];
    private void FormatText(string name,Func<string,int,int,AssStyle,AssTextEdit> operation,bool selectedLines=false)
    {
        if(Draft is null||SelectedEvent is null||ActiveEditor is null)return;
        // Older recovery bundles and direct draft callers may still contain
        // physical newlines. Commit normalizes those; retain the same range.
        var raw=Draft.Text;
        int CommittedOffset(int index)=>AssEditorProjection.EncodeNewlines(raw[..Math.Clamp(index,0,raw.Length)]).Length;
        var start=CommittedOffset(TextSelectionStart);var end=CommittedOffset(TextSelectionEnd);
        var beforePosition=new TextPosition(CommittedOffset(TextCursor),start,end);
        if(!CommitDraft())return;
        var edit=operation(SelectedEvent.Text,start,end,FormattingStyle);
        var editor=ActiveEditor;var line=SelectedEvent;
        var visible=AssFormatting.VisibleSelection(line.Text,start,end);
        var edits=new List<(AssEvent Line,AssTextEdit Edit)> { (line,edit) };
        if(selectedLines)
            foreach(var target in Selection().Where(target=>!ReferenceEquals(target,line)&&MangetsuMetadata.Kind(target)==MangetsuMetadataKind.None&&!MangetsuMetadata.IsInherited(target)))
            {
                var range=AssFormatting.SourceSelection(target.Text,visible.Start,visible.End);
                var style=editor.Document.Styles.FirstOrDefault(style=>style.Name==target.Style)??editor.Document.Styles.FirstOrDefault()??FormattingStyle;
                edits.Add((target,operation(target.Text,range.Start,range.End,style)));
            }
        var afterPosition=new TextPosition(edit.SelectionEnd,edit.SelectionStart,edit.SelectionEnd);
        void Position(TextPosition position)
        {
            _textPositions.Remove(line);_textPositions.Add(line,position);
            if(!ReferenceEquals(ActiveEditor,editor)||!ReferenceEquals(SelectedEvent,line))return;
            TextCursor=position.Caret;TextSelectionStart=position.Start;TextSelectionEnd=position.End;
        }
        if(edits.Any(item=>item.Edit.Text!=item.Line.Text))
        {
            using var transaction=editor.Undo.BeginTransaction(name);
            foreach(var item in edits)editor.SetField(item.Line,"Text",item.Edit.Text,name);
            editor.Undo.Execute(new Yoake.Core.Undo.DelegateUndoOperation(name,()=>Position(beforePosition),()=>Position(afterPosition)));
            transaction.Commit();
        }
        else Position(afterPosition);
        ReloadDraft();
        TextSelectionStart=edit.SelectionStart;TextSelectionEnd=edit.SelectionEnd;TextCursor=edit.SelectionEnd;
        TextFormattingApplied?.Invoke(this,EventArgs.Empty);
    }
    private AssStyle? ResolveFormatStyle(string name)=>ActiveEditor?.Document.Styles.FirstOrDefault(s=>s.Name==name);
    private void InsertNewline(string escape)
    {
        if(Draft is null)return;
        var start=Math.Clamp(Math.Min(TextSelectionStart,TextSelectionEnd),0,Draft.Text.Length);
        var end=Math.Clamp(Math.Max(TextSelectionStart,TextSelectionEnd),start,Draft.Text.Length);
        Draft.Text=Draft.Text[..start]+escape+Draft.Text[end..];
        TextSelectionStart=TextSelectionEnd=TextCursor=start+2;
        TextFormattingApplied?.Invoke(this,EventArgs.Empty);
    }
    private void ToggleFormat(string tag)=>FormatText("Format "+tag,(text,start,end,style)=>AssFormatting.Toggle(text,start,end,tag,style,ResolveFormatStyle),true);
    private void RegisterFormattingDialogCommands()
    {
        foreach (var (id, channel) in new[] { (CommandIds.FormatFont, 0), (CommandIds.FormatPrimary, 1),
            (CommandIds.FormatSecondary, 2), (CommandIds.FormatOutline, 3), (CommandIds.FormatShadow, 4) })
        {
            var colorChannel = channel;
            var label = channel == 0 ? "Font family and size…" : "Choose subtitle color…";
            _registry.Register(new(new(id,label,label,"Edit"),
                (_,token) => colorChannel == 0 ? FormatFontAsync(token) : FormatColorAsync(colorChannel,token),
                context => !_disposed && _activeId is {} owner && (context.DocumentId is null || context.DocumentId == owner)
                    && HasSelectedEvent && !HasGesture && Dialogs is not null));
            Actions[id] = new Yoake.UI.Commands.RegistryCommand(_registry,id,CurrentContext,hotkeys:()=>HotkeyProfile);
        }
        const string raw = "edit/color/insert_value";
        _registry.Register(new(new(raw, "Insert Color Value…", "Insert an ASS color value at the caret", "Edit"),
            async (_, token) =>
            {
                if (Dialogs is null || CaptureFormattingTarget() is not { } current) return;
                var initial = Formatting.Primary ?? new AssColor(255, 255, 255, 0);
                var chosen = await Dialogs.ChooseColorAsync(initial, token);
                token.ThrowIfCancellationRequested();
                if (chosen is { } color && current())
                    FormatText("Insert color value", (text, start, end, _) => AssTransformColors.InsertValue(text, start, end, color));
            }, context => !_disposed && _activeId is not null && (context.DocumentId is null || context.DocumentId == _activeId) &&
                HasSelectedEvent && !HasGesture && Dialogs is not null));
        Actions[raw] = new Yoake.UI.Commands.RegistryCommand(_registry, raw, CurrentContext, hotkeys: () => HotkeyProfile);
        foreach(var (command,rawDefault) in new[]{("edit/mangetsu/gradient",false),("edit/color/control_center",true)})
        {
            var label=rawDefault?"Color Control Center…":"Subtitle Gradients…";
            _registry.Register(new(new(command,label,"Edit subtitle paint or insert an ASS color value","Edit"),
                async (_,token)=>await OpenColorCenterAsync(rawDefault,token),
                context=>!_disposed&&_activeId is not null&&(context.DocumentId is null||context.DocumentId==_activeId)&&
                SelectedEvent is {IsComment:false,IsVisualLocked:false}&&!HasGesture&&Dialogs is not null));
            Actions[command]=new Yoake.UI.Commands.RegistryCommand(_registry,command,CurrentContext,hotkeys:()=>HotkeyProfile);
        }
        const string chat = "edit/chat/style";
        _registry.Register(new(new(chat, "Mangetsu Chat Style…", "Edit the active event’s chat appearance", "Edit"), async (_, token) =>
        {
            if (Dialogs is null || !CommitDraft() || ActiveEditor is not { } editor || SelectedEvent is not { } line ||
                CaptureFormattingTarget() is not { } current) return;
            var style = editor.Document.Styles.FirstOrDefault(style => style.Name == line.Style);
            bool Apply(AssTextEdit edit)
            {
                if (!current()) return false;
                FormatText("Edit Mangetsu chat style", (_, _, _, _) => edit);
                current = CaptureFormattingTarget() ?? (() => false);
                return true;
            }
            var presets = Path.Combine(Path.GetDirectoryName(RecentColorsPath)!, "chat-appearance-presets.json");
            await Dialogs.ShowChatStyleEditorAsync(new(new(line.Text, TextSelectionStart, TextSelectionEnd),
                AssChatStyle.Defaults(style), RecentColorsPath, presets, Apply), token);
        }, context => !_disposed && _activeId is not null && (context.DocumentId is null || context.DocumentId == _activeId) &&
            SelectedEvent is { IsComment: false } && !HasGesture && Dialogs is not null));
        Actions[chat] = new Yoake.UI.Commands.RegistryCommand(_registry, chat, CurrentContext, hotkeys: () => HotkeyProfile);
    }
    private async ValueTask OpenColorCenterAsync(bool rawDefault,CancellationToken token)
    {
        if(Dialogs is null||!CommitDraft()||ActiveEditor is not {} editor||
            SelectedEvent is not {IsComment:false,IsVisualLocked:false} line||CaptureFormattingTarget() is not {} current)return;
        var start=line.StartMilliseconds??0;var end=Math.Max(start+1,line.EndMilliseconds??start+1);
        var time=CurrentTimeSeconds>=start/1000d&&CurrentTimeSeconds<end/1000d
            ?CurrentTimeSeconds:(start+Math.Min(500d,(end-start)/2d))/1000d;
        var preview=VisualMeasurement.AuthoringPreview(editor.Document,line);
        AssColor Resolve(AssGradientTarget target)
        {
            var channel=target.Surface switch
            {
                AssGradientSurface.Border or AssGradientSurface.WaitingOutline=>3,
                AssGradientSurface.BoxBorder=>4,
                _=>Math.Clamp(target.Index,1,4)
            };
            var state=AssFormatting.State(line.Text,AssFormatting.Boundary(line.Text,TextSelectionStart,true),FormattingStyle,ResolveFormatStyle);
            var rgb=AssColor.TryParse(state.GetValueOrDefault(channel+"c"),out var c)?c:new AssColor(255,255,255,0);
            if(AssColor.TryParse(state.GetValueOrDefault(channel+"a"),out var a))rgb=rgb with{Transparency=a.Red};
            var solid=AssGradientEditing.ReadSolid(line.Text,TextSelectionStart,target with{Alpha=false});
            if(AssColor.TryParse(solid,out var s))rgb=s with{Transparency=rgb.Transparency};
            var alpha=AssGradientEditing.ReadSolid(line.Text,TextSelectionStart,target with{Alpha=true});
            if(AssColor.TryParse(alpha,out var opacity))rgb=rgb with{Transparency=opacity.Red};
            return rgb;
        }
        bool Apply(AssTextEdit edit)
        {
            if(!current()||line.IsVisualLocked)return false;
            FormatText("Edit subtitle color",(_,_,_,_)=>edit);
            current=CaptureFormattingTarget()??(()=>false);
            return true;
        }
        await Dialogs.ShowGradientEditorAsync(new(new(line.Text,TextSelectionStart,TextSelectionEnd),preview,time,RecentColorsPath,Apply)
        {
            StartWithRawColor=rawDefault,InitialColor=Resolve(new(AssGradientSurface.Text,1,false)),ResolveColor=Resolve
        },token);
    }
    // A modal result belongs to the exact editor, draft and text range that opened
    // it. Neither tab activation nor edits/undo while it is pending may redirect it.
    private Func<bool>? CaptureFormattingTarget()
    {
        if (_activeId is not {} owner || !_documents.TryGetValue(owner,out var state) ||
            Draft is not {} draft || SelectedEvent is not {} line || ActiveEditor is not {} editor) return null;
        var revision = editor.Document.Revision; var draftRevision = state.DraftRevision;
        var selection=SelectedEvents.ToArray();
        var start = TextSelectionStart; var end = TextSelectionEnd; var caret = TextCursor;
        return () => !_disposed && _activeId == owner && _documents.TryGetValue(owner,out var live) && ReferenceEquals(live,state)
            && ReferenceEquals(ActiveEditor,editor) && ReferenceEquals(SelectedEvent,line) && ReferenceEquals(Draft,draft)
            && editor.Document.Revision == revision && state.DraftRevision == draftRevision && !HasGesture
            &&selection.SequenceEqual(SelectedEvents)
            && TextSelectionStart == start && TextSelectionEnd == end && TextCursor == caret;
    }
    private async ValueTask FormatFontAsync(CancellationToken token)
    {
        if(Dialogs is null || CaptureFormattingTarget() is not {} current)return;
        var state=CaretFormatState();
        var choice=await Dialogs.ChooseFontAsync(state.GetValueOrDefault("fn",""),state.GetValueOrDefault("fs","60"),token);
        token.ThrowIfCancellationRequested();
        if(choice is not null && current())FormatText("Change subtitle font",(text,start,end,style)=>AssFormatting.Apply(text,start,end,new Dictionary<string,string>{{"fn",choice.Family},{"fs",choice.Size}},style,ResolveFormatStyle),true);
    }
    private async ValueTask FormatColorAsync(int channel,CancellationToken token)
    {
        if(Dialogs is null || Draft is null || CaptureFormattingTarget() is not {} current)return;
        var state=CaretFormatState();
        AssColor.TryParse(state.GetValueOrDefault(channel+"c"),out var rgb);AssColor.TryParse(state.GetValueOrDefault(channel+"a"),out var alpha);
        var initial = rgb with { Transparency = alpha.Red };
        var transform = AssTransformColors.Resolve(Draft.Text, TextSelectionStart, TextSelectionEnd);
        if (transform is { } scope) initial = AssTransformColors.Read(Draft.Text, scope, channel, initial);
        // The idle editor commit is not a user edit. If it fires during a
        // modal picker it replaces Draft and changes the document revision,
        // invalidating an otherwise legitimate color result. Share the
        // document's existing draft-pause counter with media operations.
        if(_activeId is not {} owner||!_documents.TryGetValue(owner,out var documentState))return;
        documentState.MediaDraftPauses++;
        _editBurstDelay?.Cancel();_editBurstDelay?.Dispose();_editBurstDelay=null;
        try
        {
            var target=new AssGradientTarget(AssGradientSurface.Text,channel,false);
            var alphaTarget=target with{Alpha=true};
            ColorPaintChoice? paint;
            if(transform is not null)
            {
                // Transform-local editing remains a solid-color operation.
                var color=await Dialogs.ChooseColorAsync(initial,token);
                paint=color is {} solid?new(solid,null,null,null):null;
            }
            else
                paint=await Dialogs.ChooseColorPaintAsync(initial,
                    AssGradientEditing.ReadInline(Draft.Text,TextSelectionStart,target),
                    AssGradientEditing.ReadInline(Draft.Text,TextSelectionStart,alphaTarget),token);
            token.ThrowIfCancellationRequested();
            if(paint is null||!current())return;
            if(paint.Format is {} format)
            {
                FormatText("Change subtitle gradient",(text,start,end,_)=>
                {
                    var edit=new AssTextEdit(text,start,end);
                    var existing=AssGradientEditing.ReadInline(text,start,target);
                    var existingAlpha=AssGradientEditing.ReadInline(text,start,alphaTarget);
                    if(paint.ColorArguments is not null||existing is not null)
                        edit=AssGradientEditing.Apply(edit.Text,edit.SelectionStart,edit.SelectionEnd,target,
                            paint.ColorArguments is null?existing!.Format:format,paint.ColorArguments??"()");
                    if(paint.AlphaArguments is not null||existingAlpha is not null&&paint.ColorArguments is null)
                        edit=AssGradientEditing.Apply(edit.Text,edit.SelectionStart,edit.SelectionEnd,alphaTarget,
                            paint.AlphaArguments is null?existingAlpha!.Format:format,paint.AlphaArguments??"()");
                    return edit;
                },true);
            }
            else if(paint.Solid is {} chosen)
            {
                if(transform is not null)
                    FormatText("Change transformation color",(text,start,end,_)=>AssTransformColors.Apply(text,start,end,channel,chosen));
                else
                    FormatText("Change subtitle color",(text,start,end,style)=>AssFormatting.Apply(text,start,end,new Dictionary<string,string>{{channel+"c",chosen.RgbOverride},{channel+"a",chosen.AlphaOverride}},style,ResolveFormatStyle),true);
            }
        }
        finally
        {
            documentState.MediaDraftPauses--;
            if(documentState.MediaDraftPauses==0&&!_disposed&&_activeId==owner&&
                _documents.TryGetValue(owner,out var live)&&ReferenceEquals(live,documentState)&&
                !documentState.KaraokeEnabled&&Draft?.IsChanged==true&&_editBurstDelay is null)
            {
                var delay=new CancellationTokenSource();_editBurstDelay=delay;_=FinalizeBurstAsync(delay.Token);
            }
        }
    }
}
