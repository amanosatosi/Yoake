using Yoake.Core.Subtitles;

namespace Yoake.Core.Tests;

public sealed class StyleImportTests
{
    private static string Event(string kind, string style, string actor, string effect, string text) =>
        $"{kind}: 0,0:00:00.00,0:00:01.00,{style},{actor},0,0,0,{effect},{text}\n";

    [Fact]
    public void ReplaceKeepBothAndSkipPreserveDependenciesAndUndoAsOneImport()
    {
        var sourceEditor = new SubtitleEditor(AssDocument.CreateEmpty());
        sourceEditor.Document.Styles[0].Set("Fontname", "Imported Default");
        var alternate = sourceEditor.AddStyle(); alternate.Name = "Alternate";
        var skipped = sourceEditor.AddStyle(); skipped.Name = "Existing";
        sourceEditor.SetScriptInfo(new Dictionary<string,string> { ["PlayResX"] = "640", ["PlayResY"] = "360" });
        var source = AssDocument.Parse(sourceEditor.Document.Serialize() +
            Event("Comment", "Alternate", "", "{note}mangetsu-style", @"{\vert1\future(~x)}") +
            Event("Comment", "Default", "", "mangetsu-style", @"{\furi1}") +
            Event("Comment", "Existing", "", "mangetsu-style", @"{\box1}") +
            Event("Comment", "Default", "mangetsu-colorcode-applied-styles", "mangetsu-colorcoding", "{Alternate}{Existing}") +
            Event("Dialogue", "Alternate", "", "{note} {uketsugu}", @"{\rAlternate\future(x)}日本語") +
            Event("Comment", "Existing", "", "prefix{uketsugu}", "မြန်မာ") +
            Event("Dialogue", "Default", "", "", "ordinary source"));
        var destination = AssDocument.CreateEmpty();
        var editor = new SubtitleEditor(destination);
        var retained = editor.AddStyle(); retained.Name = "Existing";
        var originalAlternate = editor.AddStyle(); originalAlternate.Name = "Alternate";
        editor.SetMangetsuMetadata(MangetsuMetadataKind.Style, "Default", @"{\future(old)}");
        editor.SetMangetsuMetadata(MangetsuMetadataKind.Style, "Existing", @"{\future(keep)}");
        editor.Insert(null, false).Text = "destination dialogue";
        var before = destination.Serialize();
        var session = editor.PrepareStyleImport(source);
        Assert.Equal((640, 360), session.SourceResolution);
        Assert.NotEqual(session.SourceResolution, session.DestinationResolution);
        Assert.Equal(new[] { "Alternate", "Existing" }, session.Entries.Where(entry => entry.ReferencedByInheritedEvent).Select(entry => entry.Source.Name));

        var choices = session.Entries.Select(entry => entry.Source.Name switch
        {
            "Default" => new StyleImportChoice(entry.Source, StyleConflictAction.Replace),
            "Alternate" => new(entry.Source, StyleConflictAction.KeepBoth, "Alternate 日本語"),
            _ => new(entry.Source, StyleConflictAction.Skip)
        }).ToArray();
        var imported = editor.ApplyStyleImport(session, choices);
        Assert.Equal(new[] { "Default", "Alternate 日本語" }, imported.Select(style => style.Name));
        Assert.Equal("Imported Default", destination.Styles[0].Get("Fontname"));
        Assert.Same(retained, destination.Styles.Single(style => style.Name == "Existing"));
        Assert.Equal("1920", destination.GetScriptInfo("PlayResX"));
        Assert.Equal(new[] { "Existing", "Alternate 日本語", "Default", "Default" }, MangetsuMetadata.Initial(destination).Select(line => line.Style));
        Assert.Contains("{Alternate 日本語}{Existing}", destination.Serialize());
        Assert.Contains("{note}mangetsu-style", destination.Serialize());
        Assert.Contains(@"{\future(keep)}", destination.Serialize());
        Assert.DoesNotContain(@"\future(old)", destination.Serialize());
        Assert.DoesNotContain("ordinary source", destination.Serialize());
        var inherited = destination.Events.Where(MangetsuMetadata.IsInherited).ToArray();
        Assert.Equal(new[] { "Alternate 日本語", "Existing" }, inherited.Select(line => line.Style));
        Assert.Equal(@"{\rAlternate 日本語\future(x)}日本語", inherited[0].Text);
        Assert.Equal("မြန်မာ", inherited[1].Text);
        var applied = destination.Serialize();
        Assert.True(editor.Undo.Undo()); Assert.Equal(before, destination.Serialize());
        Assert.True(editor.Undo.Redo()); Assert.Equal(applied, destination.Serialize());
    }

    [Fact]
    public void MissingInheritedDecisionAndStaleDestinationAbortBeforeAnyMutation()
    {
        var dst = new SubtitleEditor(AssDocument.CreateEmpty());
        var source = AssDocument.Parse(dst.Document.Serialize() + Event("Dialogue", "Default", "", "{uketsugu}", "inherit"));
        var plan = dst.PrepareStyleImport(source);
        var before = dst.Document.Serialize();
        Assert.Empty(dst.ApplyStyleImport(plan, []));
        Assert.Equal(before, dst.Document.Serialize());
        Assert.Throws<ArgumentException>(() => dst.ApplyStyleImport(plan, [new(source.Styles[0], StyleConflictAction.KeepBoth, "Default")]));
        Assert.Equal(before, dst.Document.Serialize());
        dst.Insert(null, false);
        var after = dst.Document.Serialize();
        Assert.Throws<InvalidOperationException>(() => dst.ApplyStyleImport(plan, [new(source.Styles[0], StyleConflictAction.Replace)]));
        Assert.Equal(after, dst.Document.Serialize());
    }
}
