using System.Text.Json;
using System.Xml;
using Xunit;
using Yoake.Core.Automation;
using Yoake.Core.Settings;

namespace Yoake.Core.Tests;

public sealed class AutomationAppearanceTests
{
    [Theory]
    [InlineData("require('l0.DependencyControl')", AutomationCompatibility.Aegisub35)]
    [InlineData("local import = require\npcall(import, 'l0.DependencyControl')", AutomationCompatibility.Aegisub35)]
    [InlineData("import = require\nok, dep = pcall import, 'l0.DependencyControl'", AutomationCompatibility.Aegisub35)]
    [InlineData("local module = [[l0.DependencyControl]]\nrequire(module)", AutomationCompatibility.Aegisub35)]
    [InlineData("require 'aegisub.lfs'", AutomationCompatibility.Aegisub35)]
    [InlineData("export script_compatibility = 'yoake-native'", AutomationCompatibility.YoakeNative)]
    [InlineData("script_min_aegisub_version = '3.6.1'", AutomationCompatibility.Aegisub35)]
    [InlineData("--[=[require('l0.DependencyControl')]=]\nlocal hint = \"require('l0.DependencyControl')\"", AutomationCompatibility.Aegisub322)]
    [InlineData("print('l0.DependencyControl')\nother.require('l0.DependencyControl')", AutomationCompatibility.Aegisub322)]
    [InlineData("if yoake and yoake.menu then yoake.menu.set_style({background = '#240000'}) end", AutomationCompatibility.Aegisub322)]
    public void ClassifiesImportsAndMetadataWithoutReadingCommentsAsCode(string source, AutomationCompatibility expected) =>
        Assert.Equal(expected, AutomationCompatibilityClassifier.Classify(source, false));

    [Fact]
    public void ExplicitOverridesTakePrecedenceOverMetadataAndInstallationRoot()
    {
        Assert.Equal(AutomationCompatibility.Aegisub35, AutomationCompatibilityClassifier.Classify("", true));
        Assert.Equal(AutomationCompatibility.Aegisub322, AutomationCompatibilityClassifier.Classify("script_compatibility = '3.2.2'", true));
        Assert.Equal(AutomationCompatibility.YoakeNative, AutomationCompatibilityClassifier.Classify(
            "require('l0.DependencyControl')", true, AutomationCompatibility.YoakeNative));
    }

    [Fact]
    public void SharedReaderResolvesThemesStatesAndScopedOverlays()
    {
        using var source = JsonDocument.Parse("""
        {
          "style": {
            "background":{"type":"radial-gradient","colors":["#263528",{"color":"#1B2920","offset":0.8}]},
            "padding":{"left":1000,"right":92},
            "hover":{"foreground":"#FFFFFF","padding":{"right":0}},
            "dark":{"dialog":{"background":"#222222"}}
          },
          "submenus": {"Timing":{"foreground":"#EAFAAA","submenu":{"width":36,"divider":"#55FF88"}}},
          "macros": {"Timing/Apply":{"submenu":{"arrow_color":"#ABDEEF"},"light":{"foreground":"#000000"}}}
        }
        """);
        var appearance = new AutomationAppearanceReader(new(), []).Read(source.RootElement);
        var styles = appearance.ForEntry("Timing/Apply", false).ToArray();
        Assert.Equal(3, styles.Length);
        var result = styles.Aggregate(new AutomationVisual(), (lower, style) => style.Resolve(AutomationVisualState.Hover, true).Over(lower));
        Assert.Equal("#000000", result.Foreground);
        Assert.Equal(AutomationPaintKind.Radial, result.Background?.Kind);
        Assert.Equal(new AutomationPadding(192, 0, 92, 0), result.Padding);
        Assert.Equal(36, result.Submenu?.Width);
        Assert.Equal("#55FF88", result.Submenu?.Divider);
        Assert.Equal("#ABDEEF", result.Submenu?.ArrowColor);
        Assert.Equal("#222222", appearance.Style!.ResolveDialog(false)?.Background);
        Assert.Null(appearance.Style.ResolveDialog(true));
    }

    [Fact]
    public void SvgResourcesAreBoundedCachedAndRestrictedToSvgGeometry()
    {
        var cache = new AutomationArtworkCache();
        const string icon = "<svg xmlns='http://www.w3.org/2000/svg' viewBox='0 0 24 24'><g transform='translate(1 2) scale(.9)'><circle cx='11' cy='11' r='8' fill='#246'/></g></svg>";
        var parsed = cache.Parse(icon);
        Assert.Same(parsed, cache.Parse(icon));
        Assert.Equal(24, parsed.Width);
        Assert.Equal(1, Assert.Single(parsed.Shapes).TranslateX);
        Assert.Throws<XmlException>(() => cache.Parse("<!DOCTYPE svg [<!ENTITY xxe SYSTEM 'file:///test'>]><svg>&xxe;</svg>"));
        Assert.Throws<FormatException>(() => cache.Parse("<svg><image href='https://example.org/a.svg'/></svg>"));
        Assert.Throws<FormatException>(() => cache.Parse("<svg><path fill='url(https://example.org/a.svg)' d='M0 0H5V6Z'/></svg>"));
        Assert.Throws<FormatException>(() => cache.Parse("<svg><circle cx='9000' r='1'/></svg>"));
        Assert.Throws<FormatException>(() => cache.Parse(new string(' ', 32769)));
        Assert.Throws<FormatException>(() => cache.Load("../outside.svg", []));
        Assert.Throws<FormatException>(() => cache.Load("C:/outside.svg", []));
    }

    [Fact]
    public void ExternalSkinsUseMetadataAndRejectAmbiguousAndInvalidDefinitions()
    {
        var root = Path.Combine(Path.GetTempPath(), "yoake-skins-" + Guid.NewGuid().ToString("N"));
        var bundled = Path.Combine(root, "bundled");
        var user = Path.Combine(root, "user");
        Directory.CreateDirectory(bundled);
        Directory.CreateDirectory(user);
        try
        {
            File.WriteAllText(Path.Combine(user, "mark.svg"), "<svg><rect width='24' height='24' fill='#C00'/></svg>");
            File.WriteAllText(Path.Combine(bundled, "pack.json"), """
            {"id":"bundle","targets":[{"package_id":"pkg.tools"},{"name":"Other","author":"Example"}],
             "style":{"background":"#570000"}}
            """);
            File.WriteAllText(Path.Combine(user, "chosen.json"), """
            {"id":"chosen","target":{"package_id":"pkg.tools"},"style":{"icon":{"file":"mark.svg"},"dialog":{"background":"#112233"}}}
            """);
            File.WriteAllText(Path.Combine(user, "invalid.json"), """
            {"id":"bad","target":{"package_id":"pkg.tools"},"style":{"icon":{"file":"missing.svg"}}}
            """);
            List<string> diagnostics = [];
            var library = new AutomationSkinLibrary();
            var skins = library.Load(bundled, user, [], diagnostics.Add, CancellationToken.None);
            Assert.Equal(new[] { "chosen", "bundle" }, skins.Select(skin => skin.Id));
            Assert.Contains(diagnostics, message => message.Contains("missing.svg", StringComparison.Ordinal));
            using var first = new TestScript(Path.Combine(root, "new-name.lua"), new("Renamed", "", "Example", "4") { PackageId = "pkg.tools" });
            using var duplicate = new TestScript(Path.Combine(root, "copy.lua"), first.Metadata);
            using var other = new TestScript(Path.Combine(root, "other.moon"), new("Other", "", "Example", "1"));
            var resolved = AutomationSkinLibrary.Match(skins, [first, other]);
            Assert.Equal(new[] { "chosen", "bundle" }, resolved[first].Select(skin => skin.Id));
            Assert.Equal("#112233", resolved[first][0].Appearance.Style?.Dialog?.Background);
            Assert.Single(resolved[other]);
            Assert.False(AutomationSkinLibrary.Match(skins, [first, duplicate], diagnostics.Add).ContainsKey(first));
            Assert.Contains(diagnostics, message => message.Contains("more than one script", StringComparison.Ordinal));
            Assert.Equal(AutomationScriptIdentity.For(first), AutomationScriptIdentity.For(duplicate));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public void WorkspaceRoundTripRetainsGroupAndMissingEntriesAndAppendsNewScripts()
    {
        var temporary = Path.Combine(Path.GetTempPath(), "yoake-layout-" + Guid.NewGuid().ToString("N"));
        try
        {
            var a = new AutomationLayoutEntry("a", "Alpha", AutomationLayoutKind.Macro, Author: "One");
            var b = new AutomationLayoutEntry("b", "Bravo", AutomationLayoutKind.Macro, Author: "Two");
            var c = new AutomationLayoutEntry("c", "Aardvark", AutomationLayoutKind.Macro);
            var parent = new AutomationLayoutEntry("s", "Script submenu", AutomationLayoutKind.ScriptSubmenu);
            var action = new AutomationLayoutEntry("x", "Nested action", AutomationLayoutKind.Macro, ScriptParent: parent.Id);
            var draft = new AutomationLayoutDraft(new(), [a, b, parent, action]);
            var group = draft.AddGroup("Timing")!;
            var separator = draft.AddSeparator(group)!;
            Assert.True(draft.Move(b, group, separator));
            Assert.True(draft.Move(parent, group));
            Assert.False(draft.Move(action, group));
            draft.RenameGroup(group, "Karaoke");
            var store = new SettingsStore(Path.Combine(temporary, "settings.json"));
            store.Save(new AppSettings { AutomationWorkspace = new() { Layout = draft.Layout, Compact = true } });
            var saved = store.Load().AutomationWorkspace!;
            Assert.True(saved.Compact);
            Assert.Equal("Karaoke", Assert.Single(saved.Layout.Groups!).Name);
            Assert.Equal(c, saved.Layout.Arrange([a, c, parent, action]).Last().Entry);
            var updated = new AutomationLayoutDraft(saved.Layout, [a, c, parent, action]);
            Assert.Equal(group, updated.Layout.Arrange([a, b, c, parent, action]).Single(row => row.Entry == b).Parent);
            updated.Remove(group);
            Assert.Equal("", updated.Layout.Arrange([a, b, c, parent, action]).Single(row => row.Entry == b).Parent);
            Assert.Equal(parent.Id, updated.Arrange().Single(row => row.Entry == action).Parent);
            updated.Reset();
            Assert.Equal(c, updated.Arrange().First().Entry);
        }
        finally { Directory.Delete(temporary, recursive: true); }
    }

    private sealed class TestScript(string path, AutomationScriptMetadata metadata) : IAutomationScript
    {
        public string Path => path;
        public AutomationScriptMetadata Metadata => metadata;
        public IReadOnlyList<AutomationMacro> Macros => [];
        public IReadOnlyList<AutomationExportFilter> Filters => [];
        public ValueTask<AutomationMacroResult> RunAsync(int macroIndex, AutomationInvocation invocation, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
        public ValueTask<AutomationValidation> ValidateAsync(int macroIndex, AutomationInvocation invocation, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
        public void Dispose() { }
    }
}
