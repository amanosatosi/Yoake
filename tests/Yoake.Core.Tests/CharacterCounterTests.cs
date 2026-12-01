using Yoake.Core.Settings;
using Yoake.Core.Subtitles;

namespace Yoake.Core.Tests;

public sealed class CharacterCounterTests
{
    [Fact]
    public void CountersMeasureGraphemesPerLineAndIgnoreAssSyntax()
    {
        var result = CharacterCounter.Count(@"{\b1}「日」\h é\Nကိ👩‍👩‍👦{\p1}m 0 0 l 2 2{\p0}", 2000,
            new(IgnoreWhitespace: true, IgnorePunctuation: true));
        Assert.Equal(new CharacterCount(4, 2, 2.0), result);
        Assert.Null(CharacterCounter.Count("日本", 0, new()).CharactersPerSecond);
    }

    [Fact]
    public void ProjectionPreferencesHideOnlyIntendedMarkup()
    {
        var source = @"Start{\future(\N)}\NFinish";
        var projection = new AssEditorProjection(source, breaksInsideOverrides: false);
        Assert.Equal("Start{\\future(\\N)}\nFinish", projection.Display);
        Assert.Equal(source.IndexOf("Finish", StringComparison.Ordinal), projection.ToSource(projection.Display.IndexOf("Finish", StringComparison.Ordinal)));
        Assert.Equal("Start·\nFinish", AssGridText.Project(source, GridTagDisplayMode.Hidden, showLineBreaks: true, hiddenPlaceholder: "·"));
    }
}
