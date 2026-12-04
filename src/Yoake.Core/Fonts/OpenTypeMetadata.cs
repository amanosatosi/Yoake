using System.Buffers.Binary;
using System.Text;

namespace Yoake.Core.Fonts;

public sealed record OpenTypeFaceMetadata(int Index,ushort? EmbeddingFlags,bool Variable,string[] Families,string[] FullNames,string[] Faces,string[] License);
public sealed record OpenTypeCatalogFace(OpenTypeFaceMetadata Metadata, int Weight, int Width, int Style,
    FontCoverage Coverage);

public sealed record OpenTypeMetadata(OpenTypeFaceMetadata[] Faces)
{
    public bool CopyRestricted=>Faces.Any(f=>f.EmbeddingFlags is {} flags&&(flags&0x0202)!=0);
    public bool RightsUnknown=>Faces.Any(f=>f.EmbeddingFlags is null);
    public static OpenTypeMetadata Read(Stream stream,CancellationToken token=default)
    {
        return new(ReadFaces(stream, false, token).Select(face => face.Metadata).ToArray());
    }

    public static OpenTypeCatalogFace[] ReadCatalog(Stream stream, CancellationToken token = default) =>
        ReadFaces(stream, true, token);

    private static OpenTypeCatalogFace[] ReadFaces(Stream stream, bool classify, CancellationToken token)
    {
        var result = new List<OpenTypeCatalogFace>();
        foreach (var directory in ReadDirectories(stream, token))
        {
            var tables = directory.Tables;
            byte[] Table(string tag, int limit)
            {
                if (!tables.TryGetValue(tag, out var entry)) return [];
                if (entry.Length > limit) throw new InvalidDataException($"Font {tag} table exceeds the metadata limit.");
                return ReadAt(stream, entry.Offset, (int)entry.Length, token);
            }
            var names = Table("name", 1024 * 1024);
            var decoded = names.Length == 0 ? [] : ReadNames(names);
            string[] Names(params int[] ids) => ids.SelectMany(id => decoded.GetValueOrDefault(id) ?? [])
                .Where(name => !string.IsNullOrWhiteSpace(name) && !name.Any(char.IsControl))
                .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            var os2 = Table("OS/2", 4096);
            var head = classify ? Table("head", 4096) : [];
            var style = os2.Length >= 64 && (U16(os2, 62) & 512) != 0 ? 2 :
                (os2.Length >= 64 && (U16(os2, 62) & 1) != 0 || head.Length >= 46 && (U16(head, 44) & 2) != 0) ? 1 : 0;
            var weight = os2.Length >= 8 ? Math.Clamp((int)U16(os2, 4), 1, 1000)
                : head.Length >= 46 && (U16(head, 44) & 1) != 0 ? 700 : 400;
            var width = os2.Length >= 8 && U16(os2, 6) is >= 1 and <= 9 ? U16(os2, 6) : 5;
            var variable = tables.ContainsKey("fvar");
            var metadata = new OpenTypeFaceMetadata(result.Count, os2.Length >= 10 ? U16(os2, 8) : null,
                variable, classify ? (variable ? Names(16, 1, 21) : Names(1, 16, 21)) : Names(16, 1),
                classify ? Names(4, 6) : Names(4), Names(17, 2), Names(13, 14));
            var maxp = classify ? Table("maxp", 4096) : [];
            var coverage = classify
                ? new OpenTypeCoverage(Table("cmap", 8 * 1024 * 1024), Table("GSUB", 16 * 1024 * 1024),
                    Table("GPOS", 16 * 1024 * 1024), maxp.Length >= 6 ? U16(maxp, 4) : 65536).Classify(token)
                : FontCoverage.Unknown;
            result.Add(new(metadata, weight, width, style, coverage));
        }
        return result.ToArray();
    }

    // Isolate one face from a TTC/OTC for a platform API that accepts a
    // standalone font stream. Table checksums stay valid except for head,
    // whose whole-font checksumAdjustment is recomputed.
    public static Stream OpenPreviewFace(Stream source, int faceIndex, CancellationToken token = default)
    {
        var directories = ReadDirectories(source, token);
        if ((uint)faceIndex >= directories.Length) throw new InvalidDataException("The font face is unavailable.");
        var directory = directories[faceIndex];
        var raw = ReadAt(source, 0, 4, token);
        if (!raw.AsSpan().SequenceEqual("ttcf"u8))
        {
            source.Position = 0;
            return source;
        }

        var records = directory.Records;
        var size = 12L + records.Length;
        foreach (var table in directory.Tables.Values) size += (table.Length + 3L) & ~3L;
        if (size > 128 * 1024 * 1024) throw new InvalidDataException("The face exceeds the preview size limit.");
        var bytes = new byte[(int)size];
        directory.Header.CopyTo(bytes, 0);
        records.CopyTo(bytes, 12);
        var offset = 12 + records.Length;
        var adjustment = -1;
        for (var i = 0; i < records.Length; i += 16)
        {
            token.ThrowIfCancellationRequested();
            var tag = Encoding.ASCII.GetString(records, i, 4);
            var table = directory.Tables[tag];
            source.Position = table.Offset;
            source.ReadExactly(bytes.AsSpan(offset, (int)table.Length));
            BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(12 + i + 8), (uint)offset);
            if (tag == "head" && table.Length >= 12) adjustment = offset + 8;
            offset += (int)((table.Length + 3L) & ~3L);
        }
        if (adjustment >= 0)
        {
            bytes.AsSpan(adjustment, 4).Clear();
            uint checksum = 0;
            for (var i = 0; i < bytes.Length; i += 4)
                checksum = unchecked(checksum + U32(bytes, i));
            BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(adjustment), unchecked(0xB1B0AFBAu - checksum));
        }
        return new MemoryStream(bytes, writable: false);
    }

    private sealed record Directory(byte[] Header, byte[] Records, Dictionary<string, (uint Offset, uint Length)> Tables);

    private static Directory[] ReadDirectories(Stream stream, CancellationToken token)
    {
        if (!stream.CanSeek) throw new ArgumentException("Font metadata requires a seekable stream.");
        var header = ReadAt(stream, 0, 12, token);
        uint[] offsets = [0];
        if (U32(header, 0) == 0x74746366)
        {
            var count = U32(header, 8);
            if (count is 0 or > 4096) throw new InvalidDataException("Invalid font collection face count.");
            var index = ReadAt(stream, 12, (int)count * 4, token);
            offsets = Enumerable.Range(0, (int)count).Select(i => U32(index, i * 4)).ToArray();
        }
        var result = new List<Directory>();
        foreach (var offset in offsets)
        {
            var directory = ReadAt(stream, offset, 12, token);
            if (U32(directory, 0) is not (0x00010000 or 0x4F54544F or 0x74727565))
                throw new InvalidDataException("Unsupported OpenType signature.");
            var count = U16(directory, 4);
            if (count is 0 or > 4096) throw new InvalidDataException("Invalid font table count.");
            var records = ReadAt(stream, (long)offset + 12, count * 16, token);
            var tables = new Dictionary<string, (uint, uint)>(StringComparer.Ordinal);
            for (var i = 0; i < records.Length; i += 16)
            {
                var tag = Encoding.ASCII.GetString(records, i, 4);
                var start = U32(records, i + 8);
                var length = U32(records, i + 12);
                if (start > stream.Length - length || !tables.TryAdd(tag, (start, length)))
                    throw new InvalidDataException("Invalid font table directory.");
            }
            result.Add(new(directory, records, tables));
        }
        return result.ToArray();
    }

    private static byte[] ReadAt(Stream stream, long offset, int count, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (offset < 0 || count < 0 || offset > stream.Length - count)
            throw new InvalidDataException("Font table lies outside its file.");
        stream.Position = offset;
        var bytes = new byte[count];
        stream.ReadExactly(bytes);
        return bytes;
    }

    private static ushort U16(ReadOnlySpan<byte> data, int offset) => BinaryPrimitives.ReadUInt16BigEndian(data[offset..]);
    private static uint U32(ReadOnlySpan<byte> data, int offset) => BinaryPrimitives.ReadUInt32BigEndian(data[offset..]);

    public static Dictionary<int,List<string>> ReadNames(ReadOnlySpan<byte> table)
    {
        var result=new Dictionary<int,List<string>>();if(table.Length<6)throw new InvalidDataException("Incomplete font name table.");
        var count=BinaryPrimitives.ReadUInt16BigEndian(table[2..]);var strings=BinaryPrimitives.ReadUInt16BigEndian(table[4..]);
        if(6+count*12>table.Length||strings>table.Length)throw new InvalidDataException("Invalid font name records.");
        for(var i=0;i<count;i++)
        {
            var record=table.Slice(6+i*12,12);var platform=BinaryPrimitives.ReadUInt16BigEndian(record);var encoding=BinaryPrimitives.ReadUInt16BigEndian(record[2..]);var id=BinaryPrimitives.ReadUInt16BigEndian(record[6..]);var length=BinaryPrimitives.ReadUInt16BigEndian(record[8..]);var offset=strings+BinaryPrimitives.ReadUInt16BigEndian(record[10..]);
            if(offset>table.Length-length)throw new InvalidDataException("Font name lies outside its table.");var data=table.Slice(offset,length);string? name=null;
            if(platform==0||platform==3&&encoding is 0 or 1 or 10){if(length%2!=0)throw new InvalidDataException("Odd-length Unicode font name.");name=Encoding.BigEndianUnicode.GetString(data);}
            else if(platform==1&&encoding==0&&data.IndexOfAnyExceptInRange((byte)0,(byte)127)<0)name=Encoding.ASCII.GetString(data);
            if(name is null)continue;if(!result.TryGetValue(id,out var list))result[id]=list=[];if(!list.Contains(name,StringComparer.OrdinalIgnoreCase))list.Add(name);
        }
        return result;
    }
}
