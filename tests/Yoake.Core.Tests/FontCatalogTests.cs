using System.Buffers.Binary;
using System.Text;
using Yoake.Core.Fonts;
using Yoake.Core.Subtitles;

namespace Yoake.Core.Tests;

public sealed class FontCatalogTests
{
    [Fact]
    public void BurmeseRequiresOrthographyMedialsAndShapingWithoutLosingLatin()
    {
        var repertoire = Orthography("my").Concat(Orthography("en")).ToHashSet();
        var unicode = new OpenTypeCoverage(Cmap(repertoire), Layout("mym2"), []).Classify();
        Assert.Contains("my", unicode.Languages);
        Assert.Contains("Mymr", unicode.Scripts);
        Assert.Contains("en", unicode.Languages);
        Assert.Contains("Latn", unicode.Scripts);

        Assert.DoesNotContain("Mymr", new OpenTypeCoverage(Cmap(repertoire), Layout("DFLT"), []).Classify().Scripts);
        Assert.DoesNotContain("Mymr", new OpenTypeCoverage(Cmap(repertoire), Layout("mymr", "locl"), []).Classify().Scripts);
        Assert.DoesNotContain("Mymr", new OpenTypeCoverage(Cmap(repertoire), Layout("mymr", "ccmp"), []).Classify().Scripts);
        Assert.Contains("my", new OpenTypeCoverage(Cmap(repertoire), Layout("mymr", "ccmp"),
            Layout("mymr", "mkmk")).Classify().Languages);
        repertoire.Remove(0x1039);
        var legacyOrIncomplete = new OpenTypeCoverage(Cmap(repertoire), Layout("mymr"), []).Classify();
        Assert.DoesNotContain("my", legacyOrIncomplete.Languages);
        Assert.Contains("Latn", legacyOrIncomplete.Scripts);
    }

    [Fact]
    public void JapaneseNeedsKanaAndTheOrthographyOnOneFace()
    {
        var japanese = Orthography("ja").ToHashSet();
        Assert.Contains("Jpan", new OpenTypeCoverage(Cmap(japanese), [], []).Classify().Scripts);
        japanese.Remove(0x3042);
        Assert.DoesNotContain("ja", new OpenTypeCoverage(Cmap(japanese), [], []).Classify().Languages);
        Assert.DoesNotContain("Jpan", new OpenTypeCoverage(Cmap(Orthography("zh-cn")), [], []).Classify().Scripts);
        Assert.Contains("Hans", new OpenTypeCoverage(Cmap(Orthography("zh-cn")), [], []).Classify().Scripts);
        Assert.Contains("Hant", new OpenTypeCoverage(Cmap(Orthography("zh-tw")), [], []).Classify().Scripts);
    }

    [Fact]
    public void CatalogReadsFacesSeparatelyAndRejectsTruncatedFilesAndUnmappedGlyphs()
    {
        var english = Cmap(Orthography("en"));
        var burmese = Cmap(Orthography("my"));
        var first = Sfnt("Fixture", english, []);
        var second = Sfnt("Fixture", burmese, Layout("mym2"));
        using var collection = new MemoryStream(Collection(first, second));
        var analyzed = OpenTypeMetadata.ReadCatalog(collection);
        Assert.Collection(analyzed, face =>
        {
            Assert.Equal(0, face.Metadata.Index);
            Assert.Contains("en", face.Coverage.Languages);
            Assert.DoesNotContain("my", face.Coverage.Languages);
        }, face =>
        {
            Assert.Equal(1, face.Metadata.Index);
            Assert.Contains("my", face.Coverage.Languages);
            Assert.DoesNotContain("en", face.Coverage.Languages);
        });
        using var isolated = OpenTypeMetadata.OpenPreviewFace(collection, 1);
        Assert.Contains("my", Assert.Single(OpenTypeMetadata.ReadCatalog(isolated)).Coverage.Languages);
        using var truncated = new MemoryStream(first[..^2]);
        Assert.Throws<InvalidDataException>(() => OpenTypeMetadata.ReadCatalog(truncated));
        Assert.False(new OpenTypeCoverage(Cmap([0x1780], firstGlyph: 0), [], []).HasGlyph(0x1780));
        Assert.False(new OpenTypeCoverage(Cmap([0x1780], firstGlyph: 2), [], [], 2).HasGlyph(0x1780));
        Assert.False(new OpenTypeCoverage([0, 0, 0, 1, 0], [], []).HasGlyph(0x1780));
        Assert.True(new OpenTypeCoverage(Cmap([0x20000]), [], []).HasGlyph(0x20000));
    }

    [Fact]
    public void FiltersComposeWithinAFaceAndLeaveExactAssNamesIntact()
    {
        var matching = new CatalogFamily("Quoted Name", ["日本語別名"],
            [new("Semibold", 600, 5, 0, false, new(["Mymr"], ["my"]))]);
        var split = new CatalogFamily("Split", [],
            [new("Regular", 400, 5, 0, false, new(["Mymr"], ["my"])),
             new("Semibold", 600, 5, 0, false, new(["Jpan"], ["ja"]))]);
        var group = Guid.NewGuid();
        var catalog = new[] { matching, split };
        var state = FontOrganization.Empty.SaveGroup(group, "Dialogue").SetMembership(group, ["Quoted Name", "Split"], true)
            .SetMembership(null, ["Quoted Name"], true);
        Assert.Equal("Quoted Name", Assert.Single(FontQuery.Apply(catalog, state, new("Mymr", "my", group, true, "semibold"))).Name);
        Assert.Empty(FontQuery.Apply(catalog, state, new("Mymr", "ja", group)));
        Assert.Empty(FontQuery.Apply([split], state, new("Mymr", Search: "semibold")));
        Assert.Same(matching, Assert.Single(FontQuery.Apply(catalog, state, new(Search: "日本語"))));
        Assert.Equal(2, FontQuery.Apply(catalog, state, new()).Count());
    }

    [Fact]
    public void CollectionOrderingAndUsePersistAndDeletingCollectionDoesNotEraseOtherMembership()
    {
        var path = Path.Combine(Path.GetTempPath(), "yoake-fonts-" + Guid.NewGuid(), "org.json");
        try
        {
            var dialogue = Guid.NewGuid();
            var karaoke = Guid.NewGuid();
            var at = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
            var state = FontOrganization.Empty.SaveGroup(dialogue, "Dialogue").SaveGroup(karaoke, "Karaoke")
                .SetMembership(dialogue, ["A", "B", "C"], true).SetMembership(karaoke, ["A"], true)
                .SetMembership(null, ["A"], true).MoveGroup(karaoke, -1)
                .SaveGroup(dialogue, "Myanmar Dialogue").MoveFonts(["A", "B", "C"], ["B", "C"], dialogue, -1)
                .RecordUse("A", at).RecordUse("a", at.AddMinutes(1)).RecordUse("C", at.AddMinutes(2))
                .SetPickerFilter("StyleFont", new("Mymr", Group: dialogue));
            FontCatalogStorage.WriteOrganization(path, state);
            var restored = FontCatalogStorage.ReadOrganization(path);
            Assert.Equal(new[] { karaoke, dialogue }, restored.Groups.Select(g => g.Id));
            Assert.Equal("Myanmar Dialogue", restored.Groups[1].Name);
            Assert.Equal(2, restored.Usage["A"].Count);
            Assert.Equal("Mymr", restored.PickerFilters["StyleFont"].Script);
            Assert.False(restored.PickerFilters.ContainsKey("UiFontFamily"));
            var catalog = new CatalogFamily[] { new("A", [], []), new("B", [], []), new("C", [], []) };
            Assert.Equal(new[] { "B", "C", "A" }, FontQuery.Apply(catalog, restored, new(Group: dialogue), FontSort.Custom).Select(f => f.Name));
            var filteredMove = restored.MoveFonts(["A", "B", "C"], ["A"], dialogue, -1, ["B", "A"]);
            Assert.Equal(new[] { "A", "C", "B" }, filteredMove.Groups[1].Families);
            Assert.Equal("C", FontQuery.Apply(catalog, restored, new(), FontSort.RecentUse).First().Name);
            Assert.Equal("A", FontQuery.Apply(catalog, restored, new(), FontSort.Frequency).First().Name);
            Assert.Equal("C", FontQuery.Apply(catalog, restored, new(), FontSort.NameDescending).First().Name);
            Assert.Equal("B", FontQuery.Apply(catalog, restored, new(), FontSort.RecentAddition,
                new Dictionary<string, DateTimeOffset> { ["B"] = at }).First().Name);
            var after = restored.RemoveGroup(dialogue);
            Assert.Equal("A", Assert.Single(Assert.Single(after.Groups).Families));
            Assert.Equal("A", Assert.Single(after.Favorites));

            File.WriteAllText(path, "{broken");
            Assert.Empty(FontCatalogStorage.ReadOrganization(path).Groups);
        }
        finally { Directory.Delete(Path.GetDirectoryName(path)!, recursive: true); }
    }

    [Fact]
    public void CacheRequiresCurrentVersionAndMatchingFileStamp()
    {
        var root = Path.Combine(Path.GetTempPath(), "yoake-cache-" + Guid.NewGuid());
        Directory.CreateDirectory(root);
        try
        {
            var file = Path.Combine(root, "fixture.ttf");
            File.WriteAllBytes(file, Sfnt("Fixture", Cmap(Orthography("en")), []));
            var stamp = FontFileStamp.Read(file);
            var cachePath = Path.Combine(root, "cache.json");
            var cache = FontCatalogCache.Empty;
            using (var input = File.OpenRead(file)) cache.Files[file] = new(stamp, OpenTypeMetadata.ReadCatalog(input));
            FontCatalogStorage.WriteCache(cachePath, cache);
            var loaded = FontCatalogStorage.ReadCache(cachePath);
            Assert.True(loaded.TryGet(file, stamp, out var entry));
            Assert.Contains("en", Assert.Single(entry!.Faces).Coverage.Languages);
            File.SetLastWriteTimeUtc(file, new DateTime(stamp.Modified, DateTimeKind.Utc).AddSeconds(2));
            Assert.False(loaded.TryGet(file, FontFileStamp.Read(file), out _));
            Assert.False((loaded with { Version = 0 }).TryGet(file, stamp, out _));
            File.Delete(file);
            Assert.Throws<FileNotFoundException>(() => FontFileStamp.Read(file));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public void RenderFontInputSharesOnlyFontSectionsAndIgnoresOrdinaryTextChanges()
    {
        var bytes = Sfnt("Fixture", Cmap(Orthography("en")), []);
        var editor = new SubtitleEditor(AssDocument.Parse("[Script Info]\nTitle: Before\n"));
        editor.ImportAttachments([PreparedAssAttachment.Create(AssAttachmentKind.Font, "private.ttf", bytes),
            PreparedAssAttachment.Create(AssAttachmentKind.Graphic, "graphic.png", [1, 2, 3])], editor.Document.Revision);
        var sections = AssDocument.ExtractFontSections(editor.Document.Serialize());
        Assert.Contains("fontname: private_0.ttf", sections);
        Assert.DoesNotContain("graphic.png", sections);
        Assert.Equal(bytes, Assert.Single(AssDocument.Parse(sections).GetAttachments()).Decode());
        Assert.Equal(sections, AssDocument.ExtractFontSections(editor.Document.Serialize().Replace("Before", "After")));
        Assert.Equal("", AssDocument.ExtractFontSections("[Events]\nDialogue: Text mentions [Fonts]\n"));
        Assert.Equal(sections.TrimEnd(), string.Join(Environment.NewLine, editor.Document.CaptureFontSectionLines()).TrimEnd());
    }

    [Fact]
    public void OrthographyFavoritesAndLastChoicesRoundTripIndependently()
    {
        var directory = Path.Combine(Path.GetTempPath(), "yoake-orthographies-" + Guid.NewGuid());
        var path = Path.Combine(directory, "font-organization.json");
        try
        {
            var state = FontOrganization.Empty
                .SetPickerFilter("StyleFont", new("Mymr", "my"))
                .SetPickerFilter("SubtitleFontPicker", new("Jpan", "ja"))
                .SetPickerFilter("UiFontFamily", new("Latn", "en"))
                .SetPickerFilter("UiFontFamily", new())
                .SetOrthographyFavorite(true, "my", true)
                .SetOrthographyFavorite(true, "en", true)
                .SetOrthographyFavorite(true, "my", true)
                .SetOrthographyFavorite(false, "Mymr", true)
                .SetOrthographyFavorite(false, "Jpan", true)
                .SetOrthographyFavorite(false, "Jpan", false)
                .SetMembership(null, ["Fixture"], true);
            FontCatalogStorage.WriteOrganization(path, state);

            var restored = FontCatalogStorage.ReadOrganization(path);
            Assert.Equal(new[] { "my", "en" }, restored.FavoriteLanguages);
            Assert.Equal("Mymr", Assert.Single(restored.FavoriteScripts));
            Assert.Equal("Fixture", Assert.Single(restored.Favorites));
            Assert.Equal(new FontFilter("Mymr", "my"), restored.PickerFilters["StyleFont"]);
            Assert.Equal(new FontFilter("Jpan", "ja"), restored.PickerFilters["SubtitleFontPicker"]);
            Assert.Equal(new FontFilter(), restored.PickerFilters["UiFontFamily"]);
            Assert.Equal("my", restored.SetOrthographyFavorite(true, "my", false).PickerFilters["StyleFont"].Language);

            File.WriteAllText(path, """{"Groups":[],"Favorites":["Fixture"],"Order":[],"Usage":{},"PickerFilters":{}}""");
            var legacy = FontCatalogStorage.ReadOrganization(path);
            Assert.Empty(legacy.FavoriteLanguages);
            Assert.Empty(legacy.FavoriteScripts);
            Assert.Equal("Fixture", Assert.Single(legacy.Favorites));
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    private static IEnumerable<int> Orthography(string tag) => FontOrthographies.All.Single(o => o.Tag == tag).Ranges
        .SelectMany(range => Enumerable.Range(range.First, range.Last - range.First + 1));

    private static byte[] Cmap(IEnumerable<int> repertoire, uint firstGlyph = 1)
    {
        var points = repertoire.Distinct().Order().ToArray();
        var bytes = new byte[28 + 12 * points.Length];
        U16(bytes, 2, 1);
        U16(bytes, 4, 3);
        U16(bytes, 6, 10);
        U32(bytes, 8, 12);
        U16(bytes, 12, 12);
        U32(bytes, 16, (uint)(bytes.Length - 12));
        U32(bytes, 24, (uint)points.Length);
        for (var i = 0; i < points.Length; i++)
        {
            U32(bytes, 28 + 12 * i, (uint)points[i]);
            U32(bytes, 32 + 12 * i, (uint)points[i]);
            U32(bytes, 36 + 12 * i, firstGlyph + (uint)i);
        }
        return bytes;
    }

    private static byte[] Layout(string script, string feature = "pref")
    {
        var bytes = new byte[50];
        U16(bytes, 0, 1);
        U16(bytes, 4, 10);
        U16(bytes, 6, 30);
        U16(bytes, 8, 44);
        U16(bytes, 10, 1);
        Encoding.ASCII.GetBytes(script).CopyTo(bytes, 12);
        U16(bytes, 16, 8);
        U16(bytes, 18, 4);
        U16(bytes, 24, ushort.MaxValue);
        U16(bytes, 26, 1);
        U16(bytes, 30, 1);
        Encoding.ASCII.GetBytes(feature).CopyTo(bytes, 32);
        U16(bytes, 36, 8);
        U16(bytes, 40, 1);
        U16(bytes, 44, 1);
        return bytes;
    }

    private static byte[] Sfnt(string name, byte[] cmap, byte[] gsub)
    {
        var text = Encoding.BigEndianUnicode.GetBytes(name);
        var names = new byte[18 + text.Length];
        U16(names, 2, 1);
        U16(names, 4, 18);
        U16(names, 6, 3);
        U16(names, 8, 1);
        U16(names, 10, 0x0409);
        U16(names, 12, 1);
        U16(names, 14, (ushort)text.Length);
        text.CopyTo(names, 18);

        (string Tag, byte[] Bytes)[] tables = [("name", names), ("cmap", cmap), ("GSUB", gsub)];
        var offset = 12 + 16 * tables.Length;
        var bytes = new byte[offset + tables.Sum(t => t.Bytes.Length)];
        U32(bytes, 0, 0x10000);
        U16(bytes, 4, (ushort)tables.Length);
        for (var i = 0; i < tables.Length; i++)
        {
            var (tag, data) = tables[i];
            Encoding.ASCII.GetBytes(tag).CopyTo(bytes, 12 + i * 16);
            U32(bytes, 20 + i * 16, (uint)offset);
            U32(bytes, 24 + i * 16, (uint)data.Length);
            data.CopyTo(bytes, offset);
            offset += data.Length;
        }
        return bytes;
    }

    private static byte[] Collection(params byte[][] faces)
    {
        var offset = 12 + 4 * faces.Length;
        var bytes = new byte[offset + faces.Sum(face => face.Length)];
        "ttcf"u8.CopyTo(bytes);
        U32(bytes, 4, 0x10000);
        U32(bytes, 8, (uint)faces.Length);
        for (var i = 0; i < faces.Length; i++)
        {
            U32(bytes, 12 + i * 4, (uint)offset);
            var face = faces[i];
            face.CopyTo(bytes, offset);
            var tables = BinaryPrimitives.ReadUInt16BigEndian(face.AsSpan(4));
            for (var j = 0; j < tables; j++)
            {
                var original = BinaryPrimitives.ReadUInt32BigEndian(face.AsSpan(20 + 16 * j));
                U32(bytes, offset + 20 + 16 * j, (uint)offset + original);
            }
            offset += face.Length;
        }
        return bytes;
    }

    private static void U16(byte[] bytes, int offset, ushort value) => BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(offset), value);
    private static void U32(byte[] bytes, int offset, uint value) => BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(offset), value);
}
