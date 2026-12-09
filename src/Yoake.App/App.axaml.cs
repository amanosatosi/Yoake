using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using Yoake.Core.Commands;
using Yoake.Core.Jobs;
using Yoake.Core.Logging;
using Yoake.Core.Settings;
using Yoake.Core.Undo;
using Yoake.Core.Workspace;
using Yoake.UI;
using Yoake.UI.Help;
using Yoake.UI.Services;
using Yoake.UI.ViewModels;

namespace Yoake.App;

public partial class App : Application
{
    private BackgroundJobService? _backgroundJobs;
    private readonly StartupOptions _startup;
    public App() : this(new StartupOptions()) { }
    internal App(StartupOptions startup) => _startup = startup;

    public override void Initialize()
    {
        StartupDiagnostics.Checkpoint("App XAML initializing");
        AvaloniaXamlLoader.Load(this);
        StartupDiagnostics.Checkpoint("App XAML initialized");
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var paths = _startup.Paths;
            var settingsPath = paths.Settings;
            StartupDiagnostics.Checkpoint($"Settings path resolved: {settingsPath}");
            if (_startup.AutomationLoadingAcceptance) AutomationLoadingAcceptance.Prepare(_startup.ProfileDirectory!);
            var settingsStore = new SettingsStore(settingsPath);
            var settingsWarnings = new List<string>();
            var settings = settingsStore.Load(message => { settingsWarnings.Add(message); StartupDiagnostics.Checkpoint(message); });
            if (_startup.PreserveFixtureResolution)
            {
                var preferences = settings.EditorPreferences ?? new EditorPreferences();
                settings = settings with
                {
                    EditorPreferences = preferences with
                    {
                        UseFirstVideoResolution = false,
                        DefaultScriptWidth = 1920,
                        DefaultScriptHeight = 1080,
                        ScriptResolutionMismatch = ScriptResolutionMismatchMode.Never,
                        MissingLayoutResolution = MissingLayoutResolutionMode.Never,
                        LayoutResolutionMismatch = LayoutResolutionMismatchMode.Never
                    }
                };
            }
            StartupDiagnostics.Checkpoint("Settings loaded and normalized");
            UiFontResources.Apply(settings.UiFontFamily, settings.UiFontSize, settings.EditorPreferences);

            var logPath = System.IO.Path.Combine(paths.Logs, "yoake.log");
            IAppLog log = new FileAppLog(logPath);
            log.Info("Yoake foundation starting.");
            StartupDiagnostics.Checkpoint("Logger initialized");
            foreach (var warning in settingsWarnings) log.Info(warning);

            var registry = new CommandRegistry(log);
            StartupDiagnostics.Checkpoint("Command registry created");
            var workspace = new WorkspaceManager();
            StartupDiagnostics.Checkpoint("Workspace created");
            var undo = new UndoManager();
            StartupDiagnostics.Checkpoint("Undo constructed");
            _backgroundJobs = new BackgroundJobService();
            var theme = new ThemeService();
            theme.LoadVisualPalette(paths.User, log.Info);
            theme.ApplyColors(settings.ThemeColors);
            theme.Apply(settings.Theme);
            StartupDiagnostics.Checkpoint($"Theme applied: {settings.Theme}");

            StartupDiagnostics.Checkpoint("MainWindowViewModel constructing");
            var viewModel = new MainWindowViewModel(registry, workspace, undo, theme, settingsStore, settings, paths);
            var contextualHelp = new ContextHelpController(() => viewModel.HotkeyProfile,
                id => viewModel.Actions.TryGetValue(id, out var command) && command is Yoake.UI.Commands.RegistryCommand action
                    ? action.Label : id);
            StartupDiagnostics.Checkpoint("MainWindowViewModel created; initial document created; commands registered");
            StartupDiagnostics.Checkpoint("MainWindow constructing");
            var window = new MainWindow();
            window.DataContext = viewModel;
            window.InitializeWindowPlacement(viewModel);
            StartupDiagnostics.Checkpoint("MainWindow DataContext attached");
            window.Opened += (_, _) =>
            {
                StartupDiagnostics.Checkpoint("MainWindow opened");
            };
            var firstLayout = true;
            window.LayoutUpdated += (_, _) =>
            {
                if (!firstLayout) return;
                firstLayout = false;
                StartupDiagnostics.Checkpoint("MainWindow first layout completed");
            };
            bool startupOpened=false;
            window.Loaded += (_, _) =>
            {
                if(startupOpened)return;startupOpened=true;
                StartupDiagnostics.Checkpoint("MainWindow loaded");
                Dispatcher.UIThread.Post(() =>
                {
                    StartupDiagnostics.Checkpoint("Dispatcher entered");
                    if (_startup.VerificationReport is null)
                    {
                        StartupDiagnostics.Complete();
                        _ = InitializeExternalOpenAsync(window,viewModel,paths);
                    }
                }, DispatcherPriority.Background);
            };
            if (_startup.VerificationReport is not null)
            {
                if (_startup.AssistantsAcceptance) new AssistantsUiAcceptanceVerification(desktop,window,viewModel,_startup).Start();
                else if (_startup.OptionsAcceptance) new OptionsUiAcceptanceVerification(desktop,window,viewModel,_startup).Start();
                else if (_startup.HotkeyAcceptance) new HotkeyUiAcceptanceVerification(desktop,window,viewModel,_startup).Start();
                else if(_startup.TimingAcceptance)new TimingUiAcceptanceVerification(desktop,window,viewModel,_startup).Start();
                else if(_startup.TimecodeAcceptance)new TimecodeUiAcceptanceVerification(desktop,window,viewModel,_startup).Start();
                else if(_startup.AudioDisplayAcceptance)new AudioDisplayUiAcceptanceVerification(desktop,window,viewModel,_startup).Start();
                else if(_startup.SelectionAcceptance)new SelectionUiAcceptanceVerification(desktop,window,viewModel,_startup).Start();
                else if(_startup.AudioClipAcceptance)new AudioClipUiAcceptanceVerification(desktop,window,viewModel,_startup).Start();
                else if(_startup.AudioPlaybackAcceptance)new AudioPlaybackUiAcceptanceVerification(desktop,window,viewModel,_startup).Start();
                else if(_startup.VideoPresentationAcceptance)new VideoPresentationUiAcceptanceVerification(desktop,window,viewModel,_startup).Start();
                else if(_startup.OriginalAndPasteAcceptance)new OriginalAndPasteUiAcceptanceVerification(desktop,window,viewModel,_startup).Start();
                else if(_startup.RecoveryCapture||_startup.RecoveryAcceptance)new RecoveryUiAcceptanceVerification(desktop,window,viewModel,_startup).Start();
                else if(_startup.AttachmentCapture||_startup.AttachmentRecovery)new AttachmentsUiAcceptanceVerification(desktop,window,viewModel,_startup).Start();
                else if(_startup.VideoUtilitiesAcceptance)new VideoUtilitiesUiAcceptanceVerification(desktop,window,viewModel,_startup).Start();
                else if(_startup.MediaOwnershipAcceptance)new MediaOwnershipUiAcceptanceVerification(desktop,window,viewModel,_startup).Start();
                else if(_startup.VideoNavigationAcceptance)new VideoNavigationUiAcceptanceVerification(desktop,window,viewModel,_startup).Start();
                else if(_startup.VideoAcceptance)new VideoUiAcceptanceVerification(desktop,window,viewModel,_startup).Start();
                else if(_startup.KaraokeAcceptance||_startup.KaraokeRecovery)new KaraokeUiAcceptanceVerification(desktop,window,viewModel,_startup).Start();
                else if(_startup.ResampleAcceptance)new ResampleUiAcceptanceVerification(desktop,window,viewModel,_startup).Start();
                else if(_startup.FontCollectorAcceptance)new FontCollectorUiAcceptanceVerification(desktop,window,viewModel,_startup).Start();
                else if(_startup.AudioTimingAcceptance)new AudioTimingUiAcceptanceVerification(desktop,window,viewModel,_startup).Start();
                else if (_startup.AutomationAppearanceAcceptance) new AutomationAppearanceAcceptance(desktop, window, viewModel, _startup).Start();
                else if (_startup.AutomationLoadingAcceptance) new AutomationLoadingAcceptance(desktop, window, viewModel, _startup).Start();
                else if (_startup.StyleImportAndFoldingAcceptance) new StyleImportAndFoldingAcceptance(desktop, window, viewModel, _startup).Start();
                else if (_startup.IntelligentEditorAcceptance) new IntelligentEditorAcceptance(desktop, window, viewModel, _startup).Start();
                else if (_startup.ContextHelpAcceptance) new ContextHelpAcceptance(desktop, window, viewModel, _startup).Start();
                else if (_startup.YohaneAcceptance) new YohaneAcceptance(desktop, window, viewModel, _startup).Start();
                else if (_startup.DrawingAcceptance) new DrawingAcceptance(desktop, window, viewModel, _startup).Start();
                else if (_startup.LivePaintAcceptance) new LivePaintAcceptance(desktop, window, viewModel, _startup).Start();
                else new UiStartupVerification(desktop, window, viewModel, _startup).Start();
            }
            desktop.MainWindow = window;
            StartupDiagnostics.Checkpoint("MainWindow assigned");
            desktop.Exit += (_, _) =>
            {
                contextualHelp.Dispose();
                _backgroundJobs?.CancelAll();
            };
        }

        base.OnFrameworkInitializationCompleted();
    }

    private async Task InitializeExternalOpenAsync(MainWindow window,MainWindowViewModel model,ApplicationPaths paths)
    {
        var broker=_startup.OpenBroker;
        bool draining=false;
        async Task Open(string[] files)
        {
            if(window.WindowState==Avalonia.Controls.WindowState.Minimized)window.WindowState=Avalonia.Controls.WindowState.Normal;
            window.Activate();
            foreach(var file in files)
            {
                try{await model.OpenExternalFileAsync(file);}
                catch(Exception error){model.Registry.ReportFailure(CommandIds.SubtitleOpen,error);}
            }
        }
        async void Drain()
        {
            if(draining||broker is null||!window.IsVisible||window.ColorNavigationActive)return;
            draining=true;
            try{while(window.IsVisible&&!window.ColorNavigationActive&&broker.TryTake(out var request))await Open(request);}
            finally{draining=false;}
        }
        try
        {
            if(_startup.OpenPaths.Count>0)await Open(_startup.OpenPaths.ToArray());
            else
            {
                await model.RestoreStartupSubtitleAsync();
                if(!_startup.NonInteractive&&_startup.ProfileDirectory is null)
                    await OfferInheritanceAsync(window,model,paths);
            }
        }
        catch(Exception error){model.Registry.ReportFailure(CommandIds.SubtitleOpen,error);}
        if(broker is not null)
        {
            broker.RequestAvailable+=()=>Dispatcher.UIThread.Post(Drain);
            window.ColorNavigationEnded+=Drain;
            Drain();
        }
    }

    private static async Task OfferInheritanceAsync(MainWindow window, MainWindowViewModel model, ApplicationPaths paths)
    {
        var marker = Path.Combine(paths.User, "inheritance-offered");
        try
        {
            if (File.Exists(marker)) return;
            Directory.CreateDirectory(paths.User);
            using (new FileStream(marker, FileMode.CreateNew, FileAccess.Write, FileShare.None)) { }
            await model.Registry.InvokeAsync(MainWindowViewModel.InheritanceCommand, new(model.ActiveDocumentId), window);
        }
        catch (IOException) when (File.Exists(marker)) { }
        catch (Exception error) { model.Registry.ReportFailure(MainWindowViewModel.InheritanceCommand, error); }
    }
}
