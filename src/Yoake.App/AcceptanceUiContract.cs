using Avalonia.Controls;
using Yoake.Core.Subtitles;

namespace Yoake.App;

// Presentation contracts: verify real, reachable command controls without
// coupling acceptance to a particular SVG implementation, path count or DIP
// canvas. Semantic command mapping and interaction remain tested by callers.
internal static class AcceptanceUiContract
{
    internal const string MediaFixtureScriptInfo = "[Script Info]\nScriptType: v4.00+\n" +
        "PlayResX: 160\nPlayResY: 90\nLayoutResX: 160\nLayoutResY: 90\n\n";

    // av.avi is a 160×90 fixture. These workflows test the loaded workspace;
    // missing-layout confirmation has its own packaged resolution checks.
    internal static void SetMediaFixtureLayout(SubtitleEditor editor) => editor.SetScriptInfo(
        new Dictionary<string, string> { ["LayoutResX"] = "160", ["LayoutResY"] = "90" });

    internal static void IconAction(Button button,string name)
    {
        if(!button.IsEffectivelyVisible||button.Bounds.Width<=0||button.Bounds.Height<=0||
           button.Content is not Control artwork||!artwork.IsEffectivelyVisible||
           artwork.Bounds.Width<=0||artwork.Bounds.Height<=0||button.Command is null||
           ToolTip.GetTip(button) is not string {Length:>0})
            throw new InvalidOperationException($"Icon action {name} must have visible artwork, an actual command and a tooltip; button {button.Bounds}, content {button.Content?.GetType().Name}.");
    }

    internal static void UniformRows(IReadOnlyList<ListBoxItem> rows,string name)
    {
        if(rows.Count==0)throw new InvalidOperationException(name+": no realized rows.");
        var height=rows[0].Bounds.Height;
        if(!double.IsFinite(height)||height<=0||rows.Any(row=>Math.Abs(row.Bounds.Height-height)>.1))
            throw new InvalidOperationException($"{name}: row heights must be positive and uniform: {string.Join(", ",rows.Select(row=>row.Bounds.Height))}.");
    }
}
