namespace Yoake.Core.Automation;

public sealed class AutomationPathResolver
{
    private readonly string _masterDirectory;
    private readonly IReadOnlyDictionary<string, string> _tokens;
    private readonly string[] _configuredIncludes;
    private readonly string? _trustedInclude;
    private readonly bool _modernDirectory;
    private readonly bool _modern;
    public bool IsModern => _modern;
    public AutomationCompatibility Compatibility { get; }
    private AutomationCompatibility? CompatibilityOverride { get; }
    public IReadOnlyList<string> IncludeDirectories { get; }
    public string PackagePath => string.Join(';', IncludeDirectories.SelectMany(p => new[] { Path.Combine(p, "?.lua"), Path.Combine(p, "?", "init.lua") })) + ";";

    public AutomationPathResolver(string masterScript, IEnumerable<string> configuredIncludes,
        IReadOnlyDictionary<string, string>? tokens = null, AutomationCompatibility? compatibilityOverride = null)
    {
        if (!Path.IsPathFullyQualified(masterScript)) throw new ArgumentException("Master script path must be absolute.");
        _masterDirectory = Path.GetDirectoryName(Path.GetFullPath(masterScript))!;
        _tokens = tokens ?? new Dictionary<string, string>();
        _configuredIncludes = SplitSearchPaths(configuredIncludes).ToArray();
        CompatibilityOverride = compatibilityOverride;
        var comparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var modernRoots = new[] { "?user", "?data" }.Where(_tokens.ContainsKey)
            .Select(key=>Path.Combine(_tokens[key],"automation-3.5-above")).ToArray();
        _modernDirectory = modernRoots.Any(root => IsWithin(masterScript, root));
        Compatibility = compatibilityOverride ?? (_modernDirectory ? AutomationCompatibility.Aegisub35 : AutomationCompatibility.Aegisub322);
        _modern = Compatibility != AutomationCompatibility.Aegisub322;
        if (_tokens.TryGetValue("?data", out var data))
            _trustedInclude = Path.Combine(data, _modern ? "automation-3.5-above" : "automation", "include");
        var includes = _modern ? modernRoots.Select(root => Path.Combine(root, "include")).Concat(_configuredIncludes.Select(DecodePath)) : _configuredIncludes.Select(DecodePath);
        IncludeDirectories = new[] { _masterDirectory }.Concat(includes
            .Where(p => Path.IsPathFullyQualified(p) && Directory.Exists(p)).Select(Path.GetFullPath)).Distinct(comparer).ToArray();
    }

    public AutomationPathResolver ForScriptSource(string masterScript, string source)
    {
        var compatibility = AutomationCompatibilityClassifier.Classify(source, _modernDirectory, CompatibilityOverride);
        return compatibility == Compatibility ? this : new(masterScript, _configuredIncludes, _tokens, compatibility);
    }

    public AutomationLoadSource InspectSource(string masterScript, string source, CancellationToken cancellationToken = default)
    {
        var inspection = AutomationCompatibilityClassifier.Inspect(source, _modernDirectory, CompatibilityOverride, cancellationToken);
        return new(masterScript, source, WithCompatibility(masterScript, inspection.Compatibility), inspection);
    }

    internal AutomationPathResolver WithCompatibility(string script, AutomationCompatibility compatibility) =>
        compatibility == Compatibility ? this : new(script, _configuredIncludes, _tokens, compatibility);

    private static bool IsWithin(string path,string root)
    {
        if(!Path.IsPathFullyQualified(root))return false;
        var relative=Path.GetRelativePath(Path.GetFullPath(root),Path.GetFullPath(path));
        return !Path.IsPathFullyQualified(relative) && relative!=".." && !relative.StartsWith(".."+Path.DirectorySeparatorChar,StringComparison.Ordinal);
    }

    public string RewriteProfilePath(string path)
    {
        if(_modern)
            foreach(var token in new[]{"?user/automation","?user\\automation","?data/automation","?data\\automation"})
                if(path.Equals(token,StringComparison.Ordinal) || path.StartsWith(token+"/",StringComparison.Ordinal) || path.StartsWith(token+"\\",StringComparison.Ordinal))
                {path=path[..(token.Length-"automation".Length)]+"automation-3.5-above"+path[token.Length..];break;}
        return path;
    }

    public string DecodePath(string path)
    {
        return DecodeTokenPath(RewriteProfilePath(path), _tokens);
    }

    public static IEnumerable<string> SplitSearchPaths(IEnumerable<string> values) =>
        values.SelectMany(value => value.Split(['|', '\r', '\n'],
            StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));

    public static string DecodeTokenPath(string path, IReadOnlyDictionary<string, string> tokens)
    {
        if (path.StartsWith('?'))
            foreach (var (token, root) in tokens)
                if (root.Length > 0 && path.StartsWith(token, StringComparison.Ordinal))
                    return path.Length == token.Length ? root :
                        Path.Combine(root, Preferred(path[token.Length..].TrimStart('/', '\\')));
        return Preferred(path);
    }

    private static string Preferred(string path) =>
        path.Replace('/', Path.DirectorySeparatorChar).Replace('\\', Path.DirectorySeparatorChar);

    public string ResolveInclude(string name)
    {
        var normalized = name.Replace('\\', Path.DirectorySeparatorChar).Replace('/', Path.DirectorySeparatorChar);
        if (TrustedModule(Path.ChangeExtension(normalized, null).Replace(Path.DirectorySeparatorChar, '.')) &&
            _trustedInclude is { } trusted && Path.Combine(trusted, normalized) is { } protectedPath &&
            IsWithin(protectedPath, trusted) && File.Exists(protectedPath))
            return protectedPath;
        if (name.IndexOfAny(['/', '\\']) >= 0 || Path.IsPathFullyQualified(name))
        {
            var candidate = Path.GetFullPath(normalized, _masterDirectory);
            if (File.Exists(candidate)) return candidate;
        }
        else
            foreach (var directory in IncludeDirectories)
            {
                var candidate = Path.Combine(directory, normalized);
                if (File.Exists(candidate)) return candidate;
            }
        throw new FileNotFoundException($"Lua include not found: {name}", name);
    }

    public string? ResolveModule(string name, string? packagePath = null)
    {
        var module = name.Replace('.', Path.DirectorySeparatorChar);
        var templates = (packagePath ?? PackagePath).Split(';', StringSplitOptions.RemoveEmptyEntries).AsEnumerable();
        if (_trustedInclude is { } trusted && name.IndexOfAny(['/', '\\', ':']) < 0 && TrustedModule(name))
        {
            var candidates = new[] { Path.Combine(trusted, "?.lua"), Path.Combine(trusted, "?", "init.lua") };
            templates = candidates.Concat(templates);
        }
        foreach (var template in templates)
        {
            var path = template.Replace("?", module, StringComparison.Ordinal);
            // Modified relative package.path entries remain master-relative,
            // avoiding process CWD changes affecting other document sessions.
            path = Path.GetFullPath(path, _masterDirectory);
            if (Path.GetExtension(path).Equals(".lua", StringComparison.OrdinalIgnoreCase))
            {
                var moon = Path.ChangeExtension(path, ".moon");
                if (File.Exists(moon)) return moon;
            }
            if (File.Exists(path)) return path;
        }
        return null;
    }

    private static bool TrustedModule(string name) =>
        name is "aegisub" or "karaskel" or "karaskel-auto4" or "mangetsu-karaskel" or "moonscript"
            or "utils" or "utils-auto4" or "unicode" or "unicode-monkeypatch" or "clipboard" or "re" or "lfs" ||
        name.StartsWith("aegisub.", StringComparison.Ordinal) ||
        name.StartsWith("moonscript.", StringComparison.Ordinal);

    public static IReadOnlyList<string> Discover(IEnumerable<string> directories, CancellationToken cancellationToken,
        Action<string, Exception>? report = null)
    {
        var comparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        HashSet<string> visited = new(comparer);
        List<string> paths = [];
        foreach (var directory in directories)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                if (!Path.IsPathFullyQualified(directory)) throw new ArgumentException("Autoload directories must be absolute.");
                if (!Directory.Exists(directory)) continue;
                var original = Path.GetFullPath(directory);
                var canonical = CanonicalDirectory(new DirectoryInfo(original));
                if (!visited.Add(canonical)) continue;
                var files = new List<string>();
                foreach (var path in Directory.EnumerateFiles(original))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (Path.GetExtension(path).ToLowerInvariant() is ".lua" or ".moon") files.Add(path);
                }
                paths.AddRange(files.Order(comparer).ThenBy(path => path, StringComparer.Ordinal));
            }
            catch (Exception error) when (report is not null && error is IOException or UnauthorizedAccessException or ArgumentException)
            { report(directory, error); }
        }
        return paths;
    }

    private static string CanonicalDirectory(DirectoryInfo directory)
    {
        if (directory.Parent is not { } parent) return directory.FullName;
        var candidate = new DirectoryInfo(Path.Combine(CanonicalDirectory(parent), directory.Name));
        return Path.TrimEndingDirectorySeparator(candidate.Attributes.HasFlag(FileAttributes.ReparsePoint)
            ? candidate.ResolveLinkTarget(returnFinalTarget: true)?.FullName ?? candidate.FullName : candidate.FullName);
    }
}
