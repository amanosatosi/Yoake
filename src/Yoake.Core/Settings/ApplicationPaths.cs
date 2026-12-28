namespace Yoake.Core.Settings;

public sealed record ApplicationPaths(string Data, string User, string Local, string Temp, bool IsPortable)
{
    public const string PortableMarker = "yoake.portable";
    public string Settings => Path.Combine(User, "settings.json");
    public string Logs => Path.Combine(Local, "logs");

    public static ApplicationPaths ForCurrentProcess(string? profile = null) => Resolve(
        AppContext.BaseDirectory,
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        Path.GetTempPath(), profile);

    public static ApplicationPaths Resolve(string application, string roaming, string local, string temp,
        string? profile = null)
    {
        application = Path.TrimEndingDirectorySeparator(Path.GetFullPath(application));
        var portable = File.Exists(Path.Combine(application, PortableMarker));
        if (profile is not null)
            return ForProfile(application, profile);
        return portable
            ? new(application, Path.Combine(application, "config"), Path.Combine(application, "local"),
                Path.Combine(application, "local", "temp"), true)
            : new(application, Path.Combine(roaming, "Yoake"), Path.Combine(local, "Yoake"), temp, false);
    }

    public static ApplicationPaths ForProfile(string application, string profile) =>
        new(Path.TrimEndingDirectorySeparator(Path.GetFullPath(application)), Path.GetFullPath(profile),
            Path.GetFullPath(profile), Path.Combine(Path.GetFullPath(profile), "temp"), false);

    public string ResolvePersistent(string value, string baseDirectory)
    {
        var fullPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(value, baseDirectory));
        if (!IsPortable) return fullPath;
        var relative = Path.GetRelativePath(Data, fullPath);
        if (Path.IsPathRooted(relative) || relative == ".." ||
            relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            throw new ArgumentException("Choose a location inside this portable Yoake directory.");
        for (var current = fullPath; !string.Equals(current, Data, StringComparison.OrdinalIgnoreCase);
            current = Path.GetDirectoryName(current)!)
            if ((File.Exists(current) || Directory.Exists(current)) &&
                (File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                throw new ArgumentException("Choose a location without a junction or symbolic link.");
        return fullPath;
    }

    public void Prepare()
    {
        if (!IsPortable) return;
        try
        {
            foreach (var directory in new[] { Data, User, Local, Temp, Logs })
            {
                _ = ResolvePersistent(directory, Data);
                Directory.CreateDirectory(directory);
                var probe = Path.Combine(directory, $".yoake-write-{Guid.NewGuid():N}");
                using var file = new FileStream(probe, FileMode.CreateNew, FileAccess.Write,
                    FileShare.None, 1, FileOptions.DeleteOnClose);
                file.WriteByte(0);
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        {
            throw new IOException($"The portable Yoake directory is not writable: {Data}. Extract Yoake to a directory you can write to.", error);
        }
    }
}
