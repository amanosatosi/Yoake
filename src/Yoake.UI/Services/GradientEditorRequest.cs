using Yoake.Core.Subtitles;

namespace Yoake.UI.Services;

public sealed record GradientEditorRequest(AssTextEdit Source, Func<string, string> Preview,
    double PreviewTime, string RecentColorsPath, Func<AssTextEdit, bool> Apply)
{
    public bool StartWithRawColor {get;init;}
    public AssColor InitialColor {get;init;}=new(255,255,255,0);
    public Func<AssGradientTarget,AssColor>? ResolveColor {get;init;}
    public Action<AssTextEdit>? PreviewEdit { get; init; }
    public Action? RestorePreview { get; init; }
}
