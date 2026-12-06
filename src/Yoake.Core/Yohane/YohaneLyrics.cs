using System.Globalization;
using System.Text;
using Yoake.Core.Subtitles;

namespace Yoake.Core.Yohane;

public sealed record YohaneWord(int Start, int End, string Reading, bool Unknown);
public sealed record YohaneReading(int Part, int Start, int End, string Text);
public sealed record YohaneMora(int SourceOffset, string Kana, string Tokens);
public sealed record YohaneMoraTime(long Start, long End, double? MinimumTokenProbability);
public sealed record YohaneTimedLine(string Text, long Start, long End, double? MinimumTokenProbability);
public sealed record YohaneLyricPart(string Surface, int[] SourceOffsets, bool IsFurigana, bool IsReadingLiteral);

/// <summary>Maps spoken graphemes to offsets in the original ASS before inference.</summary>
public sealed class YohaneLyrics
{
    private readonly string _source;
    private readonly AssSyntaxTagSpan[] _oldTiming;
    public IReadOnlyList<YohaneLyricPart> Parts { get; }
    public bool HasExistingTiming => _oldTiming.Length != 0;

    public YohaneLyrics(string source)
    {
        _source = source;
        var parts = new List<YohaneLyricPart>();
        var tags = AssSyntax.Tags(source).ToArray();
        var visible = new bool[source.Length];
        var ruby = new bool[source.Length];
        foreach (var token in AssSyntax.Tokenize(source))
        {
            if (token.Kind is AssSyntaxKind.Text or AssSyntaxKind.Furigana)
                Array.Fill(visible, true, token.Start, token.Length);
            if (token.Kind == AssSyntaxKind.Furigana)
                Array.Fill(ruby, true, token.Start, token.Length);
        }

        var bases = new List<(int First, int Last)>();
        var surface = new StringBuilder();
        var offsets = new List<int>();
        void Flush(bool isRuby)
        {
            if (surface.Length == 0) return;
            var value = surface.ToString();
            parts.Add(new(value, offsets.ToArray(), isRuby, isRuby || IsKanaOrLatin(value)));
            surface.Clear();
            offsets.Clear();
        }

        void Append(int position, string text)
        {
            surface.Append(text);
            for (var i = 0; i < text.Length; i++) offsets.Add(position);
        }

        bool IsSpoken(string element)
        {
            var first = Rune.GetRuneAt(element.Normalize(NormalizationForm.FormKC), 0);
            return Rune.IsLetterOrDigit(first) || first.Value is 'ー' or '々' or '\'';
        }

        void AddRuby(int first, int last)
        {
            for (var i = first; i < last;)
            {
                var element = StringInfo.GetNextTextElement(source, i);
                if (visible[i] && IsSpoken(element)) Append(i, element);
                i += element.Length;
            }
        }

        for (var i = 0; i < source.Length;)
        {
            if (ruby[i] && source[i] == '<' && AssSyntax.Furigana(source, i) is (true, var end, var pipes))
            {
                Flush(false);
                bases.Add((i + 1, pipes[0]));
                AddRuby(pipes[0] + 1, pipes.Length == 2 ? pipes[1] : end - 1);
                if (surface.Length == 0 && pipes.Length == 2) AddRuby(pipes[1] + 1, end - 1);
                if (surface.Length == 0)
                    throw new ArgumentException("A Mangetsu furigana group needs a spoken reading.");
                Flush(true);
                i = end;
                continue;
            }
            var element = StringInfo.GetNextTextElement(source, i);
            if (visible[i])
            {
                if (IsSpoken(element)) Append(i, element);
                else Flush(false);
            }
            else if (source[i] == '\\' && i + 1 < source.Length && source[i + 1] is 'N' or 'n' or 'h')
            {
                Flush(false);
            }
            i += element.Length;
        }
        Flush(false);
        Parts = parts;
        _oldTiming = tags.Where(tag => tag.Name is "k" or "K" or "kf" or "ko" or "kO" or "kt")
            .Where(tag => !bases.Any(range => tag.Start >= range.First && tag.Start < range.Last)).ToArray();
    }

    /// <summary>Dictionary spans are UTF-16 ranges in Surface; ruby readings are always authoritative.</summary>
    public YohaneReading[] Suggest(IReadOnlyList<YohaneWord[]>? dictionary = null)
    {
        if (dictionary is not null && dictionary.Count != Parts.Count)
            throw new InvalidDataException("Yohane returned a different number of reading groups.");
        var readings = new List<YohaneReading>();
        for (var i = 0; i < Parts.Count; i++)
        {
            var part = Parts[i];
            var words = dictionary?[i];
            if (part.IsFurigana || words is null || words.Length == 0)
            {
                readings.Add(new(i, 0, part.Surface.Length, part.IsReadingLiteral ? part.Surface : ""));
                continue;
            }
            var expected = 0;
            var boundaries = StringInfo.ParseCombiningCharacters(part.Surface).Append(part.Surface.Length).ToHashSet();
            foreach (var word in words)
            {
                if (word.Start != expected || word.End <= word.Start || !boundaries.Contains(word.End))
                    throw new InvalidDataException("Yohane returned an invalid Japanese dictionary span.");
                var original = part.Surface[word.Start..word.End];
                readings.Add(new(i, word.Start, word.End, word.Unknown && !IsKanaOrLatin(original) ? "" :
                    word.Unknown ? original : word.Reading));
                expected = word.End;
            }
            if (expected != part.Surface.Length)
                throw new InvalidDataException("Yohane returned an incomplete Japanese dictionary span.");
        }
        return readings.ToArray();
    }

    public YohaneMora[] Map(IReadOnlyList<YohaneReading> readings)
    {
        var morae = new List<(int Offset, string Kana)>();
        var index = 0;
        for (var partNumber = 0; partNumber < Parts.Count; partNumber++)
        {
            var part = Parts[partNumber];
            var end = 0;
            while (index < readings.Count && readings[index].Part == partNumber)
            {
                var reading = readings[index++];
                if (reading.Start != end || reading.End <= end || reading.End > part.Surface.Length)
                    throw new ArgumentException("Review the readings again after changing the lyrics.");
                var word = part.Surface[reading.Start..reading.End];
                var spelling = part.IsFurigana ? word : reading.Text;
                var units = Units(spelling);
                if (units.Length == 0)
                    throw new ArgumentException($"Enter the kana reading for 「{word}」 before aligning.");
                var original = Units(word, allowKanji: true);
                var indices = MapWord(original, units);
                for (var j = 0; j < units.Length; j++)
                    morae.Add((part.SourceOffsets[reading.Start + original[indices[j]].Offset], units[j].Kana));
                end = reading.End;
            }
            if (end != part.Surface.Length)
                throw new ArgumentException("Review every reading before aligning.");
        }
        if (index != readings.Count || morae.Count == 0)
            throw new ArgumentException("Enter Japanese lyrics with at least one spoken mora.");
        var result = new YohaneMora[morae.Count];
        var lastVowel = 'a';
        for (var i = 0; i < morae.Count; i++)
        {
            var mora = morae[i];
            var tokens = mora.Kana switch
            {
                "ー" => lastVowel.ToString(),
                "っ" => i + 1 < morae.Count ? Geminate(Spell(morae[i + 1].Kana)) : "'",
                _ => Spell(mora.Kana)
            };
            if (tokens.Length == 0)
                throw new ArgumentException($"The reading 「{mora.Kana}」 cannot be aligned. Enter its pronunciation in kana.");
            if ("aeiou".Contains(tokens[^1])) lastVowel = tokens[^1];
            result[i] = new(mora.Offset, mora.Kana, tokens);
        }
        return result;
    }

    public YohaneTimedLine Render(IReadOnlyList<YohaneMora> morae, IReadOnlyList<YohaneMoraTime> times,
        long audioOffset, long? keepStart = null, long? keepEnd = null)
    {
        if (morae.Count == 0 || morae.Count != times.Count || audioOffset < 0 ||
            times.Any(t => t.Start < 0 || t.End <= t.Start) ||
            times.Zip(times.Skip(1)).Any(pair => pair.First.End > pair.Second.Start))
            throw new InvalidDataException("The model did not return one ordered interval for each mora.");

        static long Round(long value) => (value + 5) / 10 * 10;
        var start = keepStart ?? Round(checked(audioOffset + times[0].Start));
        var end = keepEnd ?? Math.Max(start + 10, Round(checked(audioOffset + times[^1].End)));
        if (start < 0 || end <= start || end > 86400000 || start % 10 != 0 || end % 10 != 0)
            throw new ArgumentException("Use a valid ASS timing range before aligning lyrics.");

        var inserts = new List<(int Offset, long Duration)>();
        var first = Math.Clamp(Round(audioOffset + times[0].Start), start, end);
        if (first > start) inserts.Add((0, first - start));
        for (var i = 0; i < morae.Count;)
        {
            var next = i + 1;
            while (next < morae.Count && morae[next].SourceOffset == morae[i].SourceOffset) next++;
            var left = Math.Clamp(Round(audioOffset + times[i].Start), start, end);
            var right = next == morae.Count ? end : Math.Clamp(Round(audioOffset + times[next].Start), left, end);
            inserts.Add((morae[i].SourceOffset, right - left));
            i = next;
        }
        var replacements = new List<(int Start, int End, string Text)>();
        foreach (var block in _oldTiming.GroupBy(tag => (tag.BlockStart, tag.BlockEnd)))
        {
            if (block.Key.BlockEnd >= _source.Length) throw new ArgumentException("Close the incomplete ASS override before replacing its timing.");
            var removed = block.ToArray();
            var empty = removed.Sum(tag => tag.End - tag.Start) == block.Key.BlockEnd - block.Key.BlockStart - 1;
            if (empty) replacements.Add((block.Key.BlockStart, block.Key.BlockEnd + 1, ""));
            else replacements.AddRange(removed.Select(tag => (tag.Start, tag.End, "")));
        }
        replacements.AddRange(inserts.Select(insert => (insert.Offset, insert.Offset,
            "{\\k" + (insert.Duration / 10).ToString(CultureInfo.InvariantCulture) + "}")));
        var result = new StringBuilder();
        var cursor = 0;
        foreach (var edit in replacements.OrderBy(edit => edit.Start).ThenBy(edit => edit.End))
        {
            if (edit.Start < cursor || edit.End > _source.Length)
                throw new InvalidDataException("The generated karaoke timing conflicts with an ASS source boundary.");
            result.Append(_source.AsSpan(cursor, edit.Start - cursor)).Append(edit.Text);
            cursor = edit.End;
        }
        result.Append(_source.AsSpan(cursor));
        return new(result.ToString(), start, end, times.Select(time => time.MinimumTokenProbability).Min());
    }

    private readonly record struct Unit(int Offset, string Kana);

    private static int[] MapWord(Unit[] spelling, Unit[] reading)
    {
        if (spelling.Length == reading.Length && spelling.All(unit => Spell(unit.Kana).Length > 0 || unit.Kana is "ー" or "っ"))
            return Enumerable.Range(0, spelling.Length).ToArray();

        // Match literal edge kana around a kanji word. Its unannotated interior
        // retains one shared source anchor when several morae map to its glyphs.
        var result = new int[reading.Length];
        var prefix = 0;
        while (prefix < Math.Min(spelling.Length - 1, reading.Length - 1) && spelling[prefix].Kana == reading[prefix].Kana)
        {
            result[prefix] = prefix;
            prefix++;
        }
        var spellEnd = spelling.Length - 1;
        var readEnd = reading.Length - 1;
        while (spellEnd > prefix && readEnd > prefix && spelling[spellEnd].Kana == reading[readEnd].Kana)
            result[readEnd--] = spellEnd--;
        Array.Fill(result, prefix, prefix, readEnd - prefix + 1);
        return result;
    }

    private static bool IsKanaOrLatin(string value) =>
        Units(value, allowKanji: true).All(unit => Spell(unit.Kana).Length > 0 || unit.Kana is "ー" or "っ");

    private static Unit[] Units(string spelling, bool allowKanji = false)
    {
        var units = new List<Unit>();
        var graphemes = StringInfo.GetTextElementEnumerator(spelling);
        while (graphemes.MoveNext())
        {
            var kana = Normalize(graphemes.GetTextElement());
            if (string.IsNullOrWhiteSpace(kana)) continue;
            if (units.Count > 0 && kana.Length == 1 && "ぁぃぅぇぉゃゅょゎ".Contains(kana[0]) &&
                Spell(units[^1].Kana + kana).Length != 0)
                units[^1] = units[^1] with { Kana = units[^1].Kana + kana };
            else if (allowKanji || Spell(kana).Length > 0 || kana is "ー" or "っ")
                units.Add(new(graphemes.ElementIndex, kana));
            else
                throw new ArgumentException($"Use kana for the reading 「{spelling}」.");
        }
        return units.ToArray();
    }

    private static string Normalize(string text)
    {
        var normalized = text.Normalize(NormalizationForm.FormKC).ToLowerInvariant();
        return string.Concat(normalized.Select(c => c is >= 'ァ' and <= 'ヶ' ? (char)(c - 0x60) : c));
    }

    private static string Geminate(string following) => following switch
    {
        ['c', 'h', ..] => "t",
        [var first, ..] when !"aeioun'".Contains(first) => first.ToString(),
        _ => "'"
    };

    private static string Spell(string kana)
    {
        if (kana.Length == 1 && (char.IsAsciiLetterLower(kana[0]) || kana[0] == '\'')) return kana;
        return Romanization.GetValueOrDefault(kana, "");
    }

    private static readonly Dictionary<string, string> Romanization = MakeRomanization();

    private static Dictionary<string, string> MakeRomanization()
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        void Add(string kana, string tokens)
        {
            var key = kana.Split(' ');
            var value = tokens.Split(' ');
            for (var i = 0; i < key.Length; i++) map.Add(key[i], value[i]);
        }
        Add("あ い う え お ぁ ぃ ぅ ぇ ぉ", "a i u e o a i u e o");
        Add("か き く け こ が ぎ ぐ げ ご", "ka ki ku ke ko ga gi gu ge go");
        Add("さ し す せ そ ざ じ ず ぜ ぞ", "sa shi su se so za ji zu ze zo");
        Add("た ち つ て と だ ぢ づ で ど", "ta chi tsu te to da ji zu de do");
        Add("な に ぬ ね の は ひ ふ へ ほ", "na ni nu ne no ha hi fu he ho");
        Add("ば び ぶ べ ぼ ぱ ぴ ぷ ぺ ぽ", "ba bi bu be bo pa pi pu pe po");
        Add("ま み む め も や ゆ よ ゃ ゅ ょ", "ma mi mu me mo ya yu yo ya yu yo");
        Add("ら り る れ ろ わ を ん ゐ ゑ ゔ ゎ ゕ ゖ", "ra ri ru re ro wa o n wi we vu wa ka ke");
        Add("きゃ きゅ きょ ぎゃ ぎゅ ぎょ", "kya kyu kyo gya gyu gyo");
        Add("しゃ しゅ しょ じゃ じゅ じょ ぢゃ ぢゅ ぢょ", "sha shu sho ja ju jo ja ju jo");
        Add("ちゃ ちゅ ちょ にゃ にゅ にょ ひゃ ひゅ ひょ", "cha chu cho nya nyu nyo hya hyu hyo");
        Add("びゃ びゅ びょ ぴゃ ぴゅ ぴょ みゃ みゅ みょ りゃ りゅ りょ",
            "bya byu byo pya pyu pyo mya myu myo rya ryu ryo");
        Add("ふぁ ふぃ ふぇ ふぉ ふゅ てぃ でぃ とぅ どぅ てゅ でゅ",
            "fa fi fe fo fyu ti di tu du tyu dyu");
        Add("うぃ うぇ うぉ いぇ しぇ じぇ ちぇ つぁ つぃ つぇ つぉ",
            "wi we wo ye she je che tsa tsi tse tso");
        Add("ゔぁ ゔぃ ゔぇ ゔぉ ゔゅ くぁ くぃ くぇ くぉ ぐぁ くゎ ぐゎ",
            "va vi ve vo vyu kwa kwi kwe kwo gwa kwa gwa");
        return map;
    }
}
