using System.Globalization;

namespace Yoake.Core.Subtitles;

public sealed partial class SubtitleEditor
{
    private void StripFoldReference(AssEvent copy)
    {
        if (copy.ExtraDataPrefix.Length == 0) return;
        var entries = Document.Extradata();
        copy.ExtraDataPrefix = AegisubExtradata.Prefix(AegisubExtradata.References(copy.ExtraDataPrefix)
            .Where(reference => entries.GetValueOrDefault(reference.Id)?.IsFold != true).Select(reference => reference.Digits));
    }

    private IReadOnlyList<AegisubExtradata.Entry> PrepareExtradataCopies(AssDocument source, IReadOnlyList<AssEvent> originals,
        IReadOnlyList<AssEvent> copies, bool keepFolds)
    {
        if (!copies.Any(line => line.ExtraDataPrefix.Length > 0)) return [];
        var definitions = source.Extradata();
        var sameDocument = ReferenceEquals(source, Document);
        var ids = ReservedExtradataIds(Document, sameDocument ? definitions : Document.Extradata());
        var next = FirstExtradataId(ids);
        var prospectiveFoldId = Document.LineFolds.LargestId;
        var markerIds = new Dictionary<AssEvent,long>();
        if (keepFolds)
        {
            var selected = originals.ToHashSet();
            foreach (var fold in source.LineFolds.Folds.Where(fold => selected.Contains(fold.First) && selected.Contains(fold.Last)))
            {
                if (++prospectiveFoldId > int.MaxValue) throw new InvalidOperationException("No Aegisub fold IDs are available.");
                markerIds[fold.First] = markerIds[fold.Last] = prospectiveFoldId;
            }
        }

        var output = new List<AegisubExtradata.Entry>();
        var shared = new Dictionary<uint,uint>();
        for (var index = 0; index < copies.Count; index++)
        {
            var copy = copies[index];
            copy.ExtraDataPrefix = AegisubExtradata.Prefix(AegisubExtradata.References(copy.ExtraDataPrefix).SelectMany(reference =>
            {
                definitions.TryGetValue(reference.Id, out var definition);
                uint value;
                if (definition?.IsFold == true)
                {
                    if (!markerIds.TryGetValue(originals[index], out var foldId) || LineFoldIndex.ParseMarker(definition) is not { } marker) return Array.Empty<string>();
                    value = ReserveExtradataId(ids, ref next);
                    var payload = FormattableString.Invariant($"e{(marker.Closing ? 1 : 0)};{(marker.Collapsed ? 1 : 0)};{foldId}");
                    output.Add(new(value, AegisubExtradata.FoldKey, payload));
                }
                else if (sameDocument) return new[] { reference.Digits };
                else if (!shared.TryGetValue(reference.Id, out value))
                {
                    value = ReserveExtradataId(ids, ref next);
                    shared[reference.Id] = value;
                    if (definition is not null) output.Add(definition with { Id = value });
                }
                return new[] { value.ToString(CultureInfo.InvariantCulture) };
            }));
        }
        return output;
    }
}
