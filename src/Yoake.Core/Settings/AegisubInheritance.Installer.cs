using System.Text.Json.Nodes;
using Yoake.Core.Automation;
using Yoake.Core.Hotkeys;

namespace Yoake.Core.Settings;

public static partial class AegisubInheritance
{
    private const string LegacyAutomation = "automation";
    private const string ModernAutomation = "automation-3.5-above";
    private static readonly HashSet<string> NonScriptProfileEntries = new(Paths)
    {
        LegacyAutomation, ModernAutomation, "config.json", "hotkey.json", "mru.json",
        "settings.json", "style-library.json", "installer_config.json", "catalog",
        "autoback", "autosave", "backup", "recovery", "log", "logs", "cache",
        "dictionaries", "crash", "crashdump", "local", "temp", "inheritance-backups"
    };

    // Read-only inspection of Lua/MoonScript, not a Lua interpreter.
    public static bool InstallerModernScript(string source)
    {
        var inspection = AutomationCompatibilityClassifier.Inspect(source, false);
        return inspection.UsesDependencyControl || inspection.Compatibility != AutomationCompatibility.Aegisub322;
    }

    public static void ImportInstallerRoot(string source, string destination, bool profile, List<string> report)
    {
        source = Path.GetFullPath(source);
        destination = Path.GetFullPath(destination);
        ValidateInstallerRoots(source, destination);
        var targets = new Dictionary<string, string>(Paths);
        ImportAutomation(source, destination, report, targets);
        if (profile) ImportScriptSettings(source, destination, report);
    }

    public static void ImportInstallerProfile(string? data, string user, ApplicationPaths target, List<string> report,
        string? dataDestination = null)
    {
        user = Path.GetFullPath(user);
        ValidateInstallerRoots(user, target.User);
        var portable = data is not null && Paths.Equals(Path.GetFullPath(data), user);
        var targets = new Dictionary<string, string>(Paths);
        if (!portable) ImportAutomation(user, target.User, report, targets);
        // A portable installation's shared scripts were already copied by the
        // installation phase. Its profile settings still belong to the user.
        if (data is not null && Directory.Exists(data) && !HasReparseAncestor(data))
            IndexAutoload(data, dataDestination ?? target.Data, targets);
        ImportScriptSettings(user, target.User, report, portable);

        var options = ReadJson(Path.Combine(user, "config.json"));
        var sourceTokens = Tokens(data ?? user, user, user, Path.GetTempPath());
        // Custom roots outside the standard trees remain usable without creating
        // inherited hash directories. Import them into the current user's roots.
        foreach (var kind in new[] { "Autoload", "Include" })
        {
            var configured = String(Member(options, "Path/Automation/" + kind));
            if (configured is null) continue;
            foreach (var entry in AutomationPathResolver.SplitSearchPaths([configured]))
            {
                var path = AutomationPathResolver.DecodeTokenPath(entry, sourceTokens);
                if (!Path.IsPathFullyQualified(path) || !Directory.Exists(path)) continue;
                if (sourceTokens.Where(pair => pair.Key is "?user" or "?data").Any(pair =>
                    new[] { LegacyAutomation, ModernAutomation }.Any(root => Within(path, Path.Combine(pair.Value, root)))))
                    continue;
                if (Within(path, target.User) || Within(target.User, path) || Within(path, target.Data) ||
                    Within(target.Data, path) || HasReparseAncestor(path)) continue;
                ImportAutomationDirectory(path, target.User, kind.ToLowerInvariant(), report, targets);
            }
        }

        // DependencyControl's own file is special only because it records paths.
        var configDirectory = Path.Combine(user, "config");
        var dependencyFile = Path.Combine(configDirectory, "l0.DependencyControl.json");
        if (ReadJson(dependencyFile) is JsonObject dependency)
        {
            var custom = String(Member(dependency, "config/paths/config")) ??
                String(Member(dependency, "config/configDir"));
            if (custom is not null)
            {
                var decoded = AutomationPathResolver.DecodeTokenPath(custom, sourceTokens);
                if (Path.IsPathFullyQualified(decoded) && Directory.Exists(decoded) && !HasReparseAncestor(decoded) &&
                    !Within(target.User, decoded) && !Within(decoded, target.User))
                {
                    configDirectory = decoded;
                    var customFile = Path.Combine(decoded, "l0.DependencyControl.json");
                    dependency = ReadJson(customFile) as JsonObject ?? dependency;
                    dependencyFile = File.Exists(customFile) ? customFile : dependencyFile;
                    foreach (var file in Directory.EnumerateFiles(decoded, "*", EnumerateTree))
                        if (!Path.GetFileName(file).Equals("l0.DependencyControl.json", StringComparison.OrdinalIgnoreCase))
                            CopyInstallerFile(file, Path.Combine(target.User, "config", Path.GetRelativePath(decoded, file)), report);
                }
            }
            RemapInstallerDependency(dependency, sourceTokens, configDirectory, target, targets);
            CopyInstallerFile(dependencyFile, Path.Combine(target.User, "config", "l0.DependencyControl.json"),
                report, dependency.ToJsonString());
        }

        var settingsStore = new SettingsStore(target.Settings);
        var before = settingsStore.Load();
        var chosen = before;
        var fresh = !File.Exists(target.Settings);
        if (fresh)
        {
            chosen = MapOptions(options, chosen, InheritanceCategory.Options | InheritanceCategory.Appearance, report);
            chosen = ImportRecent(ReadJson(Path.Combine(user, "mru.json")), chosen, report);
            var commands = AegisubHotkeyDefaults.ForYoake().Select(binding => binding.CommandId).ToHashSet(StringComparer.Ordinal);
            chosen = ImportHotkeys(ReadJson(Path.Combine(user, "hotkey.json")), chosen, commands, targets, report);
        }
        // A custom Yoake profile must not hide the newly imported default paths.
        if (chosen.AutomationAutoloadDirectories is { } autoload)
            chosen = chosen with { AutomationAutoloadDirectories = Append(autoload,
                ["?data/automation/autoload", "?user/automation/autoload", "?data/automation-3.5-above/depctrl-autoload",
                 "?data/automation-3.5-above/autoload", "?user/automation-3.5-above/autoload"]) };
        if (chosen.AutomationIncludeDirectories is { } include)
            chosen = chosen with { AutomationIncludeDirectories = Append(include,
                ["?user/automation/include", "?data/automation/include"]) };
        if (chosen.AutomationBaseDirectories is { } bases)
            chosen = chosen with { AutomationBaseDirectories = Append(bases, ["?data/automation", "?user/automation"]) };

        var style = PlanStyles(user, target, report, CancellationToken.None);
        if (chosen != before || style is not null)
            ApplyAsync(new(style is null ? [] : [style], report, chosen, chosen, chosen != before, false),
                target, false, CancellationToken.None).GetAwaiter().GetResult();
    }

    private static void ValidateInstallerRoots(string source, string destination)
    {
        if (!Directory.Exists(source)) throw new DirectoryNotFoundException(source);
        if (Within(source, destination) || Within(destination, source) ||
            HasReparseAncestor(source) || HasReparseAncestor(destination))
            throw new IOException("Unsafe Aegisub migration roots: " + source + " → " + destination);
    }

    private static void ImportAutomation(string source, string destination, List<string> report,
        Dictionary<string, string> targets)
    {
        foreach (var name in new[] { LegacyAutomation, ModernAutomation })
        {
            var root = Path.Combine(source, name);
            if (!Directory.Exists(root) || HasReparseAncestor(root)) continue;
            foreach (var directory in Directory.EnumerateDirectories(root))
            {
                if (HasReparseAncestor(directory)) continue;
                var kind = Path.GetFileName(directory);
                // DependencyControl distributions sometimes use a separate autoload folder.
                if (kind.Equals("depctrl-autoload", StringComparison.OrdinalIgnoreCase)) kind = "autoload";
                if (kind.Equals("modules", StringComparison.OrdinalIgnoreCase)) kind = "include";
                ImportAutomationDirectory(directory, destination, kind, report, targets);
            }
            foreach (var file in Directory.EnumerateFiles(root))
                CopyInstallerFile(file, Path.Combine(destination, name, Path.GetFileName(file)), report,
                    allowAutomationLibrary: true);
        }
    }

    private static void ImportAutomationDirectory(string directory, string destination, string kind,
        List<string> report, Dictionary<string, string> targets)
    {
        if (HasReparseAncestor(directory)) return;
        var isAutoload = kind.Equals("autoload", StringComparison.OrdinalIgnoreCase);
        foreach (var file in Directory.EnumerateFiles(directory, "*", EnumerateTree))
        {
            var relative = Path.GetRelativePath(directory, file);
            var entry = isAutoload && IsScript(file) && !relative.Contains(Path.DirectorySeparatorChar);
            try
            {
                if (entry)
                {
                    var modern = InstallerModernScript(File.ReadAllText(file));
                    var mapped = Path.Combine(destination, modern ? ModernAutomation : LegacyAutomation, "autoload", relative);
                    if (CopyInstallerFile(file, mapped, report)) targets[file] = mapped;
                }
                else
                {
                    // Shared libraries/resources may be required by either engine;
                    // copy markerless files to both. Marked libraries are modern only.
                    var modern = IsScript(file) && InstallerModernScript(File.ReadAllText(file));
                    var modernPath = Path.Combine(destination, ModernAutomation, kind, relative);
                    if (!modern)
                        CopyInstallerFile(file, Path.Combine(destination, LegacyAutomation, kind, relative), report,
                            allowAutomationLibrary: true);
                    if (CopyInstallerFile(file, modernPath, report, allowAutomationLibrary: true)) targets.TryAdd(file, modernPath);
                }
            }
            catch (IOException error) { report.Add("Error · " + file + ": " + error.Message); }
            catch (UnauthorizedAccessException error) { report.Add("Error · " + file + ": " + error.Message); }
        }
    }

    private static void IndexAutoload(string source, string destination, Dictionary<string, string> targets)
    {
        foreach (var root in new[] { LegacyAutomation, ModernAutomation })
        foreach (var kind in new[] { "autoload", "depctrl-autoload" })
        {
            var directory = Path.Combine(source, root, kind);
            if (!Directory.Exists(directory) || HasReparseAncestor(directory)) continue;
            foreach (var file in Directory.EnumerateFiles(directory).Where(IsScript))
            {
                if (HasReparseAncestor(file)) continue;
                var modern = InstallerModernScript(File.ReadAllText(file));
                var mapped = Path.Combine(destination, modern ? ModernAutomation : LegacyAutomation, "autoload", Path.GetFileName(file));
                if (File.Exists(mapped)) targets[file] = mapped;
            }
        }
    }

    private static void ImportScriptSettings(string source, string destination, List<string> report, bool portable = false)
    {
        foreach (var file in Directory.EnumerateFiles(source))
        {
            if (NonScriptProfileEntries.Contains(Path.GetFileName(file))) continue;
            if (portable && !new[] { ".conf", ".cfg", ".ini", ".json", ".xml", ".txt", ".dat", ".preset" }
                .Contains(Path.GetExtension(file), Paths)) continue;
            CopyInstallerFile(file, Path.Combine(destination, Path.GetFileName(file)), report);
        }
        foreach (var directory in Directory.EnumerateDirectories(source))
        {
            var name = Path.GetFileName(directory);
            if (NonScriptProfileEntries.Contains(name) || HasReparseAncestor(directory)) continue;
            if (portable && !name.Contains("config", StringComparison.OrdinalIgnoreCase) &&
                !name.Contains("preset", StringComparison.OrdinalIgnoreCase)) continue;
            foreach (var file in Directory.EnumerateFiles(directory, "*", EnumerateTree))
            {
                if (name.Equals("config", StringComparison.OrdinalIgnoreCase) &&
                    Path.GetFileName(file).Equals("l0.DependencyControl.json", StringComparison.OrdinalIgnoreCase)) continue;
                CopyInstallerFile(file, Path.Combine(destination, Path.GetRelativePath(source, file)), report);
            }
        }
    }

    private static void RemapInstallerDependency(JsonObject root, Dictionary<string, string> sourceTokens,
        string configDirectory, ApplicationPaths target, Dictionary<string, string> targets)
    {
        if (root["config"] is not JsonObject config) root["config"] = config = new();
        if (config["paths"] is JsonObject paths)
        {
            paths["config"] = "?user/config";
            paths["log"] = "?local/logs/DependencyControl";
            paths["cache"] = "?local/cache/DependencyControl";
        }
        foreach (var (key, value) in new[] { ("configDir", "?user/config"),
                     ("logDir", "?local/logs/DependencyControl"), ("cacheDir", "?local/cache/DependencyControl") })
            if (config.ContainsKey(key)) config[key] = value;
        foreach (var section in new[] { "macros", "modules" })
            if (root[section] is JsonObject packages)
                foreach (var (_, record) in packages)
                    if (record is JsonObject package)
                        foreach (var field in new[] { "configFile", "file", "path" })
                            if (String(package[field]) is { } original)
                            {
                                var decoded = AutomationPathResolver.DecodeTokenPath(original, sourceTokens);
                                if (!Path.IsPathFullyQualified(decoded)) continue;
                                if (field == "configFile" && Within(decoded, configDirectory))
                                    package[field] = TokenPath("?user", target.User,
                                        Path.Combine(target.User, "config", Path.GetRelativePath(configDirectory, decoded)));
                                else if (targets.TryGetValue(decoded, out var mapped))
                                    package[field] = Within(mapped, target.User)
                                        ? TokenPath("?user", target.User, mapped) : TokenPath("?data", target.Data, mapped);
                                else if (field != "configFile")
                                    package.Remove(field); // Let DependencyControl rediscover moved modules.
                                else if (Within(decoded, sourceTokens["?user"]))
                                    package[field] = TokenPath("?user", sourceTokens["?user"], decoded);
                            }
        static string TokenPath(string token, string root, string file) =>
            token + "/" + Path.GetRelativePath(root, file).Replace('\\', '/');
    }

    private static bool CopyInstallerFile(string source, string destination, List<string> report, string? text = null,
        bool allowAutomationLibrary = false)
    {
        var extension = Path.GetExtension(source);
        var library = allowAutomationLibrary && extension.Equals(".dll", StringComparison.OrdinalIgnoreCase);
        if ((BinaryExtensions.Contains(extension) && !library) || HasReparseAncestor(source) || HasReparseAncestor(destination))
        {
            report.Add("Skipped unsafe file · " + source);
            return false;
        }
        try
        {
            if (library)
            {
                if (WindowsAutomationLibrary.IsRuntimeName(Path.GetFileName(source)))
                {
                    report.Add("Skipped reserved runtime DLL · " + source);
                    return false;
                }
                try { WindowsAutomationLibrary.ValidateImage(source); }
                catch (Exception error) when (error is BadImageFormatException or InvalidDataException)
                {
                    report.Add("Skipped incompatible Automation DLL · " + source + ": " + error.Message);
                    return false;
                }
            }
            if (File.Exists(destination))
            {
                var same = text is null ? Hash(source, CancellationToken.None) == Hash(destination, CancellationToken.None)
                    : File.ReadAllText(destination) == text;
                if (!same) report.Add("Conflict · keeping " + destination);
                return same;
            }
            if (Directory.Exists(destination))
            {
                report.Add("Conflict · keeping directory " + destination);
                return false;
            }
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            if (text is null) File.Copy(source, destination, overwrite: false);
            else
            {
                using var output = new FileStream(destination, FileMode.CreateNew);
                using var writer = new StreamWriter(output);
                writer.Write(text);
            }
            report.Add("Copy · " + source + " → " + destination);
            return true;
        }
        catch (IOException error) { report.Add("Error · " + destination + ": " + error.Message); return false; }
        catch (UnauthorizedAccessException error) { report.Add("Error · " + destination + ": " + error.Message); return false; }
    }
}
