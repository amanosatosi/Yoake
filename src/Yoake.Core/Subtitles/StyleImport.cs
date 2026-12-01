namespace Yoake.Core.Subtitles;

public enum StyleConflictAction { Add, Replace, Skip, KeepBoth }

public sealed record StyleImportChoice(AssStyle Source, StyleConflictAction Action, string? Name = null);

public sealed record StyleImportEntry(AssStyle Source, AssStyle? Existing, bool ReferencedByInheritedEvent);

public sealed class StyleImportSession
{
    internal SubtitleEditor Owner { get; }
    internal AssDocument Source { get; }
    internal long SourceRevision { get; }
    internal long DestinationRevision { get; }
    public IReadOnlyList<StyleImportEntry> Entries { get; }
    public (int Width, int Height) SourceResolution { get; }
    public (int Width, int Height) DestinationResolution { get; }

    internal StyleImportSession(SubtitleEditor owner, AssDocument source)
    {
        Owner = owner;
        Source = source;
        SourceRevision = source.Revision;
        DestinationRevision = owner.Document.Revision;
        SourceResolution = Resolution(source);
        DestinationResolution = Resolution(owner.Document);
        var inherited = source.Events.Where(MangetsuMetadata.IsInherited)
            .Where(line => MangetsuMetadata.Kind(line) != MangetsuMetadataKind.Actor)
            .Select(line => MangetsuMetadata.ReferenceName(line.Style)).ToHashSet(StringComparer.Ordinal);
        var existing = owner.Document.Styles.ToLookup(style => MangetsuMetadata.DefinitionName(style.Name), StringComparer.Ordinal);
        Entries = source.Styles.Select(style =>
        {
            var name = MangetsuMetadata.DefinitionName(style.Name);
            return new StyleImportEntry(style, existing[name].FirstOrDefault(), inherited.Contains(name));
        }).ToArray();
    }

    private static (int Width, int Height) Resolution(AssDocument document) =>
        ResampleGeometry.ReadResolution(document.GetScriptInfo("PlayResX"), document.GetScriptInfo("PlayResY"));
}

public sealed partial class SubtitleEditor
{
    public StyleImportSession PrepareStyleImport(AssDocument source)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (ReferenceEquals(source, Document)) throw new ArgumentException("Choose a different subtitle document.");
        if (source.Styles.Count == 0) throw new ArgumentException("The selected file contains no styles.");
        if (source.Styles.Any(style => style.Fields.Length != style.Format.Length || string.IsNullOrWhiteSpace(style.Name)))
            throw new ArgumentException("The selected file contains an incomplete style.");
        if (source.Styles.Select(style => MangetsuMetadata.DefinitionName(style.Name)).Distinct(StringComparer.Ordinal).Count() != source.Styles.Count)
            throw new ArgumentException("The selected file has ambiguous duplicate style names.");
        return new(this, source);
    }

    public IReadOnlyList<AssStyle> ApplyStyleImport(StyleImportSession session, IReadOnlyList<StyleImportChoice> choices)
    {
        if (!ReferenceEquals(session.Owner, this) || session.DestinationRevision != Document.Revision ||
            session.SourceRevision != session.Source.Revision)
            throw new InvalidOperationException("A subtitle document changed while the import dialog was open. Start the import again.");
        if (choices.Count == 0) return [];
        var selected = choices.ToDictionary(choice => choice.Source);
        if (selected.Keys.Any(style => !session.Source.Styles.Contains(style)))
            throw new ArgumentException("An import choice belongs to another document.");
        var names = Document.Styles.Select(style => MangetsuMetadata.DefinitionName(style.Name)).ToHashSet(StringComparer.Ordinal);
        foreach(var entry in session.Entries.Where(entry=>entry.Existing is null&&(entry.ReferencedByInheritedEvent||selected.ContainsKey(entry.Source))))
            names.Add(MangetsuMetadata.DefinitionName(entry.Source.Name));
        var replacements = new Dictionary<AssStyle, AssStyle>();
        var added = new List<AssStyle>();
        var imported = new List<AssStyle>();
        var mapping = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var entry in session.Entries)
        {
            if (!selected.TryGetValue(entry.Source, out var choice))
            {
                if (!entry.ReferencedByInheritedEvent) continue;
                if (entry.Existing is not null) throw new ArgumentException("Resolve the conflict for inherited style: " + entry.Source.Name);
                choice = new(entry.Source, StyleConflictAction.Add);
            }
            if (!Enum.IsDefined(choice.Action) || entry.Existing is null && choice.Action != StyleConflictAction.Add ||
                entry.Existing is not null && choice.Action == StyleConflictAction.Add)
                throw new ArgumentException("Choose how to import style: " + entry.Source.Name);
            if (choice.Action == StyleConflictAction.Skip) continue;
            var copy = entry.Source.Clone();
            if (choice.Action == StyleConflictAction.Replace)
            {
                var existing = entry.Existing!;
                copy.Name = existing.Name;
                replacements.Add(existing, copy);
            }
            else
            {
                if (choice.Action == StyleConflictAction.KeepBoth)
                    copy.Name = string.IsNullOrWhiteSpace(choice.Name) ? AvailableName(copy.Name, names) : choice.Name.Trim();
                if (choice.Action == StyleConflictAction.KeepBoth && !names.Add(MangetsuMetadata.DefinitionName(copy.Name)))
                    throw new ArgumentException("The import name is already in use: " + copy.Name);
                added.Add(copy);
            }
            mapping[entry.Source.Name] = copy.Name;
            imported.Add(copy);
        }

        var metadata = PrepareStyleMetadata(session.Source, mapping);
        var extradata = PrepareExtradataCopies(session.Source, metadata, metadata, keepFolds:false);
        var covered = metadata.Where(line => MangetsuMetadata.Kind(line) == MangetsuMetadataKind.Style)
            .Select(line => MangetsuMetadata.ReferenceName(line.Style)).ToHashSet(StringComparer.Ordinal);
        var replaced = replacements.Values.Select(style => MangetsuMetadata.DefinitionName(style.Name)).ToHashSet(StringComparer.Ordinal);
        var oldDeclarations = MangetsuMetadata.Initial(Document).Where(line => MangetsuMetadata.Kind(line) == MangetsuMetadataKind.Style &&
            covered.Contains(MangetsuMetadata.ReferenceName(line.Style)) && replaced.Contains(MangetsuMetadata.ReferenceName(line.Style))).ToHashSet();

        if (imported.Count > 0 || metadata.Length > 0)
            Structure("Import styles", () =>
            {
                if (replacements.Count > 0 || oldDeclarations.Count > 0)
                    Document.Restore(Document.Source.Where(line => line.Record is not AssEvent evt || !oldDeclarations.Contains(evt))
                        .Select(line => line.Record is AssStyle style && replacements.TryGetValue(style, out var replacement)
                            ? line with { Record = replacement } : line).ToArray());
                foreach (var style in added) Document.Insert(style);
                InsertStyleMetadata(metadata);
                Document.AddExtradata(extradata);
            });
        return imported;
    }

    private static string AvailableName(string original, HashSet<string> names)
    {
        for (var suffix = 1; ; suffix++)
        {
            var name = original + " " + suffix;
            if (!names.Contains(MangetsuMetadata.DefinitionName(name))) return name;
        }
    }
}
