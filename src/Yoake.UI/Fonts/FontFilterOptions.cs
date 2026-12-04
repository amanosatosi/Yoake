using System.Text;
using Avalonia.Controls;
using Yoake.Core.Fonts;

namespace Yoake.UI.Fonts;

internal sealed record FontFilterOption(string? Id, string Label, bool IsFavorite = false, bool IsCurrent = false)
{
    public override string ToString() => Label;
}

internal static class FontFilterOptions
{
    private static readonly Lazy<FontFilterOption[]> Scripts = new(() => FontOrthographies.ScriptNames
        .Select(item => new FontFilterOption(item.Key, item.Value)).OrderBy(item => item.Label, FontQuery.DisplayOrder)
        .Prepend(new(null, "All writing systems")).ToArray());
    private static readonly Lazy<FontFilterOption[]> Languages = new(() => FontOrthographies.All
        .Select(item => new FontFilterOption(item.Tag, FontOrthographies.LanguageName(item.Tag)))
        .OrderBy(item => item.Label, FontQuery.DisplayOrder).Prepend(new(null, "All languages")).ToArray());

    public static void SetOrthographies(OrthographyPicker scripts, OrthographyPicker languages, FontFilter filter,
        FontOrganization organization, Func<Task> refreshFavorites)
    {
        scripts.SetOptions(Scripts.Value, filter.Script, organization.FavoriteScripts, refreshFavorites);
        languages.SetOptions(Languages.Value, filter.Language, organization.FavoriteLanguages, refreshFavorites);
    }

    public static void Set(ComboBox combo, FontFilterOption[] options, string? id)
    {
        combo.ItemsSource = options;
        combo.SelectedItem = options.FirstOrDefault(item => item.Id == id) ?? options[0];
    }

    public static FontFilterOption[] Groups(FontOrganization organization) =>
        [new(null, "All fonts"), new("favorites", "Favorites"),
            .. organization.Groups.Select(item => new FontFilterOption(item.Id.ToString(), item.Name))];

    public static string? Selected(ComboBox combo) => (combo.SelectedItem as FontFilterOption)?.Id;

    private static readonly Dictionary<string, string> Samples = new(StringComparer.Ordinal)
    {
        ["en"] = "The quick brown fox jumps over the lazy dog. 0123456789",
        ["my"] = "မြန်မာစာ အလှစာလုံး",
        ["ja"] = "日本語の字幕と文字",
        ["zh-cn"] = "简体中文字幕与文字",
        ["zh-tw"] = "繁體中文字幕與文字",
        ["ko"] = "한국어 자막과 글꼴",
        ["ru"] = "Съешь ещё этих мягких французских булок.",
        ["uk"] = "Українські субтитри й шрифти",
        ["el"] = "Ελληνικοί υπότιτλοι και γράμματα",
        ["ar"] = "الترجمة العربية والخطوط",
        ["he"] = "כתוביות וגופנים בעברית",
        ["th"] = "คำบรรยายและตัวอักษรภาษาไทย",
        ["km"] = "អក្សរ និងចំណងជើងរងភាសាខ្មែរ",
        ["lo"] = "ຕົວອັກສອນລາວ",
        ["vi"] = "Phụ đề tiếng Việt và kiểu chữ",
        ["hi"] = "हिन्दी उपशीर्षक और अक्षर",
        ["bn"] = "বাংলা অক্ষর ও উপশিরোনাম",
        ["ta"] = "தமிழ் எழுத்துகள் மற்றும் வசனங்கள்",
        ["fr"] = "Portez ce vieux whisky au juge blond qui fume.",
        ["de"] = "Zwölf Boxkämpfer jagen Viktor quer über den großen Sylter Deich.",
        ["es"] = "El veloz murciélago hindú comía feliz cardillo y kiwi.",
        ["pt"] = "Legendas e fontes em português",
        ["sr"] = "Српски титлови и слова",
        ["fa"] = "زیرنویس و قلم فارسی",
        ["am"] = "የአማርኛ ጽሑፍ",
        ["ka"] = "ქართული დამწერლობა",
        ["hy"] = "Հայերեն տառեր և ենթագրեր"
    };

    public static (string Text, string? Language) Sample(FontFilter filter, CatalogFace face)
    {
        var language = filter.Language;
        if (language is null)
        {
            var candidates = face.Coverage.Languages.Where(tag => filter.Script is null ||
                FontOrthographies.All.Any(o => o.Tag == tag && o.Scripts.Contains(filter.Script, StringComparer.Ordinal))).ToArray();
            language = Samples.Keys.FirstOrDefault(candidates.Contains) ?? candidates.FirstOrDefault();
        }
        var sampleLanguage = language switch
        {
            "zh-sg" => "zh-cn",
            "zh-hk" or "zh-mo" => "zh-tw",
            _ => language
        };
        if (sampleLanguage is not null && Samples.TryGetValue(sampleLanguage, out var sample)) return (sample, language);
        if (language is not null && FontOrthographies.All.FirstOrDefault(o => o.Tag == language) is { } orthography)
        {
            var letters = orthography.Ranges.SelectMany(range => Enumerable.Range(range.First, range.Last - range.First + 1))
                .Where(Rune.IsValid).Select(code => new Rune(code)).Where(Rune.IsLetter).Take(24);
            return (string.Concat(letters.Select(rune => rune.ToString())), language);
        }
        return (Samples["en"], null);
    }
}
