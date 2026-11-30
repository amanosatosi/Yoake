using Yoake.Core.Subtitles;

namespace Yoake.UI.Services;

public sealed record GradientEditorRequest(AssTextEdit Source, Func<string, string> Preview,
    double PreviewTime, string RecentColorsPath, Func<AssTextEdit, bool> Apply);
