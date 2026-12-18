using System.Reflection;
using Avalonia;
using Avalonia.Logging;
using Avalonia.Threading;
using Yoake.Core.Logging;
using Yoake.Core.Settings;
using Yoake.Native;

namespace Yoake.App;

internal static class Program
{
    private static StartupOptions _options = new();
    private static int _fatalPresented;

    [STAThread]
    public static int Main(string[] args)
    {
        var assembly = typeof(Program).Assembly;
        var version = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
            ?? assembly.GetName().Version?.ToString() ?? "unknown";
        try
        {
            // The installer invokes this before any GUI, native runtime or Automation startup.
            if (args.Length > 0 && args[0] == "--installer-inherit-aegisub")
                return OperatingSystem.IsWindows() ? InstallerAegisubMigration.Run(args) : 2;
            _options = StartupOptions.Parse(args);
            var paths = _options.Paths;
            StartupDiagnostics.Initialize(version, _options.DiagnosticsDirectory ?? paths.Logs, !paths.IsPortable);
            paths.Prepare();
            using var installerLock = OperatingSystem.IsWindows() && !paths.IsPortable && _options.ProfileDirectory is null
                ? new Mutex(false, @"Global\Yoake.Installed.Running")
                : null;
            using var broker = OperatingSystem.IsWindows() && !_options.NewWindow && !_options.NonInteractive && _options.VerificationReport is null && _options.ProfileDirectory is null
                ? new ExternalOpenBroker(paths.User) : null;
            if(broker is { IsPrimary:false })
            {
                broker.Forward(_options.OpenPaths);
                return 0;
            }
            _options.OpenBroker=broker;
            AppDomain.CurrentDomain.UnhandledException += (_, e) => Fatal("AppDomain unhandled exception", e.ExceptionObject as Exception ?? new Exception(e.ExceptionObject?.ToString()));
            TaskScheduler.UnobservedTaskException += (_, e) => StartupDiagnostics.ReportFatal("Unobserved task exception (runtime policy unchanged)", e.Exception);
            WindowsNativeRuntime.ConfigurePackagedRuntime(AppContext.BaseDirectory);
            StartupDiagnostics.Checkpoint("Packaged native runtime configured");
            if (args.Length == 3 && args[0] == "--verify-editor") return EditorVerification.Run(args[1], args[2]);
            var builder = BuildAvaloniaApp(_options);
            StartupDiagnostics.Checkpoint("Avalonia builder created");
            if (_options.VerificationReport is not null) ArmVerificationTimeout();
            return builder.StartWithClassicDesktopLifetime(args);
        }
        catch (Exception exception)
        {
            Fatal("Desktop startup/dispatcher", exception);
            return 1;
        }
    }

    public static AppBuilder BuildAvaloniaApp() => BuildAvaloniaApp(new StartupOptions());
    private static AppBuilder BuildAvaloniaApp(StartupOptions options) => AppBuilder.Configure(() => new App(options))
        .With(TypographyUiAcceptanceVerification.Options(options))
        .With(WindowsRenderingOptions())
        .UsePlatformDetect().LogToTrace()
        .AfterPlatformServicesSetup(_ => { Logger.Sink = new StartupLogSink(Logger.Sink); TypographyUiAcceptanceVerification.Install(options); })
        .AfterSetup(_ =>
        {
            StartupDiagnostics.Checkpoint("Avalonia framework initialized");
            Dispatcher.UIThread.UnhandledException += (_, e) =>
            {
                Fatal("UI dispatcher unhandled exception", e.Exception);
                // Leave Handled false. A fatal UI exception must still terminate.
            };
        });

    // Prefer the low-latency Windows presentation path. Keep all original
    // fallbacks and allow an A/B comparison without rebuilding the application.
    private static Win32PlatformOptions WindowsRenderingOptions()
    {
        var options = new Win32PlatformOptions();
        if (!OperatingSystem.IsWindows()) return options;
        var useDefault = string.Equals(Environment.GetEnvironmentVariable("YOAKE_WIN32_COMPOSITION"),
            "default", StringComparison.OrdinalIgnoreCase);
        if (!useDefault)
        {
            options.RenderingMode = new[]
            {
                Win32RenderingMode.AngleEgl, Win32RenderingMode.Software
            };
            options.CompositionMode = new[]
            {
                Win32CompositionMode.LowLatencyDxgiSwapChain,
                Win32CompositionMode.WinUIComposition,
                Win32CompositionMode.DirectComposition,
                Win32CompositionMode.RedirectionSurface
            };
        }
        StartupDiagnostics.Checkpoint($"Requested Windows rendering: {string.Join(", ", options.RenderingMode)}; composition: {string.Join(", ", options.CompositionMode)}");
        return options;
    }

    internal static void Fatal(string context, Exception exception)
    {
        var path = StartupDiagnostics.ReportFatal(context, exception);
        try { _options.FinishVerification($"FAIL\n{context}\n{exception}\nCrash report: {path}\n"); } catch (Exception) { }
        if (!_options.NonInteractive && Interlocked.Exchange(ref _fatalPresented, 1) == 0)
        {
            try { WindowsNativeRuntime.ShowFatalError($"Yoake could not start. A crash report was written to:\n{path}\n\n{exception.Message}"); }
            catch (Exception) { /* The independent crash log is still available. */ }
        }
    }

    private static void ArmVerificationTimeout() => _ = Task.Run(async () =>
    {
        const int startupTimeoutMilliseconds = 25_000;
        const int pollMilliseconds = 100;
        for (var waited = 0;
             waited < startupTimeoutMilliseconds && !_options.VerificationFinished && !_options.StartupVerified;
             waited += pollMilliseconds)
        {
            await Task.Delay(pollMilliseconds);
        }

        if (_options.VerificationFinished) return;
        if (!_options.StartupVerified)
        {
            Fatal("UI startup verification timeout", new TimeoutException("The real MainWindow did not complete opened/layout/dispatcher verification in 25 seconds."));
            Environment.Exit(2);
            return;
        }

        // Startup and expensive integration verification have different budgets.
        // Keep a background watchdog even if the dispatcher stops responding.
        // Full acceptance uses non-renewable phase deadlines plus a hard cap;
        // all the other packaged acceptance entry points retain their old budget.
        var totalSeconds = _options.FullUiAcceptance ? 270 : _options.ProfileStartupOnly ? 25 : 90;
        var overallDeadline = Environment.TickCount64 + totalSeconds * 1000L;
        while (!_options.VerificationFinished)
        {
            var now = Environment.TickCount64;
            var phase = _options.AcceptancePhase;
            if (phase is not null && now >= phase.Deadline)
            {
                Fatal("UI acceptance verification timeout",
                    new TimeoutException($"Packaged {phase.Name} verification did not complete within its {phase.Seconds}-second budget."));
                Environment.Exit(3);
                return;
            }
            if (now >= overallDeadline)
            {
                Fatal("UI acceptance verification timeout",
                    new TimeoutException($"The packaged UI verification exceeded its {totalSeconds}-second overall budget (phase: {phase?.Name ?? "unspecified"})."));
                Environment.Exit(3);
                return;
            }
            await Task.Delay(pollMilliseconds);
        }
    });
}
