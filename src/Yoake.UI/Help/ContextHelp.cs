using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.VisualTree;
using Yoake.Core.Hotkeys;
using Yoake.UI.Commands;
using Yoake.UI.Controls;

namespace Yoake.UI.Help;

public sealed class ContextHelp : AvaloniaObject
{
    public static readonly AttachedProperty<string?> TopicProperty =
        AvaloniaProperty.RegisterAttached<ContextHelp, Control, string?>("Topic");

    internal static readonly AttachedProperty<HelpTopic?> SettingProperty =
        AvaloniaProperty.RegisterAttached<ContextHelp, Control, HelpTopic?>("Setting");

    public static string? GetTopic(Control control) => control.GetValue(TopicProperty);
    public static void SetTopic(Control control, string? topic) => control.SetValue(TopicProperty, topic);

    private static readonly string[] GridColumns =
        ["number", "layer", "start", "end", "style", "actor", "effect", "left", "right", "vertical", "text"];

    internal static HelpTopic Resolve(Visual source, TopLevel root, Point position)
    {
        var hit = source;
        for (Visual? visual = source; visual is not null;)
        {
            if (visual is Control control)
            {
                var id = GetTopic(control);
                if (id == "grid.columns" && control is Grid grid &&
                    FindGridColumn(hit, grid) is { } column)
                    return HelpCatalog.Get("grid.column." + GridColumns[column])!;
                if (Find(control, root, position) is { } topic) return topic;
            }

            hit = visual;
            visual = visual is PopupRoot popup
                ? (popup.Parent as Popup)?.PlacementTarget ?? popup.ParentTopLevel
                : visual.GetVisualParent();
        }
        return HelpCatalog.Get("help.unavailable")!;
    }

    private static int? FindGridColumn(Visual source, Grid grid)
    {
        var cell = source;
        while (cell.GetVisualParent() is { } parent && !ReferenceEquals(parent, grid))
            cell = parent;
        if (!ReferenceEquals(cell.GetVisualParent(), grid) || cell is not Control control) return null;
        var column = Grid.GetColumn(control);
        return column >= 0 && column < GridColumns.Length ? column : null;
    }

    private static HelpTopic? Find(Control control, TopLevel root, Point position)
    {
        var id = GetTopic(control);
        if (id == "grid.columns" && control is Grid grid &&
            root.TranslatePoint(position, grid) is { } local)
        {
            var boundary = 0d;
            for (var i = 0; i < Math.Min(GridColumns.Length, grid.ColumnDefinitions.Count); i++)
            {
                boundary += grid.ColumnDefinitions[i].ActualWidth;
                if (local.X >= 0 && local.X < boundary)
                    return HelpCatalog.Get("grid.column." + GridColumns[i]);
            }
        }
        if (control is AudioWaveformControl audio && root.TranslatePoint(position, audio) is { } audioPoint)
        {
            if (audioPoint.Y < AudioWaveformControl.RulerHeight) return HelpCatalog.Get("audio.ruler");
            if (audio.Model?.ShowKaraoke == true) return HelpCatalog.Get("audio.karaoke");
        }
        if (control is VisualOverlayControl { Model.ActiveVisualTool: { } tool } &&
            HelpCatalog.Get("video/tool/" + tool.ToLowerInvariant()) is { } visualHelp)
            return visualHelp;
        if (id == "editor" && control is AssTextBox editor &&
            editor.GetInlineHelpTopic(root, position) is { } inlineTopic)
            return HelpCatalog.Get(inlineTopic);

        var command = (control switch
        {
            Button button => button.Command,
            MenuItem item => item.Command,
            _ => null
        }) as RegistryCommand;
        var setting = control.GetValue(SettingProperty);
        if (setting is not null)
            setting = setting with { Instructions = HelpCatalog.Get(setting.Instructions)?.Description ?? "" };
        var topic = HelpCatalog.Get(id) ?? HelpCatalog.Get(setting is null ? null : "settings." + control.Name) ?? setting
            ?? HelpCatalog.ForCommand(command) ?? HelpCatalog.ForControl(control);
        if (topic is not null && command is not null)
            return topic with { Commands = [command.CommandId, .. topic.Commands.Where(id => id != command.CommandId)] };

        return topic;
    }

    internal static string[] Shortcuts(HelpTopic topic, HotkeyProfile profile, Func<string, string> label) =>
        topic.Commands.SelectMany(id => profile.Resolver.Bindings
            .Where(binding => binding.CommandId == id && binding.Gesture.Format() != "F1")
            .Select(binding => $"{label(id)}  ·  {binding.Gesture.Format()} ({binding.Context})"))
            .Distinct(StringComparer.Ordinal).ToArray();
}
