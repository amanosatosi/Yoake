using System.Reflection.PortableExecutable;

namespace Yoake.Core.Automation;

// Shared by the copy-only installer and the runtime loader. PE inspection
// reads headers and import descriptors without mapping an executable image.
internal static class WindowsAutomationLibrary
{
    internal static bool IsRuntimeName(string name) =>
        name.Equals("lua51.dll", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("lua52-yoake.dll", StringComparison.OrdinalIgnoreCase) ||
        name.StartsWith("yoake-automation", StringComparison.OrdinalIgnoreCase);

    internal static void ValidateImage(string path)
    {
        using var stream = File.OpenRead(path);
        using var image = new PEReader(stream);
        CheckHeader(image);
    }

    internal static void ValidateForLoad(string path, bool modern)
    {
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        Check(path);

        void Check(string file)
        {
            if (!visited.Add(file)) return;
            if (IsRuntimeName(Path.GetFileName(file)))
                throw new InvalidDataException($"'{file}' is a Yoake runtime name, reserved for the packaged Automation engines.");
            using var stream = File.OpenRead(file);
            using var image = new PEReader(stream);
            CheckHeader(image);
            var header = image.PEHeaders.PEHeader!;
            foreach (var import in Imports(image, header.ImportTableDirectory, false)
                .Concat(Imports(image, header.DelayImportTableDirectory, true)))
            {
                if (import.Equals("lua51.dll", StringComparison.OrdinalIgnoreCase) ||
                    import.Equals("lua52-yoake.dll", StringComparison.OrdinalIgnoreCase))
                {
                    var wantsModern = import.Equals("lua52-yoake.dll", StringComparison.OrdinalIgnoreCase);
                    if (wantsModern != modern)
                        throw new InvalidDataException($"'{file}' imports {import} and cannot load in this Automation profile.");
                    if (File.Exists(Path.Combine(Path.GetDirectoryName(file)!, import)))
                        throw new InvalidDataException($"'{file}' ships a private {import}, which would conflict with Yoake's interpreter.");
                    continue;
                }
                if (import.IndexOfAny(['/', '\\', ':']) >= 0)
                    throw new InvalidDataException($"'{file}' has a path-qualified native dependency: {import}.");
                var sibling = Path.Combine(Path.GetDirectoryName(file)!, import);
                if (File.Exists(sibling)) Check(sibling);
            }
        }
    }

    private static void CheckHeader(PEReader image)
    {
        var header = image.PEHeaders;
        var machine = header.CoffHeader.Machine;
        if (header.PEHeader?.Magic != PEMagic.PE32Plus || machine != Machine.Amd64 ||
            (header.CoffHeader.Characteristics & Characteristics.Dll) == 0 || header.CorHeader is not null)
            throw new InvalidDataException($"Expected an unmanaged Windows x64 DLL. Found {machine}.");
    }

    private static IEnumerable<string> Imports(PEReader image, DirectoryEntry directory, bool delayed)
    {
        if (directory.RelativeVirtualAddress == 0 || directory.Size == 0) yield break;
        var table = image.GetSectionData(directory.RelativeVirtualAddress);
        var stride = delayed ? 32 : 20;
        var limit = Math.Min(table.Length, directory.Size);
        for (var offset = 0; offset <= limit - stride; offset += stride)
        {
            var name = ImportName(image, table, offset, stride, delayed);
            if (name is null) yield break;
            yield return name;
        }
        throw new BadImageFormatException("The native import table has no terminator.");
    }

    // BlobReader is a ref struct in some target frameworks. Keep it outside
    // the iterator's suspended state.
    private static string? ImportName(PEReader image, PEMemoryBlock table, int offset, int stride, bool delayed)
    {
        var row = table.GetReader(offset, stride);
        var flags = row.ReadInt32();
        row.Offset = delayed ? 4 : 12;
        var nameAddress = row.ReadInt32();
        if (flags == 0 && nameAddress == 0) return null;
        if (delayed && (flags & 1) == 0)
            throw new BadImageFormatException("The delay import table does not use relative addresses.");
        var name = image.GetSectionData(nameAddress).GetReader();
        var length = 0;
        while (length < 260 && name.RemainingBytes > 0)
        {
            if (name.ReadByte() == 0)
            {
                if (length == 0) break;
                name.Offset = 0;
                return name.ReadUTF8(length);
            }
            length++;
        }
        throw new BadImageFormatException("Invalid native import name.");
    }
}
