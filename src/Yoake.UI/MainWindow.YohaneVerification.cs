using Yoake.Core.Subtitles;
using Yoake.Core.Yohane;

namespace Yoake.UI;

public partial class MainWindow
{
    // Packaged acceptance drives the production review and commit with explicit
    // spans, independently of optional model installation or inference.
    public async Task VerifyAutomaticKaraokeReviewAsync()
    {
        var model = _model ?? throw new InvalidOperationException("The editor is not loaded.");
        var editor = model.ActiveEditor ?? throw new InvalidOperationException("Open the karaoke fixture first.");
        model.SetSelectedEvents(editor.Document.Events);
        var session = model.CaptureYohaneSession();
        if (session.Lines.Length != 2) throw new InvalidOperationException("Expected two selected fixture events.");
        var original = editor.Document.Serialize();
        var lines = session.Lines.Select(line =>
        {
            var lyric = new YohaneLyrics(line.Text);
            var morae = lyric.Map(lyric.Suggest());
            var spans = morae.Select((_, i) => new YohaneMoraTime(i * 100, (i + 1) * 100, null)).ToArray();
            return lyric.Render(morae, spans, line.Start!.Value, line.Start, line.End);
        }).ToArray();
        model.ReviewYohane(session, new(lines, 0, 0, true), default);
        if (!model.ShowKaraoke || model.KaraokePlan is not { } plan || plan.Boundaries[0] != 100 ||
            editor.Document.Serialize() != original || editor.Undo.CanUndo)
            throw new InvalidOperationException("Automatic timings must be staged in Toshiki before any source mutation.");
        plan.MoveBoundary(0, 140);
        if (!await model.Registry.InvokeAsync("karaoke/automatic/apply", new(model.ActiveDocumentId)) ||
            !editor.Document.Events[0].Text.Contains(@"{\k14}お", StringComparison.Ordinal) ||
            !editor.Document.Events[1].Text.Contains(@"{\k10}きゃ", StringComparison.Ordinal))
            throw new InvalidOperationException("Commit must apply both lines and retain the corrected boundary.");
        if (!editor.Undo.Undo() || editor.Undo.CanUndo || editor.Document.Serialize() != original)
            throw new InvalidOperationException("One Undo must restore the exact pre-alignment ASS document.");
        // Undo restores untimed source. Toshiki may initially propose fresh
        // auto-cut slots for that source. Clear them through the real command,
        // which is the same precondition as starting a new review in the UI.
        if (model.KaraokePlan?.Changed == true &&
            !await model.Registry.InvokeAsync("karaoke/cancel", new(model.ActiveDocumentId)))
            throw new InvalidOperationException("Cancel the default manual timing proposal before a new automatic review.");
        model.ReviewYohane(model.CaptureYohaneSession() with { Lines = session.Lines }, new(lines, 0, 0, true), default);
        if (!await model.Registry.InvokeAsync("karaoke/automatic/discard", new(model.ActiveDocumentId)) ||
            editor.Document.Serialize() != original || editor.Undo.CanUndo || model.KaraokePlan?.Changed == true)
            throw new InvalidOperationException("Discard must leave the source and its undo history unchanged.");
    }
}
