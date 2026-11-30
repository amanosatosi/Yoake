using Avalonia.Threading;
using Yoake.Core.Automation;

namespace Yoake.UI.ViewModels;

public sealed record AutomationCompatibilityChoice(AutomationScriptItem Script, AutomationCompatibility? Override);
public sealed record AutomationSkinChoice(AutomationScriptItem Script, string? SkinId);
public sealed record AutomationAppearanceOptions(bool Embedded, bool External, bool Decorations, bool Compact);

internal sealed record AutomationPaletteEntry(AutomationLayoutEntry Layout, IAutomationScript Script, string ScriptPath,
    AutomationMenuEntry? Macro, AutomationAppearance? Embedded, AutomationAppearance? External, AutomationAppearance? Global);

public sealed partial class MainWindowViewModel
{
    private static readonly AutomationWorkspacePreferences DefaultAutomationPreferences = new();
    private readonly AutomationSkinLibrary _automationSkins = new();
    private IReadOnlyList<AutomationExternalSkin> _externalSkins = [];
    public IReadOnlyList<AutomationExternalSkin> GlobalAutomationSkins { get; private set; } = [];
    private IAutomationScript[] _skinScripts = [];
    private IReadOnlyDictionary<IAutomationScript, IReadOnlyList<AutomationExternalSkin>> _skinMatches =
        new Dictionary<IAutomationScript, IReadOnlyList<AutomationExternalSkin>>();
    private readonly HashSet<string> _skinWarnings = new(StringComparer.Ordinal);
    private CancellationTokenSource? _skinReload;
    private FileSystemWatcher[]? _skinWatchers;
    private DispatcherTimer? _skinDebounce;
    private int _skinEventPending;
    public AutomationWorkspacePreferences AutomationPreferences => _settings.AutomationWorkspace ?? DefaultAutomationPreferences;
    public string AutomationAppearanceDirectory => Path.Combine(AutomationUserDirectory, "appearances");
    internal long AutomationAppearanceRevision { get; private set; }
    internal IReadOnlyList<AutomationExternalSkin> BundledAutomationSkins => _externalSkins.Where(skin => skin.Bundled && !skin.IsGlobal).ToArray();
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
        if (_disposed) return;
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(token, _automationLifetime.Token);
        _skinReload?.Cancel();
        _skinReload = cancellation;
        var installed = Path.Combine(AutomationBaseDirectory, "appearances");
        var user = AutomationAppearanceDirectory;
        var resolver = new AutomationPathResolver(Path.Combine(AppContext.BaseDirectory, "context.lua"), [], AutomationTokens(null));
        var includes = AutomationIncludeDirectories.Select(resolver.DecodePath)
            .Concat([resolver.DecodePath("?user/automation-3.5-above/include"), resolver.DecodePath("?data/automation-3.5-above/include")])
            .Where(Path.IsPathFullyQualified).ToArray();
        var diagnostics = _automationDiagnosticsEnabled ? new AutomationDiagnostics() : null;
        try
        {
            await EnsureAutomationSkinWatchersAsync(installed, user);
            IReadOnlyList<AutomationExternalSkin> candidates;
            using (diagnostics?.Measure("appearance.prepare_external"))
                candidates = await Task.Run(() => _automationSkins.Load(installed, user, includes, LogAppearance, cancellation.Token), cancellation.Token);
            if (_disposed || cancellation.IsCancellationRequested) return;
            _externalSkins = candidates;
            GlobalAutomationSkins = candidates.Where(skin => skin.IsGlobal).DistinctBy(skin => skin.Id, StringComparer.Ordinal)
                .OrderBy(skin => skin.Name, StringComparer.CurrentCultureIgnoreCase).ThenBy(skin => skin.Id, StringComparer.Ordinal).ToArray();
            AutomationAppearanceRevision++;
            _skinScripts = [];
            _skinMatches = new Dictionary<IAutomationScript, IReadOnlyList<AutomationExternalSkin>>();
            _skinWarnings.Clear();
            if (diagnostics is not null) LogAppearance(diagnostics.Report());
            OnPropertyChanged(nameof(GlobalAutomationSkins));
            OnPropertyChanged(nameof(AutomationScripts));
            OnPropertyChanged(nameof(AutomationMacros));
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested && !token.IsCancellationRequested) { }
        finally { if (ReferenceEquals(_skinReload, cancellation)) _skinReload = null; }
    }

    private async Task EnsureAutomationSkinWatchersAsync(string installed, string user)
    {
        if (_skinWatchers is not null) return;
        _skinWatchers = [];
        var watchers = await Task.Run(() =>
        {
            List<FileSystemWatcher> active = [];
            var comparison = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
            foreach (var directory in new[] { user, installed }.Distinct(comparison))
            {
                FileSystemWatcher? watcher = null;
                try
                {
                    if (comparison.Equals(directory, user)) Directory.CreateDirectory(directory);
                    var parent = Path.GetDirectoryName(directory)!;
                    if (!Directory.Exists(parent)) continue;
                    var prefix = directory + Path.DirectorySeparatorChar;
                    var caseRule = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
                    watcher = new FileSystemWatcher(parent)
                    {
                        IncludeSubdirectories = true,
                        NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size
                    };
                    watcher.Created += Changed;
                    watcher.Deleted += Changed;
                    watcher.Changed += Changed;
                    watcher.Renamed += (_, change) =>
                    {
                        if (Contains(change.FullPath) || Contains(change.OldFullPath)) QueueAutomationSkinRefresh();
                    };
                    watcher.Error += (_, _) => QueueAutomationSkinRefresh();
                    watcher.EnableRaisingEvents = true;
                    active.Add(watcher);

                    bool Contains(string path) => path.Equals(directory, caseRule) || path.StartsWith(prefix, caseRule);
                    void Changed(object _, FileSystemEventArgs change)
                    {
                        if (!Contains(change.FullPath)) return;
                        if (change.ChangeType == WatcherChangeTypes.Changed &&
                            !change.FullPath.EndsWith(".xml", caseRule) && !change.FullPath.EndsWith(".svg", caseRule)) return;
                        QueueAutomationSkinRefresh();
                    }
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException
                    or System.ComponentModel.Win32Exception or PlatformNotSupportedException)
                {
                    watcher?.Dispose();
                    LogAppearance($"Could not watch appearance directory '{directory}': {error.Message}");
                }
            }
            return active.ToArray();
        });
        if (_disposed)
        {
            foreach (var watcher in watchers) watcher.Dispose();
        }
        else _skinWatchers = watchers;
    }

    private void QueueAutomationSkinRefresh()
    {
        if (Interlocked.Exchange(ref _skinEventPending, 1) != 0) return;
        Dispatcher.UIThread.Post(() =>
        {
            Interlocked.Exchange(ref _skinEventPending, 0);
            if (_disposed) return;
            if (_skinDebounce is null)
            {
                _skinDebounce = new() { Interval = TimeSpan.FromMilliseconds(300) };
                _skinDebounce.Tick += RefreshWatchedAutomationSkins;
            }
            _skinDebounce.Stop();
            _skinDebounce.Start();
        }, DispatcherPriority.Background);
    }

    private async void RefreshWatchedAutomationSkins(object? sender, EventArgs args)
    {
        _skinDebounce?.Stop();
        try { await ReloadAutomationSkinsAsync(_automationLifetime.Token); }
        catch (OperationCanceledException) when (_automationLifetime.IsCancellationRequested) { }
        catch (Exception error) { LogAppearance($"Could not refresh Automation appearances: {error.Message}"); }
    }

    private void DisposeAutomationSkinWatchers()
    {
        _skinDebounce?.Stop();
        foreach (var watcher in _skinWatchers ?? []) watcher.Dispose();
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
        var global = AutomationPreferences.GlobalSkin.Select(script, embedded, external?.Appearance, GlobalAutomationSkins, dialog: true);
        AutomationAppearance?[] appearances = global is null ? [embedded, external?.Appearance] : [global];
        var light = Resolve(true);
        var dark = Resolve(false);
        return light is null && dark is null ? null : new(light, dark);

        AutomationDialogColors? Resolve(bool isLight)
        {
            AutomationDialogColors? colors = null;
            foreach (var appearance in appearances)
                if (appearance is not null)
                    foreach (var style in appearance.ForEntry(path, false))
                        if (style.ResolveDialog(isLight) is { } overlay) colors = overlay.Over(colors);
            return colors;
        }
    }

    internal IReadOnlyList<AutomationPaletteEntry> BuildAutomationPalette(IReadOnlyList<AutomationMenuEntry> macros)
    {
        var scripts = macros.Select(macro => macro.Script).Distinct<IAutomationScript>(ReferenceEqualityComparer.Instance);
        var settings = scripts.ToDictionary(script => script, script =>
        {
            var (embedded, external) = GetAutomationAppearance(script);
            var global = AutomationPreferences.GlobalSkin.Select(script, embedded, external?.Appearance, GlobalAutomationSkins, dialog: false);
            return (Id: PresentationIdentity(script), Embedded: embedded, External: external?.Appearance, Global: global);
        },
            (IEqualityComparer<IAutomationScript>)ReferenceEqualityComparer.Instance);
        var result = new Dictionary<string, AutomationPaletteEntry>(StringComparer.Ordinal);
        foreach (var macro in macros)
        {
            var (id, embedded, external, global) = settings[macro.Script];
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
                    command, embedded, external, global);
        }
        return result.Values.ToArray();
    }
}
