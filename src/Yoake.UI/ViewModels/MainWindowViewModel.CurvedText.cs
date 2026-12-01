using Yoake.Core.Subtitles;

namespace Yoake.UI.ViewModels;

public sealed partial class MainWindowViewModel
{
    public bool IsCurvedTextTool => ActiveVisualTool == "CurvedText";
    public IReadOnlyList<string> CurvedModes { get; } = ["Arc", "Edit path", "Append line", "Append Bézier", "Insert point",
        "Remove point", "Convert segment", "Move curve", "Along path", "Normal offset"];
    private static readonly string[] CurvedModeIds = ["arc", "edit", "line", "bezier", "insert", "delete", "convert", "move", "along", "normal"];
    public string CurvedTextMode
    {
        get => VisualState?.CurvedTextMode ?? "Arc";
        set => SetVisualOption(value, CurvedModes, nameof(CurvedTextMode), (state, mode) => state.CurvedTextMode = mode);
    }

    private bool CanEditCurve() => IsCurvedTextTool && !HasGesture && SelectedEvent is { IsVisualLocked: false, IsComment: false } &&
        !string.Equals(Draft?.Effect.Trim(), "LOCK", StringComparison.Ordinal) && AssCurvedText.HasPathSource(VisualText);

    private void EditCurve(string label, Func<string, string> edit)
    {
        if (SelectedEvent is not { } selected || !BeginGesture(label)) return;
        try
        {
            UpdateVisualGesture(line => ReferenceEquals(line.Line, selected) ? edit(line.Text) : line.Text);
            EndGesture();
        }
        catch { CancelGesture(); throw; }
    }
}
