using System.Collections.Specialized;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.VisualTree;
using Yoake.Core.Automation;

namespace Yoake.UI.Controls;

internal sealed class AutomationMenuAppearance
{
    private readonly AutomationVisual[][] _variants;
    private static readonly AutomationVisualState[] States = Enum.GetValues<AutomationVisualState>();

    public AutomationMenuAppearance(AutomationCompatibility compatibility, string path, bool submenu,
        AutomationAppearance? embedded, AutomationAppearance? external, Action<Exception>? report = null,
        AutomationAppearance? global = null)
    {
        _variants = new AutomationVisual[2][];
        foreach (var light in new[] { false, true })
        {
            var styles = States.Select(state => AutomationMenuDefaults.For(compatibility).Resolve(state, light)).ToArray();
            if (!Merge(global))
            {
                Merge(embedded);
                Merge(external);
            }
            foreach (var style in styles) AutomationMenuDrawing.Prepare(style);
            _variants[light ? 1 : 0] = styles;

            bool Merge(AutomationAppearance? appearance)
            {
                if (appearance is null) return false;
                try
                {
                    var candidate = (AutomationVisual[])styles.Clone();
                    foreach (var style in appearance.ForEntry(path, submenu))
                        foreach (var state in States)
                        {
                            var fallback = state is AutomationVisualState.Pressed or AutomationVisualState.Focused or AutomationVisualState.Open &&
                                style.States?.ContainsKey(state) != true
                                ? AutomationVisualState.Hover : state;
                            candidate[(int)state] = style.Resolve(fallback, light).Over(candidate[(int)state]);
                        }
                    foreach (var visual in candidate) AutomationMenuDrawing.Prepare(visual);
                    styles = candidate;
                    return true;
                }
                catch (Exception error) when (error is ArgumentException or FormatException or InvalidOperationException)
                {
                    report?.Invoke(error);
                    return false;
                }
            }
        }
    }

    public IReadOnlyList<AutomationVisual> ForTheme(bool light) => _variants[light ? 1 : 0];
}

// The lookless MenuItem continues to own selection, popup navigation, commands,
// and automation peers. The row deals solely with measurement and painting.
internal sealed class AutomationMenuRow : Panel
{
    private sealed class Chrome(AutomationMenuRow row) : Control
    {
        public override void Render(DrawingContext context) => row.DrawChrome(context);
    }

    private readonly AutomationMenuAppearance _appearance;
    private readonly MenuItem? _item;
    private readonly bool _submenu;
    private readonly bool _decorations;
    private readonly TextBlock _header;
    private readonly Chrome _chrome;
    private readonly TextBlock _shortcut = new()
    {
        IsHitTestVisible = false, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center
    };
    private readonly AutomationVisualState _previewState;
    private IReadOnlyList<AutomationVisual> _styles;
    private AutomationVisualState _state;
    private double _left, _right, _top, _bottom, _icon, _art, _extension;
    private double _iconHeight;
    private Rect _iconRect, _artRect, _extensionRect, _checkRect;
    private readonly Dictionary<(Size Size, AutomationVisualState State), (Geometry Frame, Geometry Inner, Geometry? Extension)> _geometry = [];
    private readonly Dictionary<AutomationVisualState, SolidColorBrush> _foregrounds = [];
    private readonly Window? _window;

    public AutomationMenuRow(string title, AutomationMenuAppearance appearance, bool submenu, bool decorations, MenuItem? item = null,
        Window? window = null, AutomationVisualState previewState = AutomationVisualState.Normal)
    {
        _appearance = appearance;
        _item = item;
        _submenu = submenu;
        _decorations = decorations;
        _previewState = previewState;
        _window = window;
        ClipToBounds = true;
        Background = Brushes.Transparent;
        _chrome = new Chrome(this) { IsHitTestVisible = false };
        _header = item is null ? new TextBlock() : new AccessText();
        _header.Text = title;
        _header.IsHitTestVisible = false;
        _header.TextTrimming = TextTrimming.CharacterEllipsis;
        _header.VerticalAlignment = VerticalAlignment.Center;
        Children.Add(_chrome);
        Children.Add(_header);
        Children.Add(_shortcut);
        _styles = appearance.ForTheme(false);
        ActualThemeVariantChanged += (_, _) => RefreshTheme();
        if (item is not null)
        {
            // AccessText still provides ampersand/underscore handling through
            // the native menu's AccessKeyHandler.
            AttachedToVisualTree += (_, _) =>
            {
                item.PropertyChanged += ItemChanged;
                item.Classes.CollectionChanged += ClassesChanged;
                _shortcut.Text = item.InputGesture?.ToString();
                RefreshState();
            };
            DetachedFromVisualTree += (_, _) =>
            {
                item.PropertyChanged -= ItemChanged;
                item.Classes.CollectionChanged -= ClassesChanged;
            };
            _shortcut.Text = item.InputGesture?.ToString();
        }
        RefreshTheme();
    }

    public static void Install(MenuItem item, string title, AutomationMenuAppearance appearance, bool submenu,
        bool decorations, Window window)
    {
        item.Template = new FuncControlTemplate<MenuItem>((owner, scope) =>
        {
            var row = new AutomationMenuRow(title, appearance, submenu, decorations, owner, window);
            if (!submenu) return row;
            var presenter = new ItemsPresenter { Name = "PART_ItemsPresenter" };
            presenter.Bind(ItemsPresenter.ItemsPanelProperty, new TemplateBinding(ItemsControl.ItemsPanelProperty));
            Grid.SetIsSharedSizeScope(presenter, true);
            scope.Register(presenter.Name!, presenter);
            var scroll = new ScrollViewer { Content = presenter, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
            scroll.Bind(ThemeProperty, new DynamicResourceExtension("FluentMenuScrollViewer"));
            var border = new Border { Child = scroll, Padding = new Thickness(3), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(5) };
            border.Bind(Border.BackgroundProperty, new DynamicResourceExtension("MenuFlyoutPresenterBackground"));
            border.Bind(Border.BorderBrushProperty, new DynamicResourceExtension("MenuFlyoutPresenterBorderBrush"));
            var popup = new Popup
            {
                Name = "PART_Popup", Child = border, Placement = PlacementMode.RightEdgeAlignedTop,
                HorizontalOffset = -4, IsLightDismissEnabled = false, WindowManagerAddShadowHint = false
            };
            popup.Bind(Popup.IsOpenProperty, new TemplateBinding(MenuItem.IsSubMenuOpenProperty) { Mode = BindingMode.TwoWay });
            scope.Register(popup.Name!, popup);
            return new Panel { Children = { row, popup } };
        });
    }

    private void ItemChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == MenuItem.InputGestureProperty)
        {
            _shortcut.Text = _item?.InputGesture?.ToString();
            InvalidateMeasure();
        }
        else if (e.Property == MenuItem.ToggleTypeProperty) InvalidateMeasure();
        else if (e.Property == MenuItem.IsCheckedProperty) _chrome.InvalidateVisual();
        else if (e.Property == InputElement.IsFocusedProperty || e.Property == InputElement.IsPointerOverProperty ||
            e.Property == InputElement.IsEffectivelyEnabledProperty || e.Property == MenuItem.IsSubMenuOpenProperty || e.Property == MenuItem.IsSelectedProperty)
            RefreshState();
    }

    private void ClassesChanged(object? sender, NotifyCollectionChangedEventArgs e) => RefreshState();

    private void RefreshTheme()
    {
        _styles = _appearance.ForTheme(ActualThemeVariant == ThemeVariant.Light);
        _geometry.Clear();
        _foregrounds.Clear();
        RefreshState();
        InvalidateMeasure();
    }

    private void RefreshState()
    {
        _state = _item switch
        {
            null => _previewState,
            { IsEffectivelyEnabled: false } => AutomationVisualState.Disabled,
            _ when _item.Classes.Contains(":pressed") => AutomationVisualState.Pressed,
            { IsSubMenuOpen: true } => AutomationVisualState.Open,
            { IsPointerOver: true } => AutomationVisualState.Hover,
            { IsFocused: true } => AutomationVisualState.Focused,
            { IsSelected: true } => AutomationVisualState.Focused,
            _ => AutomationVisualState.Normal
        };
        var visual = _styles[(int)_state];
        if (!_foregrounds.TryGetValue(_state, out var foreground))
        {
            var background = ActualThemeVariant == ThemeVariant.Light ? Colors.White : Color.Parse("#242529");
            foreground = AutomationMenuDrawing.LegibleForeground(visual.Foreground, visual.Background, background);
            _foregrounds.Add(_state, foreground);
        }
        _header.Foreground = _shortcut.Foreground = foreground;
        _header.Opacity = _shortcut.Opacity = _state == AutomationVisualState.Disabled ? .6 : 1;
        _chrome.InvalidateVisual();
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var normal = _styles[(int)AutomationVisualState.Normal];
        var padding = normal.Padding ?? new(12, 3, 12, 3);
        _icon = _decorations ? _styles.Max(style => style.Icon?.Width ?? 0) : 0;
        _iconHeight = _decorations ? _styles.Max(style => style.Icon?.Height ?? 0) : 0;
        _art = _decorations ? _styles.Max(style => style.Decoration?.Width ?? 0) : 0;
        _extension = _submenu ? normal.Submenu?.Width ?? 34 : 0;
        _left = Math.Max(padding.Left, _icon > 0 ? _icon + 14 : 10);
        _right = Math.Max(padding.Right, _art > 0 ? _art + 8 : (_submenu ? 0 : 10));
        _top = padding.Top;
        _bottom = padding.Bottom;
        _chrome.Measure(availableSize);
        _header.Measure(Size.Infinity);
        _shortcut.Measure(Size.Infinity);
        var left = _left + (_item?.ToggleType == MenuItemToggleType.CheckBox ? 18 : 0);
        var shortcut = string.IsNullOrEmpty(_shortcut.Text) ? 0 : _shortcut.DesiredSize.Width + 14;
        var screen = _window?.Screens.ScreenFromWindow(_window) ?? _window?.Screens.Primary;
        var maxWidth = screen is null || _window is null ? 720 : Math.Max(220, Math.Min(720, screen.WorkingArea.Width / _window.RenderScaling - 32));
        var textHeight = Math.Max(_header.DesiredSize.Height, _shortcut.DesiredSize.Height);
        var artworkHeight = Math.Max(_iconHeight, _decorations ? _styles.Max(style => style.Decoration?.Height ?? 0) : 0);
        return new(Math.Min(maxWidth, left + _header.DesiredSize.Width + shortcut + _right + _extension),
            Math.Max(30, Math.Max(textHeight, artworkHeight) + _top + _bottom));
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var width = finalSize.Width;
        var height = finalSize.Height;
        var textHeight = Math.Max(0, height - _top - _bottom);
        var extension = Math.Min(_extension, width * .34);
        var shortcut = Math.Min(_shortcut.DesiredSize.Width, width * .33);
        var gap = shortcut > 0 ? 14 : 0;
        var toggle = _item?.ToggleType == MenuItemToggleType.CheckBox ? 18 : 0;
        var budget = Math.Max(0, width - extension - shortcut - gap - toggle);
        var desiredText = Math.Min(_header.DesiredSize.Width, 72);
        var usable = Math.Max(0, budget - desiredText);
        var paddingScale = Math.Min(1, usable / Math.Max(1, _left + _right));
        var left = _left * paddingScale;
        var right = _right * paddingScale;
        var textWidth = Math.Max(0, budget - left - right);
        var iconWidth = Math.Min(_icon, Math.Max(0, left - 10));
        _iconRect = new(7, (height - Math.Min(_iconHeight, height)) / 2, iconWidth, Math.Min(_iconHeight, height));
        _checkRect = new(left, (height - 12) / 2, toggle, 12);
        var artHeight = Math.Max(0, height - 4);
        var artRight = width - extension - 4;
        var artLeft = _art > 0 ? left + toggle + textWidth + gap + shortcut + 4 : artRight;
        _artRect = new(Math.Min(artLeft, artRight), 2, Math.Max(0, artRight - artLeft), artHeight);
        _extensionRect = new(width - extension, 1, Math.Max(0, extension - 1), Math.Max(0, height - 2));
        _chrome.Arrange(new Rect(finalSize));
        _header.Arrange(new(left + toggle, _top, textWidth, textHeight));
        _shortcut.Arrange(new(left + toggle + textWidth + gap, _top, shortcut, textHeight));
        if (Bounds.Size != finalSize) _geometry.Clear();
        _chrome.InvalidateVisual();
        return finalSize;
    }

    private void DrawChrome(DrawingContext context)
    {
        var size = _chrome.Bounds.Size;
        if (size.Width < 3 || size.Height < 3) return;
        var visual = _styles[(int)_state];
        var rect = new Rect(size).Deflate(1);
        var corners = visual.Corners ?? AutomationCorners.Uniform(0);
        var key = (size, _state);
        if (!_geometry.TryGetValue(key, out var geometry))
        {
            var innerCorners = new AutomationCorners(corners.Chamfer, Math.Max(0, corners.TopLeft - .5), Math.Max(0, corners.TopRight - .5),
                Math.Max(0, corners.BottomRight - .5), Math.Max(0, corners.BottomLeft - .5));
            var extension = visual.Submenu;
            var inset = extension?.Inset ?? 0;
            geometry = (AutomationMenuDrawing.ShapeGeometry(rect, corners),
                AutomationMenuDrawing.ShapeGeometry(rect.Deflate(1), innerCorners),
                !_submenu || extension?.Background is null || _extensionRect.Height <= 2 * inset ? null :
                    AutomationMenuDrawing.ShapeGeometry(new Rect(_extensionRect.X, _extensionRect.Y + inset,
                        Math.Max(0, _extensionRect.Width - inset), _extensionRect.Height - inset * 2),
                        new(corners.Chamfer, 0, Math.Max(0, corners.TopRight - inset / 2),
                            Math.Max(0, corners.BottomRight - inset / 2), 0), extension.Slant ?? 0));
            _geometry[key] = geometry;
        }
        using var opacity = context.PushOpacity(_state == AutomationVisualState.Disabled ? .55 : 1);
        if (visual.Shadow is { } shadow)
            context.DrawRectangle(null, null, rect, corners.TopLeft, corners.TopLeft,
                new BoxShadows(new BoxShadow { Color = Color.Parse(shadow.Color), Blur = shadow.Radius, OffsetX = shadow.X, OffsetY = shadow.Y }));
        context.DrawGeometry(AutomationMenuDrawing.Brush(visual.Background), null, geometry.Frame);
        using (context.PushGeometryClip(geometry.Frame))
        {
            if (_decorations && visual.BackgroundArt is { } background)
            {
                using var fade = context.PushOpacity(.14);
                AutomationMenuDrawing.DrawArt(context, background, rect);
            }
            context.DrawGeometry(AutomationMenuDrawing.Brush(visual.Highlight), null, geometry.Inner);
            if (geometry.Extension is not null) context.DrawGeometry(AutomationMenuDrawing.Brush(visual.Submenu?.Background), null, geometry.Extension);
            if (_decorations && visual.Icon is { } icon) AutomationMenuDrawing.DrawArt(context, icon, _iconRect);
            if (_decorations && visual.Decoration is { } artwork) AutomationMenuDrawing.DrawArt(context, artwork, _artRect);
            if (_submenu) DrawSubmenu(context, visual.Submenu);
            if (_state == AutomationVisualState.Pressed) context.DrawGeometry(new SolidColorBrush(Color.FromArgb(32, 0, 0, 0)), null, geometry.Frame);
        }
        if (visual.Border is { Width: > 0 } edge) context.DrawGeometry(null, new Pen(AutomationMenuDrawing.Brush(edge.Paint), edge.Width), geometry.Frame);
        if (visual.EdgeHighlight is { } glint)
        {
            var pen = new Pen(new SolidColorBrush(Color.Parse(glint)), .65);
            context.DrawLine(pen, new(rect.Left + corners.TopLeft + .5, rect.Top + 1.5), new(rect.Right - corners.TopRight - 1, rect.Top + 1.5));
            context.DrawLine(pen, new(rect.Right - corners.TopRight - 1, rect.Top + 1.5), new(rect.Right - 1.5, rect.Top + corners.TopRight + 1));
            context.DrawLine(pen, new(rect.Left + 1.5, rect.Top + corners.TopLeft + 1), new(rect.Left + 1.5, rect.Bottom - corners.BottomLeft - 1));
        }
        if (_state == AutomationVisualState.Focused || _item is { IsFocused: true, IsPointerOver: false })
            context.DrawGeometry(null, new Pen(_header.Foreground, 1, DashStyle.Dot), geometry.Inner);
        if (_item?.IsChecked == true && _checkRect.Width >= 12)
        {
            var pen = new Pen(_header.Foreground, 1.5);
            var x = _checkRect.Left + 2; var y = _checkRect.Center.Y;
            context.DrawLine(pen, new(x, y), new(x + 4, y + 4));
            context.DrawLine(pen, new(x + 4, y + 4), new(x + 11, y - 4));
        }
    }

    private void DrawSubmenu(DrawingContext context, AutomationSubmenu? submenu)
    {
        var center = _extensionRect.Center;
        if (submenu?.Divider is { } divider)
            context.DrawLine(new Pen(new SolidColorBrush(Color.Parse(divider))), new(_extensionRect.Left, center.Y - 8), new(_extensionRect.Left, center.Y + 8));
        if (_decorations && submenu?.Decoration is { } decoration)
        {
            using var fade = context.PushOpacity(.4);
            AutomationMenuDrawing.DrawArt(context, decoration, _extensionRect);
        }
        var arrow = new Pen(new SolidColorBrush(Color.Parse(submenu?.ArrowColor ?? "#F4F0F4")), 1.7, lineCap: PenLineCap.Square);
        var rtl = FlowDirection == FlowDirection.RightToLeft;
        var start = center.X + (rtl ? 2.5 : -2.5); var end = center.X + (rtl ? -2.5 : 2.5);
        context.DrawLine(arrow, new(start, center.Y - 5), new(end, center.Y));
        context.DrawLine(arrow, new(end, center.Y), new(start, center.Y + 5));
    }
}
