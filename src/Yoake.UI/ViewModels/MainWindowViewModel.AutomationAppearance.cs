using Yoake.Core.Automation;

namespace Yoake.UI.ViewModels;

public sealed record AutomationCompatibilityChoice(AutomationScriptItem Script, AutomationCompatibility? Override);
public sealed record AutomationSkinChoice(AutomationScriptItem Script, string? SkinId);
public sealed record AutomationAppearanceOptions(bool Embedded, bool External, bool Decorations, bool Compact);

internal sealed record AutomationPaletteEntry(AutomationLayoutEntry Layout, IAutomationScript Script, string ScriptPath,
    AutomationMenuEntry? Macro, AutomationAppearance? Embedded, AutomationAppearance? External);

public sealed partial class MainWindowViewModel
{
    private static readonly AutomationWorkspacePreferences DefaultAutomationPreferences = new();
    private readonly AutomationSkinLibrary _automationSkins = new();
    private IReadOnlyList<AutomationExternalSkin> _externalSkins = [];
    private IAutomationScript[] _skinScripts = [];
    private IReadOnlyDictionary<IAutomationScript, IReadOnlyList<AutomationExternalSkin>> _skinMatches =
        new Dictionary<IAutomationScript, IReadOnlyList<AutomationExternalSkin>>();
    private readonly HashSet<string> _skinWarnings = new(StringComparer.Ordinal);
    private long _skinLoadGeneration;
    public AutomationWorkspacePreferences AutomationPreferences => _settings.AutomationWorkspace ?? DefaultAutomationPreferences;
    public string AutomationAppearanceDirectory => Path.Combine(AutomationUserDirectory, "appearances");
    internal long AutomationAppearanceRevision { get; private set; }
    internal IReadOnlyList<AutomationExternalSkin> BundledAutomationSkins => _externalSkins.Where(skin => skin.Bundled).ToArray();
    public bool IsAutomationScanning => _automationScanning;

    internal void ReportAutomationAppearanceError(string path, Exception error)
    {
        var message = $"Appearance for '{path}': {error.Message}";
        if (_skinWarnings.Count < 256 && _skinWarnings.Add(message)) LogAppearance(message);
    }

    private void LogAppearance(string message)
    {
        try { _automationLog.Info(message); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private async Task ReloadAutomationSkinsAsync(CancellationToken token)
    {
        var generation = ++_skinLoadGeneration;
        var resolver = new AutomationPathResolver(Path.Combine(AppContext.BaseDirectory, "context.lua"), [], AutomationTokens(null));
        var includes = AutomationIncludeDirectories.Select(resolver.DecodePath)
            .Concat([resolver.DecodePath("?user/automation-3.5-above/include"), resolver.DecodePath("?data/automation-3.5-above/include")])
            .Where(Path.IsPathFullyQualified).ToArray();
        var diagnostics = _automationDiagnosticsEnabled ? new AutomationDiagnostics() : null;
        using var measurement = diagnostics?.Measure("appearance.prepare_external");
        var candidates = await Task.Run(() => _automationSkins.Load(Path.Combine(AutomationBaseDirectory, "appearances"),
            AutomationAppearanceDirectory, includes, LogAppearance, token), token);
        if (_disposed || token.IsCancellationRequested || generation != _skinLoadGeneration) return;
        _externalSkins = candidates;
        AutomationAppearanceRevision++;
        _skinScripts = [];
        _skinMatches = new Dictionary<IAutomationScript, IReadOnlyList<AutomationExternalSkin>>();
        _skinWarnings.Clear();
        measurement?.Dispose();
        if (diagnostics is not null) LogAppearance(diagnostics.Report());
        OnPropertyChanged(nameof(AutomationScripts));
        OnPropertyChanged(nameof(AutomationMacros));
    }

    private void SaveAutomationPreferences(AutomationWorkspacePreferences preferences)
    {
        var settings = _settings with { AutomationWorkspace = preferences.Normalize() };
        _settingsStore.Save(settings);
        _settings = settings;
        OnPropertyChanged(nameof(AutomationPreferences));
        OnPropertyChanged(nameof(AutomationScripts));
        OnPropertyChanged(nameof(AutomationMacros));
    }

    public AutomationCompatibility? CompatibilityOverride(AutomationScriptItem item) =>
        AutomationPreferences.CompatibilityOverrides.TryGetValue(AutomationScriptIdentity.ForPath(item.Path), out var value) ? value : null;

    public string? SelectedAutomationSkin(AutomationScriptItem item) => item.Script is { } script
        ? AutomationPreferences.SkinSelections.GetValueOrDefault(PresentationIdentity(script)) : null;

    private string PresentationIdentity(IAutomationScript script)
    {
        var identity = AutomationScriptIdentity.For(script);
        return AutomationScripts.Any(item => item.Script is { } another && !string.Equals(another.Path, script.Path, StringComparison.OrdinalIgnoreCase)
            && AutomationScriptIdentity.For(another) == identity) ? AutomationScriptIdentity.ForPath(script.Path) : identity;
    }

    public IReadOnlyList<AutomationExternalSkin> AvailableAutomationSkins(AutomationScriptItem item) =>
        item.Script is { } script ? AvailableAutomationSkins(script) : [];

    private IReadOnlyList<AutomationExternalSkin> AvailableAutomationSkins(IAutomationScript script)
    {
        var visible = AutomationScripts.Select(item => item.Script).OfType<IAutomationScript>().ToArray();
        if (!_skinScripts.SequenceEqual(visible, ReferenceEqualityComparer.Instance))
        {
            _skinScripts = visible;
            _skinMatches = AutomationSkinLibrary.Match(_externalSkins, visible, message =>
            {
                if (_skinWarnings.Count < 256 && _skinWarnings.Add(message)) LogAppearance(message);
            });
        }
        return _skinMatches.GetValueOrDefault(script) ?? [];
    }

    private (AutomationAppearance? Embedded, AutomationExternalSkin? External) GetAutomationAppearance(IAutomationScript script)
    {
        var preferences = AutomationPreferences;
        var selection = preferences.SkinSelections.GetValueOrDefault(PresentationIdentity(script));
        if (selection == "") return (null, null);
        var candidates = preferences.ExternalSkins ? AvailableAutomationSkins(script) : [];
        return (preferences.EmbeddedSkins ? script.Appearance : null,
            selection is null ? candidates.FirstOrDefault() : candidates.FirstOrDefault(skin => skin.Id == selection));
    }

    private AutomationDialogAppearance? GetAutomationDialogAppearance(IAutomationScript script, string path)
    {
        var (embedded, external) = GetAutomationAppearance(script);
        var light = Resolve(true);
        var dark = Resolve(false);
        return light is null && dark is null ? null : new(light, dark);

        AutomationDialogColors? Resolve(bool isLight)
        {
            AutomationDialogColors? colors = null;
            foreach (var appearance in new[] { embedded, external?.Appearance })
                if (appearance is not null)
                    foreach (var style in appearance.ForEntry(path, false))
                        if (style.ResolveDialog(isLight) is { } overlay) colors = overlay.Over(colors);
            return colors;
        }
    }

    internal IReadOnlyList<AutomationPaletteEntry> BuildAutomationPalette(IReadOnlyList<AutomationMenuEntry> macros)
    {
        var scripts = macros.Select(macro => macro.Script).Distinct<IAutomationScript>(ReferenceEqualityComparer.Instance);
        var settings = scripts.ToDictionary(script => script, script => (Id: PresentationIdentity(script), Style: GetAutomationAppearance(script)),
            (IEqualityComparer<IAutomationScript>)ReferenceEqualityComparer.Instance);
        var result = new Dictionary<string, AutomationPaletteEntry>(StringComparer.Ordinal);
        foreach (var macro in macros)
        {
            var (id, (embedded, external)) = settings[macro.Script];
            var parent = "";
            for (var i = macro.Name.IndexOf('/'); i >= 0; i = macro.Name.IndexOf('/', i + 1))
            {
                var path = macro.Name[..i];
                var name = path[(path.LastIndexOf('/') + 1)..];
                // Identically named script-defined submenus share their existing menu path.
                var submenuId = AutomationScriptIdentity.Key("submenu", path);
                result.TryAdd(submenuId, Make(submenuId, name, path, AutomationLayoutKind.ScriptSubmenu, null, parent));
                parent = submenuId;
            }
            var macroId = AutomationScriptIdentity.Key("macro", id, macro.Name);
            var label = macro.Name[(macro.Name.LastIndexOf('/') + 1)..];
            result.TryAdd(macroId, Make(macroId, label, macro.Name, AutomationLayoutKind.Macro, macro, parent));

            AutomationPaletteEntry Make(string key, string text, string scriptPath, AutomationLayoutKind kind, AutomationMenuEntry? command, string scriptParent) =>
                new(new(key, text, kind, scriptParent, macro.Script.Metadata.Author, macro.Script.Compatibility), macro.Script, scriptPath,
                    command, embedded, external?.Appearance);
        }
        return result.Values.ToArray();
    }
}
