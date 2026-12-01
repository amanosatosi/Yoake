using System.Globalization;
using System.Text;

namespace Yoake.Core.Subtitles;

public sealed record LineFold(long Id, AssEvent First, AssEvent Last, bool IsCollapsed);

public sealed class LineFoldIndex
{
    internal readonly record struct Marker(bool Closing, bool Collapsed, long Id);
    public IReadOnlyList<LineFold> Folds { get; }
    private readonly Dictionary<AssEvent,LineFold> _openers;
    private readonly Dictionary<AssEvent,LineFold> _owners = [];
    private readonly Dictionary<AssEvent,AssEvent> _hidden = [];
    private readonly HashSet<AssEvent> _boundaries;
    internal long LargestId { get; }

    private LineFoldIndex(IReadOnlyList<AssEvent> events, LineFold[] folds, long largestId)
    {
        Folds = folds;
        LargestId = largestId;
        _openers = folds.ToDictionary(fold => fold.First);
        _boundaries = folds.SelectMany(fold => new[] { fold.First, fold.Last }).ToHashSet();
        if (folds.Length == 0) return;
        var stack = new Stack<LineFold>();
        AssEvent? collapsed = null;
        foreach (var line in events)
        {
            if (stack.TryPeek(out var active)) _owners[line] = active;
            if (collapsed is not null) _hidden[line] = collapsed;
            if (_openers.TryGetValue(line, out var opener))
            {
                stack.Push(opener);
                if (collapsed is null && opener.IsCollapsed) collapsed = line;
            }
            else if (active?.Last == line)
            {
                if (collapsed == active.First) collapsed = null;
                stack.Pop();
            }
        }
    }

    public LineFold? For(AssEvent line) => _openers.GetValueOrDefault(line) ?? _owners.GetValueOrDefault(line);
    public AssEvent? CollapsedAncestor(AssEvent line) => _hidden.GetValueOrDefault(line);
    public bool IsEndpoint(AssEvent line) => _boundaries.Contains(line);

    public bool CanCreate(AssEvent first, AssEvent last) => first.Number > 0 && first.Number < last.Number &&
        !_boundaries.Contains(first) && !_boundaries.Contains(last) && Folds.All(fold =>
            first.Number > fold.Last.Number || last.Number < fold.First.Number ||
            first.Number < fold.First.Number && last.Number > fold.Last.Number ||
            first.Number > fold.First.Number && last.Number < fold.Last.Number);

    internal static Marker? ParseMarker(AegisubExtradata.Entry entry)
    {
        if (!entry.IsFold) return null;
        string value;
        if (entry.EncodedValue.StartsWith('e')) value = AegisubExtradata.DecodeAscii(entry.EncodedValue[1..]);
        else if (entry.EncodedValue.StartsWith('u') && entry.EncodedValue.Length <= 80)
        {
            try { value = Encoding.ASCII.GetString(AssAttachmentCodec.Decode([entry.EncodedValue[1..]])); }
            catch (InvalidDataException) { return null; }
        }
        else return null;
        var tokens = value.Split(';');
        if (tokens.Length != 3 || tokens[0] is not ("0" or "1") || tokens[1] is not ("0" or "1") ||
            !long.TryParse(tokens[2], NumberStyles.None, CultureInfo.InvariantCulture, out var id) || id > int.MaxValue) return null;
        return new(tokens[0] == "1", tokens[1] == "1", id);
    }

    internal static LineFoldIndex Read(AssDocument document)
    {
        var entries = document.Extradata();
        var markers = new Dictionary<uint,Marker>();
        var largestId = 0L;
        foreach (var entry in entries.Values)
            if (ParseMarker(entry) is { } marker) { markers.Add(entry.Id, marker); largestId = Math.Max(largestId, marker.Id); }
        if (markers.Count == 0) return new(document.Events, [], largestId);
        var pending = new List<(AssEvent Line, Marker Marker)>();
        var seen = new Dictionary<long,int>();
        var folds = new List<LineFold>();
        foreach (var line in document.Events)
        {
            Marker? match = null;
            foreach (var reference in AegisubExtradata.References(line.ExtraDataPrefix))
                if (markers.TryGetValue(reference.Id, out var marker)) { match = marker; break; }
            if (match is not { } endpoint) continue;
            if (!endpoint.Closing)
            {
                if (!seen.TryAdd(endpoint.Id, pending.Count)) continue;
                pending.Add((line, endpoint));
                continue;
            }
            if (!seen.TryGetValue(endpoint.Id, out var start)) continue;
            var opener = pending[start];
            // Crossing markers cannot form a hierarchy. Keep the matched
            // outer range and leave the invalid records available for undo.
            for (var index = pending.Count - 1; index >= start; index--) seen.Remove(pending[index].Marker.Id);
            pending.RemoveRange(start, pending.Count - start);
            folds.Add(new(endpoint.Id, opener.Line, line, opener.Marker.Collapsed));
        }
        return new(document.Events, folds.OrderBy(fold => fold.First.Number).ToArray(), largestId);
    }
}

public sealed partial class SubtitleEditor
{
    public bool CanCreateFold(AssEvent first, AssEvent last) => Owns(first) && Owns(last) &&
        !MangetsuMetadata.Initial(Document).Contains(first) && Document.LineFolds.CanCreate(first, last);

    private bool Owns(AssEvent line) => line.Number > 0 && line.Number <= Document.Events.Count && ReferenceEquals(Document.Events[line.Number - 1], line);

    private bool CanReorderAcrossFold(AssEvent first, AssEvent last)
    {
        var folds = Document.LineFolds;
        return !folds.IsEndpoint(first) && !folds.IsEndpoint(last) && folds.For(first) == folds.For(last);
    }

    public void CreateFold(AssEvent first, AssEvent last, bool collapsed = true)
    {
        if (!CanCreateFold(first, last)) throw new ArgumentException("A fold needs two free endpoints and must not cross an existing fold.");
        var id = checked(Document.LineFolds.LargestId + 1);
        if (id > int.MaxValue) throw new InvalidOperationException("No Aegisub fold IDs are available.");
        WriteFolds("Create line fold", [(new(id, first, last, collapsed), collapsed)]);
    }

    public void ChangeFolds(IEnumerable<LineFold> folds, bool? collapsed)
    {
        var available = Document.LineFolds.Folds.ToHashSet();
        var selected = folds.Distinct().ToArray();
        if (selected.Any(fold => !available.Contains(fold))) throw new InvalidOperationException("The chosen fold no longer belongs to this document.");
        WriteFolds(collapsed is null ? "Remove line folds" : collapsed.Value ? "Collapse line folds" : "Expand line folds",
            selected.Where(fold => collapsed != fold.IsCollapsed).Select(fold => (fold, collapsed)).ToArray());
    }

    private void WriteFolds(string label, IReadOnlyList<(LineFold Fold, bool? Collapsed)> edits)
    {
        if (edits.Count == 0) return;
        var entries = Document.Extradata();
        var ids = ReservedExtradataIds(Document, entries);
        var next = FirstExtradataId(ids);
        var obsolete = new HashSet<uint>();
        var added = new List<AegisubExtradata.Entry>();
        var changed = new List<(AssEvent Line, string Before, string After)>();
        foreach (var (fold, collapse) in edits)
        {
            void SetEndpoint(AssEvent line, int side)
            {
                var kept = new List<string>();
                foreach (var reference in AegisubExtradata.References(line.ExtraDataPrefix))
                {
                    if (entries.GetValueOrDefault(reference.Id)?.IsFold == true) obsolete.Add(reference.Id);
                    else kept.Add(reference.Digits);
                }
                if (collapse is { } state)
                {
                    var id = ReserveExtradataId(ids, ref next);
                    added.Add(new(id, AegisubExtradata.FoldKey, FormattableString.Invariant($"e{side};{(state ? 1 : 0)};{fold.Id}")));
                    kept.Add(id.ToString(CultureInfo.InvariantCulture));
                }
                changed.Add((line, line.ExtraDataPrefix, AegisubExtradata.Prefix(kept)));
            }
            SetEndpoint(fold.First, 0); SetEndpoint(fold.Last, 1);
        }
        using var update = Document.BeginUpdate();
        using var transaction = Undo.BeginTransaction(label);
        Undo.Execute(new Yoake.Core.Undo.DelegateUndoOperation(label,
            () => SetPrefixes(false), () => SetPrefixes(true)));
        Structure(label, () =>
        {
            Document.AddExtradata(added);
            var referenced = Document.Events.SelectMany(line => AegisubExtradata.References(line.ExtraDataPrefix)).Select(reference => reference.Id).ToHashSet();
            obsolete.ExceptWith(referenced);
            Document.RemoveFoldData(obsolete);
        });
        transaction.Commit();
        void SetPrefixes(bool after)
        {
            using var scope = Document.BeginUpdate();
            foreach (var (line, before, value) in changed) line.ExtraDataPrefix = after ? value : before;
        }
    }

    private static HashSet<uint> ReservedExtradataIds(AssDocument document, Dictionary<uint,AegisubExtradata.Entry> entries)
    {
        var ids = entries.Keys.ToHashSet();
        foreach (var line in document.Events.Where(line => line.ExtraDataPrefix.Length > 0))
            foreach (var reference in AegisubExtradata.References(line.ExtraDataPrefix)) ids.Add(reference.Id);
        return ids;
    }

    private static uint FirstExtradataId(HashSet<uint> used) => used.Count == 0 || used.Max() == uint.MaxValue ? 0u : used.Max() + 1;

    private static uint ReserveExtradataId(HashSet<uint> used, ref uint next)
    {
        // Do not bind an existing dangling reference.
        while (!used.Add(next)) next = unchecked(next + 1);
        var result = next;
        next = unchecked(next + 1);
        return result;
    }
}
