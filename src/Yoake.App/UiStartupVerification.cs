using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Yoake.Core.Commands;
using Yoake.Core.Logging;
using Yoake.UI;
using Yoake.UI.Controls;
using Yoake.UI.Icons;
using Yoake.UI.ViewModels;

namespace Yoake.App;

// Exercises the shipping window, compiled bindings, native platform and layout.
// It does not substitute a headless/fake window or claim GPU/device/input QA.
internal sealed class UiStartupVerification(IClassicDesktopStyleApplicationLifetime desktop,
    MainWindow window, MainWindowViewModel model, StartupOptions options)
{
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(100) };
    private int _ticks, _layouts;
    private bool _opened, _loaded, _inserted, _editorVerified, _iconsVerified, _gridVerified;
    private StylesWindow? _styles;
    private AuthoringUiVerification? _authoring;
    private AutomationUiVerification? _automation;
    private bool _authoringCompleted, _automationCompleted;
    private WorkspaceViewVerification? _emptyViews, _loadedViews;
    private bool _emptyViewsCompleted;
    private long _initialStylePreviewStarted;

    public void Start()
    {
        window.Opened += (_, _) => _opened = true;
        window.Loaded += (_, _) => _loaded = true;
        window.LayoutUpdated += (_, _) => _layouts++;
        _timer.Tick += Verify;
        _timer.Start();
    }

    private void Verify(object? sender, EventArgs args)
    {
        if (!_opened || !_loaded || _layouts == 0) return;
        if (options.MarkStartupVerified())
        {
            options.BeginAcceptancePhase("startup and empty workspace",25);
            StartupDiagnostics.Checkpoint("UI startup gate passed: opened, loaded, first layout, dispatcher responsive");
        }
        try
        {
            if (!_inserted)
            {
                Require(model.Events.Count == 1 && model.Draft is not null && ReferenceEquals(model.SelectedEvent, model.Events[0]) &&
                    model.Draft.Text == "" && !model.ActiveEditor!.IsDirty && !model.ActiveEditor.Undo.CanUndo,
                    "A new document must start with one selected, editable, clean dialogue line.");
                Require(StartupDiagnostics.BindingWarningCount == 0, "Initial document must produce no binding warnings.");
                _inserted = true;
                return; // Let real row containers/bindings and selection initialize.
            }
            if (++_ticks < 10) return;
            Require(window.IsVisible && window.IsLoaded && window.ClientSize.Width > 0 && window.ClientSize.Height > 0, "Window must be visible, loaded and have a nonzero client area.");
            Require(window.TryGetPlatformHandle() is not null, "Native window platform must exist.");
            Require(ReferenceEquals(window.DataContext, model) && model.ActiveEditor is not null, "Real document model must be attached.");
            if (!_gridVerified)
            {
                GridLayoutVerification.Verify(window, model.Events);
                _gridVerified = true;
            }
            var rows = window.FindControl<ListBox>("SubtitleRows")!;
            Require(ReferenceEquals(rows.ItemsSource, model.Events) && (_authoring is null?model.Events.Count==1:model.Events.Count>=1), "Real grid ItemsSource must be bound.");
            Require(rows.SelectedItems?.Contains(model.SelectedEvent!) == true, $"Grid selection must contain the current row (events {model.Events.Count}, model selected {model.SelectedEvents.Count}, view selected {rows.SelectedItems?.Count}, current index {model.Events.ToList().IndexOf(model.SelectedEvent!)}).");
            Require(rows.GetVisualDescendants().OfType<Grid>().Any(g => g.Tag as string == "SubtitleRow" && g.Bounds.Height > 0), "A real subtitle row template must be realized and laid out.");
            Require(ReferenceEquals(window.FindControl<AudioWaveformControl>("AudioDisplay")?.Model, model), "Waveform model binding must initialize.");
            Require(ReferenceEquals(window.FindControl<VisualOverlayControl>("VisualOverlay")?.Model, model), "Visual overlay model binding must initialize.");
            Require(window.GetVisualDescendants().OfType<Button>().Count(b => b.Command is not null) >= 8, "Toolbar command bindings must initialize.");
            if (!_iconsVerified)
            {
                var toolbar = window.FindControl<Grid>("MainToolbar")!;
                Require(window.FindControl<ScrollViewer>("MainActionScroll")!.Viewport.Height >= 24,
                    "Toolbar scrolling must leave the full command buttons visible.");
                var toolbarButtons = toolbar.GetVisualDescendants().OfType<Button>().ToArray();
                foreach (var id in new[]
                {
                    "video/open","video/close","styles/manage","automation/manager",
                })
                {
                    var action = toolbarButtons.SingleOrDefault(b => ReferenceEquals(b.Command, model.Actions[id]))
                        ?? throw new InvalidOperationException($"Main toolbar is missing {id}.");
                    AcceptanceUiContract.IconAction(action,id);
                }
                Require(!toolbarButtons.Single(b => ReferenceEquals(b.Command, model.Actions["video/close"])).IsEffectivelyEnabled,
                    "The close-video toolbar action must be disabled when no video is open.");
                _iconsVerified = true;
            }
            var text = window.FindControl<AssTextBox>("SubtitleText")!;
            var presenter = text.GetVisualDescendants().OfType<AssTextPresenter>().Single();
            if (!_editorVerified)
            {
                const string source = "{\\bord2\\1c&H88FF00&\\distort(0,0,1,1)}日本語 မြန်မာ é 👩‍👩‍👧‍👦\\NHello";
                text.SetCurrentValue(AssTextBox.SourceTextProperty, source);
                Require(model.Draft?.Text == source, "Real ASS TextBox must update the edit draft without rewriting source.");
                Invoke(CommandIds.EditCommit);
                text.CaretIndex = text.DisplayIndex(source.Length);
                text.SelectionStart = text.DisplayIndex(source.Length - 5);
                text.SelectionEnd = text.DisplayIndex(source.Length);
                Invoke(CommandIds.FormatBold);
                Require(model.SelectedEvent!.Text.EndsWith("{\\b1}Hello{\\b0}", StringComparison.Ordinal), "Real selection formatting must preserve text and restore bold state.");
                Require(text.Text![Math.Min(text.SelectionStart,text.SelectionEnd)..Math.Max(text.SelectionStart,text.SelectionEnd)]=="Hello", "Native text selection must stay on formatted visible text.");
                Require(presenter.TextLayout.TextLines.Count > 0, "Tagged Unicode must shape through the ASS text presenter.");
                var formatted = text.Text;
                presenter.PreeditText = "にほんご";
                Require(presenter.TextLayout.TextLines.Count > 0, "IME preedit must use valid native text layout.");
                presenter.PreeditText = null;
                Require(text.Text == formatted, "IME preedit presentation must not modify the source.");
                Invoke(CommandIds.EditUndo);
                Require(model.SelectedEvent.Text == source, "Formatting undo must restore the exact tagged Unicode source.");
                Invoke(CommandIds.EditUndo); // Undo text entry; the initial row remains for style preview.
                _editorVerified = true;
                return;
            }
            if (!_authoringCompleted)
            {
            Require(window.FindControl<MenuItem>("UndoMenu")!.Header as string==model.Actions[CommandIds.EditUndo].Label,
                "Shipping undo menu must display the contextual command label after history changes.");
            Require(window.FindControl<MenuItem>("RedoMenu")!.Header as string==model.Actions[CommandIds.EditRedo].Label,
                "Shipping redo menu must display the contextual command label after history changes.");
            if (!_emptyViewsCompleted)
            {
                // Startup autoload runs asynchronously and adds scripts one by one.
                // Capture a stable baseline only after that independent work ends.
                if (!model.Actions[CommandIds.AutomationRescan].CanExecute(null)) return;
                _emptyViews ??= new(window, model, options.VerificationReport!, false);
                if (!_emptyViews.Tick()) return;
                _emptyViewsCompleted = true;
                StartupDiagnostics.Checkpoint("Startup acceptance: empty workspace views verified");
                if (options.ProfileStartupOnly)
                {
                    Finish("PASS: profile startup; native MainWindow opened/loaded, real model, grid/selection, editor and command bindings, ASS shaping, formatting and undo; subtitles-only workspace; no binding warnings or Avalonia startup errors.\n");
                    return;
                }
                options.BeginAcceptancePhase("authoring",120);
            }
            if (_styles is null)
            {
                StartupDiagnostics.Checkpoint("Startup acceptance: opening Style Manager");
                _styles = new StylesWindow(model.ActiveEditor!, model.StyleLibraryPath, model.SelectedEvent);
                _styles.Show(window);
                _initialStylePreviewStarted = Environment.TickCount64;
                StartupDiagnostics.Checkpoint("Startup acceptance: waiting for initial Mangetsu style preview");
                return; // Exercise the shipping inline style editor and background Mangetsu preview.
            }
            Require(_styles.Preview.LastError is null, "Mangetsu style preview failed: " + _styles.Preview.LastError);
            if (_authoring is null)
            {
                // Only the initial authoring entry requires a current frame here.
                // Authoring owns its own later waits, including Clear/re-render.
                if (!_styles.Preview.HasCurrentFrame)
                {
                    var viewport = _styles.Preview.GetVisualDescendants().OfType<Grid>().SingleOrDefault(g => g.Name == "StylePreviewViewport");
                    Require(Environment.TickCount64 - _initialStylePreviewStarted < 20000,
                        $"Initial Mangetsu style preview did not complete: preview {_styles.Preview.Bounds}, viewport {viewport?.Bounds}, requested {_styles.Preview.RequestedRevision}, displayed {_styles.Preview.DisplayedRevision}, has frame {_styles.Preview.HasFrame}.");
                    return;
                }
                var realizedViewport = _styles.Preview.GetVisualDescendants().OfType<Grid>().Single(g => g.Name == "StylePreviewViewport");
                Require(realizedViewport.Bounds.Width > 0 && realizedViewport.Bounds.Height > 0, "Style preview must render into a nonzero independent viewport.");
                Require(_styles.GetVisualDescendants().OfType<FontPicker>().Any(), "Style font picker must be realized.");
                Require(_styles.GetVisualDescendants().OfType<AssColorField>().Any(), "Style color controls must be realized.");
                Require(_styles.GetVisualDescendants().OfType<AssAlignmentPicker>().Any(), "Style alignment control must be realized.");
                StartupDiagnostics.Checkpoint("Startup acceptance: initial Mangetsu style preview verified");
                _authoring=new(window,model,_styles,options.VerificationReport!,options.VerificationMedia);
            }
            if(!_authoring.Tick())return;
            _styles.Close();
            _authoringCompleted = true;
            StartupDiagnostics.Checkpoint("Startup acceptance: authoring verified");
            }
            if (!_automationCompleted)
            {
                if (_automation is null)
                {
                    options.BeginAcceptancePhase("Automation",90);
                    StartupDiagnostics.Checkpoint("Full acceptance: starting Automation");
                    _automation = new(window, model, options.VerificationReport!, options.VerificationMedia!);
                }
                if (!_automation.Tick()) return;
                _automationCompleted = true;
                options.BeginAcceptancePhase("loaded workspace and cleanup",25);
                StartupDiagnostics.Checkpoint("Full acceptance: Automation verified; starting loaded workspace checks");
            }
            // Automation has just restored the original tab. Let its normal
            // asynchronous preview finish before comparing retained media.
            if (_loadedViews is null && (model.VideoFrame is null || model.WaveformSamples is null || model.DisplayedPreviewRevision < model.PreviewRevision ||
                !model.Actions[CommandIds.AutomationRescan].CanExecute(null))) return;
            _loadedViews ??= new(window, model, options.VerificationReport!, true);
            if (!_loadedViews.Tick()) return;
            VerifyVideoTimingActions();
            Finish($"PASS: full acceptance; real MainWindow opened/visible/loaded; native platform; {_layouts} layouts; dispatcher responsive; real model, grid row/selection, custom controls and command bindings; ASS syntax reaches shaped runs in dark/light themes; normal/narrow field bounds; preserved formatting selection; inline style draft/library switching and latest Mangetsu preview; 100/125/150/200% render captures; mixed-script fixed rows and 20,000-event virtualization; standard style fields with persistent preview; full color spectrum/recent area; font browser; independent audio controls and panner; hidden caption/measured tab clearance; actual keyframe ruler drawing/snapping; visual-tool toggles/features, all vector subtools, legacy distort preservation and visual LOCK, pointer/key gestures, one-step multi-line undo, live/cancelled Mangetsu pixels, color strip input, live desktop magnifier/latch/cancel, linked audio levels and real sash persistence; no binding warnings or Avalonia startup errors.\n");
        }
        catch (Exception exception)
        {
            _timer.Stop();
            Program.Fatal("Real MainWindow startup verification", exception);
            desktop.Shutdown(1);
        }
    }

    private void VerifyVideoTimingActions()
    {
        foreach (var (name, id) in new[]
        {
            ("VideoGoStart", "timing/jump-start"), ("VideoGoEnd", "timing/jump-end"),
            ("VideoSetStart", "time/snap/start_video"), ("VideoSetEnd", "time/snap/end_video")
        })
        {
            var action = window.FindControl<Button>(name)
                ?? throw new InvalidOperationException($"Video controls are missing {name}.");
            Require(ReferenceEquals(action.Command, model.Actions[id]), $"{name} must invoke {id}.");
            AcceptanceUiContract.IconAction(action, id);
        }
    }

    private void Finish(string report)
    {
        Require(StartupDiagnostics.FrameworkErrorCount == 0, "Avalonia logged startup errors; inspect startup.log.");
        Require(StartupDiagnostics.BindingWarningCount == 0, "Authoring controls logged binding warnings; inspect startup.log.");
        while(model.ActiveEditor!.Undo.CanUndo)Invoke(CommandIds.EditUndo);
        Require(!model.ActiveEditor!.IsDirty, "Startup probe must leave no unsaved document.");
        _timer.Stop();
        StartupDiagnostics.Checkpoint($"UI verified: opened, loaded, {_layouts} layouts, real model, command and editor bindings");
        options.FinishVerification(report);
        StartupDiagnostics.Complete();
        desktop.Shutdown(0);
    }

    private void Invoke(string id)
    {
        var result = model.Registry.InvokeAsync(id, new());
        Require(result.IsCompletedSuccessfully && result.Result, $"Startup command failed: {id}");
    }
    private static void Require(bool valid, string message) { if (!valid) throw new InvalidOperationException(message); }
}
