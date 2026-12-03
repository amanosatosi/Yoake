using System.Runtime.InteropServices;
using Microsoft.Win32;
using System.Runtime.Versioning;

namespace Yoake.Native;

public sealed unsafe partial class WindowsFontFileResolver
{
    // The resolver and catalog share the same refreshed DirectWrite collection
    // and local loader. This discovery does not hash, copy or open the files.
    [SupportedOSPlatform("windows")]
    public string[] GetInstalledFontFiles(CancellationToken token = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var familyCount = ((delegate* unmanaged[Stdcall]<nint, uint>)Method(_collection, 3))(_collection);
        for (uint i = 0; i < familyCount && i < 50000; i++)
        {
            token.ThrowIfCancellationRequested();
            nint family = 0;
            try
            {
                if (((delegate* unmanaged[Stdcall]<nint, uint, nint*, int>)Method(_collection, 4))(_collection, i, &family) < 0)
                    continue;
                var fontCount = ((delegate* unmanaged[Stdcall]<nint, uint>)Method(family, 4))(family);
                for (uint j = 0; j < fontCount && j < 4096; j++)
                {
                    token.ThrowIfCancellationRequested();
                    nint font = 0, face = 0;
                    try
                    {
                        if (((delegate* unmanaged[Stdcall]<nint, uint, nint*, int>)Method(family, 5))(family, j, &font) < 0 ||
                            ((delegate* unmanaged[Stdcall]<nint, nint*, int>)Method(font, 13))(font, &face) < 0)
                            continue;
                        uint count = 0;
                        var getFiles = (delegate* unmanaged[Stdcall]<nint, uint*, nint*, int>)Method(face, 4);
                        if (getFiles(face, &count, null) < 0 || count is 0 or > 16) continue;
                        var files = new nint[count];
                        try
                        {
                            fixed (nint* pointer = files)
                                if (getFiles(face, &count, pointer) < 0) continue;
                            foreach (var file in files)
                            {
                                try { paths.Add(FilePath(file)); }
                                catch (Exception error) when (error is COMException or IOException or ArgumentException or
                                    InvalidOperationException or InvalidCastException or UnauthorizedAccessException or NotSupportedException) { }
                            }
                        }
                        finally { foreach (var file in files) Release(file); }
                    }
                    finally { Release(face); Release(font); }
                }
            }
            finally { Release(family); }
        }
        // Older collection views can omit fonts registered for the current
        // user. Read only registered entries, never arbitrary font directories.
        AddUserFonts(paths, token);
        return paths.ToArray();
    }

    [SupportedOSPlatform("windows")]
    private static void AddUserFonts(HashSet<string> paths, CancellationToken token)
    {
        try
        {
            using var fonts = Registry.CurrentUser.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Fonts");
            if (fonts is null) return;
            var directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Microsoft", "Windows", "Fonts");
            foreach (var key in fonts.GetValueNames())
            {
                token.ThrowIfCancellationRequested();
                if (fonts.GetValue(key) is not string value || string.IsNullOrWhiteSpace(value)) continue;
                try
                {
                    var absolute = Path.GetFullPath(value, directory);
                    if (File.Exists(absolute)) paths.Add(absolute);
                }
                catch (Exception error) when (error is ArgumentException or IOException or NotSupportedException) { }
            }
        }
        catch (Exception error) when (error is UnauthorizedAccessException or IOException or System.Security.SecurityException) { }
    }
}
