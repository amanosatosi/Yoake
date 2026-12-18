using Microsoft.Win32;
using System.Runtime.Versioning;
using Yoake.Core.Settings;

namespace Yoake.App;

[SupportedOSPlatform("windows")]
internal static class InstallerAegisubMigration
{
    private static readonly StringComparer Paths = StringComparer.OrdinalIgnoreCase;

    public static int Run(string[] args)
    {
        if (args.Length != 2 || args[1] is not ("data" or "user")) return 2;
        var paths = ApplicationPaths.ForCurrentProcess();
        var machine = args[1] == "data";
        var report = new List<string>();
        var log = Path.Combine(machine ? paths.Data : paths.Logs, "aegisub-migration.log");
        try
        {
            if (paths.IsPortable) throw new InvalidOperationException("Installer migration cannot target portable Yoake.");
            // Only the original-user phase reads HKCU, AppData and portable locations.
            var installed = FindMachineData(report);
            if (machine)
            {
                foreach (var data in installed)
                    Attempt(data, () => AegisubInheritance.ImportInstallerRoot(data, paths.Data, false, report), report);
            }
            else
            {
                var personal = FindUserData(report).Where(path => !installed.Contains(path, Paths)).ToArray();
                foreach (var data in personal)
                    Attempt(data, () => AegisubInheritance.ImportInstallerRoot(data, paths.User, false, report), report);
                var processed = new HashSet<string>(Paths);
                foreach (var user in FindProfiles(report))
                {
                    var data = MatchInstallation(user, installed.Concat(personal));
                    var dataDestination = data is not null && personal.Contains(data, Paths) ? paths.User : paths.Data;
                    Attempt(user, () => AegisubInheritance.ImportInstallerProfile(data, user, paths, report, dataDestination), report);
                    processed.Add(user);
                }
                // A local config.json denotes a portable profile. Its scripts
                // were already copied by the corresponding data phase above.
                foreach (var data in installed.Concat(personal))
                {
                    if (!File.Exists(Path.Combine(data, "config.json")) || !processed.Add(data)) continue;
                    var dataDestination = personal.Contains(data, Paths) ? paths.User : paths.Data;
                    Attempt(data, () => AegisubInheritance.ImportInstallerProfile(data, data, paths, report, dataDestination), report);
                }
            }
            if (report.Count == 0) report.Add("No Aegisub installation or profile data detected.");
            return report.Any(line => line.StartsWith("Error · ", StringComparison.Ordinal)) ? 1 : 0;
        }
        catch (Exception error)
        {
            report.Add("Error · " + error);
            return 1;
        }
        finally
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(log)!);
                File.AppendAllLines(log, report.Prepend(DateTimeOffset.Now.ToString("O")));
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    private static void Attempt(string source, Action action, List<string> report)
    {
        try { action(); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or ArgumentException)
        {
            report.Add("Error · " + source + ": " + error.Message);
        }
    }

    private static string[] FindMachineData(List<string> report)
    {
        var found = new HashSet<string>(Paths);
        foreach (var special in new[] { Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86,
                     Environment.SpecialFolder.CommonApplicationData })
            AddMatchingFolders(Environment.GetFolderPath(special), found, report, IsInstallation);
        AddRegisteredInstallations(RegistryHive.LocalMachine, found, report);
        return Ordered(found);
    }

    private static string[] FindUserData(List<string> report)
    {
        var found = new HashSet<string>(Paths);
        AddRegisteredInstallations(RegistryHive.CurrentUser, found, report);
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        AddMatchingFolders(Path.Combine(local, "Programs"), found, report, IsInstallation);
        AddMatchingFolders(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), found, report, IsPortableInstallation);
        AddMatchingFolders(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads"),
            found, report, IsPortableInstallation);
        return Ordered(found);
    }

    private static string[] FindProfiles(List<string> report)
    {
        var found = new HashSet<string>(Paths);
        AddMatchingFolders(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), found, report,
            path => File.Exists(Path.Combine(path, "config.json")) || Directory.Exists(Path.Combine(path, "automation")) ||
                Directory.Exists(Path.Combine(path, "automation-3.5-above")) || Directory.Exists(Path.Combine(path, "catalog")));
        return Ordered(found);
    }

    private static string? MatchInstallation(string profile, IEnumerable<string> installations)
    {
        var candidates = installations.Where(path => !File.Exists(Path.Combine(path, "config.json"))).ToArray();
        return candidates.FirstOrDefault(path => Paths.Equals(Path.GetFileName(path), Path.GetFileName(profile)))
            ?? candidates.FirstOrDefault(path => Paths.Equals(Path.GetFileName(path), "Aegisub"))
            ?? candidates.FirstOrDefault();
    }

    private static string[] Ordered(IEnumerable<string> paths) =>
        paths.OrderBy(path => Paths.Equals(Path.GetFileName(path), "Aegisub") ? 0 : 1).ThenBy(path => path, Paths).ToArray();

    private static void AddMatchingFolders(string root, HashSet<string> found, List<string> report, Func<string, bool> predicate)
    {
        if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root)) return;
        Attempt(root, () =>
        {
            foreach (var path in Directory.EnumerateDirectories(root, "*Aegisub*", new EnumerationOptions
                { MatchCasing = MatchCasing.CaseInsensitive, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint }))
                AddDirectory(path, found, predicate);
        }, report);
    }

    private static bool IsInstallation(string path) =>
        Directory.Exists(Path.Combine(path, "automation")) || Directory.Exists(Path.Combine(path, "automation-3.5-above"));

    private static bool IsPortableInstallation(string path) =>
        IsInstallation(path) && File.Exists(Path.Combine(path, "config.json"));

    private static void AddDirectory(string? path, HashSet<string> found, Func<string, bool> predicate)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        path = Environment.ExpandEnvironmentVariables(path.Trim().Trim('"'));
        if (!Path.IsPathFullyQualified(path) || !Directory.Exists(path)) return;
        path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        for (string? part = path; part is not null; part = Path.GetDirectoryName(part))
            if ((File.GetAttributes(part) & FileAttributes.ReparsePoint) != 0) return;
        if (predicate(path)) found.Add(path);
    }

    private static void AddRegisteredInstallations(RegistryHive hive, HashSet<string> found, List<string> report)
    {
        foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
        {
            Attempt(hive + "/" + view, () =>
            {
                using var root = RegistryKey.OpenBaseKey(hive, view);
                using var legacy = root.OpenSubKey(@"SOFTWARE\Aegisub\info");
                AddDirectory(legacy?.GetValue("InstallDir") as string, found, IsInstallation);
                using var uninstall = root.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall");
                foreach (var key in uninstall?.GetSubKeyNames() ?? [])
                {
                    using var entry = uninstall!.OpenSubKey(key);
                    if (entry?.GetValue("DisplayName") is not string title ||
                        !title.Contains("Aegisub", StringComparison.OrdinalIgnoreCase)) continue;
                    AddDirectory(entry.GetValue("InstallLocation") as string, found, IsInstallation);
                    if (entry.GetValue("DisplayIcon") is string icon)
                    {
                        var executable = icon.Split(',')[0].Trim().Trim('"');
                        if (Path.IsPathFullyQualified(executable))
                            AddDirectory(Path.GetDirectoryName(executable), found, IsInstallation);
                    }
                }
            }, report);
        }
    }
}
