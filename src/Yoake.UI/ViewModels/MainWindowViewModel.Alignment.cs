using Yoake.Core.Commands;
using Yoake.Core.Hotkeys;
using Yoake.Core.Subtitles;
using Yoake.UI.Commands;

namespace Yoake.UI.ViewModels;

public sealed partial class MainWindowViewModel
{
    public int HorizontalTextAlignment
    {
        get
        {
            if(Draft is null||ActiveEditor is null)return 5;
            var style=StyleDefaultProperties.Read(ActiveEditor.Document,FormattingStyle.Name,"ta");
            var fallback=int.TryParse(style,out var stored)&&stored>=1&&stored<=9?stored:2;
            var (value,inherited)=AssAlignmentEditing.ReadLogicalLine(Draft.Text,Math.Min(TextSelectionStart,TextSelectionEnd),fallback);
            return 4+((value==0?inherited:value)-1)%3;
        }
    }
    private void RegisterAlignmentCommands()
    {
        bool CanAlign(CommandContext context) => (context.DocumentId is null || context.DocumentId == _activeId) &&
            HasSelectedEvent && !HasGesture;
        void Register(string id, string label, Func<CommandInvocation, CancellationToken, ValueTask> execute, Func<CommandContext, bool> available)
        {
            _registry.Register(new(new(id, label, label, "Alignment"), execute, available));
            Actions[id] = new RegistryCommand(_registry, id, CurrentContext, hotkeys: () => HotkeyProfile);
        }

        for (var alignment = 1; alignment <= 9; alignment++)
        {
            var value = alignment;
            Register("subtitle/set_alignment/an" + value, "Set event alignment " + value, (_, token) =>
            {
                token.ThrowIfCancellationRequested();
                FormatText("Set event alignment", (text, start, end, _) => AssAlignmentEditing.SetEvent(text, start, end, value), true);
                return ValueTask.CompletedTask;
            }, CanAlign);
        }
        foreach (var direction in new[] { AlignmentDirections.Left, AlignmentDirections.Right, AlignmentDirections.Up, AlignmentDirections.Down })
        {
            Register("subtitle/alignment/picker/" + direction.ToString().ToLowerInvariant(), "Alignment picker · " + direction, (invocation, token) =>
            {
                token.ThrowIfCancellationRequested();
                if (invocation.Parameter is KeyModifiers modifiers && modifiers != KeyModifiers.None)
                    Dialogs?.PreviewAlignmentDirection(direction, modifiers);
                else
                    FormatText("Set event alignment", (text, start, end, _) =>
                        AssAlignmentEditing.SetEvent(text, start, end, AssAlignmentEditing.FromDirections(direction)), true);
                return ValueTask.CompletedTask;
            }, CanAlign);
        }

        Register("edit/mangetsu/alignment/cycle","Cycle horizontal text alignment",(_,token)=>
        {
            token.ThrowIfCancellationRequested();
            if(Draft is null||ActiveEditor is null)return ValueTask.CompletedTask;
            var next=4+HorizontalTextAlignment%3;
            FormatText("Cycle Mangetsu text alignment",(text,start,end,_)=>AssAlignmentEditing.SetLogicalLine(text,start,end,next),true);
            return ValueTask.CompletedTask;
        }, context=>CanAlign(context)&&SelectedEvent is {IsComment:false});
        Register("edit/mangetsu/alignment", "Mangetsu Text Alignment…", async (_, token) =>
        {
            if (Dialogs is null || Draft is null || ActiveEditor is null || CaptureFormattingTarget() is not { } current) return;
            var style = StyleDefaultProperties.Read(ActiveEditor.Document, FormattingStyle.Name, "ta");
            var fallback = int.TryParse(style, out var stored) && stored is >= 1 and <= 9 ? stored : 2;
            var (value, inherited) = AssAlignmentEditing.ReadLogicalLine(Draft.Text, Math.Min(TextSelectionStart, TextSelectionEnd), fallback);
            var chosen = await Dialogs.ChooseLogicalAlignmentAsync(value, inherited, token);
            token.ThrowIfCancellationRequested();
            if (chosen is { } alignment && current())
                FormatText("Set Mangetsu text alignment", (text, start, end, _) => AssAlignmentEditing.SetLogicalLine(text, start, end, alignment), true);
        }, context => CanAlign(context) && SelectedEvent is { IsComment: false } && Dialogs is not null);
    }
}
