using System.Diagnostics;
using Microsoft.Win32;
using Yoake.Core.Settings;

namespace Yoake.UI.Services;

internal static class AegisubDiscovery
{
    public static IReadOnlyList<AegisubSource> Find(CancellationToken cancellation)
    {
        var roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        var configurations = MatchingFolders(roaming).Where(HasConfiguration).ToList();
        var installations = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var root in new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads")
        })
            installations.UnionWith(MatchingFolders(root));
        if (OperatingSystem.IsWindows())
            foreach (var hive in new[] { RegistryHive.LocalMachine, RegistryHive.CurrentUser })
            foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
            {
                cancellation.ThrowIfCancellationRequested();
                using var root = RegistryKey.OpenBaseKey(hive, view);
                using var uninstall = root.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Uninstall");
                foreach (var name in uninstall?.GetSubKeyNames() ?? [])
                {
                    cancellation.ThrowIfCancellationRequested();
                    using var entry = uninstall!.OpenSubKey(name);
                    if (entry?.GetValue("DisplayName") is not string title ||
                        !title.Contains("Aegisub", StringComparison.OrdinalIgnoreCase)) continue;
                    if (entry.GetValue("InstallLocation") is string path && Directory.Exists(path))
                        installations.Add(Path.GetFullPath(path));
                    else if (entry.GetValue("DisplayIcon") is string icon)
                    {
                        var executable = icon.Split(',')[0].Trim('"');
                        if (Path.IsPathFullyQualified(executable) && Path.GetDirectoryName(executable) is { } folder)
                            installations.Add(folder);
                    }
                }
            }

        var results = new List<AegisubSource>();
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var directory in installations.Order(StringComparer.OrdinalIgnoreCase))
        {
            cancellation.ThrowIfCancellationRequested();
            if (!Directory.Exists(directory)) continue;
            var executable = Directory.EnumerateFiles(directory, "aegisub*.exe",
                new EnumerationOptions { IgnoreInaccessible = true }).FirstOrDefault();
            if (executable is null && !HasConfiguration(directory)) continue;
            var version = executable is null ? null : FileVersionInfo.GetVersionInfo(executable).ProductVersion;
            var config = File.Exists(Path.Combine(directory, "config.json")) ? directory :
                configurations.FirstOrDefault(path => string.Equals(Path.GetFileName(path), Path.GetFileName(directory),
                    StringComparison.OrdinalIgnoreCase)) ??
                configurations.FirstOrDefault(path => Path.GetFileName(path).Equals("Aegisub", StringComparison.OrdinalIgnoreCase));
            var label = Path.GetFileName(directory) + (string.IsNullOrWhiteSpace(version) ? "" : $" {version}");
            results.Add(new(directory, config ?? directory, label));
            if (config is not null) used.Add(config);
        }
        foreach (var config in configurations.Where(config => !used.Contains(config)))
            results.Add(new(config, config, "Aegisub configuration"));
        return results;
    }

    private static IEnumerable<string> MatchingFolders(string root) =>
        string.IsNullOrEmpty(root) || !Directory.Exists(root) ? [] :
            Directory.EnumerateDirectories(root, "*Aegisub*", new EnumerationOptions
            {
                MatchCasing = MatchCasing.CaseInsensitive, IgnoreInaccessible = true,
                AttributesToSkip = FileAttributes.ReparsePoint
            });

    private static bool HasConfiguration(string directory) => File.Exists(Path.Combine(directory, "config.json")) ||
        Directory.Exists(Path.Combine(directory, "automation")) || Directory.Exists(Path.Combine(directory, "catalog"));
}
