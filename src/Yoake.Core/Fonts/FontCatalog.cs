using System.Text.Json;
using System.Text.Json.Serialization;
using Yoake.Core.Subtitles;

namespace Yoake.Core.Fonts;

public sealed record CatalogFace(string Name, int Weight, int Width, int Style, bool Variable,
    FontCoverage Coverage, string? File = null, int Index = 0, AssAttachment? Attachment = null, byte[]? SourceBytes = null)
{
    private static readonly string[] WidthNames =
        ["Ultra-condensed", "Extra-condensed", "Condensed", "Semi-condensed", "Normal width",
            "Semi-expanded", "Expanded", "Extra-expanded", "Ultra-expanded"];
    public string StyleDescription => $"{Name} · {Weight} · {WidthNames[Math.Clamp(Width, 1, 9) - 1]}" +
        (Variable ? " · Variable" : "");
    public override string ToString() => StyleDescription;
}

public sealed record CatalogFamily(string Name, string[] Aliases, CatalogFace[] Faces)
{
    public override string ToString() => Name;
}

public sealed record FontGroup(Guid Id, string Name, string[] Families)
{
    public override string ToString() => Name;
}
public sealed record FontUse(int Count, DateTimeOffset LastUsed);
public sealed record FontFilter(string? Script = null, string? Language = null, Guid? Group = null,
    bool Favorites = false, string? Search = null);
public enum FontSort { Name, NameDescending, RecentUse, Frequency, RecentAddition, Custom }

public sealed record FontOrganization(FontGroup[] Groups, string[] Favorites, string[] Order,
    Dictionary<string, FontUse> Usage, Dictionary<string, FontFilter> PickerFilters)
{
    public string[] FavoriteLanguages { get; init; } = [];
    public string[] FavoriteScripts { get; init; } = [];

    public FontOrganization SetOrthographyFavorite(bool language, string tag, bool favorite)
    {
        var current = language ? FavoriteLanguages : FavoriteScripts;
        var updated = favorite ? current.Append(tag).Distinct(StringComparer.Ordinal).ToArray()
            : current.Where(item => !string.Equals(item, tag, StringComparison.Ordinal)).ToArray();
        return language ? this with { FavoriteLanguages = updated } : this with { FavoriteScripts = updated };
    }

    public static FontOrganization Empty => new([], [], [], new(StringComparer.OrdinalIgnoreCase), new(StringComparer.Ordinal));

    public FontOrganization SaveGroup(Guid id, string name)
    {
        name = name.Trim();
        if (name.Length is 0 or > 100) throw new ArgumentException("Enter a collection name of 1 to 100 characters.");
        if (Groups.Any(g => g.Id != id && FontQuery.NameComparer.Equals(g.Name, name)))
            throw new ArgumentException("A collection already has that name.");
        return this with
        {
            Groups = Groups.Any(g => g.Id == id) ? Groups.Select(g => g.Id == id ? g with { Name = name } : g).ToArray()
                : [.. Groups, new(id, name, [])]
        };
    }

    public FontOrganization RemoveGroup(Guid id) => this with { Groups = Groups.Where(g => g.Id != id).ToArray() };
    public FontOrganization MoveGroup(Guid id, int direction) => this with
    {
        Groups = Move(Groups, g => g.Id == id, direction)
    };

    public FontOrganization SetMembership(Guid? id, string[] families, bool add)
    {
        string[] Change(string[] source) => add ? source.Union(families, FontQuery.NameComparer).ToArray()
            : source.Except(families, FontQuery.NameComparer).ToArray();
        return id is null ? this with { Favorites = Change(Favorites) } : this with
        {
            Groups = Groups.Select(g => g.Id == id ? g with { Families = Change(g.Families) } : g).ToArray()
        };
    }

    public FontOrganization MoveFonts(string[] all, string[] selected, Guid? group, int direction,
        string[]? visible = null)
    {
        var selection = selected.ToHashSet(FontQuery.NameComparer);
        var displayed = visible?.ToHashSet(FontQuery.NameComparer);
        string[] Reorder(string[] names)
        {
            if (displayed is null) return Move(names, selection.Contains, direction);
            var reordered = Move(names.Where(displayed.Contains).ToArray(), selection.Contains, direction);
            var i = 0;
            return names.Select(name => displayed.Contains(name) ? reordered[i++] : name).ToArray();
        }

        if (group is { } id)
            return this with { Groups = Groups.Select(g => g.Id == id
                ? g with { Families = Reorder(g.Families) } : g).ToArray() };
        return this with { Order = Reorder(Order.Union(all, FontQuery.NameComparer).ToArray()) };
    }

    public FontOrganization RecordUse(string name, DateTimeOffset at)
    {
        if (string.IsNullOrWhiteSpace(name)) return this;
        var usage = new Dictionary<string, FontUse>(Usage, FontQuery.NameComparer);
        var count = usage.GetValueOrDefault(name)?.Count ?? 0;
        usage[name] = new(count == int.MaxValue ? count : count + 1, at);
        return this with { Usage = usage };
    }

    public FontOrganization SetPickerFilter(string key, FontFilter filter)
    {
        var filters = new Dictionary<string, FontFilter>(PickerFilters, StringComparer.Ordinal) { [key] = filter };
        return this with { PickerFilters = filters };
    }

    private static T[] Move<T>(T[] source, Func<T, bool> isSelected, int direction)
    {
        var rows = (T[])source.Clone();
        var step = Math.Sign(direction);
        if (step == 0) return rows;
        for (var i = step < 0 ? 1 : rows.Length - 2; i >= 0 && i < rows.Length; i -= step)
        {
            var neighbor = i + step;
            if (isSelected(rows[i]) && !isSelected(rows[neighbor]))
                (rows[i], rows[neighbor]) = (rows[neighbor], rows[i]);
        }
        return rows;
    }
}

public static class FontQuery
{
    public static readonly StringComparer NameComparer = StringComparer.OrdinalIgnoreCase;
    public static readonly StringComparer DisplayOrder = StringComparer.CurrentCultureIgnoreCase;

    public static IEnumerable<CatalogFamily> Apply(IEnumerable<CatalogFamily> catalog, FontOrganization organization,
        FontFilter filter, FontSort sort = FontSort.Name, IReadOnlyDictionary<string, DateTimeOffset>? added = null)
    {
        var group = organization.Groups.FirstOrDefault(g => g.Id == filter.Group);
        var membership = group?.Families.ToHashSet(NameComparer);
        var favorites = filter.Favorites ? organization.Favorites.ToHashSet(NameComparer) : null;
        var search = filter.Search?.Trim();
        var rows = catalog.Where(family =>
            (favorites is null || favorites.Contains(family.Name)) &&
            (membership is null || membership.Contains(family.Name)) &&
            Matches(family, filter, search));
        var ascending = rows.OrderBy(f => f.Name, DisplayOrder);
        var priority = (group?.Families ?? organization.Order).Select((name, index) => (name, index))
            .DistinctBy(item => item.name, NameComparer).ToDictionary(item => item.name, item => item.index, NameComparer);
        return sort switch
        {
            FontSort.NameDescending => rows.OrderByDescending(f => f.Name, DisplayOrder),
            FontSort.RecentUse => ascending.OrderByDescending(f => organization.Usage.GetValueOrDefault(f.Name)?.LastUsed),
            FontSort.Frequency => ascending.OrderByDescending(f => organization.Usage.GetValueOrDefault(f.Name)?.Count),
            FontSort.RecentAddition => ascending.OrderByDescending(f => added?.GetValueOrDefault(f.Name)),
            FontSort.Custom => ascending.OrderBy(f => priority.GetValueOrDefault(f.Name, int.MaxValue)),
            _ => ascending
        };
    }

    public static bool MatchesFace(CatalogFace face, FontFilter filter) =>
        (filter.Script is null || face.Coverage.Scripts.Contains(filter.Script, StringComparer.Ordinal)) &&
        (filter.Language is null || face.Coverage.Languages.Contains(filter.Language, StringComparer.Ordinal));

    private static bool Matches(CatalogFamily family, FontFilter filter, string? search)
    {
        var familyMatches = string.IsNullOrEmpty(search) || family.Name.Contains(search, StringComparison.CurrentCultureIgnoreCase) ||
            family.Aliases.Any(alias => alias.Contains(search, StringComparison.CurrentCultureIgnoreCase));
        if (familyMatches && filter.Script is null && filter.Language is null) return true;
        return family.Faces.Any(face => MatchesFace(face, filter) && (familyMatches ||
            face.StyleDescription.Contains(search!, StringComparison.CurrentCultureIgnoreCase)));
    }
}

public sealed record FontFileStamp(long Length, long Modified, long Created)
{
    public static FontFileStamp Read(string path)
    {
        var file = new FileInfo(path);
        return new(file.Length, file.LastWriteTimeUtc.Ticks, file.CreationTimeUtc.Ticks);
    }
}

public sealed record FontCacheFile(FontFileStamp Stamp, OpenTypeCatalogFace[] Faces);
public sealed record FontCatalogCache(int Version, Dictionary<string, FontCacheFile> Files,
    Dictionary<string, DateTimeOffset?> FirstSeen)
{
    public const int CurrentVersion = 4;
    public static FontCatalogCache Empty => new(CurrentVersion, new(), new(FontQuery.NameComparer));

    public bool TryGet(string path, FontFileStamp stamp, out FontCacheFile? cached)
    {
        if (Version == CurrentVersion && Files.TryGetValue(path, out cached) && cached.Stamp == stamp) return true;
        cached = null;
        return false;
    }
}

public static class FontCatalogStorage
{
    public static FontOrganization ReadOrganization(string path) =>
        Read(path, FontCatalogJson.Default.FontOrganization) is { } value ? value with
        {
            Usage = new(value.Usage ?? new(), FontQuery.NameComparer),
            Groups = (value.Groups ?? []).Where(group => group?.Name is not null && group.Families is not null).ToArray(),
            Favorites = (value.Favorites ?? []).Where(name => !string.IsNullOrWhiteSpace(name)).ToArray(),
            Order = (value.Order ?? []).Where(name => !string.IsNullOrWhiteSpace(name)).ToArray(),
            PickerFilters = value.PickerFilters ?? new(),
            FavoriteLanguages = (value.FavoriteLanguages ?? []).Where(tag => !string.IsNullOrWhiteSpace(tag)).Distinct(StringComparer.Ordinal).ToArray(),
            FavoriteScripts = (value.FavoriteScripts ?? []).Where(tag => !string.IsNullOrWhiteSpace(tag)).Distinct(StringComparer.Ordinal).ToArray()
        } : FontOrganization.Empty;

    public static FontCatalogCache ReadCache(string path) =>
        Read(path, FontCatalogJson.Default.FontCatalogCache) is { Version: FontCatalogCache.CurrentVersion } cache &&
        cache.Files is not null && cache.FirstSeen is not null
            ? cache with { Files = cache.Files.Where(pair => ValidCacheFile(pair.Value)).ToDictionary() }
            : FontCatalogCache.Empty;

    private static bool ValidCacheFile(FontCacheFile? file) => file is { Stamp: not null, Faces: not null } &&
        file.Faces.All(face => face?.Metadata is { Families: not null, FullNames: not null, Faces: not null, License: not null } &&
            face.Coverage is { Scripts: not null, Languages: not null } &&
            face.Metadata.Families.All(name => !string.IsNullOrWhiteSpace(name)) &&
            face.Metadata.FullNames.All(name => !string.IsNullOrWhiteSpace(name)) &&
            face.Coverage.Scripts.All(tag => !string.IsNullOrWhiteSpace(tag)) &&
            face.Coverage.Languages.All(tag => !string.IsNullOrWhiteSpace(tag)));

    public static void WriteOrganization(string path, FontOrganization value) =>
        Write(path, value, FontCatalogJson.Default.FontOrganization);
    public static void WriteCache(string path, FontCatalogCache value) =>
        Write(path, value, FontCatalogJson.Default.FontCatalogCache);

    private static T? Read<T>(string path, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> type)
    {
        try { using var file = File.OpenRead(path); return JsonSerializer.Deserialize(file, type); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException) { return default; }
    }

    private static void Write<T>(string path, T value, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> type)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(file, value, type);
                file.Flush(true);
            }
            File.Move(temporary, path, overwrite: true);
        }
        finally { File.Delete(temporary); }
    }
}

[JsonSerializable(typeof(FontCatalogCache))]
[JsonSerializable(typeof(FontOrganization))]
internal sealed partial class FontCatalogJson : JsonSerializerContext;
