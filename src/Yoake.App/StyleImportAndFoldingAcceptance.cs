using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Yoake.Core.Commands;
using Yoake.Core.Subtitles;
using Yoake.UI;
using Yoake.UI.ViewModels;

namespace Yoake.App;

internal sealed class StyleImportAndFoldingAcceptance(IClassicDesktopStyleApplicationLifetime desktop, MainWindow window,
    MainWindowViewModel model, StartupOptions options)
{
    public void Start() => window.Opened += async (_, _) =>
    {
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
        options.MarkStartupVerified();
        try
        {
            await Verify();
            options.FinishVerification("PASS: native style import resolution warning, Cancel, Replace All, metadata and inherited events; nested fold commands, row control, undo and reopen.");
            desktop.Shutdown(0);
        }
        catch (Exception error)
        {
            options.FinishVerification("FAIL: " + error);
            desktop.Shutdown(1);
        }
    };

    private async Task Verify()
    {
        var directory = Path.GetDirectoryName(options.VerificationReport)!;
        Directory.CreateDirectory(directory);
        var destination = model.ActiveEditor!;
        var original = destination.Document.Events.Single();
        original.Text = "Fold header";
        var second = destination.AddStyle(); second.Name = "Caption";
        for (var i = 0; i < 5; i++) destination.Insert(null, false).Text = "日本語 မြန်မာ " + i;
        destination.SetMangetsuMetadata(MangetsuMetadataKind.Style,"Default",@"{\future(old)}");
        var initial = destination.Document.Serialize();

        var source = new SubtitleEditor(AssDocument.CreateEmpty());
        source.SetScriptInfo(new Dictionary<string,string> { ["PlayResX"] = "640", ["PlayResY"] = "360" });
        source.Document.Styles[0].Set("Fontname", "Courier New");
        var caption = source.AddStyle(); caption.Name = "Caption"; caption.Set("Fontname", "Arial Black");
        source.SetMangetsuMetadata(MangetsuMetadataKind.Style, "Default", @"{\vert1\future(imported)}");
        source.SetMangetsuMetadata(MangetsuMetadataKind.Actor, "Aki", @"{\1c&H1188AA&}");
        var inherited = source.Insert(null, false);
        inherited.Style = "Caption"; inherited.Effect = "{annotation} {uketsugu}"; inherited.Text = @"{\rCaption}継承 မြန်မာ";
        var importPath = Path.Combine(directory, "style-import-source.ass");
        File.WriteAllText(importPath, source.Document.Serialize());

        model.SelectedEvent = original;
        var stylesOpening = model.Registry.InvokeAsync("styles/manage", new(model.ActiveDocumentId)).AsTask();
        var styles = await Until(() => window.OwnedWindows.OfType<StylesWindow>().FirstOrDefault(candidate => candidate.IsVisible), "Styles Manager");
        var importing = styles.Registry.InvokeAsync("script/style/import", new(), importPath).AsTask();
        var dialog = await Until(() => styles.OwnedWindows.FirstOrDefault(owned => owned.Name == "StyleImportDialog" && owned.IsVisible), "style import dialog");
        Require(dialog.GetVisualDescendants().OfType<TextBlock>().Any(label => label.Name == "StyleImportResolutionWarning" &&
            label.Text?.Contains("640 × 360", StringComparison.Ordinal) == true), "The native dialog must warn about differing authoring resolutions.");
        Click(NamedButton(dialog, "StyleImportCancel"));
        Require(await Complete(importing, "Cancel style import") && destination.Document.Serialize() == initial,
            "Cancel must preserve the document byte for byte.");

        importing = styles.Registry.InvokeAsync("script/style/import", new(), importPath).AsTask();
        dialog = await Until(() => styles.OwnedWindows.FirstOrDefault(owned => owned.Name == "StyleImportDialog" && owned.IsVisible), "style import dialog after Cancel");
        Click(NamedButton(dialog, "StyleImportReplaceAll"));
        Require(dialog.GetVisualDescendants().OfType<ComboBox>().Count(box => box.SelectedIndex == 1) == 2,
            "Replace All must select Replace for both conflicts, including the inherited dependency.");
        Click(NamedButton(dialog, "StyleImportConfirm"));
        Require(await Complete(importing, "Confirm style import"), "Import command must complete.");
        Require(destination.Document.Styles.First(style => style.Name == "Default").Get("Fontname") == "Courier New" &&
            destination.Document.Styles.First(style => style.Name == "Caption").Get("Fontname") == "Arial Black",
            "Replace All must replace both definitions in the original slots.");
        Require(!destination.Document.Serialize().Contains(@"\future(old)", StringComparison.Ordinal) &&
            destination.Document.Events.Count(MangetsuMetadata.IsInherited) == 1,
            "Replacement must retain the incoming style metadata and inherited event.");
        styles.Close(); Require(await Complete(stylesOpening, "Close Style Manager"), "Style Manager command must complete.");
        Require(destination.Undo.Undo() && destination.Document.Serialize() == initial, "Import must undo as one action.");

        var rows = destination.Document.Events.Where(line => !line.IsComment).ToArray();
        await CreateFold(rows[0], rows[5]);
        Require(model.Events.Count == 7 && model.GridEvents.SequenceEqual([rows[0]]), "Collapsing the outer fold must hide five grid rows without changing the document.");
        await Command("grid/fold/open");
        await CreateFold(rows[1], rows[4]);
        var grid = window.FindControl<ListBox>("SubtitleRows")!;
        var toggle = await Until(() => grid.GetVisualDescendants().OfType<Button>().FirstOrDefault(button =>
            button.Classes.Contains("fold-toggle") && ReferenceEquals(button.DataContext, rows[1]) && button.IsEffectivelyVisible && button.Bounds.Width > 0),
            "nested fold gutter control");
        Require(grid.GetVisualDescendants().OfType<Button>().Where(button => button.Classes.Contains("fold-toggle") &&
            button.DataContext is AssEvent line && !line.HasFold).All(button => !button.IsEffectivelyVisible),
            "Ordinary grid rows must not display fold markers.");
        Click(toggle);
        await Until(() => model.GridEvents.Contains(rows[4]) ? grid : null, "expansion through the row control");
        await Command(CommandIds.EditUndo);
        Require(!model.GridEvents.Contains(rows[4]) && model.Events.Contains(rows[4]) && !rows[4].IsComment,
            "Undo must restore nested collapse without altering rendered events.");
        var reopen = Path.Combine(directory, "folded-roundtrip.ass");
        File.WriteAllText(reopen, destination.Document.Serialize());
        Require(model.OpenSubtitle(reopen), "Saved ASS must reopen.");
        Require(model.ActiveEditor!.Document.LineFolds.Folds.Count == 2 && model.GridEvents.Count == 3,
            "Both folds and the nested collapse state must persist through reopen.");
    }

    private static async Task<bool> Complete(Task<bool> command, string operation)
    {
        try { return await command.WaitAsync(TimeSpan.FromSeconds(5)); }
        catch (TimeoutException error) { throw new InvalidOperationException(operation + " did not complete after button activation.", error); }
    }

    private async Task CreateFold(AssEvent first, AssEvent last)
    {
        model.SelectedEvent = first;
        model.SetSelectedEvents([first, last]);
        await Command("grid/fold/create");
    }

    private async Task Command(string id) => Require(await model.Registry.InvokeAsync(id, new(model.ActiveDocumentId)), "Command failed: " + id);
    private static Button NamedButton(Window dialog, string name) => dialog.GetVisualDescendants().OfType<Button>().Single(button => button.Name == name);
    private static void Click(Button button)
    {
        Require(button.IsEffectivelyVisible && button.IsEnabled, "The button must be usable: " + button.Name);
        // Raising ClickEvent alone does not invoke Avalonia Button.OnClick's
        // command dispatch. Mirror its order, including the Handled guard,
        // while retaining event-backed controls such as the fold gutter.
        var click = new RoutedEventArgs(Button.ClickEvent);
        button.RaiseEvent(click);
        if (!click.Handled && button.Command is { } command)
        {
            Require(command.CanExecute(button.CommandParameter), "The button command must be available: " + button.Name);
            command.Execute(button.CommandParameter);
        }
    }

    private static async Task<T> Until<T>(Func<T?> read, string operation) where T : class
    {
        for (var retry=0; retry<100; retry++)
        {
            if (read() is { } result) return result;
            await Task.Delay(40);
        }
        throw new InvalidOperationException("Waiting for " + operation + " timed out.");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
