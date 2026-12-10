using Avalonia.Controls;

namespace Yoake.UI.Controls;

// The only guarded call is the automatic menu Open during an Alt release.
// Keep normal pointer selection, menu navigation and the Fluent Menu theme.
public sealed class EditorMainMenu : Menu
{
    protected override Type StyleKeyOverride => typeof(Menu);

    internal bool SuppressAltReleaseOpen { get; set; }

    public override void Open()
    {
        if (!SuppressAltReleaseOpen) base.Open();
    }
}
