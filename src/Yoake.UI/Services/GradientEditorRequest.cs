using Yoake.Core.Subtitles;

namespace Yoake.UI.Services;

public sealed record GradientEditorRequest(AssTextEdit Source, Func<string, string> Preview,
    double PreviewTime, string RecentColorsPath, Func<AssTextEdit, bool> Apply);

// A color toolbar picker can also return a gradient for its own ASS channel.
public sealed record ColorPaintChoice(AssColor? Solid, AssGradientFormat? Format, string? Color, string? Alpha);
