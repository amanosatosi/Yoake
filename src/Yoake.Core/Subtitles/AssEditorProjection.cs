using System.Text;

namespace Yoake.Core.Subtitles;

// One event's editing presentation. All application tools continue to use ASS
// source offsets; only the TextBox, clipboard and native caret use display offsets.
public sealed class AssEditorProjection
{
    internal const string MotionPlaceholder = "{motion tracking}";
    private readonly record struct MotionSpan(int SourceStart,int SourceEnd,int DisplayStart,int DisplayEnd);
    private readonly int[] _displayToSource, _sourceToDisplay;
    private readonly List<MotionSpan> _motion=[];
    private readonly List<MotionBlock> _motionBlocks=[];
    public readonly record struct MotionBlock(int SourceStart,int SourceEnd,int DisplayStart,int DisplayEnd,bool Collapsed);
    public string Source { get; }
    public string Display { get; }
    public AssEditorColumns? Columns { get; }
    private IReadOnlyList<AssOverrideBlock> Blocks { get; }
    public bool IsInsideBlock(int start, int source) =>
        Blocks.Any(block => block.Start == start && source > start && (!block.Closed || source < block.End));
    private AssSyntaxTagSpan[]? _fontArguments;
    public IReadOnlyList<AssSyntaxTagSpan> FontArguments => _fontArguments ??=
        Source.Contains(@"\fn", StringComparison.Ordinal)
            ? AssSyntax.Tags(Source).Where(tag => tag.Name == "fn").ToArray() : [];
    public readonly record struct FoldedBlock(int SourceStart, int SourceEnd, int DisplayStart);
    public IReadOnlyList<FoldedBlock> Folds => _folds;
    private readonly List<FoldedBlock> _folds = [];
    public AssEditorProjection(string source,bool betterView=true,bool showMotionData=false,IReadOnlySet<int>? expandedMotionBlocks=null,
        bool breaksInsideOverrides=true, bool foldTags=false, int? expandedTag=null, bool alignColumns=true)
    {
        Source = source;
        var hasColumns = alignColumns && source.Contains(@"\col", StringComparison.Ordinal);
        var tokens = AssSyntax.Tokenize(source);
        var blocks = AssTextOperations.Blocks(source, tokens).ToArray();
        Blocks = blocks;
        if (hasColumns) Columns = AssEditorColumns.Parse(source, tokens, blocks);
        var breaks = betterView ? HardBreakPositions(source, breaksInsideOverrides, tokens, blocks).ToHashSet() : new HashSet<int>();
        if (Columns is not null) breaks.UnionWith(Columns.Breaks);
        var text = new StringBuilder(source.Length);
        var motionBlocks = betterView
            ? blocks.Where(block => IsMotionBlock(source, block)).ToDictionary(block=>block.Start,block=>block.End)
            : new Dictionary<int,int>();
        var folds = foldTags ? blocks.Where(block => block.Closed && block.Start != expandedTag)
            .ToDictionary(block => block.Start, block => block.End) : new Dictionary<int,int>();
        List<int> offsets = [0];
        _sourceToDisplay = new int[source.Length + 1];
        for (var i = 0; i < source.Length;)
        {
            _sourceToDisplay[i] = text.Length;
            if (folds.TryGetValue(i, out var foldedEnd))
            {
                var visual = text.Length;
                _folds.Add(new(i, foldedEnd, visual));
                text.Append(AssGridText.FoldedTag);
                for (var p = i + 1; p < foldedEnd; p++)
                    _sourceToDisplay[p] = p - i < (foldedEnd - i) / 2 ? visual : visual + 1;
                offsets.Add(foldedEnd);
                i = foldedEnd;
                continue;
            }
            if(i != expandedTag && motionBlocks.TryGetValue(i,out var rawEnd) && !showMotionData && expandedMotionBlocks?.Contains(i)!=true)
            {
                var begin=i;var displayStart=text.Length;var displayEnd=displayStart+MotionPlaceholder.Length;
                text.Append(MotionPlaceholder);
                for(var p=1;p<=MotionPlaceholder.Length;p++) offsets.Add(p<MotionPlaceholder.Length/2?begin:rawEnd);
                offsets[^1]=rawEnd;
                for(var p=begin+1;p<rawEnd;p++)_sourceToDisplay[p]=p-begin<(rawEnd-begin)/2?displayStart:displayEnd;
                _motion.Add(new(begin,rawEnd,displayStart,displayEnd));i=rawEnd;
                continue;
            }
            if (breaks.Contains(i))
            {
                _sourceToDisplay[i + 1] = text.Length;
                text.Append('\n'); i += 2;
            }
            else text.Append(source[i++]);
            offsets.Add(i);
        }
        _sourceToDisplay[source.Length] = text.Length;
        Display = text.ToString(); _displayToSource = offsets.ToArray();
        foreach(var block in motionBlocks)
            _motionBlocks.Add(new(block.Key,block.Value,_sourceToDisplay[block.Key],_sourceToDisplay[block.Value],
                folds.ContainsKey(block.Key) || (block.Key != expandedTag && !showMotionData && expandedMotionBlocks?.Contains(block.Key) != true)));
    }
    public MotionBlock? MotionAtDisplay(int position)
    {
        foreach(var block in _motionBlocks)if(position>=block.DisplayStart&&position<block.DisplayEnd)return block;
        return null;
    }
    public int ToSource(int display) => _displayToSource[Math.Clamp(display, 0, Display.Length)];
    public int ToDisplay(int source) => _sourceToDisplay[Math.Clamp(source, 0, Source.Length)];

    internal static bool IsMotionBlock(string source, AssOverrideBlock block) =>
        block.Closed && (source.AsSpan(block.Start, block.End - block.Start).StartsWith("{[yoake motion position]", StringComparison.Ordinal) ||
            source.AsSpan(block.Start, block.End - block.Start).StartsWith("{[toshiban motion track helper]", StringComparison.Ordinal));

    internal static IEnumerable<int> HardBreakPositions(string source, bool insideOverrides = true,
        IReadOnlyList<AssSyntaxToken>? tokens = null, AssOverrideBlock[]? parsedBlocks = null)
    {
        if (!source.Contains(@"\N", StringComparison.Ordinal)) yield break;
        using var blocks = insideOverrides ? null : (parsedBlocks?.AsEnumerable() ?? AssTextOperations.Blocks(source, tokens)).GetEnumerator();
        var hasBlock = blocks?.MoveNext() == true;
        bool Visible(int index)
        {
            while (hasBlock && index >= blocks!.Current.End) hasBlock = blocks.MoveNext();
            return !hasBlock || index < blocks!.Current.Start;
        }
        foreach (var token in tokens ?? AssSyntax.Tokenize(source))
        {
            if (token.Kind == AssSyntaxKind.Unknown && token.Length == 2 && source[token.Start + 1] == 'N' && Visible(token.Start))
                yield return token.Start;
            if (token.Kind != AssSyntaxKind.Escape) continue;
            for (var i = token.Start; i < token.Start + token.Length;)
            {
                if (source[i + 1] == 'N' && Visible(i)) yield return i;
                i += source[i + 1] == '|' && i + 2 < source.Length && source[i + 2] == '\\' ? 3 : 2;
            }
        }
    }

    // Splice only the changed displayed range. Retained source, including
    // escaped literals and unknown extensions, is copied byte for byte.
    public string Edit(string display)
    {
        return TryEdit(display,out var source)?source:Source;
    }
    // A partial edit of a collapsed marker is rejected. The user can expose
    // the real block to edit it, or deliberately select and delete it whole.
    public bool TryEdit(string display, out string source) => TryEdit(display, null, out source, out _);

    public readonly record struct EditMap(int Start, int OldEnd, int NewEnd, int SourceStart, int SourceEnd, int OldSourceEnd)
    {
        public int ToSource(AssEditorProjection before, string display, int position)
        {
            position = Math.Clamp(position, 0, display.Length);
            if (position <= Start) return before.ToSource(position);
            if (position >= NewEnd) return before.ToSource(position - NewEnd + OldEnd) + SourceEnd - OldSourceEnd;
            return SourceStart + EncodeNewlines(display[Start..position]).Length;
        }
    }

    public bool TryEdit(string display, (int Start, int End)? preferred, out string source, out EditMap map)
    {
        var start = 0;
        var end = Display.Length;
        var newEnd = display.Length;
        if (preferred is { } range && range.Start >= 0 && range.End >= range.Start && range.End <= Display.Length &&
            display.Length - (Display.Length - range.End) >= range.Start &&
            Display.AsSpan(0, range.Start).SequenceEqual(display.AsSpan(0, range.Start)) &&
            Display.AsSpan(range.End).SequenceEqual(display.AsSpan(display.Length - (Display.Length - range.End))))
        {
            start = range.Start;
            end = range.End;
            newEnd = display.Length - (Display.Length - range.End);
        }
        else
        {
            while (start < Display.Length && start < display.Length && Display[start] == display[start]) start++;
            while (end > start && newEnd > start && Display[end - 1] == display[newEnd - 1]) { end--; newEnd--; }
        }

        foreach (var block in _motion)
            if ((start == end && start > block.DisplayStart && start < block.DisplayEnd) ||
                (start < block.DisplayEnd && end > block.DisplayStart && (start > block.DisplayStart || end < block.DisplayEnd)))
            { source = Source; map = default; return false; }

        var sourceStart = ToSource(start);
        var sourceEnd = ToSource(end);
        var inserted = EncodeNewlines(display[start..newEnd]);
        source = string.Concat(Source.AsSpan(0, sourceStart), inserted, Source.AsSpan(sourceEnd));
        map = new(start, end, newEnd, sourceStart, sourceStart + inserted.Length, sourceEnd);
        return true;
    }
    public static string EncodeNewlines(string text)
    {
        var result = new StringBuilder(text.Length);
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] is '\r' or '\n')
            {
                if (text[i] == '\r' && i + 1 < text.Length && text[i + 1] == '\n') i++;
                result.Append(@"\N");
            }
            else result.Append(text[i]);
        }
        return result.ToString();
    }
}
