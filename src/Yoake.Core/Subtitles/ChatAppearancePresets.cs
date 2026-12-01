using System.Text.Json;

namespace Yoake.Core.Subtitles;

public sealed class ChatAppearancePresets
{
    private readonly string _path;
    private SortedDictionary<string, ChatAppearance> _entries = new(StringComparer.OrdinalIgnoreCase);

    public ChatAppearancePresets(string path)
    {
        _path = Path.GetFullPath(path);
        if (!File.Exists(_path)) return;
        using var stream = File.OpenRead(_path);
        using var file = JsonDocument.Parse(stream);
        if (file.RootElement.ValueKind != JsonValueKind.Object || !file.RootElement.TryGetProperty("version", out var version) ||
            version.ValueKind != JsonValueKind.Number || !version.TryGetInt32(out var number) || number != 1 ||
            !file.RootElement.TryGetProperty("presets", out var presets) || presets.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException("The chat preset file has an unsupported format.");
        foreach (var entry in presets.EnumerateObject())
        {
            if (!ValidName(entry.Name) || entry.Value.ValueKind != JsonValueKind.String ||
                !AssChatStyle.TryReadPreset(entry.Value.GetString()!, out var appearance) || !_entries.TryAdd(entry.Name, appearance))
                throw new InvalidDataException("The chat preset file contains an invalid preset.");
        }
    }

    public IReadOnlyList<string> Names => _entries.Keys.ToArray();
    public ChatAppearance? Find(string? name) => name is null ? null : _entries.GetValueOrDefault(name);

    public void Add(string name, ChatAppearance appearance)
    {
        name = Validate(name);
        var next = Copy();
        if (!next.TryAdd(name, Explicit(appearance))) throw new ArgumentException("A preset with that name already exists.");
        Save(next);
    }

    public void Replace(string name, ChatAppearance appearance)
    {
        var next = Copy();
        if (!next.ContainsKey(name)) throw new ArgumentException("Choose a preset to save.");
        next[name] = Explicit(appearance);
        Save(next);
    }

    public void Rename(string oldName, string newName)
    {
        newName = Validate(newName);
        var next = Copy();
        if (!next.Remove(oldName, out var appearance)) throw new ArgumentException("Choose a preset to rename.");
        if (!next.TryAdd(newName, appearance)) throw new ArgumentException("A preset with that name already exists.");
        Save(next);
    }

    public void Delete(string name)
    {
        var next = Copy();
        if (next.Remove(name)) Save(next);
    }

    private static bool ValidName(string name) => name.Length is > 0 and <= 128 && name == name.Trim() && !name.Any(char.IsControl);
    private static string Validate(string name) => ValidName(name.Trim()) ? name.Trim() : throw new ArgumentException("Enter a preset name of 1 to 128 characters.");
    private static ChatAppearance Explicit(ChatAppearance appearance) => appearance with { HeaderText = appearance.EffectiveHeaderText,
        HeaderBackground = appearance.EffectiveHeaderBackground };
    private SortedDictionary<string, ChatAppearance> Copy() => new(_entries, _entries.Comparer);

    private void Save(SortedDictionary<string, ChatAppearance> next)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        var temporary = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = File.Create(temporary))
            {
                using var json = new Utf8JsonWriter(stream, new() { Indented = true });
                json.WriteStartObject();
                json.WriteNumber("version", 1);
                json.WriteStartObject("presets");
                foreach (var (name, appearance) in next) json.WriteString(name, AssChatStyle.SerializePreset(appearance));
                json.WriteEndObject();
                json.WriteEndObject();
                json.Flush();
                stream.Flush(true);
            }
            File.Move(temporary, _path, overwrite: true);
            _entries = next;
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
}
