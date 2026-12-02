using Yoake.Core.Subtitles;

namespace Yoake.UI.Services;

public sealed record ColorEditorRequest(AssColor Initial, Action<AssColor> Preview)
{
    public AssGradientValue? Rgb { get; init; }
    public AssGradientValue? Alpha { get; init; }
    public Func<PublishGradientPaint>? BeginGradient { get; init; }
}

public delegate bool PublishGradientPaint(GradientPaintChoice? paint, bool accept);
public sealed record GradientPaintChoice(AssGradientFormat Format, string? ColorArguments, string? AlphaArguments);
