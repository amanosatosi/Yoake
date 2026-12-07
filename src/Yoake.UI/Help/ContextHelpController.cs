using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Primitives.PopupPositioning;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Yoake.Core.Hotkeys;
using AvaloniaKeyModifiers = Avalonia.Input.KeyModifiers;

namespace Yoake.UI.Help;

public sealed class ContextHelpController : IDisposable
{
    private readonly ContextHelpGesture _gesture = new();
    private readonly Func<HotkeyProfile> _hotkeys;
    private readonly Func<string, string> _commandLabel;
    private readonly IDisposable[] _handlers;
    private Window? _owner;
    private Popup? _popup;
    private DispatcherTimer? _timer;
    private IPointer? _suppressedPointer;
    private Cursor? _cursor;
    private InputElement? _cursorTarget;
    private IDisposable? _cursorOverride;
    private bool _nativeFallback;

    public ContextHelpController(Func<HotkeyProfile> hotkeys, Func<string, string> commandLabel)
    {
        _hotkeys = hotkeys;
        _commandLabel = commandLabel;
        const RoutingStrategies tunnel = RoutingStrategies.Tunnel;
        _handlers =
        [
            InputElement.KeyDownEvent.AddClassHandler<TopLevel>(KeyDown, tunnel, handledEventsToo: true),
            InputElement.KeyUpEvent.AddClassHandler<TopLevel>(KeyUp, tunnel, handledEventsToo: true),
            InputElement.PointerPressedEvent.AddClassHandler<TopLevel>(PointerPressed, tunnel, handledEventsToo: true),
            InputElement.PointerReleasedEvent.AddClassHandler<TopLevel>(PointerReleased, tunnel, handledEventsToo: true),
            InputElement.PointerMovedEvent.AddClassHandler<TopLevel>(PointerMoved, tunnel),
            InputElement.PointerExitedEvent.AddClassHandler<TopLevel>((root, _) =>
            {
                if (TopLevel.GetTopLevel(_cursorTarget) == root) OverrideCursor(null);
            }, RoutingStrategies.Direct)
        ];
    }

    private void KeyDown(TopLevel root, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && (_popup is not null || _gesture.IsHeld))
        {
            e.Handled = true;
            _gesture.Cancel();
            OverrideCursor(null);
            ClosePopup();
            return;
        }
        if (e.Key != Key.F1 && e.PhysicalKey != PhysicalKey.F1)
        {
            if (_gesture.IsHeld) _gesture.Use();
            return;
        }
        if (!_gesture.IsHeld && e.KeyModifiers != AvaloniaKeyModifiers.None) return;
        var inputRoot = TopLevel.GetTopLevel(e.Source as Visual) ?? root;
        if (FindWindow(inputRoot) is not { } window) return;
        e.Handled = true;
        if (!_gesture.PressKey()) return;

        SetOwner(window);
        ClosePopup();
        OverrideCursor(inputRoot.GetVisualDescendants().OfType<InputElement>().LastOrDefault(element => element.IsPointerOver)
            ?? (inputRoot.IsPointerOver ? inputRoot : null));
    }

    private void KeyUp(TopLevel root, KeyEventArgs e)
    {
        if ((e.Key != Key.F1 && e.PhysicalKey != PhysicalKey.F1) || !_gesture.IsHeld) return;
        _nativeFallback = false;
        e.Handled = true;
        OverrideCursor(null);
        if (_gesture.ReleaseKey() && _owner is { } window)
            Show(window, HelpCatalog.Get("help.intro")!, null);
    }

    private void PointerMoved(TopLevel root, PointerEventArgs e)
    {
        if (e.Pointer.Type != PointerType.Mouse) return;
        SynchronizeNativeKey(root);
        if (_gesture.IsInspecting && e.Source is InputElement source)
            OverrideCursor(source);
    }

    private void PointerPressed(TopLevel root, PointerPressedEventArgs e)
    {
        if (e.Source is not Visual source) return;
        if (_popup?.Child is { } panel && (source == panel || panel.IsVisualAncestorOf(source))) return;
        ClosePopup();
        if (e.Pointer.Type != PointerType.Mouse ||
            e.GetCurrentPoint(root).Properties.PointerUpdateKind != PointerUpdateKind.LeftButtonPressed) return;

        // A new down can follow a lost release (for example, after leaving the window).
        _suppressedPointer = null;
        SynchronizeNativeKey(root);
        if (!_gesture.IsInspecting || _owner is null) return;
        e.Handled = true;
        _suppressedPointer = e.Pointer;
        _gesture.Use();

        var inputRoot = TopLevel.GetTopLevel(source) ?? root;
        var position = e.GetPosition(inputRoot);
        var target = source;
        Show(inputRoot, ContextHelp.Resolve(target, inputRoot, position), position);
    }

    private void PointerReleased(TopLevel root, PointerReleasedEventArgs e)
    {
        if (_suppressedPointer is null || !ReferenceEquals(e.Pointer, _suppressedPointer) ||
            e.InitialPressMouseButton != MouseButton.Left) return;
        e.Handled = true;
        _suppressedPointer = null;
    }

    // F1 is not a modifier in Avalonia. If a native child, menu or keyboard
    // binding consumes its key-down, recover the chord from the physical
    // Windows key state at the actual mouse event. Never install a global hook.
    private void SynchronizeNativeKey(TopLevel root)
    {
        if (!OperatingSystem.IsWindows()) return;
        var down = Yoake.Native.WindowsChrome.IsHelpKeyDown();
        if (_nativeFallback && !down)
        {
            _nativeFallback = false;
            _gesture.Reset();
            OverrideCursor(null);
        }
        if (!down || _gesture.IsHeld || FindWindow(root) is not { IsActive: true } window) return;
        SetOwner(window);
        _nativeFallback = _gesture.PressKey();
    }

    private static Window? FindWindow(TopLevel root)
    {
        while (root is PopupRoot popup) root = popup.ParentTopLevel;
        return root as Window;
    }

    private void OverrideCursor(InputElement? target)
    {
        if (ReferenceEquals(target, _cursorTarget)) return;
        _cursorOverride?.Dispose();
        _cursorTarget = target;
        _cursorOverride = target?.SetValue(InputElement.CursorProperty,
            _cursor ??= new Cursor(StandardCursorType.Help), BindingPriority.Animation);
    }

    private void Show(TopLevel root, HelpTopic topic, Point? position)
    {
        IBrush Brush(string key, IBrush fallback) =>
            root.TryFindResource(key, root.ActualThemeVariant, out var value) && value is IBrush brush ? brush : fallback;

        var foreground = Brush("IconForegroundBrush", Brushes.Black);
        var text = new StackPanel { Spacing = 6 };
        void Add(string value, bool emphasize = false)
        {
            if (value.Length == 0) return;
            text.Children.Add(new TextBlock
            {
                Text = value,
                TextWrapping = TextWrapping.Wrap,
                Foreground = foreground,
                FontWeight = emphasize ? FontWeight.SemiBold : FontWeight.Normal
            });
        }
        Add(topic.Title, true);
        Add(topic.Description);
        Add(topic.Instructions);
        Add(topic.Tip);
        foreach (var shortcut in ContextHelp.Shortcuts(topic, _hotkeys(), _commandLabel)) Add(shortcut);

        var width = Math.Min(360, Math.Max(140, (_owner ?? root).ClientSize.Width - 20));
        var body = new Border
        {
            Name = position.HasValue ? "ContextHelpCard" : "ContextHelpIntroduction",
            Width = width,
            Background = Brush("PanelBrush", Brushes.White),
            BorderBrush = Brush("DividerBrush", Brushes.Gray),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(10, 8),
            Child = new ScrollViewer
            {
                MaxHeight = Math.Clamp((_owner ?? root).ClientSize.Height - 24, 80, 300),
                Content = text
            }
        };
        _popup = new Popup
        {
            PlacementTarget = root,
            Placement = PlacementMode.AnchorAndGravity,
            PlacementRect = new Rect(position ?? new Point((root.ClientSize.Width - width) / 2, 8), new Size(1, 1)),
            PlacementAnchor = PopupAnchor.BottomRight,
            PlacementGravity = PopupGravity.BottomRight,
            HorizontalOffset = position.HasValue ? 8 : 0,
            VerticalOffset = position.HasValue ? 8 : 0,
            ShouldUseOverlayLayer = root is Window,
            TakesFocusFromNativeControl = false,
            Child = body
        };
        // PlacementTarget only establishes positioning. OverlayPopupHost inherits
        // its Fluent theme through the Popup's logical parent, just as ToolTip
        // and PopupFlyoutBase do in Avalonia. An orphaned popup can be registered
        // as open without attaching or laying out its child.
        ((ISetLogicalParent)_popup).SetParent(root);
        _popup.IsOpen = true;
        if (!position.HasValue)
        {
            _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4) };
            _timer.Tick += IntroductionElapsed;
            _timer.Start();
        }
    }

    private void IntroductionElapsed(object? sender, EventArgs e) => ClosePopup();

    private void ClosePopup()
    {
        if (_timer is not null)
        {
            _timer.Stop();
            _timer.Tick -= IntroductionElapsed;
            _timer = null;
        }
        if (_popup is null) return;
        var popup = _popup;
        _popup = null;
        popup.IsOpen = false;
        ((ISetLogicalParent)popup).SetParent(null);
        popup.PlacementTarget = null;
        popup.Child = null;
    }

    private void SetOwner(Window? window)
    {
        if (_owner is not null)
        {
            _owner.Deactivated -= OwnerLost;
            _owner.Closed -= OwnerLost;
        }
        _owner = window;
        if (window is null) return;
        window.Deactivated += OwnerLost;
        window.Closed += OwnerLost;
    }

    private void OwnerLost(object? sender, EventArgs e)
    {
        _gesture.Reset();
        _nativeFallback = false;
        _suppressedPointer = null;
        OverrideCursor(null);
        ClosePopup();
        SetOwner(null);
    }

    public void Dispose()
    {
        foreach (var handler in _handlers) handler.Dispose();
        OwnerLost(null, EventArgs.Empty);
        _cursor?.Dispose();
        _cursor = null;
    }
}
