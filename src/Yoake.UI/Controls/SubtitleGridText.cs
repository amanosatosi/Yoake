using Avalonia;
using Avalonia.Controls;
using Yoake.Core.Subtitles;

namespace Yoake.UI.Controls;

// Only realized rows create a projection; changing modes does not reparse a
// whole document, alter record fields or invalidate the renderer.
public sealed class SubtitleGridText : TextBlock
{
    public static readonly StyledProperty<string?> SourceTextProperty=AvaloniaProperty.Register<SubtitleGridText,string?>(nameof(SourceText));
    public static readonly AttachedProperty<GridTagDisplayMode> TagDisplayModeProperty=AvaloniaProperty.RegisterAttached<SubtitleGridText,Control,GridTagDisplayMode>(nameof(TagDisplayMode),GridTagDisplayMode.Simplified,inherits:true);
    public static GridTagDisplayMode GetTagDisplayMode(AvaloniaObject control)=>control.GetValue(TagDisplayModeProperty);
    public static void SetTagDisplayMode(AvaloniaObject control,GridTagDisplayMode value)=>control.SetValue(TagDisplayModeProperty,value);
    public string? SourceText {get=>GetValue(SourceTextProperty);set=>SetValue(SourceTextProperty,value);}
    public GridTagDisplayMode TagDisplayMode {get=>GetValue(TagDisplayModeProperty);set=>SetValue(TagDisplayModeProperty,value);}
    public static readonly AttachedProperty<bool> ShowLineBreaksProperty =
        AvaloniaProperty.RegisterAttached<SubtitleGridText, Control, bool>(nameof(ShowLineBreaks), inherits: true);
    public static bool GetShowLineBreaks(AvaloniaObject control) => control.GetValue(ShowLineBreaksProperty);
    public static void SetShowLineBreaks(AvaloniaObject control, bool value) => control.SetValue(ShowLineBreaksProperty, value);
    public bool ShowLineBreaks => GetValue(ShowLineBreaksProperty);
    public static readonly AttachedProperty<bool> CompactMotionProperty =
        AvaloniaProperty.RegisterAttached<SubtitleGridText, Control, bool>(nameof(CompactMotion), inherits: true);
    public static bool GetCompactMotion(AvaloniaObject control) => control.GetValue(CompactMotionProperty);
    public static void SetCompactMotion(AvaloniaObject control, bool value) => control.SetValue(CompactMotionProperty, value);
    public bool CompactMotion => GetValue(CompactMotionProperty);
    public static readonly AttachedProperty<string> HiddenPlaceholderProperty =
        AvaloniaProperty.RegisterAttached<SubtitleGridText, Control, string>(nameof(HiddenPlaceholder), "", inherits: true);
    public static string GetHiddenPlaceholder(AvaloniaObject control) => control.GetValue(HiddenPlaceholderProperty);
    public static void SetHiddenPlaceholder(AvaloniaObject control, string value) => control.SetValue(HiddenPlaceholderProperty, value);
    public string HiddenPlaceholder => GetValue(HiddenPlaceholderProperty);
    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == ShowLineBreaksProperty) MaxLines = ShowLineBreaks ? 0 : 1;
        if (change.Property == SourceTextProperty || change.Property == TagDisplayModeProperty ||
            change.Property == ShowLineBreaksProperty || change.Property == CompactMotionProperty || change.Property == HiddenPlaceholderProperty)
            Text = AssGridText.Project(SourceText ?? "", TagDisplayMode, ShowLineBreaks, CompactMotion, HiddenPlaceholder);
    }

    public SubtitleGridText() => MaxLines = ShowLineBreaks ? 0 : 1;
}
