using Avalonia.Controls;
using Avalonia.Platform.Storage;
using Avalonia.Platform;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Avalonia.Threading;
using System.Diagnostics;
using Yoake.UI.Commands;
using Yoake.Core.Automation;
using Yoake.Core.Commands;
using Yoake.UI.Controls;
using Yoake.UI.Services;
using Yoake.UI.ViewModels;
using Yoake.Native.Automation;

namespace Yoake.UI;

public partial class MainWindow
{
    private AutomationProgressWindow? _automationProgress;
    private bool _automationStarted;
    private (string Id, string Name, IAutomationScript Script)[] _automationMenuStructure = [];
    private bool _automationMenuInitialized;
    private AutomationWorkspacePreferences? _automationMenuPreferences;
    private long _automationMenuSkinRevision;
    private bool _automationHighContrast;
    private readonly Dictionary<string, MenuItem> _automationMenuItems = [];
    public async Task<string?> OpenAutomationScriptAsync()
    {
        var files = await StorageProvider.OpenFilePickerAsync(new()
        {
            Title = "Add Automation script", AllowMultiple = false,
            FileTypeFilter = [new FilePickerFileType("Lua / MoonScript") { Patterns = ["*.lua", "*.moon"] }, FilePickerFileTypes.All]
        });
        return files.FirstOrDefault()?.TryGetLocalPath();
    }
    public Task ShowAutomationManagerAsync(MainWindowViewModel model) => new AutomationManagerWindow(model).ShowDialog(this);
    public async Task OpenAutomationAppearanceDirectoryAsync(DirectoryInfo directory)
    {
        if (!await Launcher.LaunchDirectoryInfoAsync(directory))
            throw new IOException($"Could not open '{directory.FullName}' in the system file manager.");
    }
    public Task<AutomationMenuLayout?> ShowAutomationLayoutAsync(MainWindowViewModel model) =>
        new AutomationLayoutWindow(model).ShowDialog<AutomationMenuLayout?>(this);
    public Task<AutomationSearchPaths?> EditAutomationPathsAsync(IReadOnlyList<string> autoload, IReadOnlyList<string> includes) => new AutomationPathsWindow(autoload, includes).ShowDialog<AutomationSearchPaths?>(this);
    public Task<IReadOnlyList<string>?> ShowAutomationFileDialogAsync(AutomationFileDialogRequest request, CancellationToken token)
    {
        Window owner = _automationProgress is { IsVisible: true } progress ? progress : this;
        return Task.FromResult(WindowsAutomationFilePicker.Pick(request, owner.TryGetPlatformHandle()?.Handle ?? 0, token));
    }
    public Task<AutomationDialogResult> ShowAutomationDialogAsync(AutomationDialogRequest request, CancellationToken cancellationToken) =>
        new AutomationDialog(request, e => _model?.Registry.ReportFailure("automation/dialog", e), _automationProgress?.DialogTitle)
            .DisplayAsync(_automationProgress is { IsVisible: true } progress ? progress : this, cancellationToken);
    public Task<AutomationExportChoice?> ShowAutomationExportAsync(IReadOnlyList<AutomationExportOption> options, IReadOnlyList<string> selected, string encoding, CancellationToken token) =>
        new AutomationExportWindow(options, selected, encoding, e => _model?.Registry.ReportFailure("automation/export/config", e)).DisplayAsync(this, token);
    public IAutomationProgressSession BeginAutomationProgress(string title)
    {
        var progress = new AutomationProgressWindow(title); _automationProgress = progress;
        progress.Closed += (_, _) => { if (ReferenceEquals(_automationProgress, progress)) _automationProgress = null; };
        _ = progress.ShowDialog(this); return progress;
    }
    private void RefreshAutomationMenu()
    {
        var entries = _model?.AutomationMacros ?? [];
        var structure = entries.Select(entry => (entry.CommandId, entry.Name, entry.Script)).ToArray();
        var preferences = _model?.AutomationPreferences;
        var revision = _model?.AutomationAppearanceRevision ?? 0;
        var highContrast = this.GetPlatformSettings()?.GetColorValues().ContrastPreference == ColorContrastPreference.High;
        // Validation updates must not replace the open submenu or keyboard focus.
        // Rebuild only when discovery/reload changes the command hierarchy.
        var rebuild = !_automationMenuInitialized || !_automationMenuStructure.SequenceEqual(structure) ||
            !ReferenceEquals(_automationMenuPreferences, preferences) || _automationMenuSkinRevision != revision || _automationHighContrast != highContrast;
        if (rebuild)
        {
            var started = Stopwatch.GetTimestamp();
            while (AutomationMacroMenu.Items.Count > 4) AutomationMacroMenu.Items.RemoveAt(4);
            _automationMenuItems.Clear(); _automationMenuInitialized = true;
            _automationMenuStructure = structure;
            _automationMenuPreferences = preferences;
            _automationMenuSkinRevision = revision;
            _automationHighContrast = highContrast;
            if (_model is { } model && preferences is not null)
            {
                var palette = model.BuildAutomationPalette(entries).ToDictionary(entry => entry.Layout.Id, StringComparer.Ordinal);
                var ordered = preferences.Layout.Arrange(palette.Values.Select(entry => entry.Layout)).ToLookup(item => item.Parent);
                AddChildren(AutomationMacroMenu, "");

                void AddChildren(MenuItem parent, string parentId)
                {
                    foreach (var (layout, _) in ordered[parentId])
                    {
                        if (layout.Kind == AutomationLayoutKind.Separator) { parent.Items.Add(new Separator()); continue; }
                        palette.TryGetValue(layout.Id, out var entry);
                        var item = new MenuItem { Header = layout.Name, Command = entry?.Macro?.Command };
                        var submenu = ordered.Contains(layout.Id);
                        if (entry is not null && !preferences.Compact && !highContrast)
                        {
                            var appearance = new AutomationMenuAppearance(entry.Script.Compatibility, entry.ScriptPath, submenu, entry.Embedded,
                                entry.External, error => model.ReportAutomationAppearanceError(entry.Script.Path, error), entry.Global);
                            AutomationMenuRow.Install(item, layout.Name, appearance, submenu, preferences.Decorations, this);
                        }
                        if (submenu) AddChildren(item, layout.Id);
                        else if (layout.Kind == AutomationLayoutKind.Group) item.IsEnabled = false;
                        if (entry?.Macro is { } macro) _automationMenuItems.Add(macro.CommandId, item);
                        parent.Items.Add(item);
                    }
                }
            }
            if (entries.Count == 0) AutomationMacroMenu.Items.Add(new MenuItem { Header = "No Automation macros loaded", IsEnabled = false });
            _model?.LogAutomationMenuLoad(started);
        }
        foreach (var entry in entries)
        {
            if (!_automationMenuItems.TryGetValue(entry.CommandId, out var item)) continue;
            item.InputGesture=(entry.Command as RegistryCommand)?.InputGesture;
            item.ToggleType = entry.Toggle ? MenuItemToggleType.CheckBox : MenuItemToggleType.None;
            item.IsChecked = entry.Active;
            ToolTip.SetTip(item, entry.Help);
        }
    }
    private void AutomationMenuOpened(object? sender, RoutedEventArgs args) => _model?.ScheduleAutomationValidation();
    private async void StartAutomation(object? sender, EventArgs args)
    {
        if (_automationStarted || _model is null) return;
        _automationStarted = true;
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
        if (!IsVisible || _model is null) return;
        if (this.GetPlatformSettings() is { } settings)
        {
            settings.ColorValuesChanged += AutomationPlatformColorsChanged;
            Closed += (_, _) => settings.ColorValuesChanged -= AutomationPlatformColorsChanged;
        }
        // ICommand registry contains failures and owns the startup rescan action.
        await _model.Registry.InvokeAsync(CommandIds.AutomationRescan, new());
    }

    private void AutomationPlatformColorsChanged(object? sender, PlatformColorValues colors) => RefreshAutomationMenu();
}
