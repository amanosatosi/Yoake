using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Yoake.Core.Subtitles;
using Yoake.UI.Commands;
using Yoake.UI.Controls;
using HotkeyModifiers = Yoake.Core.Hotkeys.KeyModifiers;

namespace Yoake.UI;

public partial class MainWindow
{
    private bool _alignmentRightAlt;
    private Guid? _alignmentDocument;
    private AssEvent? _alignmentLine;
    private IInputElement? _alignmentFocus;
    private HotkeyModifiers _alignmentModifiers;
    private AlignmentDirections _alignmentDirections, _alignmentHeld;
    private long _alignmentLastArrow;

    public void PreviewAlignmentDirection(AlignmentDirections direction, HotkeyModifiers modifiers)
    {
        if (_model is not { SelectedEvent: { } line } model) return;
        if (!AlignmentShortcutPopup.IsOpen)
        {
            _alignmentDocument = model.ActiveDocumentId;
            _alignmentLine = line;
            _alignmentFocus = FocusManager?.GetFocusedElement();
            _alignmentModifiers = modifiers;
        }
        if (_alignmentLastArrow != 0 && Stopwatch.GetElapsedTime(_alignmentLastArrow) > TimeSpan.FromMilliseconds(150))
            _alignmentDirections = _alignmentHeld;
        _alignmentDirections |= direction;
        _alignmentHeld |= direction;
        _alignmentLastArrow = Stopwatch.GetTimestamp();
        AlignmentShortcutPreview.Value = AssAlignmentEditing.FromDirections(_alignmentDirections);
        AlignmentShortcutPopup.IsOpen = true;
    }

    private async void HandleAlignmentKeyUp(object? sender, KeyEventArgs args)
    {
        if (args.Key == Key.RightAlt) _alignmentRightAlt = false;
        if (!AlignmentShortcutPopup.IsOpen) return;
        _alignmentHeld &= ~(args.Key switch
        {
            Key.Left => AlignmentDirections.Left, Key.Right => AlignmentDirections.Right,
            Key.Up => AlignmentDirections.Up, Key.Down => AlignmentDirections.Down, _ => AlignmentDirections.None
        });
        var modifiers = EditorKeyNames.FromModifiers(args.KeyModifiers);
        var released = args.Key switch
        {
            Key.LeftCtrl or Key.RightCtrl => HotkeyModifiers.Control,
            Key.LeftAlt or Key.RightAlt => HotkeyModifiers.Alt,
            Key.LeftShift or Key.RightShift => HotkeyModifiers.Shift,
            Key.LWin or Key.RWin => HotkeyModifiers.Meta,
            _ => HotkeyModifiers.None
        };
        if (((modifiers & ~released) & _alignmentModifiers) == _alignmentModifiers) return;
        var value = AlignmentShortcutPreview.Value;
        var model = _model;
        var document = _alignmentDocument;
        var valid = model is not null && model.ActiveDocumentId == document && ReferenceEquals(model.SelectedEvent, _alignmentLine) &&
            ReferenceEquals(FocusManager?.GetFocusedElement(), _alignmentFocus) &&
            !ActiveTextEditor.GetVisualDescendants().OfType<Avalonia.Controls.Presenters.TextPresenter>().Any(presenter => !string.IsNullOrEmpty(presenter.PreeditText));
        CancelAlignmentPicker();
        if (valid) await model!.Registry.InvokeAsync("subtitle/set_alignment/an" + value, new(document));
    }

    private void CancelAlignmentPicker()
    {
        AlignmentShortcutPopup.IsOpen = false;
        _alignmentDocument = null;
        _alignmentLine = null;
        _alignmentFocus = null;
        _alignmentDirections = _alignmentHeld = AlignmentDirections.None;
        _alignmentLastArrow = 0;
    }

    public async Task<int?> ChooseLogicalAlignmentAsync(int explicitValue, int inherited, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var picker = new AssAlignmentPicker { Value = explicitValue == 0 ? inherited : explicitValue, HorizontalAlignment = HorizontalAlignment.Center };
        var inherit = new CheckBox { Content = "Use inherited alignment", IsChecked = explicitValue == 0 };
        picker.ValueChanged += (_, _) => inherit.IsChecked = false;
        inherit.IsCheckedChanged += (_, _) => { if (inherit.IsChecked == true) picker.Value = inherited; };
        var accept = new Button { Content = "OK", IsDefault = true, MinWidth = 70 };
        var cancel = new Button { Content = "Cancel", IsCancel = true, MinWidth = 70 };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8 };
        buttons.Children.Add(accept);
        buttons.Children.Add(cancel);
        var form = new StackPanel { Margin = new Thickness(12), Spacing = 8 };
        form.Children.Add(picker);
        form.Children.Add(inherit);
        form.Children.Add(buttons);
        var dialog = new Window
        {
            Title = "Mangetsu Text Alignment", WindowStartupLocation = WindowStartupLocation.CenterOwner,
            SizeToContent = SizeToContent.WidthAndHeight, CanResize = false, Content = form
        };
        accept.Click += (_, _) => dialog.Close((int?)(inherit.IsChecked == true ? 0 : picker.Value));
        cancel.Click += (_, _) => dialog.Close((int?)null);
        using var registration = token.Register(() => Dispatcher.UIThread.Post(() => { if (dialog.IsVisible) dialog.Close((int?)null); }));
        return await dialog.ShowDialog<int?>(this);
    }
}
