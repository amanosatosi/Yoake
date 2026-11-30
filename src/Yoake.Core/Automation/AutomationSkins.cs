using System.Security.Cryptography;
using System.Text;
using System.Xml;

namespace Yoake.Core.Automation;

public sealed record AutomationSkinTarget(string? PackageId, string? Name, string? Author, string? Path, string? Macro)
{
    public bool IsGlobal { get; init; }

    public bool Matches(IAutomationScript script)
    {
        var metadata = script.Metadata;
        var path = script.Path.Replace('\\', '/');
        return !IsGlobal && (PackageId is null || Same(PackageId, metadata.PackageId)) &&
            (Name is null || Same(Name, metadata.Name)) && (Author is null || Same(Author, metadata.Author)) &&
            (Path is null || Same(Path, path) || path.EndsWith('/' + Path, StringComparison.OrdinalIgnoreCase)) &&
            (Macro is null || script.Macros.Any(m => Same(Macro, m.Name)));
    }

    private static bool Same(string a, string? b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}

public sealed record AutomationExternalSkin(string Id, string Name, string Path, bool Bundled,
    IReadOnlyList<AutomationSkinTarget> Targets, AutomationAppearance Appearance)
{
    public bool IsGlobal => Targets.Count == 1 && Targets[0].IsGlobal;
    public override string ToString() => Name;
}

public sealed class AutomationSkinLibrary
{
    private readonly AutomationArtworkCache _artwork = new();

    public IReadOnlyList<AutomationExternalSkin> Load(string installed, string user, IReadOnlyList<string> includes,
        Action<string> report, CancellationToken cancellationToken)
    {
        var skins = new List<AutomationExternalSkin>();
        ReadDirectory(installed, true);
        if (!string.Equals(user, installed, StringComparison.OrdinalIgnoreCase)) ReadDirectory(user, false);
        return skins.OrderBy(skin => skin.Bundled).ThenBy(skin => skin.Id, StringComparer.Ordinal)
            .ThenBy(skin => skin.Path, StringComparer.Ordinal).ToArray();

        void ReadDirectory(string directory, bool bundled)
        {
            try
            {
                if (!Directory.Exists(directory)) return;
                var paths = Directory.EnumerateFiles(directory, "*.xml").Take(257).ToArray();
                if (paths.Length > 256)
                {
                    report($"'{directory}' contains more than 256 appearance files. Remove excess files and rescan.");
                    return;
                }
                foreach (var file in paths.Order(StringComparer.Ordinal))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    try
                    {
                        if (File.GetAttributes(file).HasFlag(FileAttributes.ReparsePoint))
                            throw new FormatException("Appearance file is a symbolic link.");
                        using var stream = File.OpenRead(file);
                        if (stream.Length > AutomationSkinXml.MaximumBytes) throw new FormatException("Appearance exceeds 256 KiB.");
                        var bytes = new byte[checked((int)stream.Length + 1)];
                        var length = stream.ReadAtLeast(bytes, bytes.Length, throwOnEndOfStream: false);
                        if (length == bytes.Length) throw new FormatException("Appearance changed during reading. Rescan to apply it.");
                        using var xml = new MemoryStream(bytes, 0, length, writable: false);
                        var styles = new AutomationAppearanceReader(_artwork, new[] { directory }.Concat(includes).ToArray());
                        skins.Add(AutomationSkinXml.Read(xml, file, bundled, styles));
                    }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException or FormatException or XmlException or ArgumentException or InvalidOperationException)
                    {
                        report($"Appearance '{file}': {error.Message}");
                    }
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                report($"Appearance directory '{directory}': {error.Message}");
            }
        }
    }

    public static IReadOnlyDictionary<IAutomationScript, IReadOnlyList<AutomationExternalSkin>> Match(
        IReadOnlyList<AutomationExternalSkin> skins, IReadOnlyList<IAutomationScript> scripts, Action<string>? report = null)
    {
        var comparison = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var distinct = scripts.GroupBy(script => script.Path, comparison).Select(group => group.ToArray()).ToArray();
        var matches = new Dictionary<IAutomationScript, List<AutomationExternalSkin>>(ReferenceEqualityComparer.Instance);
        foreach (var skin in skins.Where(skin => !skin.IsGlobal))
        {
            foreach (var target in skin.Targets)
            {
                var candidates = distinct.Where(group => group.Any(target.Matches)).Take(2).ToArray();
                if (candidates.Length > 1)
                {
                    report?.Invoke($"Appearance '{skin.Name}' matches more than one script. Add a package ID or path to disambiguate.");
                    continue;
                }
                if (candidates.Length == 0) continue;
                foreach (var script in candidates[0].Where(target.Matches))
                {
                    if (!matches.TryGetValue(script, out var list)) matches.Add(script, list = []);
                    if (!list.Any(candidate => candidate.Id == skin.Id)) list.Add(skin);
                }
            }
        }
        return matches.ToDictionary(pair => pair.Key, pair => (IReadOnlyList<AutomationExternalSkin>)pair.Value.ToArray(),
            (IEqualityComparer<IAutomationScript>)ReferenceEqualityComparer.Instance);
    }
}

public static class AutomationScriptIdentity
{
    public static string For(IAutomationScript script)
    {
        if (!string.IsNullOrWhiteSpace(script.Metadata.PackageId)) return Key("package", script.Metadata.PackageId.ToUpperInvariant());
        if (!string.IsNullOrWhiteSpace(script.Metadata.Author) && !string.IsNullOrWhiteSpace(script.Metadata.Name))
            return Key("metadata", script.Metadata.Author.ToUpperInvariant(), script.Metadata.Name.ToUpperInvariant());
        return ForPath(script.Path);
    }

    public static string ForPath(string path) => Key("path", OperatingSystem.IsWindows() ? path.ToUpperInvariant() : path);

    public static string Key(string scope, params string[] parts)
    {
        var value = string.Concat(parts.Select(part => FormattableString.Invariant($"{part.Length}:{part}")));
        return scope + "/" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
    }
}
