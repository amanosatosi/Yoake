using Yoake.Core.Settings;

namespace Yoake.App;

internal static class InstallerAegisubMigration
{
    public static int Run(string[] args)
    {
        if (!OperatingSystem.IsWindows() || args.Length != 4 || args[1] is not ("data" or "user"))
            return 2;
        var paths = ApplicationPaths.ForCurrentProcess();
        var machine = args[1] == "data";
        var report = new List<string>();
        var log = Path.Combine(machine ? paths.Data : paths.Logs, "aegisub-migration.log");
        try
        {
            if (paths.IsPortable) throw new InvalidOperationException("Installer migration cannot target portable Yoake.");
            var data = args[2] == "-" ? FindData() : Path.GetFullPath(args[2]);
            // Never resolve the roaming profile in the elevated installation phase.
            if (machine)
            {
                if (data is not null)
                    AegisubInheritance.ImportInstallerRoot(data, paths.Data, false, report);
            }
            else
            {
                var user = args[3] == "-" ? FindUser(data) : Path.GetFullPath(args[3]);
                if (user is not null)
                    AegisubInheritance.ImportInstallerProfile(data, user, paths, report);
            }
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

    private static string? FindData()
    {
        foreach (var root in new[] { Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86 })
        {
            var folder = Path.Combine(Environment.GetFolderPath(root), "Aegisub");
            if (Directory.Exists(folder)) return folder;
        }
        return null;
    }

    private static string? FindUser(string? data)
    {
        if (data is not null && File.Exists(Path.Combine(data, "config.json"))) return data;
        var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Aegisub");
        return Directory.Exists(folder) ? folder : null;
    }
}
