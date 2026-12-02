using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Yoake.Core.Automation;
using Yoake.Core.Commands;
using Yoake.Core.Logging;
using Yoake.Core.Subtitles;
using Yoake.UI;
using Yoake.UI.Controls;
using Yoake.UI.ViewModels;

namespace Yoake.App;

internal sealed class AutomationLoadingAcceptance(IClassicDesktopStyleApplicationLifetime desktop,
    MainWindow window, MainWindowViewModel model, StartupOptions options)
{
    private readonly string _profile = options.ProfileDirectory!;
    private string Autoload => Path.Combine(_profile, "automation", "autoload");
    private string FastScript => Path.Combine(Autoload, "01-fast.lua");
    private const string FastMacro = "Loading fixture / ready";
    private const string HeldMacro = "Loading fixture / held";

    public static void Prepare(string profile)
    {
        var scripts = Directory.CreateDirectory(Path.Combine(profile, "automation", "autoload")).FullName;
        var modules = Directory.CreateDirectory(Path.Combine(profile, "automation-3.5-above", "include", "l0")).FullName;
        File.WriteAllText(Path.Combine(profile, "settings.json"),
            """{"automationAutoloadDirectories":["?user/automation/autoload"],"autosaveEnabled":false}""");
        File.WriteAllText(Path.Combine(modules, "DependencyControl.lua"), "return true");
        File.WriteAllText(Path.Combine(scripts, "00-dependency.lua"),
            "local dependency = require('l0.DependencyControl')\n" + WaitFor(profile, "dependency") +
            "\naegisub.register_macro('Loading fixture / dependency', '', function() end)");
        File.WriteAllText(Path.Combine(scripts, "01-fast.lua"), FastSource(profile, "first"));
        File.WriteAllText(Path.Combine(scripts, "02-ordinary.lua"), WaitFor(profile, "ordinary") +
            "\naegisub.register_macro('Loading fixture / after slow', '', function() end)");
        File.WriteAllText(Path.Combine(scripts, "03-broken.lua"), "this is invalid Lua!");
        File.WriteAllText(Path.Combine(scripts, "ignored.txt"), "this file must never be loaded");
    }

    public void Start() => window.Opened += (_, _) => Dispatcher.UIThread.Post(async () =>
    {
        options.MarkStartupVerified();
        try
        {
            await VerifyAsync();
            options.FinishVerification("PASS: real two-stage startup, responsive editor, progressive macros, atomic rescan, supersession, interpreter retirement, reload and cooperative shutdown.\n");
            StartupDiagnostics.Complete();
            desktop.Shutdown(0);
        }
        catch (Exception error)
        {
            Program.Fatal("Automation loading acceptance", error);
            desktop.Shutdown(1);
        }
    }, DispatcherPriority.Background);

    private async Task VerifyAsync()
    {
        await Until(() => model.AutomationLoadingProgress is { Stage: AutomationLoadStage.Ordinary, Total: 3 } &&
            HasMacro(FastMacro), "the first ordinary macro while another ordinary script is blocked");
        Require(!File.Exists(Marker("dependency", "started")), "DependencyControl ran before the ordinary stage finished.");
        Require(File.Exists(Marker("ordinary", "started")), "Two ordinary initializers must run independently.");
        await CaptureAsync("stage-1-automation.png");
        model.Draft!.Text = "Editable during Automation startup";
        Require(await Command(CommandIds.EditCommit), "Editing must remain available during Automation startup.");
        Require(await Command(AutomationCommandCatalog.CommandId(FastScript, FastMacro)) && model.SelectedEvent?.Text == "first",
            "The ordinary macro must be usable while Stage 1 is still in progress.");
        Release("ordinary");
        await Until(() => model.AutomationLoadingProgress is { Stage: AutomationLoadStage.DependencyControl, Total: 1 } &&
            File.Exists(Marker("dependency", "started")), "the DependencyControl stage");
        Require(HasMacro("Loading fixture / after slow"), "Every ready ordinary macro must publish before DependencyControl starts.");
        await CaptureAsync("stage-2-dependencycontrol.png");
        Release("dependency");
        await Until(() => !model.IsAutomationScanning && HasMacro("Loading fixture / dependency"), "initial load completion");
        Require(model.AutomationLoadingProgress is { Stage: AutomationLoadStage.Finished, Failed: 1, Completed: 4 },
            "Broken files count as attempted and unsupported files are excluded.");

        var old = model.AutomationScripts.Single(item => item.Path == FastScript);
        var heldRun = Command(AutomationCommandCatalog.CommandId(FastScript, HeldMacro)).AsTask();
        await Until(() => File.Exists(Marker("invocation", "started")), "a running old macro");
        File.WriteAllText(FastScript, FastSource(_profile, "replacement"));
        var obsolete = Path.Combine(Autoload, "04-obsolete.lua");
        File.WriteAllText(obsolete, WaitFor(_profile, "obsolete") +
            "\naegisub.register_macro('Cancelled generation', '', function() end)");
        var pending = Command(CommandIds.AutomationRescan).AsTask();
        await Until(() => File.Exists(Marker("obsolete", "started")), "the first replacement in flight");
        Require(HasMacro(FastMacro) && !HasMacro("Cancelled generation"), "The old collection must remain published during a rescan.");
        File.Delete(obsolete);
        File.Delete(Path.Combine(Autoload, "03-broken.lua"));
        Require(await Command(CommandIds.AutomationRescan).AsTask().WaitAsync(TimeSpan.FromSeconds(12)), "The latest rescan must complete.");
        await pending.WaitAsync(TimeSpan.FromSeconds(5));
        Require(!HasMacro("Cancelled generation") && ReferenceEquals(old, model.AutomationScripts.Single(item => item.Path == FastScript)),
            "A superseded generation must never publish and matching scripts must retain their identities.");
        Release("invocation");
        Require(await heldRun.WaitAsync(TimeSpan.FromSeconds(5)) && model.SelectedEvent?.Text == "first held",
            "A macro already using the old interpreter must finish on that interpreter.");
        Require(await Command(AutomationCommandCatalog.CommandId(FastScript, FastMacro)) && model.SelectedEvent?.Text == "replacement",
            "The replacement must become available after atomic publication.");

        File.WriteAllText(FastScript, FastSource(_profile, "reloaded"));
        Require(await Command(CommandIds.AutomationReload, old) && old.Error is null &&
            await Command(AutomationCommandCatalog.CommandId(FastScript, FastMacro)) && model.SelectedEvent?.Text == "reloaded",
            "Individual reload must preserve the stable command ID and publish the replacement.");
        File.WriteAllText(FastScript, "this is invalid Lua!");
        await Command(CommandIds.AutomationReload, old);
        Require(old.Error is not null && await Command(AutomationCommandCatalog.CommandId(FastScript, FastMacro)) &&
            model.SelectedEvent?.Text == "reloaded", "A failed reload must report the error and keep the previous version usable.");

        var output = Path.Combine(_profile, "loading-export.ass");
        var export = Command(CommandIds.AutomationExport, output).AsTask();
        await Until(() => window.OwnedWindows.OfType<AutomationExportWindow>().Any(item => item.IsVisible), "the export configuration window");
        var exportWindow = window.OwnedWindows.OfType<AutomationExportWindow>().Single(item => item.IsVisible);
        exportWindow.GetVisualDescendants().OfType<CheckBox>().Single(item => Equals(item.Content, "Loading export fixture")).IsChecked = true;
        File.WriteAllText(FastScript, FastSource(_profile, "export replacement"));
        Require(await Command(CommandIds.AutomationReload, old) && old.Error is null,
            "A script may reload while its previous export filter is held by a dialog.");
        exportWindow.GetVisualDescendants().OfType<Button>().Single(item => item.Name == "AutomationExportAccept")
            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Require(await export.WaitAsync(TimeSpan.FromSeconds(5)) && AssDocument.Load(output).Events.Single().Text == "reloaded exported",
            "An open export must use its original filter even after the script is replaced.");

        File.WriteAllText(Path.Combine(Autoload, "05-shutdown.lua"), WaitFor(_profile, "shutdown"));
        var shutdown = Command(CommandIds.AutomationRescan).AsTask();
        await Until(() => File.Exists(Marker("shutdown", "started")), "an initializer to cancel on shutdown");
        model.Dispose();
        await shutdown.WaitAsync(TimeSpan.FromSeconds(5));
    }

    private ValueTask<bool> Command(string id, object? parameter = null) =>
        model.Registry.InvokeAsync(id, new(model.ActiveDocumentId), parameter);
    private bool HasMacro(string name) => model.AutomationMacros.Any(macro => macro.Name == name);
    private string Marker(string name, string state) => Path.Combine(_profile, name + "." + state);
    private void Release(string name) => File.WriteAllText(Marker(name, "release"), "");

    private static string FastSource(string profile, string version) => $$"""
        local function set_text(subs, active, text)
          local line = subs[active]
          line.text = text
          subs[active] = line
        end
        aegisub.register_macro('{{FastMacro}}', '', function(subs, _, active) set_text(subs, active, '{{version}}') end)
        aegisub.register_macro('{{HeldMacro}}', '', function(subs, _, active)
          {{WaitFor(profile, "invocation")}}
          set_text(subs, active, '{{version}} held')
        end)
        aegisub.register_filter('Loading export fixture', '', 100, function(subs)
          for index = 1, #subs do
            if subs[index].class == 'dialogue' then set_text(subs, index, '{{version}} exported') end
          end
        end)
        """;

    private static string WaitFor(string profile, string name)
    {
        var stem = Path.Combine(profile, name).Replace('\\', '/');
        return $$"""
            local ready = assert(io.open([=[{{stem}}.started]=], 'w'))
            ready:close()
            repeat
              local gate = io.open([=[{{stem}}.release]=], 'r')
              if gate then gate:close(); break end
            until false
            """;
    }

    private async Task CaptureAsync(string name)
    {
        await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Background);
        var badge = window.FindControl<Button>("AutomationLoadIndicator");
        Require(badge is { IsEffectivelyVisible: true, Bounds.Width: > 0 }, "The compact loading indicator must be visible.");
        var size = window.ClientSize;
        using var screenshot = new RenderTargetBitmap(new PixelSize((int)Math.Ceiling(size.Width), (int)Math.Ceiling(size.Height)), new Vector(96, 96));
        screenshot.Render(window);
        screenshot.Save(Path.Combine(Path.GetDirectoryName(options.VerificationReport!)!, name));
    }

    private static async Task Until(Func<bool> ready, string description)
    {
        for (var attempt = 0; attempt < 500; attempt++)
        {
            if (ready()) return;
            await Task.Delay(20);
        }
        throw new TimeoutException("Waiting for " + description + ".");
    }

    private static void Require(bool condition, string message)
    { if (!condition) throw new InvalidOperationException(message); }
}
