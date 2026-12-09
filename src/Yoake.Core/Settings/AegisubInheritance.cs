using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Yoake.Core.Automation;
using Yoake.Core.Hotkeys;
using Yoake.Core.Subtitles;

namespace Yoake.Core.Settings;

[Flags]
public enum InheritanceCategory
{
    Scripts = 1, Libraries = 2, ScriptSettings = 4, DependencyControl = 8, Options = 16,
    Hotkeys = 32, Styles = 64, Appearance = 128, Recent = 256
}

public sealed record AegisubSource(string Installation, string Configuration, string Label)
{
    public override string ToString() => $"{Label} · {Configuration}";
}

public sealed record InheritanceFile(string Source, string Destination, string? Text = null, string? ExpectedHash = null);
public sealed record InheritancePlan(IReadOnlyList<InheritanceFile> Files, IReadOnlyList<string> Report,
    AppSettings Preferences, AppSettings ActivatedPreferences, bool SettingsChanged, bool HasScripts);

public static partial class AegisubInheritance
{
    private static readonly StringComparer Paths = StringComparer.OrdinalIgnoreCase;
    private static readonly EnumerationOptions EnumerateTree = new()
    {
        RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = false
    };
    private static readonly HashSet<string> BinaryExtensions = new(Paths)
    {
        ".exe", ".dll", ".com", ".msi", ".msp", ".sys", ".ocx", ".scr", ".cpl", ".so", ".dylib", ".pyd",
        ".lnk", ".url", ".bat", ".cmd", ".ps1", ".vbs"
    };

    public static InheritancePlan Preview(AegisubSource source, ApplicationPaths target, AppSettings existing,
        InheritanceCategory categories, IReadOnlySet<string> commands, IReadOnlyList<string> autoload,
        IReadOnlyList<string> includes, IReadOnlyList<string> bases, bool replacePreferences, CancellationToken cancellation)
    {
        var user = Path.GetFullPath(source.Configuration);
        var data = Path.GetFullPath(source.Installation);
        if (!Directory.Exists(user) || !Directory.Exists(data))
            throw new DirectoryNotFoundException("Choose existing Aegisub installation and configuration folders.");
        if (Within(target.User, user) || Within(target.User, data) || Within(user, target.User) || Within(data, target.User))
            throw new ArgumentException("Choose Aegisub folders outside this Yoake profile.");
        var report = new List<string>();
        var files = new Dictionary<string, InheritanceFile>(Paths);
        var roots = new Dictionary<string, string>(Paths);
        var scriptTargets = new Dictionary<string, string>(Paths);
        var autoPaths = new List<string>();
        var includePaths = new List<string>();
        var basePaths = new List<string>();
        var scriptHashes = new HashSet<string>(StringComparer.Ordinal);
        var local = Paths.Equals(user, data) ? user : Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), Path.GetFileName(user));
        var sourceTokens = Tokens(data, user, local, Path.GetTempPath());
        var targetTokens = Tokens(target.Data, target.User, target.Local, target.Temp);
        var options = ReadJson(Path.Combine(user, "config.json"));
        var chosen = existing;
        bool Has(InheritanceCategory category) => categories.HasFlag(category);
        var libraries = Has(InheritanceCategory.Libraries);
        var scripts = Has(InheritanceCategory.Scripts);
        var dependency = Has(InheritanceCategory.DependencyControl);
        var scriptSettings = Has(InheritanceCategory.ScriptSettings);

        var automation = new[]
        {
            Path.Combine(user, "automation"), Path.Combine(data, "automation"),
            Path.Combine(user, "automation-3.5-above"), Path.Combine(data, "automation-3.5-above")
        }.Distinct(Paths).ToArray();
        foreach (var root in automation)
        {
            var modern = Path.GetFileName(root).EndsWith("3.5-above", StringComparison.Ordinal);
            roots[root] = Path.Combine(target.User, modern ? "automation-3.5-above" : "automation", "inherited", Identity(root));
        }

        if (scripts || dependency)
            foreach (var path in AutomationPathResolver.Discover(
                autoload.Select(path => AutomationPathResolver.DecodeTokenPath(path, targetTokens))
                    .Where(Path.IsPathFullyQualified), cancellation))
                scriptHashes.Add(Hash(path, cancellation));

        var activeAutoload = ReadDirectories("Autoload", automation.Select(root => Path.Combine(root, "autoload"))).ToArray();
        var includeDirectories = ReadDirectories("Include", automation.Select(root => Path.Combine(root, "include")))
            .Concat(automation.Select(root => Path.Combine(root, "modules"))).Distinct(Paths).ToArray();
        var baseDirectories = ReadDirectories("Base", automation).ToArray();
        foreach (var directory in baseDirectories.OrderBy(path => path.Length)) _ = MapDirectory(directory);

        if (scripts || dependency)
            foreach (var directory in activeAutoload)
            {
                var destination = MapDirectory(directory);
                if (CopyTree(directory, destination, file =>
                {
                    var relative = Path.GetRelativePath(directory, file);
                    var entry = IsScript(file) && !relative.Contains(Path.DirectorySeparatorChar);
                    if (entry && !(IsDependencyToolbox(file) ? dependency : scripts)) return false;
                    if (!entry && !scripts && !dependency) return false;
                    if (entry)
                    {
                        var mapped = Path.Combine(destination, relative);
                        if (File.Exists(mapped))
                        {
                            if (Hash(mapped, cancellation) != Hash(file, cancellation))
                            {
                                report.Add("Conflict · " + mapped);
                                return false;
                            }
                            scriptTargets[file] = mapped;
                            return true;
                        }
                        if (!scriptHashes.Add(Hash(file, cancellation)))
                        {
                            report.Add("Duplicate script · " + file);
                            return false;
                        }
                        scriptTargets[file] = mapped;
                    }
                    return true;
                }) && scriptTargets.Values.Any(path => Paths.Equals(Path.GetDirectoryName(path), destination)))
                    autoPaths.Add(AsToken(destination));
            }

        if (libraries || dependency)
            foreach (var directory in includeDirectories)
            {
                var destination = MapDirectory(directory);
                if (CopyTree(directory, destination, _ => true)) includePaths.Add(AsToken(destination));
            }

        if (scripts || libraries || dependency)
            foreach (var directory in baseDirectories)
            {
                var destination = MapDirectory(directory);
                if (CopyTree(directory, destination, path =>
                {
                    if (activeAutoload.Concat(includeDirectories).Any(root => Within(path, root))) return false;
                    return libraries || scripts || dependency;
                }) || Directory.Exists(directory))
                    basePaths.Add(AsToken(destination));
            }

        var configDirectory = Path.Combine(user, "config");
        var dependencyFile = Path.Combine(configDirectory, "l0.DependencyControl.json");
        var dependencySettings = ReadJson(dependencyFile) as JsonObject;
        if (dependencySettings is not null)
        {
            var custom = String(Member(dependencySettings, "config/paths/config"))
                ?? String(Member(dependencySettings, "config/configDir"));
            if (custom is not null)
            {
                var decoded = AutomationPathResolver.DecodeTokenPath(custom, sourceTokens);
                if (Path.IsPathFullyQualified(decoded) && Directory.Exists(decoded))
                {
                    configDirectory = Path.GetFullPath(decoded);
                    dependencyFile = Path.Combine(configDirectory, "l0.DependencyControl.json");
                    dependencySettings = ReadJson(dependencyFile) as JsonObject ?? dependencySettings;
                }
            }
        }
        if (scriptSettings)
            CopyTree(configDirectory, Path.Combine(target.User, "config"), file =>
                !Path.GetFileName(file).Equals("l0.DependencyControl.json", StringComparison.OrdinalIgnoreCase));
        if (dependency && dependencySettings is not null)
        {
            RemapDependencyControl(dependencySettings, sourceTokens, configDirectory, scriptTargets, roots, report);
            AddFile(dependencyFile, Path.Combine(target.User, "config", "l0.DependencyControl.json"), dependencySettings.ToJsonString());
        }

        if (Has(InheritanceCategory.Styles))
        {
            var styleFile = PlanStyles(user, target, report, cancellation);
            if (styleFile is not null) files.Add(styleFile.Destination, styleFile);
        }
        if (Has(InheritanceCategory.Options) || Has(InheritanceCategory.Appearance))
        {
            if (File.Exists(target.Settings) && !replacePreferences)
                report.Add("Conflict · existing Yoake options and appearance will be kept.");
            else
                chosen = MapOptions(options, chosen, categories, report);
        }
        if (Has(InheritanceCategory.Recent))
            chosen = ImportRecent(ReadJson(Path.Combine(user, "mru.json")), chosen, report);
        if (Has(InheritanceCategory.Hotkeys))
            chosen = ImportHotkeys(ReadJson(Path.Combine(user, "hotkey.json")), chosen, commands, scriptTargets, report);

        var activated = chosen with
        {
            AutomationAutoloadDirectories = Append(autoload, autoPaths),
            AutomationIncludeDirectories = Append(includes, includePaths),
            AutomationBaseDirectories = Append(bases, basePaths)
        };
        if (scriptTargets.Count > 0) report.Add("Activation · imported macros can be enabled for the next launch.");
        return new(files.Values.ToArray(), report.ToArray(), chosen, activated, chosen != existing, scriptTargets.Count > 0);

        bool CopyTree(string directory, string destination, Func<string, bool> select)
        {
            if (!Directory.Exists(directory)) return false;
            if (Within(target.User, directory) || Within(directory, target.User) || HasReparseAncestor(directory))
            {
                report.Add("Skipped unsafe folder · " + directory);
                return false;
            }
            var any = false;
            foreach (var file in Directory.EnumerateFiles(directory, "*", EnumerateTree))
            {
                cancellation.ThrowIfCancellationRequested();
                if (!select(file)) continue;
                if (BinaryExtensions.Contains(Path.GetExtension(file)))
                {
                    report.Add("Unsupported executable or native library · " + file);
                    continue;
                }
                any |= AddFile(file, Path.Combine(destination, Path.GetRelativePath(directory, file)), null);
            }
            return any;
        }

        bool AddFile(string file, string destination, string? text)
        {
            if (!Within(destination, target.User) || HasReparseAncestor(destination))
                throw new IOException("Unsafe Yoake destination: " + destination);
            if (files.TryGetValue(destination, out var pending))
            {
                if (Paths.Equals(file, pending.Source)) return true;
                report.Add("Conflict · " + destination + " (also from " + file + ")");
                return false;
            }
            if (File.Exists(destination))
            {
                var wanted = text is null ? Hash(file, cancellation) : Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
                if (Hash(destination, cancellation) == wanted)
                {
                    report.Add("Already imported · " + destination);
                    return true;
                }
                report.Add("Conflict · keeping " + destination);
                return false;
            }
            if (Directory.Exists(destination))
            {
                report.Add("Conflict · keeping directory " + destination);
                return false;
            }
            report.Add("Copy · " + file + " → " + AsToken(destination));
            files.Add(destination, new(file, destination, text));
            return true;
        }

        IEnumerable<string> ReadDirectories(string option, IEnumerable<string> defaults)
        {
            var value = String(Member(options, $"Path/Automation/{option}"));
            var fallbacks = defaults.ToArray();
            var configured = value is null ? fallbacks.AsEnumerable() :
                AutomationPathResolver.SplitSearchPaths([value]).Select(path => AutomationPathResolver.DecodeTokenPath(path, sourceTokens));
            // Source autoload activation follows the configured list. Bundled
            // include/base locations are still available as supporting files.
            if (option != "Autoload") configured = configured.Concat(fallbacks);
            foreach (var path in configured.Distinct(Paths))
            {
                cancellation.ThrowIfCancellationRequested();
                if (Path.IsPathFullyQualified(path)) yield return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
                else report.Add("Unsupported unresolved Automation path · " + path);
            }
        }

        string MapDirectory(string directory)
        {
            var root = roots.Keys.Where(root => Within(directory, root)).OrderByDescending(root => root.Length).FirstOrDefault();
            if (root is not null) return Path.GetFullPath(Path.Combine(roots[root], Path.GetRelativePath(root, directory)));
            var mapped = Path.Combine(target.User, "automation", "inherited", Identity(directory));
            roots.Add(directory, mapped);
            return mapped;
        }

        string AsToken(string path) => "?user/" + Path.GetRelativePath(target.User, path).Replace('\\', '/');
    }

    public static async Task<string?> ApplyAsync(InheritancePlan plan, ApplicationPaths paths, bool activate,
        CancellationToken cancellation)
    {
        var preferencesChanged = plan.SettingsChanged || activate;
        if (!preferencesChanged && plan.Files.Count == 0) return null;
        var journal = Path.Combine(paths.User, "inheritance-backups", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(journal);
        var completed = new List<(string Destination, string? Backup)>();
        var snapshot = File.Exists(paths.Settings) ? Path.Combine(journal, "settings.json") : null;
        try
        {
            if (snapshot is not null) await CopyAsync(paths.Settings, snapshot, cancellation);
            for (var i = 0; i < plan.Files.Count; i++)
            {
                cancellation.ThrowIfCancellationRequested();
                var file = plan.Files[i];
                if (!Within(file.Destination, paths.User) || HasReparseAncestor(file.Destination))
                    throw new IOException("Unsafe Yoake destination: " + file.Destination);
                var staged = Path.Combine(journal, i.ToString(System.Globalization.CultureInfo.InvariantCulture) + ".stage");
                if (file.Text is null) await CopyAsync(file.Source, staged, cancellation);
                else await File.WriteAllTextAsync(staged, file.Text, cancellation);
                Directory.CreateDirectory(Path.GetDirectoryName(file.Destination)!);
                if (file.ExpectedHash is { } expected)
                {
                    if (!File.Exists(file.Destination) || Hash(file.Destination, cancellation) != expected)
                        throw new IOException("Yoake data changed since preview: " + file.Destination);
                    var backup = Path.Combine(journal, Path.GetFileName(file.Destination));
                    File.Replace(staged, file.Destination, backup);
                    completed.Add((file.Destination, backup));
                }
                else
                {
                    File.Move(staged, file.Destination);
                    completed.Add((file.Destination, null));
                }
            }
            cancellation.ThrowIfCancellationRequested();
            if (preferencesChanged)
            {
                if (snapshot is null ? File.Exists(paths.Settings) : !File.Exists(paths.Settings) ||
                    Hash(snapshot, cancellation) != Hash(paths.Settings, cancellation))
                    throw new IOException("Yoake Settings changed during inheritance. Preview the import again.");
                new SettingsStore(paths.Settings).Save(activate ? plan.ActivatedPreferences : plan.Preferences);
            }
            return journal;
        }
        catch
        {
            foreach (var (destination, backup) in completed.AsEnumerable().Reverse())
                if (backup is null) File.Delete(destination);
                else File.Move(backup, destination, overwrite: true);
            throw;
        }
        finally
        {
            foreach (var path in Directory.EnumerateFiles(journal, "*.stage"))
                File.Delete(path);
        }
    }

    private static async Task CopyAsync(string source, string destination, CancellationToken cancellation)
    {
        if (HasReparseAncestor(source)) throw new IOException("Source changed to a link: " + source);
        await using var input = File.OpenRead(source);
        await using var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, useAsync: true);
        await input.CopyToAsync(output, cancellation);
    }

    private static string[] Append(IEnumerable<string> existing, IEnumerable<string> additions) =>
        existing.Concat(additions).Distinct(Paths).ToArray();
    private static bool IsScript(string path) => Path.GetExtension(path).ToLowerInvariant() is ".lua" or ".moon";
    private static bool IsDependencyToolbox(string path) => Path.GetFileName(path).Contains("DependencyControl", StringComparison.OrdinalIgnoreCase);
    private static string Identity(string path) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(path.ToUpperInvariant())))[..16].ToLowerInvariant();
    private static bool Within(string path, string root)
    {
        var relative = Path.GetRelativePath(root, path);
        return !Path.IsPathRooted(relative) && relative != ".." && !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal);
    }

    private static bool HasReparseAncestor(string path)
    {
        for (string? segment = path; segment is not null; segment = Path.GetDirectoryName(segment))
            if (File.Exists(segment) || Directory.Exists(segment))
                if ((File.GetAttributes(segment) & FileAttributes.ReparsePoint) != 0) return true;
        return false;
    }

    private static string Hash(string path, CancellationToken cancellation)
    {
        using var file = File.OpenRead(path);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[65536];
        int count;
        while ((count = file.Read(buffer)) != 0)
        {
            cancellation.ThrowIfCancellationRequested();
            hash.AppendData(buffer.AsSpan(0, count));
        }
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    private static Dictionary<string, string> Tokens(string data, string user, string local, string temp) =>
        new() { ["?data"] = data, ["?user"] = user, ["?local"] = local, ["?temp"] = temp };
    private static JsonNode? ReadJson(string path) =>
        File.Exists(path) && !HasReparseAncestor(path)
            ? JsonNode.Parse(File.ReadAllText(path), documentOptions: new()
            {
                AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip
            })
            : null;
    private static JsonNode? Member(JsonNode? node, string path)
    {
        foreach (var key in path.Split('/')) node = (node as JsonObject)?[key];
        return node;
    }
    private static T? Value<T>(JsonNode? node) where T : struct =>
        node is JsonValue value && value.TryGetValue<T>(out var result) ? result : null;
    private static string? String(JsonNode? node) =>
        node is JsonValue value && value.TryGetValue<string>(out var result) ? result : null;
}
