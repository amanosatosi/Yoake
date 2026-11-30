using Yoake.Core.Hotkeys;
using Yoake.Core.Subtitles;

namespace Yoake.Core.Tests;

public sealed class AssAlignmentEditingTests
{
    [Fact]
    public void EventAlignmentPreservesSelectedTextTransformsAndUnknownSyntax()
    {
        const string source = @"{\an2\t(0,500,\an3\future(x))\ta9}日本語{\an7}\Nမြန်မာ";
        var end = source.IndexOf(@"{\an7}", StringComparison.Ordinal);
        var edit = AssAlignmentEditing.SetEvent(source, end - 3, end, 8);
        Assert.Equal(@"{\an8\t(0,500,\an3\future(x))\ta9}日本語\Nမြန်မာ", edit.Text);
        Assert.Equal("日本語", edit.Text[edit.SelectionStart..edit.SelectionEnd]);
        Assert.Equal(edit, AssAlignmentEditing.SetEvent(edit.Text, edit.SelectionStart, edit.SelectionEnd, 8));
    }

    [Fact]
    public void LogicalLineEditsFirstStaticAlignmentAndKeepsOtherLinesAndTransforms()
    {
        const string source = @"{\ta4\future(\N)}日本語\N{\t(0,500,\ta8)\ta3\ta2}မြန်မာ\Nlast";
        var start = source.IndexOf("မြန်မာ", StringComparison.Ordinal);
        Assert.Equal((3, 4), AssAlignmentEditing.ReadLogicalLine(source, start, 2));
        var edit = AssAlignmentEditing.SetLogicalLine(source, start, start + "မြန်မာ".Length, 7);
        Assert.Contains(@"\t(0,500,\ta8)\ta7\ta2", edit.Text);
        Assert.Equal("မြန်မာ", edit.Text[edit.SelectionStart..edit.SelectionEnd]);
        var reset = AssAlignmentEditing.SetLogicalLine(edit.Text, edit.SelectionStart, edit.SelectionEnd, 0);
        Assert.Equal(@"{\ta4\future(\N)}日本語\N{\t(0,500,\ta8)}မြန်မာ\Nlast", reset.Text);
        var addition = AssAlignmentEditing.SetLogicalLine(reset.Text, reset.Text.Length, reset.Text.Length, 6);
        Assert.EndsWith(@"\N{\ta6}last", addition.Text);
    }

    [Theory]
    [InlineData(AlignmentDirections.Left, 4)]
    [InlineData(AlignmentDirections.Right | AlignmentDirections.Down, 3)]
    [InlineData(AlignmentDirections.Left | AlignmentDirections.Up, 7)]
    [InlineData(AlignmentDirections.Up | AlignmentDirections.Down, 5)]
    [InlineData(AlignmentDirections.Left | AlignmentDirections.Right | AlignmentDirections.Up, 5)]
    public void ArrowCombinationsResolveToAssNumpadPositions(AlignmentDirections directions, int expected) =>
        Assert.Equal(expected, AssAlignmentEditing.FromDirections(directions));

    [Fact]
    public void AlignmentShortcutsAreConfigurableAndBracketPickerIsOptIn()
    {
        var profile = new HotkeyProfile(AegisubHotkeyDefaults.ForYoake());
        string? Resolve(string gesture) => profile.Resolver.Resolve(HotkeyGesture.Parse(gesture), [HotkeyContext.Default])?.CommandId;
        Assert.Equal("subtitle/set_alignment/an8", Resolve("Ctrl-Alt-8"));
        Assert.Equal("subtitle/set_alignment/an8", Resolve("Ctrl-Alt-KP_8"));
        Assert.Equal("subtitle/set_alignment/an5", Resolve("Ctrl-Alt-Enter"));
        Assert.Equal("subtitle/alignment/picker/up", Resolve("Ctrl-Alt-Up"));
        profile.Set(HotkeyContext.Default, "subtitle/alignment/picker/up", ["Ctrl-Alt-F8"]);
        Assert.Null(Resolve("Ctrl-Alt-Up"));
        Assert.Equal("subtitle/alignment/picker/up", Resolve("Ctrl-Alt-F8"));
        Assert.DoesNotContain(profile.Resolver.Bindings, binding => binding.CommandId == "edit/bracket");
        profile.Set(HotkeyContext.SubtitleEdit, "edit/bracket", ["F9"]);
        Assert.Equal("edit/bracket", profile.Resolver.Resolve(HotkeyGesture.Parse("F9"), [HotkeyContext.Default, HotkeyContext.SubtitleEdit])?.CommandId);
    }

    [Theory]
    [InlineData(true, "<日本語|>မြန်မာ", 5)]
    [InlineData(false, "<|日本語>မြန်မာ", 1)]
    public void FuriganaTemplatesPlaceTheCaretAtTheEditableDelimiter(bool reading, string expected, int caret)
    {
        var edit = AssInlineInsertion.FuriganaDelimiter("日本語မြန်မာ", 0, 3, reading);
        Assert.Equal(expected, edit.Text);
        Assert.Equal(caret, edit.SelectionStart);
        Assert.Equal(caret, edit.SelectionEnd);
    }
}
