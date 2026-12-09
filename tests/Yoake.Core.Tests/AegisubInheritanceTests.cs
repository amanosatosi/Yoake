using Yoake.Core.Automation;
using Yoake.Core.Settings;

namespace Yoake.Core.Tests;

public sealed class AegisubInheritanceTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "yoake-inheritance-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public void InstalledAndTwoPortableCopiesUseIndependentRoots()
    {
        var installed = Directory.CreateDirectory(Path.Combine(_root, "installed")).FullName;
        var first = Directory.CreateDirectory(Path.Combine(_root, "portable Å")).FullName;
        var second = Directory.CreateDirectory(Path.Combine(_root, "portable 日本語")).FullName;
        File.WriteAllText(Path.Combine(first, ApplicationPaths.PortableMarker), "");
        File.WriteAllText(Path.Combine(second, ApplicationPaths.PortableMarker), "");
        var roaming = Path.Combine(_root, "roaming");
        var local = Path.Combine(_root, "local");
        var installedPaths = ApplicationPaths.Resolve(installed, roaming, local, Path.GetTempPath());
        var firstPaths = ApplicationPaths.Resolve(first, roaming, local, Path.GetTempPath());
        var secondPaths = ApplicationPaths.Resolve(second, roaming, local, Path.GetTempPath());
        Assert.Equal(Path.Combine(roaming, "Yoake", "settings.json"), installedPaths.Settings);
        Assert.Equal(Path.Combine(local, "Yoake", "logs"), installedPaths.Logs);
        Assert.False(installedPaths.IsPortable);
        foreach (var paths in new[] { firstPaths, secondPaths })
        {
            Assert.True(paths.IsPortable);
            paths.Prepare();
            new SettingsStore(paths.Settings).Save(new AppSettings { UiFontFamily = paths.Data });
            Assert.StartsWith(paths.Data, paths.Temp);
            Assert.StartsWith(paths.Data, paths.Logs);
        }
        Assert.Equal(first, new SettingsStore(firstPaths.Settings).Load().UiFontFamily);
        Assert.Equal(second, new SettingsStore(secondPaths.Settings).Load().UiFontFamily);
        Assert.False(File.Exists(installedPaths.Settings));
        Directory.Delete(firstPaths.Temp);
        File.WriteAllText(firstPaths.Temp, "directory collision");
        Assert.Contains("not writable", Assert.Throws<IOException>(firstPaths.Prepare).Message);
    }

    [Theory]
    [InlineData("Aegisub 3.2.2", false)]
    [InlineData("Aegisub 3.5", true)]
    [InlineData("Aegisub Toshi-ban", false)]
    public async Task ImportsNestedPathsAndConfigurationWithoutExecutingScripts(string version, bool portable)
    {
        var data = Path.Combine(_root, version);
        var user = portable ? data : Path.Combine(_root, "custom profile");
        var target = Target();
        var script = Write(data, "custom/base/autoload/日本語.lua", "error('must never execute')");
        Write(user, "automation/autoload/duplicate.lua", File.ReadAllText(script));
        Write(data, "custom/base/include/preset/色.lua", "return {}");
        Write(data, "custom/base/autoload/images/palette.png", "resource");
        Write(data, "custom/base/include/native.dll", "never copy");
        Write(user, "automation/modules/vendor/name.lua", "return 'module'");
        Write(user, "config/preset/日本語.json", "{}");
        Write(user, "config/l0.DependencyControl.json", """
            {"config":{"paths":{"config":"?user/config","log":"?user/log","cache":"?user/cache"}},
             "macros":{"io.fixture":{"configFile":"?user/config/preset/日本語.json"}}}
            """);
        Write(user, "config.json", """
            {"Path":{"Automation":{"Autoload":"?data/custom/base/autoload|?user/automation/autoload",
            "Include":"?data/custom/base/include","Base":"?data/custom/base|?user/automation"}},
            "App":{"Show Toolbar":false},"Video":{"Provider":"obsolete"}}
            """);
        Write(user, "hotkey.json", """
            {"Default":{"subtitle/save/as":["Ctrl-Alt-K"],"automation/lua/日本語/Tool":["Ctrl-Alt-L"]}}
            """);
        var before = new AppSettings();
        var plan = AegisubInheritance.Preview(new(data, user, version), target, before,
            InheritanceCategory.Scripts | InheritanceCategory.Libraries | InheritanceCategory.ScriptSettings |
            InheritanceCategory.DependencyControl | InheritanceCategory.Options | InheritanceCategory.Hotkeys,
            new HashSet<string> { "subtitle/save-as" }, [], [], [], false, CancellationToken.None);
        Assert.True(plan.HasScripts);
        Assert.False(plan.Preferences.ToolbarVisible);
        Assert.Null(plan.Preferences.AutomationAutoloadDirectories);
        Assert.Single(plan.ActivatedPreferences.AutomationAutoloadDirectories!);
        Assert.Contains(plan.Report, line => line.Contains("Duplicate script"));
        Assert.Contains(plan.Report, line => line.Contains("Video/Provider"));
        Assert.Contains(plan.Preferences.HotkeyOverrides!, key => key.CommandId == "subtitle/save-as");
        Assert.Contains(plan.Preferences.HotkeyOverrides!, key => key.CommandId.StartsWith("automation/lua/"));
        Assert.Contains(plan.Files, file => file.Destination.EndsWith(Path.Combine("include", "preset", "色.lua")));
        Assert.Contains(plan.Files, file => file.Destination.EndsWith(Path.Combine("autoload", "images", "palette.png")));
        Assert.DoesNotContain(plan.Files, file => file.Destination.EndsWith(".dll"));
        Assert.False(File.Exists(target.Settings));
        await AegisubInheritance.ApplyAsync(plan, target, false, CancellationToken.None);
        Assert.Null(new SettingsStore(target.Settings).Load().AutomationAutoloadDirectories);
        var dependency = File.ReadAllText(Path.Combine(target.User, "config", "l0.DependencyControl.json"));
        Assert.Contains("?local/cache/DependencyControl", dependency);
        Assert.Equal("error('must never execute')", File.ReadAllText(script));
    }

    [Fact]
    public async Task ConflictsAndCancellationRollBackNewFilesAndPreserveSettings()
    {
        var target = Target();
        var source = Write(_root, "Aegisub/automation/include/module.lua", "return {}");
        var conflict = Write(target.User, "existing.lua", "original");
        var first = Path.Combine(target.User, "new.lua");
        var settings = new AppSettings { UiFontFamily = "Consolas" };
        new SettingsStore(target.Settings).Save(settings);
        var plan = new InheritancePlan([new(source, first), new(source, conflict)], [],
            settings with { UiFontFamily = "Arial" }, settings, true, false);
        await Assert.ThrowsAsync<IOException>(() => AegisubInheritance.ApplyAsync(plan, target, false, CancellationToken.None));
        Assert.False(File.Exists(first));
        Assert.Equal("original", File.ReadAllText(conflict));
        Assert.Equal("Consolas", new SettingsStore(target.Settings).Load().UiFontFamily);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => AegisubInheritance.ApplyAsync(plan, target, true, cancellation.Token));
        Assert.False(File.Exists(first));
    }

    private ApplicationPaths Target() =>
        ApplicationPaths.ForProfile(Path.Combine(_root, "yoake"), Path.Combine(_root, "yoake", "profile"));

    private static string Write(string root, string relative, string text)
    {
        var path = Path.Combine(root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return path;
    }

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }
}
