using Yoake.Core.Subtitles;
using Yoake.Core.Commands;
using Yoake.UI.Commands;

namespace Yoake.UI.ViewModels;

public sealed partial class MainWindowViewModel
{
    private void RefreshInlineSelection(bool previouslySelected)
    {
        if(previouslySelected!=(TextSelectionStart!=TextSelectionEnd)&&Actions.TryGetValue("text/insert/furigana",out var command))command.Refresh();
    }
    private void RegisterInlineInsertionCommands()
    {
        bool Applies(CommandContext context) => !_disposed && _activeId is {} owner &&
            (context.DocumentId is null || context.DocumentId==owner) && HasSelectedEvent && !HasGesture;
        foreach (var pair in AssInlineInsertion.Brackets)
        {
            var id="text/insert/brackets/"+pair.Id;
            _registry.Register(new(new(id,"Insert "+pair.Left+pair.Right,"Wrap the selection or insert paired Japanese brackets at the caret","Edit"),
                (_,token)=>{token.ThrowIfCancellationRequested();if(Draft is null)return ValueTask.CompletedTask;AssInlineInsertion.Bracket(Draft.Text,TextSelectionStart,TextSelectionEnd,pair.Id);FormatText("Insert Japanese brackets",(text,start,end,_)=>AssInlineInsertion.Bracket(text,start,end,pair.Id));return ValueTask.CompletedTask;},Applies));
            Actions[id]=new RegistryCommand(_registry,id,CurrentContext,hotkeys:()=>HotkeyProfile);
        }
        const string clearTags="text/clear/tags";
        _registry.Register(new(new(clearTags,"Clear override tags","Remove override blocks in the selected range","Edit"),(_,token)=>
        {
            token.ThrowIfCancellationRequested();
            FormatText("Clear override tags",(text,start,end,_) =>
            {
                var left=AssFormatting.Boundary(text,Math.Min(start,end),false);
                var right=AssFormatting.Boundary(text,Math.Max(start,end),true);
                if(start==end)return new(text,start,end);
                var segment=text[left..right];
                // Preserve comments, plain text, escapes and drawing commands;
                // only remove well-formed override blocks without drawing mode.
                foreach(var block in AssTextOperations.Blocks(segment).Where(b=>b.Closed).Reverse())
                {
                    var source=segment[block.Start..block.End];
                    if(!source.StartsWith(@"{\",StringComparison.Ordinal)||source.Contains(@"\p",StringComparison.Ordinal)||source.Contains(@"\N",StringComparison.Ordinal))continue;
                    segment=segment.Remove(block.Start,block.End-block.Start);
                }
                return new(text[..left]+segment+text[right..],left,left+segment.Length);
            });
            return ValueTask.CompletedTask;
        },Applies));
        Actions[clearTags]=new RegistryCommand(_registry,clearTags,CurrentContext,hotkeys:()=>HotkeyProfile);
        const string picker = "edit/bracket";
        _registry.Register(new(new(picker, "Brackets and Furigana…", "Choose a bracket pair or furigana delimiter at the caret", "Edit"),
            async (_, token) =>
            {
                if (Dialogs is null || CaptureFormattingTarget() is not { } current) return;
                var choice = await Dialogs.ChooseBracketPairAsync(token);
                token.ThrowIfCancellationRequested();
                if (choice is null || !current()) return;
                FormatText("Insert brackets or furigana delimiters", (text, start, end, _) =>
                {
                    if (choice is "ruby-reading" or "ruby-base") return AssInlineInsertion.FuriganaDelimiter(text, start, end, choice == "ruby-reading");
                    var edit = AssInlineInsertion.Bracket(text, start, end, choice);
                    return edit with { SelectionStart = edit.SelectionEnd };
                });
            }, context => Applies(context) && Dialogs is not null));
        Actions[picker] = new RegistryCommand(_registry, picker, CurrentContext, hotkeys: () => HotkeyProfile);
        const string furigana="text/insert/furigana";
        _registry.Register(new(new(furigana,"Insert furigana…","Add Mangetsu reading and opposite-side reading to selected base text","Edit"),
            async (_,token)=>
            {
                if(Dialogs is null || CaptureFormattingTarget() is not {} current || Draft is null)return;
                AssInlineInsertion.FuriganaBase(Draft.Text,TextSelectionStart,TextSelectionEnd);
                var choice=await Dialogs.ChooseFuriganaAsync(Draft.Text,TextSelectionStart,TextSelectionEnd,token);
                token.ThrowIfCancellationRequested();
                if(choice is not null&&current())
                {
                    AssInlineInsertion.Furigana(Draft!.Text,TextSelectionStart,TextSelectionEnd,choice);
                    FormatText("Insert furigana",(text,start,end,_)=>AssInlineInsertion.Furigana(text,start,end,choice));
                }
            },context=>Applies(context)&&Dialogs is not null&&TextSelectionStart!=TextSelectionEnd));
        Actions[furigana]=new RegistryCommand(_registry,furigana,CurrentContext,hotkeys:()=>HotkeyProfile);
    }
}
