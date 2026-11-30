namespace Yoake.Core.Automation;

public sealed record AutomationLayoutGroup(string Id, string Name);
public sealed record AutomationLayoutPlacement(string Id, string Parent);
public enum AutomationLayoutKind { Macro, ScriptSubmenu, Group, Separator }
public sealed record AutomationLayoutEntry(string Id, string Name, AutomationLayoutKind Kind, string ScriptParent = "",
    string? Author = null, AutomationCompatibility? Compatibility = null);

public sealed record AutomationMenuLayout(AutomationLayoutPlacement[]? Order = null, AutomationLayoutGroup[]? Groups = null,
    string[]? Separators = null)
{
    public AutomationMenuLayout Normalize() => new(
        (Order ?? []).Where(p => p is { Id.Length: > 0 and <= 160, Parent.Length: <= 160 })
            .DistinctBy(p => p.Id, StringComparer.Ordinal).Take(4096).ToArray(),
        (Groups ?? []).Where(g => g is { Id.Length: > 0 and <= 160, Name.Length: > 0 and <= 100 } && !string.IsNullOrWhiteSpace(g.Name))
            .DistinctBy(g => g.Id, StringComparer.Ordinal).Take(128).ToArray(),
        (Separators ?? []).Where(id => id is { Length: > 0 and <= 160 }).Distinct(StringComparer.Ordinal).Take(128).ToArray());

    public IReadOnlyList<(AutomationLayoutEntry Entry, string Parent)> Arrange(IEnumerable<AutomationLayoutEntry> entries)
    {
        var groups = (Groups ?? []).Select(group => new AutomationLayoutEntry(group.Id, group.Name, AutomationLayoutKind.Group));
        var separators = (Separators ?? []).Select(id => new AutomationLayoutEntry(id, "Separator", AutomationLayoutKind.Separator));
        var all = groups.Concat(separators).Concat(entries).ToDictionary(entry => entry.Id, StringComparer.Ordinal);
        var result = new List<(AutomationLayoutEntry, string)>(all.Count);
        foreach (var place in Order ?? [])
        {
            if (!all.Remove(place.Id, out var entry)) continue;
            var parent = entry.ScriptParent;
            if (parent.Length == 0 && entry.Kind != AutomationLayoutKind.Group && (Groups ?? []).Any(group => group.Id == place.Parent))
                parent = place.Parent;
            result.Add((entry, parent));
        }
        result.AddRange(all.Values.OrderBy(entry => entry.Name, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(entry => entry.Id, StringComparer.Ordinal).Select(entry => (entry, entry.ScriptParent)));
        return result;
    }
}

public sealed class AutomationLayoutDraft
{
    private readonly IReadOnlyList<AutomationLayoutEntry> _entries;
    private readonly List<AutomationLayoutGroup> _groups;
    private readonly List<string> _separators;
    private readonly List<AutomationLayoutPlacement> _order;

    public AutomationLayoutDraft(AutomationMenuLayout saved, IReadOnlyList<AutomationLayoutEntry> entries)
    {
        _entries = entries;
        _groups = [.. saved.Groups ?? []];
        _separators = [.. saved.Separators ?? []];
        _order = [.. saved.Order ?? []];
        var known = _order.Select(placement => placement.Id).ToHashSet(StringComparer.Ordinal);
        _order.AddRange(saved.Arrange(entries).Where(item => known.Add(item.Entry.Id)).Select(item => new AutomationLayoutPlacement(item.Entry.Id, item.Parent)));
    }

    public AutomationMenuLayout Layout => new(_order.ToArray(), _groups.ToArray(), _separators.ToArray());
    public IReadOnlyList<(AutomationLayoutEntry Entry, string Parent)> Arrange() => Layout.Arrange(_entries);

    public string? AddGroup(string name)
    {
        name = name.Trim();
        if (name.Length is 0 or > 100 || _groups.Count >= 128) return null;
        var group = new AutomationLayoutGroup("group/" + Guid.NewGuid().ToString("N"), name);
        _groups.Add(group);
        _order.Add(new(group.Id, ""));
        return group.Id;
    }

    public void RenameGroup(string id, string name)
    {
        name = name.Trim();
        var index = _groups.FindIndex(group => group.Id == id);
        if (index >= 0 && name.Length is > 0 and <= 100) _groups[index] = new(id, name);
    }

    public string? AddSeparator(string parent = "")
    {
        if (_separators.Count >= 128 || parent.Length > 0 && !_groups.Any(group => group.Id == parent)) return null;
        var id = "separator/" + Guid.NewGuid().ToString("N");
        _separators.Add(id);
        _order.Add(new(id, parent));
        return id;
    }

    public void Remove(string id)
    {
        if (!_separators.Remove(id) && _groups.RemoveAll(group => group.Id == id) == 0) return;
        var position = _order.FindIndex(entry => entry.Id == id);
        if (position < 0) return;
        var before = _order.Take(position).Count(entry => entry.Parent != id);
        var members = _order.Where(entry => entry.Parent == id).Select(entry => entry with { Parent = "" }).ToArray();
        _order.RemoveAll(entry => entry.Id == id || entry.Parent == id);
        _order.InsertRange(before, members);
    }

    public bool CanMove(AutomationLayoutEntry entry, string parent) =>
        entry.ScriptParent.Length > 0 ? entry.ScriptParent == parent :
        parent.Length == 0 || entry.Kind != AutomationLayoutKind.Group && _groups.Any(group => group.Id == parent);

    public bool Move(AutomationLayoutEntry entry, string parent, string? adjacent = null, bool after = false)
    {
        if (!CanMove(entry, parent) || adjacent == entry.Id) return false;
        _order.RemoveAll(placement => placement.Id == entry.Id);
        var index = adjacent is null ? -1 : _order.FindIndex(placement => placement.Id == adjacent);
        _order.Insert(index < 0 ? _order.Count : index + (after ? 1 : 0), new(entry.Id, parent));
        return true;
    }

    public void Reset()
    {
        _groups.Clear();
        _separators.Clear();
        _order.Clear();
    }

    public void GroupUnassigned(bool byAuthor)
    {
        foreach (var bucket in Arrange().Where(item => item.Parent.Length == 0 &&
            item.Entry.Kind is AutomationLayoutKind.Macro or AutomationLayoutKind.ScriptSubmenu)
                     .GroupBy(item => byAuthor ? item.Entry.Author : item.Entry.Compatibility?.DisplayName(), StringComparer.CurrentCultureIgnoreCase))
        {
            if (string.IsNullOrWhiteSpace(bucket.Key)) continue;
            var group = _groups.FirstOrDefault(group => string.Equals(group.Name, bucket.Key, StringComparison.CurrentCultureIgnoreCase))?.Id
                ?? AddGroup(bucket.Key);
            if (group is null) continue;
            foreach (var item in bucket) Move(item.Entry, group);
        }
    }
}

public enum AutomationGlobalSkinMode { Disabled, OverrideAll, UnskinnedOnly }

public sealed record AutomationGlobalSkinPreferences(
    AutomationGlobalSkinMode Mode = AutomationGlobalSkinMode.Disabled, string? SkinId = null, bool ApplyToDialogs = false)
{
    public AutomationGlobalSkinPreferences Normalize() => this with
    {
        Mode = Enum.IsDefined(Mode) ? Mode : AutomationGlobalSkinMode.Disabled,
        SkinId = SkinId?.Trim() is { Length: > 0 and <= 512 } id ? id : null
    };

    public AutomationAppearance? Select(IAutomationScript script, AutomationAppearance? embedded, AutomationAppearance? external,
        IReadOnlyList<AutomationExternalSkin> available, bool dialog)
    {
        if (SkinId is null || Mode == AutomationGlobalSkinMode.Disabled || dialog && !ApplyToDialogs) return null;
        var global = available.FirstOrDefault(skin => skin.IsGlobal && skin.Id == SkinId)?.Appearance;
        return Mode switch
        {
            AutomationGlobalSkinMode.OverrideAll => global,
            AutomationGlobalSkinMode.UnskinnedOnly when global is not null &&
                embedded?.AppliesTo(script) != true && external?.AppliesTo(script) != true => global,
            _ => null
        };
    }
}

public sealed record AutomationWorkspacePreferences
{
    public bool EmbeddedSkins { get; init; } = true;
    public bool ExternalSkins { get; init; } = true;
    public bool Decorations { get; init; } = true;
    public bool Compact { get; init; }
    public AutomationGlobalSkinPreferences GlobalSkin { get; init; } = new();
    public AutomationMenuLayout Layout { get; init; } = new();
    public Dictionary<string, AutomationCompatibility> CompatibilityOverrides { get; init; } = new(StringComparer.Ordinal);
    // Empty selection explicitly restores the compatibility default for that script.
    public Dictionary<string, string> SkinSelections { get; init; } = new(StringComparer.Ordinal);

    public AutomationWorkspacePreferences Normalize() => this with
    {
        Layout = (Layout ?? new()).Normalize(),
        GlobalSkin = (GlobalSkin ?? new()).Normalize(),
        CompatibilityOverrides = (CompatibilityOverrides ?? []).Where(p => ValidKey(p.Key) && Enum.IsDefined(p.Value))
            .Take(4096).ToDictionary(StringComparer.Ordinal),
        SkinSelections = (SkinSelections ?? []).Where(p => ValidKey(p.Key) && p.Value is { Length: <= 512 })
            .Take(4096).ToDictionary(StringComparer.Ordinal)
    };

    private static bool ValidKey(string value) => value is { Length: > 0 and <= 160 };
}
