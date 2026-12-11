using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Presenters;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Yoake.Core.Fonts;
using Yoake.Core.Subtitles;

namespace Yoake.UI.Controls;

public sealed partial class AssTextBox
{
    internal Func<CancellationToken, Task<string[]>>? LoadInlineFonts { get; set; }
    internal Func<Action, Action<bool, string?>?>? BeginFontNavigation { get; set; }
    internal Action<string>? CommitAtomicEdit { get; set; }
    internal event Action? SourceSelectionChanged;

    private sealed class FontWheel(AssSyntaxTagSpan argument)
    {
        public AssSyntaxTagSpan Argument = argument;
        public CancellationTokenSource Loading { get; } = new();
        public string[] Names = [];
        public string? Typed;
        public string? Selected;
        public int Index = -1;
        public Action<bool, string?>? Finish;
    }

    private const int MaxFontNeighbors = 7;
    private static readonly Thickness OverlayPadding = new(0, 2);
    private static readonly Thickness OverlayBorder = new(0, 1);

    private readonly record struct FontWheelLayout(FontWheel Wheel, int Index, bool Matched, Rect Anchor,
        double Above, double Below, double Scale, FontFamily Font, double FontSize, IBrush? Foreground);

    private FontWheel? _wheel;
    private FontWheelLayout? _fontWheelLayout;
    private int? _dismissedArgument;
    private bool _inlineUpdateQueued;
    private Popup? _hover, _above, _below;
    private int? _hoveredBlock;
    private (string Text, int Start, int End)? _fontWordDrag;
    private bool HasPreedit => !string.IsNullOrEmpty(_presenter?.PreeditText);

    private void PresenterChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property != AssTextPresenter.PreeditTextProperty) return;
        if (HasPreedit)
        {
            CloseTagHover();
            HideFontNeighbors();
        }
        else QueueInlineTools();
    }

    private void QueueInlineTools()
    {
        if (_inlineUpdateQueued) return;
        _inlineUpdateQueued = true;
        Dispatcher.UIThread.Post(() =>
        {
            _inlineUpdateQueued = false;
            UpdateInlineTools();
        });
    }

    private void UpdateInlineTools()
    {
        if (_projecting || _pendingMap is not null || HasPreedit) return;
        var argument = CurrentFontArgument();
        if (argument?.Start != _dismissedArgument) _dismissedArgument = null;
        if (_wheel is { } previous && previous.Argument.Start != argument?.Start)
        {
            CloseFontWheel(accept: false, preserveSelection: true);
            argument = CurrentFontArgument();
        }
        if (_expandedTag is { } expanded)
        {
            var caret = SourceIndex(CaretIndex);
            if (!_projection.IsInsideBlock(expanded, caret))
            {
                _expandedTag = null;
                Reproject();
            }
        }
        if (argument is not { } tag || _dismissedArgument == tag.Start) return;
        if (_wheel is null && LoadInlineFonts is { } load)
        {
            _wheel = new(tag);
            _ = OpenFontWheelAsync(_wheel, load);
        }
        if (_wheel is { } wheel)
        {
            wheel.Argument = tag;
            if (wheel.Typed is null) wheel.Index = Match(wheel.Names, SourceText[tag.ValueStart..tag.End]);
            DrawFontWheel();
        }
    }

    private AssSyntaxTagSpan? CurrentFontArgument()
    {
        if (!IsKeyboardFocusWithin || IsReadOnly || SelectionStart != SelectionEnd ||
            LoadInlineFonts is null) return null;
        var caret = SourceIndex(CaretIndex);
        foreach (var tag in _projection.FontArguments)
            if (tag.Name == "fn" && tag.ValueStart <= caret && caret <= tag.End &&
                !_projection.Folds.Any(fold => fold.SourceStart == tag.BlockStart))
                return tag;
        return null;
    }

    private async Task OpenFontWheelAsync(FontWheel wheel, Func<CancellationToken, Task<string[]>> load)
    {
        try
        {
            var names = await load(wheel.Loading.Token);
            if (_wheel != wheel) return;
            wheel.Names = names;
            UpdateInlineTools();
        }
        catch (OperationCanceledException) { }
    }

    private static int Match(string[] names, string argument)
    {
        if (names.Length == 0) return -1;
        var prefix = argument.Trim();
        var exact = Array.BinarySearch(names, prefix, FontQuery.DisplayOrder);
        if (exact >= 0) return exact;
        var matching = Array.FindIndex(names, family => family.StartsWith(prefix, StringComparison.CurrentCultureIgnoreCase));
        return matching >= 0 ? matching : Math.Min(~exact, names.Length - 1);
    }

    internal bool TryHandleInlineFontKey(KeyEventArgs e)
    {
        if (e.Handled || HasPreedit || !IsKeyboardFocusWithin) return false;
        if (e.KeyModifiers != KeyModifiers.None)
        {
            if ((e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Meta | KeyModifiers.Alt)) != 0)
                CloseFontWheel(accept: false, preserveSelection: true);
            return false;
        }
        if (e.Key is not (Key.Up or Key.Down or Key.Enter or Key.Escape)) return false;
        UpdateInlineTools();
        if (_wheel is not { } wheel) return false;
        if (e.Key == Key.Escape) CloseFontWheel(accept: false);
        else if (e.Key == Key.Enter)
        {
            if (wheel.Selected is null && wheel.Index >= 0)
                ChooseFont(wheel, wheel.Index);
            CloseFontWheel(accept: true);
        }
        else if (wheel.Index >= 0)
        {
            var argument = SourceText[wheel.Argument.ValueStart..wheel.Argument.End].Trim();
            var step = e.Key == Key.Up ? -1 : 1;
            var index = wheel.Typed is null && !FontQuery.NameComparer.Equals(wheel.Names[wheel.Index], argument)
                ? wheel.Index + (step < 0 ? -1 : 0) : wheel.Index + step;
            ChooseFont(wheel, Math.Clamp(index, 0, wheel.Names.Length - 1));
        }
        e.Handled = true;
        return true;
    }

    private void ChooseFont(FontWheel wheel, int index)
    {
        var tag = wheel.Argument;
        var current = SourceText[tag.ValueStart..tag.End];
        wheel.Typed ??= current;
        var family = wheel.Names[index];
        var first = current.Length - current.TrimStart().Length;
        var last = Math.Max(first, current.TrimEnd().Length);
        var value = string.Concat(current.AsSpan(0, first), family, current.AsSpan(last));
        wheel.Index = index;
        wheel.Selected = family;
        if (value != current)
        {
            wheel.Finish ??= BeginFontNavigation?.Invoke(() => CloseFontWheel(accept: false, preserveSelection: true));
            wheel.Argument = tag with { End = tag.ValueStart + value.Length };
            ReplaceSource(tag.ValueStart, tag.End, value, tag.ValueStart + first + family.Length);
        }
        DrawFontWheel();
    }

    private void PrepareFontTyping()
    {
        _dismissedArgument = null;
        if (_wheel is not { Typed: { } typed, Selected: not null } wheel) return;
        var tag = wheel.Argument;
        wheel.Typed = null;
        wheel.Selected = null;
        ReplaceSource(tag.ValueStart, tag.End, typed, tag.ValueStart + typed.Length);
        wheel.Argument = tag with { End = tag.ValueStart + typed.Length };
    }

    internal void CloseFontWheel(bool accept, bool restore = true, bool preserveSelection = false)
    {
        if (_wheel is not { } wheel) return;
        _wheel = null;
        _dismissedArgument = wheel.Argument.Start;
        wheel.Loading.Cancel();
        wheel.Loading.Dispose();
        HideFontNeighbors();
        if (!accept && restore && wheel.Typed is { } typed && wheel.Selected is not null)
        {
            var tag = wheel.Argument;
            var end = tag.ValueStart + typed.Length;
            int Remap(int index) => index <= tag.ValueStart ? index : index >= tag.End ? index + end - tag.End : end;
            var caret = preserveSelection ? Remap(SourceIndex(CaretIndex)) : end;
            var selection = preserveSelection
                ? (Remap(SourceIndex(SelectionStart)), Remap(SourceIndex(SelectionEnd))) : (end, end);
            ReplaceSource(tag.ValueStart, tag.End, typed, caret, selection: selection);
        }
        wheel.Finish?.Invoke(accept, accept ? wheel.Selected : null);
    }

    private void HideFontNeighbors()
    {
        _fontWheelLayout = null;
        if (_above is not null) _above.IsOpen = false;
        if (_below is not null) _below.IsOpen = false;
        if (_hoveredBlock is null) SetCurrentValue(ToolTip.ServiceEnabledProperty,false);
    }

    private void DrawFontWheel()
    {
        if (_wheel is not { Index: >= 0 } wheel || _presenter is not { } presenter ||
            !presenter.IsAttachedToVisualTree() || HasPreedit) return;

        var anchor = presenter.TextLayout.HitTestTextPosition(DisplayIndex(wheel.Argument.ValueStart));
        var viewport = presenter.GetVisualAncestors().OfType<ScrollContentPresenter>().FirstOrDefault();
        if (OverlayLayer.GetOverlayLayer(presenter) is not { } overlay ||
            presenter.TranslatePoint(anchor.TopLeft, overlay) is not { } top ||
            presenter.TranslatePoint(anchor.BottomLeft, overlay) is not { } bottom ||
            (viewport is not null && presenter.TranslatePoint(anchor.Center, viewport) is { } center &&
                (center.Y < 0 || center.Y > viewport.Bounds.Height)))
        {
            HideFontNeighbors();
            return;
        }

        // Use the window overlay's bounds so the upper list can cover the
        // toolbar and audio panel without participating in their layout.
        var matched = wheel.Selected is not null ||
            FontQuery.NameComparer.Equals(wheel.Names[wheel.Index], SourceText[wheel.Argument.ValueStart..wheel.Argument.End].Trim());
        var scale = TopLevel.GetTopLevel(presenter)?.RenderScaling ?? 1;
        var layout = new FontWheelLayout(wheel, wheel.Index, matched, anchor, top.Y,
            overlay.AvailableSize.Height - bottom.Y, scale, FontFamily, FontSize, Foreground);
        // Opening or resizing an overlay can itself trigger LayoutUpdated.
        if (layout == _fontWheelLayout) return;
        _fontWheelLayout = layout;
        CloseTagHover();

        Show(_above, wheel.Index - 1, -1, layout.Above);
        // When the typed name is a prefix, show its first completion below it.
        Show(_below, wheel.Index + (matched ? 1 : 0), 1, layout.Below);

        void Show(Popup? popup, int start, int step, double space)
        {
            if (popup is null) return;
            var remaining = space - OverlayPadding.Top - OverlayPadding.Bottom - OverlayBorder.Top - OverlayBorder.Bottom;
            var rows = new StackPanel();
            for (var i = start; (uint)i < (uint)wheel.Names.Length && rows.Children.Count < MaxFontNeighbors; i += step)
            {
                var row = new TextBlock { Text = wheel.Names[i], Foreground = Foreground,
                    FontFamily = FontFamily, FontSize = FontSize, TextTrimming = TextTrimming.CharacterEllipsis };
                // Measure every visible name because a fallback script can
                // have different font metrics from the surrounding rows.
                row.Measure(Size.Infinity);
                var height = Math.Ceiling(row.DesiredSize.Height * scale) / scale;
                if (height > remaining) break;
                remaining -= height;
                if (step < 0) rows.Children.Insert(0, row);
                else rows.Children.Add(row);
            }
            if (rows.Children.Count == 0) popup.IsOpen = false;
            else ShowEditorOverlay(popup, anchor, rows);
        }
        if (_above?.IsOpen != true && _below?.IsOpen != true) SetCurrentValue(ToolTip.ServiceEnabledProperty,false);
    }

    private void ShowEditorOverlay(Popup? popup, Rect anchor, Control child)
    {
        if (popup is null || _presenter is not { } presenter || !presenter.IsAttachedToVisualTree()) return;
        if (popup.Child is null)
        {
            var border = new Border { Padding = OverlayPadding, CornerRadius = new CornerRadius(3),
                BorderThickness = OverlayBorder, IsHitTestVisible = false };
            border[!Border.BackgroundProperty] = this[!BackgroundProperty];
            border[!Border.BorderBrushProperty] = this[!BorderBrushProperty];
            popup.Child = border;
        }
        SetCurrentValue(ToolTip.ServiceEnabledProperty, false);
        popup.PlacementTarget = presenter;
        popup.PlacementRect = anchor;
        ((Border)popup.Child!).Child = child;
        popup.IsOpen = true;
    }

    private AssEditorProjection.FoldedBlock? HitFold(PointerEventArgs e)
        => _presenter is { } presenter ? HitFold(e.GetPosition(presenter)) : null;

    private AssEditorProjection.FoldedBlock? HitFold(Point point)
    {
        if (_presenter is not { } presenter || Text != _projection.Display || HasPreedit) return null;
        var layout = presenter.TextLayout;
        var hit = layout.HitTestPoint(point);
        if (!hit.IsInside) return null;
        foreach (var fold in _projection.Folds)
        {
            // At the edge of a widened pipe, hit affinity can select the
            // adjacent run. Use the painted glyph bounds for the marker.
            if (Math.Abs(fold.DisplayStart - hit.TextPosition) <= 1 &&
                layout.HitTestTextRange(fold.DisplayStart, 1).Any(bounds => bounds.Contains(point))) return fold;
        }
        return null;
    }

    internal string? GetInlineHelpTopic(Visual root, Point position)
    {
        if (_presenter is not { } presenter || Text != _projection.Display || HasPreedit ||
            root.TranslatePoint(position, presenter) is not { } point) return null;
        if (HitFold(point) is not null) return "edit/fold-ass-tags";
        var hit = presenter.TextLayout.HitTestPoint(point);
        if (!hit.IsInside || IsReadOnly || LoadInlineFonts is null) return null;
        var source = SourceIndex(hit.TextPosition);
        return _projection.FontArguments.Any(tag => tag.Name == "fn" && source >= tag.ValueStart && source < tag.End)
            ? "font.inline" : null;
    }

    private bool TryExpandFold(PointerPressedEventArgs e)
    {
        if (e.ClickCount < 2 || IsReadOnly || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed || HitFold(e) is not { } fold)
            return false;
        ExpandFold(fold);e.Handled=true;return true;
    }

    private void ExpandFold(AssEditorProjection.FoldedBlock fold)
    {
        if(IsReadOnly||!_projection.Folds.Contains(fold))return;
        var before = SourceText.Length;
        var wheelStart = _wheel?.Argument.Start;
        CloseTagHover();
        CloseFontWheel(accept: false, preserveSelection: true);
        var start = fold.SourceStart + (wheelStart is int offset && offset < fold.SourceStart ? SourceText.Length - before : 0);
        var font = _projection.FontArguments.FirstOrDefault(tag => tag.BlockStart == start);
        _expandedTag = start;
        Reproject();
        var caret = font.Name is not null ? font.End : start + 1;
        RestoreSourceSelection(caret, caret, caret);
        Focus();
        QueueInlineTools();
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (_fontWordDrag is { } drag)
        {
            if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed || Text != drag.Text)
                _fontWordDrag = null;
            else
            {
                SelectionStart = Math.Clamp(SelectionStart, drag.Start, drag.End);
                SelectionEnd = Math.Clamp(SelectionEnd, drag.Start, drag.End);
            }
        }
        if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed || _wheel is not null || HitFold(e) is not { } fold)
        {
            CloseTagHover();
            return;
        }
        if (_hoveredBlock == fold.SourceStart || _presenter is not { } presenter) return;
        _hoveredBlock = fold.SourceStart;
        var original = SourceText[fold.SourceStart..fold.SourceEnd];
        var display = new TextBlock { FontFamily = FontFamily, FontSize = FontSize, Padding = new Thickness(6, 2),
            MaxWidth = 600, TextWrapping = TextWrapping.Wrap };
        var inlines = display.Inlines!;
        foreach (var token in AssSyntax.Tokenize(original))
            inlines.Add(new Run(original.Substring(token.Start, token.Length)) { Foreground = presenter.SyntaxBrush(token.Kind) });
        ShowEditorOverlay(_hover, presenter.TextLayout.HitTestTextRange(fold.DisplayStart, 1).FirstOrDefault(), display);
    }

    private void CloseTagHover()
    {
        if (_hoveredBlock is null) return;
        _hoveredBlock = null;
        if (_hover is not null) _hover.IsOpen = false;
        if (_wheel is null) SetCurrentValue(ToolTip.ServiceEnabledProperty,false);
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        CloseTagHover();
        base.OnPointerExited(e);
    }

    protected override void OnGotFocus(FocusChangedEventArgs e)
    {
        base.OnGotFocus(e);
        QueueInlineTools();
    }

    protected override void OnLostFocus(FocusChangedEventArgs e)
    {
        _fontWordDrag = null;
        CloseFontWheel(accept: false, preserveSelection: true);
        CloseTagHover();
        base.OnLostFocus(e);
        QueueInlineTools();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        CloseFontWheel(accept: false, restore: false);
        CloseTagHover();
        base.OnDetachedFromVisualTree(e);
    }
}
