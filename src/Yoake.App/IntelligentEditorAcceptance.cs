using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Input.Raw;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Yoake.Core.Commands;
using Yoake.Core.Media;
using Yoake.Core.Subtitles;
using Yoake.UI;
using Yoake.UI.Controls;
using Yoake.UI.ViewModels;

namespace Yoake.App;

internal sealed class IntelligentEditorAcceptance(IClassicDesktopStyleApplicationLifetime desktop,
    MainWindow window, MainWindowViewModel model, StartupOptions options)
{
    public void Start() => window.Opened += async (_, _) =>
    {
        await Layout();
        options.MarkStartupVerified();
        try
        {
            await VerifyAsync().WaitAsync(TimeSpan.FromSeconds(50));
            options.FinishVerification("PASS: native ASS folding, clipboard, undo/redo, Unicode editing, column layout, adaptive inline font navigation and source round trip." +
                (OperatingSystem.IsWindows() ? " Mangetsu video accepted the live draft revision before Enter." : ""));
            desktop.Shutdown(0);
        }
        catch (Exception error)
        {
            options.FinishVerification("FAIL: " + error);
            desktop.Shutdown(1);
        }
    };

    private async Task VerifyAsync()
    {
        const string open = @"{\col1\future(a|b)}";
        const string font = @"{\fn}";
        const string original = open + "HP|" + font + @"504\NMP||80\NAttack|1200{\col0}";
        var path = Path.Combine(options.ProfileDirectory!, "intelligent-editor.ass");
        File.WriteAllText(path, AssDocument.CreateEmpty().Serialize() +
            "\nDialogue: 0,0:00:00.00,0:00:05.00,Default,,0,0,0,," + original + "\n");
        Require(model.OpenSubtitle(path), "Open the ASS fixture.");
        await Layout();
        var editor = window.FindControl<AssTextBox>("SubtitleText")!;
        var presenter = editor.GetVisualDescendants().OfType<AssTextPresenter>().Single();
        var clipboard = window.Clipboard ?? throw new InvalidOperationException("The real editor needs a clipboard.");
        Require(editor.Focus(), "The real subtitle editor must accept input focus.");
        var line = model.SelectedEvent!;
        var document = model.ActiveEditor!.Document;
        var before = document.Serialize();

        void Select(int start, int end)
        {
            editor.CaretIndex = editor.DisplayIndex(end);
            editor.SelectionStart = editor.DisplayIndex(start);
            editor.SelectionEnd = editor.DisplayIndex(end);
        }
        KeyEventArgs Press(Key key)
        {
            var args = new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Source = editor, Key = key };
            editor.RaiseEvent(args);
            return args;
        }
        void Type(string text) => editor.RaiseEvent(new TextInputEventArgs
            { RoutedEvent = InputElement.TextInputEvent, Source = editor, Text = text });
        double[] Delimiters()
        {
            var display = editor.Text!;
            var offset = 0;
            return display.Split('\n').Select(row =>
            {
                var x = presenter.TextLayout.HitTestTextPosition(offset + row.IndexOf('|') + 1).X;
                offset += row.Length + 1;
                return x;
            }).ToArray();
        }
        void RequireAligned()
        {
            var columns = Delimiters();
            Require(columns.Length == 3 && columns.Max() - columns.Min() < 1.1,
                $"First visible delimiters should share a horizontal coordinate (got {string.Join(", ", columns)}).");
        }

        var rowText = original.IndexOf("Attack", StringComparison.Ordinal);
        Select(rowText, rowText + "Attack".Length);
        await Invoke("edit/fold-ass-tags");
        await Layout();
        Require(editor.Text == "☀HP|☀504\nMP||80\nAttack|1200☀", $"Expected a combined projection, got '{editor.Text}'.");
        Require(editor.SelectedText == "Attack" && document.Serialize() == before, "Folding preserves caret, selection and source.");
        RequireAligned();
        Select(0, open.Length);
        editor.Copy();
        await Wait(async () => await clipboard.TryGetTextAsync() == open, "Copy emits the complete original override block.");
        await clipboard.SetTextAsync("{replacement note}");
        Select(open.Length + 3, open.Length + 3);
        editor.Paste();
        await Wait(() => editor.SourceText.Contains("{replacement note}", StringComparison.Ordinal),
            "Paste inserts ASS source in the native editor.");
        await Invoke(CommandIds.EditUndo);
        Require(editor.SourceText == original, "Undo restores the line after pasting ASS.");
        Select(open.Length + 3, open.Length + 3);
        Press(Key.Delete);
        await Wait(() => line.Text == original.Replace(font, "", StringComparison.Ordinal), "Delete removes one folded block as a unit.");
        await Invoke(CommandIds.EditUndo);
        Require(editor.SourceText == original, "One undo restores the exact deleted tag.");
        await Invoke(CommandIds.EditRedo);
        Require(!editor.SourceText.Contains(font, StringComparison.Ordinal), "Redo removes the same tag.");
        await Invoke(CommandIds.EditUndo);

        var xBefore = Delimiters()[0];
        var longText = "မြန်မာစာ မြန်မာစာ 日本語 日本語";
        Select(rowText, rowText + "Attack".Length);
        Type(longText);
        await Layout();
        Require(editor.SourceText == original.Replace("Attack", longText, StringComparison.Ordinal), "Native text input retains Myanmar and Japanese source.");
        RequireAligned();
        Require(Delimiters()[0] > xBefore, "Changing a cell resizes its column.");
        Press(Key.Back);
        await Layout();
        Require(!editor.SourceText.Contains(longText, StringComparison.Ordinal), "Backspace reaches the Unicode dialogue.");
        RequireAligned();
        await Invoke(CommandIds.EditCommit);
        await Invoke(CommandIds.EditUndo);
        Require(editor.SourceText == original, "Undo preserves the original column source.");

        var fontOpen = original.IndexOf(font, StringComparison.Ordinal);
        var marker = editor.DisplayIndex(fontOpen);
        var rect = presenter.TextLayout.HitTestTextRange(marker, 1).Single();
        var root = presenter.GetVisualAncestors().Last();
        var point = presenter.TranslatePoint(rect.Center, root)!.Value;
        var mouse = new Pointer(812, PointerType.Mouse, true);
        var moved = new PointerEventArgs(InputElement.PointerMovedEvent, presenter, mouse, root, point, 0,
            new(RawInputModifiers.None, PointerUpdateKind.Other), KeyModifiers.None);
        presenter.RaiseEvent(moved);
        await Layout();
        var hover = editor.GetVisualDescendants().OfType<Popup>().Single(popup => popup.Name == "PART_TagHover");
        Require(hover.IsOpen && hover.Child is Border { Child: TextBlock block } && block.IsAttachedToVisualTree() &&
            block.Inlines is { } inlines && string.Concat(inlines.OfType<Run>().Select(run => run.Text)) == font,
            $"Hover reveals the complete syntax-colored font override at {rect.Center} (pointer {moved.GetPosition(presenter)}).");
        presenter.RaiseEvent(new PointerPressedEventArgs(presenter, mouse, root, point, 0,
            new(RawInputModifiers.LeftMouseButton, PointerUpdateKind.LeftButtonPressed), KeyModifiers.None, clickCount: 2));
        await Layout();
        Require(editor.Text!.Contains(font, StringComparison.Ordinal), "Double-click exposes the folded font argument.");
        RequireAligned();

        if (OperatingSystem.IsWindows())
        {
            await Invoke("video/open/dummy", new DummyVideoOptions { Width = 640, Height = 480, FrameCount = 120 });
            await model.SeekPlaybackAsync(0);
            await Wait(() => model.VideoFrame is not null && model.DisplayedPreviewRevision == model.PreviewRevision,
                "The original Mangetsu subtitle frame must render.");
            Require(editor.Focus(), "The font argument keeps editor input focus.");
        }
        var argument = fontOpen + font.Length - 1;
        Select(argument, argument);
        await Wait(() =>
        {
            Press(Key.Down);
            return model.Draft!.Text != original;
        }, "Down navigates installed fonts and changes the live draft.");
        var firstChoice = model.Draft!.Text;
        Require(editor.GetVisualDescendants().OfType<Popup>().Any(popup =>
            popup.Name is "PART_FontBefore" or "PART_FontAfter" && popup.IsOpen &&
            popup.Child is Border { Child: StackPanel rows } && rows.IsAttachedToVisualTree() && rows.Children.Count > 0),
            "A neighboring font is displayed beside the inline argument.");
        Require(model.PreviewRevision > 0 && document.Serialize() == before, "Font navigation remains a live draft.");
        presenter.PreeditText = "にほん";
        await Layout();
        Press(Key.Enter);
        Require(presenter.PreeditText == "にほん" && editor.SourceText == firstChoice && document.Serialize() == before &&
            !editor.GetVisualDescendants().OfType<Popup>().Any(popup =>
                popup.Name is "PART_FontBefore" or "PART_FontAfter" && popup.IsOpen),
            "IME owns Enter during composition and keeps the provisional font and ASS source intact.");
        presenter.PreeditText = null;
        await Layout();
        if (OperatingSystem.IsWindows())
            await Wait(() => model.DisplayedPreviewRevision == model.PreviewRevision, "Mangetsu renders the candidate before Enter.");
        Require(Press(Key.Escape).Handled && editor.SourceText == original, "Escape restores the text typed before navigation.");
        Require(document.Serialize() == before, "Cancelling font navigation preserves committed source.");

        Select(argument - 1, argument - 1);
        await Layout();
        Select(argument, argument);
        await Wait(() =>
        {
            Press(Key.Down);
            return editor.SourceText != original;
        }, "Re-entering the same argument opens the wheel again.");
        Press(Key.Down);
        Press(Key.Down);
        if ((await model.FontCatalog.GetFamiliesAsync(document, CancellationToken.None)).Length >= 16)
        {
            for (var i = 0; i < 5; i++) Press(Key.Down);
            await Layout();
            var beforePopup = editor.GetVisualDescendants().OfType<Popup>().Single(popup => popup.Name == "PART_FontBefore");
            var afterPopup = editor.GetVisualDescendants().OfType<Popup>().Single(popup => popup.Name == "PART_FontAfter");
            int Count(Popup popup) => popup.IsOpen && popup.Child is Border { Child: StackPanel names }
                ? names.Children.Count : 0;
            var above = Count(beforePopup);
            var below = Count(afterPopup);
            Require(above <= 7 && below == 7, "The wheel shows seven nearby names on a side with room.");
            var originalSize = editor.FontSize;
            var provisional = editor.SourceText;
            editor.SetCurrentValue(AssTextBox.FontSizeProperty, originalSize * 3);
            await Layout();
            Require(Count(beforePopup) < above && Count(afterPopup) == below,
                "A layout change reduces the constrained side independently of the side with space.");
            Require(editor.SourceText == provisional, "Recalculating the wheel keeps the provisional font.");
            editor.SetCurrentValue(AssTextBox.FontSizeProperty, originalSize);
            await Layout();
            Require(Count(beforePopup) == above && Count(afterPopup) == below,
                "The wheel expands again when its rows fit.");
        }
        var accepted = editor.SourceText;
        Require(accepted != original && firstChoice.Contains(@"\fn", StringComparison.Ordinal), "The chosen family occupies the real ASS argument.");
        Require(Press(Key.Enter).Handled && line.Text == accepted, "Enter accepts inside the current line.");
        await Invoke(CommandIds.EditUndo);
        Require(line.Text == original, "One undo reverses the entire font-navigation session.");
        await Invoke(CommandIds.EditRedo);
        Require(line.Text == accepted, "Redo restores the final font independently of intermediate suggestions.");
        await Invoke("edit/fold-ass-tags");
        await Invoke(CommandIds.SubtitleSave);
        Require(AssDocument.Load(path).Events.Single().Text == accepted, "Save and reopen preserve exact ASS spelling with no visual padding.");
    }

    private async Task Invoke(string command, object? parameter = null) =>
        Require(await model.Registry.InvokeAsync(command, new(model.ActiveDocumentId), parameter), $"Command {command} must run.");

    private async Task Layout() => await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Background);
    private Task Wait(Func<bool> check, string message) => Wait(() => Task.FromResult(check()), message);
    private async Task Wait(Func<Task<bool>> check, string message)
    {
        var end = Environment.TickCount64 + 8000;
        do
        {
            await Layout();
            if (await check()) return;
            await Task.Delay(30);
        } while (Environment.TickCount64 < end);
        throw new InvalidOperationException(message);
    }
    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
