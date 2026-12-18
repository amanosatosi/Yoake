using Yoake.Core.Automation;
using Yoake.Core.Settings;

namespace Yoake.Core.Tests;

public sealed class InstallerInheritanceTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "yoake-installer-" + Guid.NewGuid().ToString("N"));

    [Theory]
    [InlineData("script_version = '3.5'", false)]
    [InlineData("-- aegisub.version()\nreturn {}", false)]
    [InlineData("local version = aegisub.version()", true)]
    [InlineData("v = aegisub['version']!", true)]
    [InlineData("local dc = require('l0.DependencyControl')", true)]
    [InlineData("DC = require 'l0.DependencyControl'", true)]
    public void DetectsCompatibilityFromSource(string source, bool modern) =>
        Assert.Equal(modern, AegisubInheritance.InstallerModernScript(source));

    [Fact]
    public void InstallerCopiesDirectlyAndKeepsProfilePresets()
    {
        var data = Path.Combine(root, "Aegisub installed");
        var user = Path.Combine(root, "Aegisub profile");
        var target = ApplicationPaths.ForProfile(Path.Combine(root, "Yoake installed"), Path.Combine(root, "Yoake profile"));
        Write(data, "automation/autoload/legacy.lua", "error('must not execute')");
        Write(data, "automation/autoload/modern.moon", "v = aegisub.version!");
        Write(data, "automation/include/shared/lib.lua", "return {}");
        Write(user, "automation/autoload/dep.lua", "local dc = require('l0.DependencyControl')");
        Write(user, "automation/autoload/legacy.lua", "return 1");
        Write(user, "automation/include/modern.lua", "return require('l0.DependencyControl')");
        Write(user, "automation/autoload/images/icon.png", "resource");
        Write(user, "encode_hardsub.conf", "preset");
        Write(user, "other-presets/nested/value.txt", "value");
        Write(user, "config/namespace/preset.json", "{}");
        Write(user, "config/l0.DependencyControl.json", "{\"config\":{\"paths\":{\"config\":\"?user/config\"}},\"macros\":{\"test\":{\"file\":\"?user/automation/autoload/dep.lua\"}}}");
        Write(user, "config.json", "{}");
        Write(user, "automation/include/unsafe.dll", "binary");
        Write(target.User, "encode_hardsub.conf", "existing");
        var report = new List<string>();
        AegisubInheritance.ImportInstallerRoot(data, target.Data, false, report);
        AegisubInheritance.ImportInstallerProfile(data, user, target, report);

        AssertFile(target.Data, "automation/autoload/legacy.lua", "error('must not execute')");
        AssertFile(target.Data, "automation-3.5-above/autoload/modern.moon", "v = aegisub.version!");
        AssertFile(target.Data, "automation/include/shared/lib.lua", "return {}");
        AssertFile(target.Data, "automation-3.5-above/include/shared/lib.lua", "return {}");
        AssertFile(target.User, "automation/autoload/legacy.lua", "return 1");
        AssertFile(target.User, "automation-3.5-above/autoload/dep.lua", "local dc = require('l0.DependencyControl')");
        AssertFile(target.User, "automation-3.5-above/include/modern.lua", "return require('l0.DependencyControl')");
        AssertFile(target.User, "automation-3.5-above/autoload/images/icon.png", "resource");
        AssertFile(target.User, "encode_hardsub.conf", "existing");
        AssertFile(target.User, "other-presets/nested/value.txt", "value");
        AssertFile(target.User, "config/namespace/preset.json", "{}");
        Assert.Contains("?user/automation-3.5-above/autoload/dep.lua",
            File.ReadAllText(Path.Combine(target.User, "config/l0.DependencyControl.json")));
        Assert.False(File.Exists(Path.Combine(target.User, "config.json")));
        Assert.False(File.Exists(Path.Combine(target.User, "automation/include/unsafe.dll")));
        Assert.False(Directory.Exists(Path.Combine(target.User, "automation/inherited")));
        Assert.Contains(report, line => line.StartsWith("Conflict"));
        Assert.DoesNotContain(report, line => line.StartsWith("Error"));
        var discovered = AutomationPathResolver.Discover([
            Path.Combine(target.Data, "automation/autoload"),
            Path.Combine(target.Data, "automation-3.5-above/autoload"),
            Path.Combine(target.User, "automation/autoload"),
            Path.Combine(target.User, "automation-3.5-above/autoload")], CancellationToken.None);
        Assert.Equal(4, discovered.Count);
        AegisubInheritance.ImportInstallerProfile(data, user, target, report);
        AssertFile(target.User, "encode_hardsub.conf", "existing");
    }

    private static void Write(string folder, string relative, string text)
    {
        var path = Path.Combine(folder, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    private static void AssertFile(string folder, string relative, string text) =>
        Assert.Equal(text, File.ReadAllText(Path.Combine(folder, relative)));

    public void Dispose()
    {
        if (Directory.Exists(root)) Directory.Delete(root, true);
    }
}
