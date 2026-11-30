using System.Xml;
using System.Xml.Schema;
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
    public void XmlResolvesThemesStatesScopedOverlaysAndInlineArtwork()
    {
        var appearance = ReadXml("""
        <skin id="test.timing">
            <target package_id="test.timing"/>
            <style edge_highlight="#22FFFFFF">
                <background type="radial-gradient">
                    <stop color="#263528"/>
                    <stop color="#1B2920" offset="0.8"/>
                </background>
                <border colors="#112233 #445566" width="1.5" angle="45"/>
                <highlight color="#338899FF"/>
                <geometry type="chamfer" top_left="6" bottom_right="4"/>
                <padding left="1000" right="92"/>
                <glow color="#AA33CC" radius="2" x="-1" y="1"/>
                <background_art width="72" height="20" fit="tile" anchor="left">
                    <!-- An ordinary SVG element with its own namespace. -->
                    <svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 24 24">
                        <circle cx="12" cy="12" r="6" fill="#89ABCD"/>
                    </svg>
                </background_art>
                <icon>
                    <svg viewBox="0 0 16 16"><circle cx="8" cy="8" r="6"/></svg>
                </icon>
                <normal background="#010101"/>
                <hover foreground="#FFFFFF"><padding right="0"/></hover>
                <pressed background="#888888"/>
                <focused><border color="#99CCDD"/></focused>
                <disabled foreground="#888899"/>
                <open><submenu background="#112233"/></open>
                <dark><dialog background="#222222" input="#010203" accent="#654321"/></dark>
            </style>
            <submenu path="Timing" foreground="#EAFAAA">
                <submenu width="36" divider="#55FF88" slant="4" inset="1">
                    <background type="linear-gradient" colors="#111111 #333333"/>
                    <decoration fit="stretch" anchor="center">
                        <svg viewBox="0 0 24 24"><rect width="24" height="24"/></svg>
                    </decoration>
                </submenu>
            </submenu>
            <macro name="Timing/Apply">
                <submenu arrow_color="#ABDEEF"/>
                <light foreground="#000000"><hover foreground="#010203"/></light>
            </macro>
        </skin>
        """);
        var styles = appearance.ForEntry("Timing/Apply", false).ToArray();
        Assert.Equal(3, styles.Length);
        var result = styles.Aggregate(new AutomationVisual(), (lower, style) => style.Resolve(AutomationVisualState.Hover, true).Over(lower));
        Assert.Equal("#010203", result.Foreground);
        Assert.Equal("#010101", Assert.Single(result.Background!.Stops).Color);
        Assert.Equal(new AutomationPadding(192, 0, 92, 0), result.Padding);
        Assert.Equal(36, result.Submenu?.Width);
        Assert.Equal("#55FF88", result.Submenu?.Divider);
        Assert.Equal("#ABDEEF", result.Submenu?.ArrowColor);
        Assert.Equal(AutomationPaintKind.Linear, result.Submenu?.Background?.Kind);
        Assert.Equal(AutomationArtworkFit.Stretch, result.Submenu?.Decoration?.Fit);
        Assert.Equal(AutomationArtworkFit.Tile, result.BackgroundArt?.Fit);
        Assert.Equal(AutomationArtworkAnchor.Left, result.BackgroundArt?.Anchor);
        Assert.Equal(1.5, result.Border?.Width);
        Assert.Equal(45, result.Border?.Paint.Angle);
        Assert.Equal(new AutomationCorners(true, 6, 0, 4, 0), result.Corners);
        Assert.Equal(new AutomationShadow("#AA33CC", 2, -1, 1), result.Shadow);
        Assert.Equal(16, result.Icon!.Svg!.Width);
        Assert.Single(result.BackgroundArt!.Svg!.Shapes);
        Assert.Equal(6, appearance.Style!.States!.Count + 1); // Five interaction overlays and the normal visual.
        Assert.Equal("#222222", appearance.Style!.ResolveDialog(false)?.Background);
        Assert.Null(appearance.Style.ResolveDialog(true));

        var radial = ReadXml("""
            <skin id="test.radial">
                <target package_id="test.radial"/>
                <style><background type="radial-gradient"><stop color="#263528"/><stop color="#1B2920" offset="0.8"/></background></style>
            </skin>
            """).Style!.Normal.Background!;
        Assert.Equal(AutomationPaintKind.Radial, radial.Kind);
        Assert.Equal(new[] { new AutomationColorStop("#263528", 0), new AutomationColorStop("#1B2920", .8) }, radial.Stops);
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
            File.WriteAllText(Path.Combine(bundled, "pack.xml"), """
            <skin id="bundle">
                <target package_id="pkg.tools"/>
                <target name="Other" author="Example"/>
                <style background="#570000"/>
            </skin>
            """);
            File.WriteAllText(Path.Combine(user, "chosen.xml"), """
            <skin id="chosen" xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance"
                  xsi:noNamespaceSchemaLocation="https://example.org/schema-must-not-load.xsd">
                <target package_id="pkg.tools"/>
                <style><icon file="mark.svg"/><dialog background="#112233"/></style>
            </skin>
            """);
            File.WriteAllText(Path.Combine(user, "invalid.xml"), """
            <skin id="bad"><target package_id="pkg.tools"/><style><icon file="missing.svg"/></style></skin>
            """);
            File.WriteAllText(Path.Combine(user, "obsolete.json"), """
            {"id":"obsolete","target":{"package_id":"pkg.tools"},"style":{"background":"#660000"}}
            """);
            List<string> diagnostics = [];
            var library = new AutomationSkinLibrary();
            var skins = library.Load(bundled, user, [], diagnostics.Add, CancellationToken.None);
            Assert.Equal(new[] { "chosen", "bundle" }, skins.Select(skin => skin.Id));
            Assert.Contains("missing.svg", Assert.Single(diagnostics), StringComparison.Ordinal);
            Assert.Same(skins[0].Appearance.Style!.Normal.Icon!.Svg,
                library.Load(bundled, user, [], _ => { }, CancellationToken.None)[0].Appearance.Style!.Normal.Icon!.Svg);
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

    [Theory]
    [InlineData("<!DOCTYPE skin [<!ENTITY test SYSTEM 'file:///secret'>]><skin id='test'><target package_id='test'/><style>&test;</style></skin>")]
    [InlineData("<skin id='test'><target package_id='test'/><style><icon><svg><image href='https://example.org/image.svg'/></svg></icon></style></skin>")]
    [InlineData("<skin id='test'><target package_id='test'/><style><icon file='../../icon.svg'/></style></skin>")]
    [InlineData("<skin id='test'><target package_id='test'/><style><icon file='mark.svg'><svg/></icon></style></skin>")]
    [InlineData("<skin id='test'><target package_id='test'/><style background='#000000'><background color='#ffffff'/></style></skin>")]
    [InlineData("<skin id='test'><target package_id='test'/><style><border width='NaN'/></style></skin>")]
    [InlineData("<skin id='test'><target scope='global' package_id='test'/><style/></skin>")]
    [InlineData("<skin id='test'><target scope='global'/><target package_id='test'/><style/></skin>")]
    [InlineData("<skin id='test'><target scope='global'/><target scope='global'/><style/></skin>")]
    [InlineData("<skin id='test'><target scope='unknown'/><style/></skin>")]
    public void XmlRejectsUnsafeAndConflictingDefinitions(string xml)
    {
        var root = Path.Combine(Path.GetTempPath(), "yoake-skin-reject-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            File.WriteAllText(Path.Combine(root, "invalid.xml"), xml);
            List<string> diagnostics = [];
            Assert.Empty(new AutomationSkinLibrary().Load(root, root, [], diagnostics.Add, CancellationToken.None));
            Assert.Contains("invalid.xml", Assert.Single(diagnostics), StringComparison.Ordinal);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public void BundledSkinXmlValidatesAgainstTheShippedSchemaAndLoads()
    {
        var root = Path.Combine(AppContext.BaseDirectory, "AutomationSkins");
        var skins = Path.Combine(root, "appearances");
        var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, ValidationType = ValidationType.Schema };
        settings.Schemas.XmlResolver = null;
        settings.Schemas.Add(null, Path.Combine(root, "appearance.xsd"));
        foreach (var path in Directory.EnumerateFiles(skins, "*.xml"))
        {
            using var reader = XmlReader.Create(path, settings);
            while (reader.Read()) { }
        }

        var result = new AutomationSkinLibrary().Load(skins, skins, [], message => throw new FormatException(message), CancellationToken.None);
        Assert.Equal(new[] { "yoake.acoustic-signature", "yoake.emerald-alchemy", "yoake.hex-engine", "yoake.unified-dawn" }, result.Select(skin => skin.Id));
        Assert.All(result.Where(skin => !skin.IsGlobal), skin =>
        {
            var style = Assert.IsType<AutomationStyle>(skin.Appearance.Style);
            Assert.NotNull(style.Normal.Icon?.Svg);
            Assert.NotNull(style.Normal.Decoration?.Svg);
            Assert.NotNull(style.Dialog);
            Assert.NotEqual(style.Normal.Background, style.Resolve(AutomationVisualState.Hover, false).Background);
        });
        var global = Assert.Single(result.Where(skin => skin.IsGlobal));
        var globalStyle = Assert.IsType<AutomationStyle>(global.Appearance.Style);
        Assert.NotNull(globalStyle.Normal.Icon?.Svg);
        Assert.Equal(AutomationCorners.Uniform(4), globalStyle.Normal.Corners);
        Assert.Equal("#222E37", globalStyle.Dialog?.Background);
    }

    [Fact]
    public void GlobalSelectionUsesStableIdAndDoesNotJoinScriptMatches()
    {
        var root = Path.Combine(Path.GetTempPath(), "yoake-global-skin-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var original = Path.Combine(root, "installed.xml");
            var renamed = Path.Combine(root, "renamed.xml");
            File.WriteAllText(original, """
                <skin id="stable-id"><target scope="global"/><style foreground="#FFFFFF"/></skin>
                """);
            File.WriteAllText(Path.Combine(root, "script.xml"), """
                <skin id="script"><target package_id="pkg.tools"/><style foreground="#CCCCCC"/></skin>
                """);
            using var script = new TestScript(Path.Combine(root, "tools.lua"), new("Tools", "", "Author", "1") { PackageId = "pkg.tools" });
            var library = new AutomationSkinLibrary();
            IReadOnlyList<AutomationExternalSkin> Load() => library.Load(root, root, [], _ => { }, CancellationToken.None);
            var preferences = new AutomationGlobalSkinPreferences(AutomationGlobalSkinMode.OverrideAll, "stable-id", true);
            var store = new SettingsStore(Path.Combine(root, "settings.json"));
            store.Save(new AppSettings { AutomationWorkspace = new() { GlobalSkin = preferences } });
            var saved = store.Load().AutomationWorkspace!.GlobalSkin;
            Assert.Equal(preferences, saved);

            var skins = Load();
            Assert.Equal("script", Assert.Single(AutomationSkinLibrary.Match(skins, [script])[script]).Id);
            Assert.Same(Assert.Single(skins.Where(skin => skin.IsGlobal)).Appearance, saved.Select(script, null, null, skins, dialog: false));
            File.Move(original, renamed);
            Assert.NotNull(saved.Select(script, null, null, Load(), dialog: true));
            File.WriteAllText(renamed, "<skin");
            Assert.Null(saved.Select(script, null, null, Load(), dialog: false));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public void GlobalModesHonorApplicableScopesAndDialogOptIn()
    {
        var root = Path.Combine(AppContext.BaseDirectory, "AutomationSkins", "appearances");
        var skins = new AutomationSkinLibrary().Load(root, root, [], _ => { }, CancellationToken.None);
        var global = Assert.Single(skins.Where(skin => skin.IsGlobal));
        using var script = new TestScript("tools.lua", new("Tools", "", "Author", "1"), [new(0, "Timing/Apply", "", false, false)]);
        var custom = new AutomationStyle(new()) { Dialog = new(Background: "#000000") };
        var submenu = AutomationAppearance.Empty with { Submenus = new Dictionary<string, AutomationStyle> { ["Timing"] = custom } };
        var unrelated = AutomationAppearance.Empty with { Macros = new Dictionary<string, AutomationStyle> { ["Other"] = custom } };
        var enabled = new AutomationGlobalSkinPreferences(AutomationGlobalSkinMode.OverrideAll, global.Id);
        Assert.Null((enabled with { Mode = AutomationGlobalSkinMode.Disabled }).Select(script, submenu, submenu, skins, dialog: false));
        Assert.Same(global.Appearance, enabled.Select(script, submenu, submenu, skins, dialog: false));
        Assert.Null(enabled.Select(script, submenu, submenu, skins, dialog: true));
        Assert.Same(global.Appearance, (enabled with { ApplyToDialogs = true }).Select(script, submenu, submenu, skins, dialog: true));
        var fill = enabled with { Mode = AutomationGlobalSkinMode.UnskinnedOnly };
        Assert.Null(fill.Select(script, submenu, null, skins, dialog: false));
        Assert.Null(fill.Select(script, null, submenu, skins, dialog: false));
        Assert.Same(global.Appearance, fill.Select(script, unrelated, AutomationAppearance.Empty, skins, dialog: false));
        Assert.Same(global.Appearance, fill.Select(script, null, null, skins, dialog: false));
    }

    private static AutomationAppearance ReadXml(string xml)
    {
        var root = Path.Combine(Path.GetTempPath(), "yoake-skin-read-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            File.WriteAllText(Path.Combine(root, "skin.xml"), xml);
            return Assert.Single(new AutomationSkinLibrary().Load(root, root, [],
                message => throw new FormatException(message), CancellationToken.None)).Appearance;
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

    private sealed class TestScript(string path, AutomationScriptMetadata metadata, IReadOnlyList<AutomationMacro>? macros = null) : IAutomationScript
    {
        public string Path => path;
        public AutomationScriptMetadata Metadata => metadata;
        public IReadOnlyList<AutomationMacro> Macros => macros ?? [];
        public IReadOnlyList<AutomationExportFilter> Filters => [];
        public ValueTask<AutomationMacroResult> RunAsync(int macroIndex, AutomationInvocation invocation, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
        public ValueTask<AutomationValidation> ValidateAsync(int macroIndex, AutomationInvocation invocation, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
        public void Dispose() { }
    }
}
