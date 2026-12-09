using Avalonia.Controls;
using Yoake.Core.Commands;
using Yoake.UI.Commands;
using Yoake.UI.Controls;

namespace Yoake.UI.ViewModels;

public sealed partial class MainWindowViewModel
{
    public const string InheritanceCommand = "settings/aegisub-inheritance";

    private void RegisterInheritanceCommand()
    {
        _registry.Register(new(new(InheritanceCommand, "Aegisub Inheritance…",
            "Preview and copy data from an Aegisub installation", "Settings"), async (invocation, token) =>
        {
            token.ThrowIfCancellationRequested();
            if (invocation.Parameter is not Window owner) return;
            var commands = _registry.Commands.Select(command => command.Metadata.Id).ToHashSet(StringComparer.Ordinal);
            var window = new AegisubInheritanceWindow(_paths, CaptureOptions(), commands, AutomationAutoloadDirectories,
                AutomationIncludeDirectories, AutomationBaseDirectories);
            await window.ShowDialog(owner);
            if (window.AppliedPreferences is { } preferences)
            {
                // The import publishes on disk once. Keep later settings writes
                // from restoring the old profile, without running any new macros.
                _settings = preferences.Normalize();
            }
        }));
        Actions[InheritanceCommand] = new RegistryCommand(_registry, InheritanceCommand, CurrentContext,
            hotkeys: () => HotkeyProfile);
    }
}
