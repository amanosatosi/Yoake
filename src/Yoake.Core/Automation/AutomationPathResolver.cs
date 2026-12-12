namespace Yoake.Core.Automation;

public sealed class AutomationPathResolver
{
    private readonly string _masterDirectory;
    private readonly IReadOnlyDictionary<string, string> _tokens;
    private readonly string[] _configuredIncludes;
    private readonly string? _trustedInclude;
    private readonly string[] _nativeDirectories;
    private readonly bool _modernDirectory;
    private readonly bool _modern;
    public bool IsModern => _modern;
    public AutomationCompatibility Compatibility { get; }
    private AutomationCompatibility? CompatibilityOverride { get; }
    public IReadOnlyList<string> IncludeDirectories { get; }
    public string PackagePath => Templates(IncludeDirectories.SelectMany(p =>
        new[] { Path.Combine(p, "?.lua"), Path.Combine(p, "?", "init.lua") }));
    public string PackageCPath => Templates(_nativeDirectories.Select(p => Path.Combine(p, "?.dll")));
    private static string Templates(IEnumerable<string> paths) => string.Join(';', paths.Select(path => path.Replace('\\', '/')));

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
        var roots = _modern ? modernRoots : new[] { "?user", "?data" }.Where(_tokens.ContainsKey)
            .Select(key => Path.Combine(_tokens[key], "automation")).ToArray();
        var includes = _configuredIncludes.Select(DecodePath).Concat(roots.SelectMany(root =>
            new[] { Path.Combine(root, "include"), Path.Combine(root, "modules") }));
        IncludeDirectories = new[] { _masterDirectory }.Concat(includes
            .Where(p => Path.IsPathFullyQualified(p) && Directory.Exists(p)).Select(Path.GetFullPath)).Distinct(comparer).ToArray();
        _nativeDirectories = IncludeDirectories.Concat(roots.SelectMany(root => new[] { Path.Combine(root, "bin"), root })
            .Where(Directory.Exists)).Distinct(comparer).ToArray();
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
        var reserved = TrustedModule(name);
        if (_trustedInclude is { } trusted && name.IndexOfAny(['/', '\\', ':']) < 0 && reserved)
        {
            var candidates = new[] { Path.Combine(trusted, "?.lua"), Path.Combine(trusted, "?", "init.lua") };
            templates = candidates;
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

    public string? ResolveNativeLibrary(string name, string? packageCPath, bool module)
    {
        if (!OperatingSystem.IsWindows()) return null;
        if (string.IsNullOrWhiteSpace(name) || name.IndexOfAny(['?', ';', '\0']) >= 0)
            throw new ArgumentException($"Invalid native Automation library name: {name}");
        var path = Preferred(name);
        var explicitlyQualified = Path.IsPathFullyQualified(path) || path.Contains(Path.DirectorySeparatorChar);
        if (explicitlyQualified)
        {
            if (module) return null;
            if (!path.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)) path += ".dll";
            return Existing(Path.GetFullPath(path, _masterDirectory));
        }

        var dllSuffix = path.EndsWith(".dll", StringComparison.OrdinalIgnoreCase);
        var stem = dllSuffix ? path[..^4] : path;
        if (stem.Length == 0 || stem.StartsWith('.') || stem.EndsWith('.') ||
            stem.Contains("..", StringComparison.Ordinal) || stem.Contains(':'))
            throw new ArgumentException($"Invalid native Automation library name: {name}");
        var nested = stem.Replace('.', Path.DirectorySeparatorChar);
        foreach (var template in (packageCPath ?? PackageCPath).Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            var candidate = Path.GetFullPath(Preferred(template).Replace("?", nested), _masterDirectory);
            if (candidate.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) && Existing(candidate) is { } found)
                return found;
        }
        // ffi.load also accepts Windows system names such as "kernel32".
        // Pass the fully qualified System32 file to LuaJIT to avoid CWD/PATH.
        if (!module && !stem.Contains('.'))
        {
            var system = Path.Combine(Environment.SystemDirectory, stem + ".dll");
            if (File.Exists(system)) return system;
        }
        return null;

        string? Existing(string candidate)
        {
            if (!File.Exists(candidate)) return null;
            WindowsAutomationLibrary.ValidateForLoad(candidate, _modern);
            return candidate;
        }
    }

    internal string? BundledAutoloadIdentity(string path)
    {
        if (!_tokens.TryGetValue("?data", out var data)) return null;
        var relative = Path.GetRelativePath(data, path).Replace('\\', '/');
        var parts = relative.Split('/');
        if (parts.Length != 3 || parts[0] is not ("automation" or "automation-3.5-above") || parts[1] != "autoload")
            return null;
        // These are paired entries in the shipped 3.2.2 and 3.5.1 packs.
        return parts[2] is "cleantags-autoload.lua" or "kara-templater.lua" or "karaoke-auto-leadin.lua" or
            "macro-1-edgeblur.lua" or "macro-2-mkfullwitdh.lua" or "select-overlaps.moon" or "strip-tags.lua"
            ? "yoake.bundled/" + parts[2] : null;
    }

    private bool TrustedModule(string name) =>
        // Keep provider-sensitive native wrappers isolated. Legacy authoring
        // libraries may be customized in master/configured/user include paths.
        name is "aegisub" or "mangetsu-karaskel" or "moonscript" or "unicode" or "unicode-monkeypatch" or "clipboard" or "re" or "lfs" ||
        (_modern && name is ("karaskel" or "karaskel-auto4" or "utils" or "utils-auto4")) ||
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
