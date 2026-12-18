using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Threading;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using Avalonia.Utilities;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.VisualTree;
using Yoake.Core.Subtitles;
using Yoake.UI.ViewModels;
using System.Windows.Input;

namespace Yoake.UI.Controls;

// TextBox owns input, IME, selection, and shaped-cluster navigation.
// The projection maps native editing operations back to the ASS draft.
public sealed partial class AssTextBox : TextBox
{
    public static readonly StyledProperty<string> SourceTextProperty = AvaloniaProperty.Register<AssTextBox, string>(nameof(SourceText), "", defaultBindingMode: Avalonia.Data.BindingMode.TwoWay);
    public static readonly StyledProperty<bool> BetterViewProperty = AvaloniaProperty.Register<AssTextBox,bool>(nameof(BetterView),true);
    public static readonly StyledProperty<bool> ShowMotionDataProperty = AvaloniaProperty.Register<AssTextBox,bool>(nameof(ShowMotionData));
    public static readonly StyledProperty<bool> BreaksInsideOverridesProperty = AvaloniaProperty.Register<AssTextBox,bool>(nameof(BreaksInsideOverrides),true);
    public static readonly StyledProperty<bool> SyntaxHighlightingProperty = AvaloniaProperty.Register<AssTextBox,bool>(nameof(SyntaxHighlighting),true);
    public static readonly StyledProperty<ICommand?> MotionToggleCommandProperty = AvaloniaProperty.Register<AssTextBox,ICommand?>(nameof(MotionToggleCommand));
    public static readonly StyledProperty<ICommand?> MotionCopyCommandProperty = AvaloniaProperty.Register<AssTextBox,ICommand?>(nameof(MotionCopyCommand));
    public string SourceText { get => GetValue(SourceTextProperty); set => SetValue(SourceTextProperty, value); }
    public bool BetterView { get=>GetValue(BetterViewProperty);set=>SetValue(BetterViewProperty,value); }
    public bool ShowMotionData { get=>GetValue(ShowMotionDataProperty);set=>SetValue(ShowMotionDataProperty,value); }
    public bool BreaksInsideOverrides { get=>GetValue(BreaksInsideOverridesProperty);set=>SetValue(BreaksInsideOverridesProperty,value); }
    public bool SyntaxHighlighting { get=>GetValue(SyntaxHighlightingProperty);set=>SetValue(SyntaxHighlightingProperty,value); }
    public ICommand? MotionToggleCommand {get=>GetValue(MotionToggleCommandProperty);set=>SetValue(MotionToggleCommandProperty,value);}
    public ICommand? MotionCopyCommand {get=>GetValue(MotionCopyCommandProperty);set=>SetValue(MotionCopyCommandProperty,value);}
    public static readonly StyledProperty<bool> FoldTagsProperty = AvaloniaProperty.Register<AssTextBox, bool>(nameof(FoldTags));
    public bool FoldTags { get => GetValue(FoldTagsProperty); set => SetValue(FoldTagsProperty, value); }
    private AssTextPresenter? _presenter;
    private (int Start, int End)? _editRange;
    private (AssEditorProjection Before, AssEditorProjection.EditMap Map)? _pendingMap;
    private int? _expandedTag;
    private (string Source, (int Caret, int Start, int End) SourceOffsets,
        (int Caret, int Start, int End) DisplayOffsets)? _beforeFolding;
    private AssEditorProjection _projection = new("");
    private readonly HashSet<int> _expandedMotion=[];
    private bool _projecting;
    public bool IsProjecting => _projecting;
    internal void RestoreSourceSelection(int caret, int start, int end)
    {
        var wasProjecting = _projecting;
        _projecting = true;
        try
        {
            CaretIndex = DisplayIndex(caret);
            SelectionStart = DisplayIndex(start);
            SelectionEnd = DisplayIndex(end);
        }
        finally { _projecting = wasProjecting; }
    }
    public int SourceIndex(int display) => _pendingMap is { } pending && Text != _projection.Display
        ? pending.Map.ToSource(pending.Before, Text ?? "", display) : _projection.ToSource(display);
    public int DisplayIndex(int source) => _projection.ToDisplay(source);

    public AssTextBox()
    {
        CopyingToClipboard += (_, e) => CopySource(e, false);
        CuttingToClipboard += (_, e) => CopySource(e, true);
        PastingFromClipboard += (_, e) => PasteSource(e);
        LayoutUpdated += (_, _) => DrawFontWheel();
        UpdateWrapping();
    }

    protected override void OnApplyTemplate(TemplateAppliedEventArgs e)
    {
        if (_presenter is not null) _presenter.PropertyChanged -= PresenterChanged;
        base.OnApplyTemplate(e);
        _presenter = e.NameScope.Find<AssTextPresenter>("PART_TextPresenter");
        if (_presenter is not null) _presenter.PropertyChanged += PresenterChanged;
        _hover = e.NameScope.Find<Popup>("PART_TagHover");
        _fontWheelLayout = null;
        _above = e.NameScope.Find<Popup>("PART_FontBefore");
        _below = e.NameScope.Find<Popup>("PART_FontAfter");
        _presenter?.SetProjection(_projection);
        QueueInlineTools();
    }

    private (int Start, int End) DisplaySelection =>
        (Math.Min(SelectionStart, SelectionEnd), Math.Max(SelectionStart, SelectionEnd));

    private async void CopySource(Avalonia.Interactivity.RoutedEventArgs e, bool cut)
    {
        var (left, right) = DisplaySelection;
        if (left == right || Text == SourceText || TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard) return;
        e.Handled = true;
        var start = SourceIndex(left);
        var end = SourceIndex(right);
        var source = SourceText;
        if (cut && !_projection.TryEdit(_projection.Display.Remove(left, right - left), (left, right), out _, out _)) return;
        try { await clipboard.SetTextAsync(source[start..end]); }
        catch (Exception ex) when (ex is InvalidOperationException or System.IO.IOException or UnauthorizedAccessException or TimeoutException or
            OperationCanceledException or System.Runtime.InteropServices.ExternalException) { return; }
        if (!cut || IsReadOnly || SourceText != source || DisplaySelection != (left, right)) return;
        ReplaceSource(start, end, "", start, atomic: TouchesFold(left, right));
    }

    private async void PasteSource(Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (IsReadOnly || _projection.Folds.Count == 0 || TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard) return;
        e.Handled = true;
        var source = SourceText;
        var (left, right) = DisplaySelection;
        var start = SourceIndex(left);
        var end = SourceIndex(right);
        string? text;
        try { text = await clipboard.TryGetTextAsync(); }
        catch (Exception ex) when (ex is InvalidOperationException or System.IO.IOException or UnauthorizedAccessException or TimeoutException or
            OperationCanceledException or System.Runtime.InteropServices.ExternalException) { return; }
        if (string.IsNullOrEmpty(text) || IsReadOnly || SourceText != source || DisplaySelection != (left, right)) return;
        var display = string.Concat((Text ?? "").AsSpan(0, left), text, (Text ?? "").AsSpan(right));
        if (!_projection.TryEdit(display, (left, right), out _, out var edit)) return;
        ReplaceSource(start, end, AssEditorProjection.EncodeNewlines(text), edit.SourceEnd, atomic: true);
        QueueInlineTools();
    }

    private bool TouchesFold(int left, int right) =>
        _projection.Folds.Any(fold => fold.DisplayStart >= left && fold.DisplayStart < right);

    private void TakeProjection(string source)
    {
        _projection = new(source, BetterView, ShowMotionData, _expandedMotion, BreaksInsideOverrides, FoldTags, _expandedTag,alignColumns:BetterView);
        _presenter?.SetProjection(_projection);
    }

    private void ProjectSelection(int caret, int start, int end)
    {
        var previous = _projecting;
        _projecting = true;
        try
        {
            _pendingMap = null;
            SetCurrentValue(TextProperty, _projection.Display);
            RestoreSourceSelection(caret, start, end);
        }
        finally { _projecting = previous; }
    }

    private void ReplaceSource(int start, int end, string value, int caret, bool atomic = false, (int Start, int End)? selection = null)
    {
        _beforeFolding = null;
        var source = string.Concat(SourceText.AsSpan(0, start), value, SourceText.AsSpan(end));
        ShiftExpandedMotion(SourceText, source);
        _projecting = true;
        try
        {
            TakeProjection(source);
            SetCurrentValue(SourceTextProperty, source);
            ProjectSelection(caret, selection?.Start ?? caret, selection?.End ?? caret);
        }
        finally { _projecting = false; }
        SourceSelectionChanged?.Invoke();
        if (atomic) CommitAtomicEdit?.Invoke(source);
    }

    private void UpdateWrapping()
    {
        SetCurrentValue(TextWrappingProperty,BetterView?TextWrapping.Wrap:TextWrapping.NoWrap);
        ScrollViewer.SetHorizontalScrollBarVisibility(this,BetterView?ScrollBarVisibility.Disabled:ScrollBarVisibility.Auto);
    }
    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        var preferred = _editRange ?? DisplaySelection;
        base.OnPropertyChanged(change);
        if(change.Property==BetterViewProperty)UpdateWrapping();
        if (_projecting) return;
        if (change.Property == SourceTextProperty || change.Property == BetterViewProperty || change.Property == ShowMotionDataProperty ||
            change.Property == BreaksInsideOverridesProperty || change.Property == FoldTagsProperty)
        {
            if (change.Property == SourceTextProperty || change.Property == FoldTagsProperty)
            {
                CloseFontWheel(accept: false, restore: change.Property == FoldTagsProperty, preserveSelection: true);
                _expandedTag = null;
            }
            if (change.Property == SourceTextProperty || change.Property == BetterViewProperty) _expandedMotion.Clear();
            CloseTagHover();
            if (change.Property == FoldTagsProperty)
            {
                var offsets = (CaretIndex, SelectionStart, SelectionEnd);
                var source = (SourceIndex(offsets.CaretIndex), SourceIndex(offsets.SelectionStart), SourceIndex(offsets.SelectionEnd));
                Reproject();
                if (FoldTags)
                    _beforeFolding = (SourceText, source, (CaretIndex, SelectionStart, SelectionEnd));
                else
                {
                    if (_beforeFolding is { } before && before.Source == SourceText && before.DisplayOffsets == offsets)
                        RestoreSourceSelection(before.SourceOffsets.Caret, before.SourceOffsets.Start, before.SourceOffsets.End);
                    _beforeFolding = null;
                }
            }
            else Reproject();
        }
        else if (change.Property == TextProperty)
        {
            var display = Text ?? "";
            var before = _projection;
            if (!_projection.TryEdit(display, preferred, out var source, out var map))
            {
                var caret = _projection.ToSource(CaretIndex);
                ProjectSelection(caret, caret, caret);
                return;
            }
            _beforeFolding = null;
            var atomic = TouchesFold(map.Start, map.OldEnd);
            CloseTagHover();
            ShiftExpandedMotion(before.Source, source);
            if (_expandedTag is int expanded && map.SourceStart < expanded)
                _expandedTag = map.OldSourceEnd <= expanded ? expanded + map.SourceEnd - map.OldSourceEnd : null;
            TakeProjection(source);
            _pendingMap = display == _projection.Display ? null : (before, map);
            _projecting = true;
            try { SetCurrentValue(SourceTextProperty, source); }
            finally { _projecting = false; }
            Dispatcher.UIThread.Post(() =>
            {
                if (Text != display || SourceText != source) return;
                if (_pendingMap is not null && !HasPreedit)
                    ProjectSelection(SourceIndex(CaretIndex), SourceIndex(SelectionStart), SourceIndex(SelectionEnd));
                if (atomic) CommitAtomicEdit?.Invoke(source);
                UpdateInlineTools();
            });
        }
        else if (change.Property == CaretIndexProperty || change.Property == SelectionStartProperty || change.Property == SelectionEndProperty)
            QueueInlineTools();
    }

    protected override void OnTextInput(TextInputEventArgs e)
    {
        if (!e.Handled && !IsReadOnly && !HasPreedit) PrepareFontTyping();
        _editRange = DisplaySelection;
        try
        {
            var (left, right) = _editRange.Value;
            if (!e.Handled && !IsReadOnly && !HasPreedit && e.Text is { } text && TouchesFold(left, right) &&
                (Text ?? "").AsSpan(left, right - left).SequenceEqual(text))
            {
                var start = SourceIndex(left);
                ReplaceSource(start, SourceIndex(right), text, start + text.Length, atomic: true);
                e.Handled = true;
            }
            else base.OnTextInput(e);
        }
        finally { _editRange = null; }
    }

    private void ShiftExpandedMotion(string before,string after)
    {
        if(_expandedMotion.Count==0||before==after)return;
        var prefix=0;while(prefix<before.Length&&prefix<after.Length&&before[prefix]==after[prefix])prefix++;
        var suffix=0;while(suffix<before.Length-prefix&&suffix<after.Length-prefix&&before[^(suffix+1)]==after[^(suffix+1)])suffix++;
        var oldEnd=before.Length-suffix;var delta=after.Length-before.Length;
        var next=new HashSet<int>();
        foreach(var start in _expandedMotion)
            if(oldEnd<=start)next.Add(start+delta);
            else if(prefix>start)next.Add(start);
        _expandedMotion.Clear();_expandedMotion.UnionWith(next);
    }
    public void ResetMotionExpansions()
    {
        if(_expandedMotion.Count==0)return;
        _expandedMotion.Clear();Reproject();
    }
    public void ToggleMotionBlock(int sourceStart)
    {
        if(!_expandedMotion.Add(sourceStart))_expandedMotion.Remove(sourceStart);
        Reproject();
    }
    private void Reproject()
    {
        var caret = SourceIndex(CaretIndex);
        var start = SourceIndex(SelectionStart);
        var end = SourceIndex(SelectionEnd);
        TakeProjection(SourceText ?? "");
        ProjectSelection(caret, start, end);
    }
    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        _fontWordDrag = null;
        if (TryExpandFold(e)) return;
        if(e.GetCurrentPoint(this).Properties.IsRightButtonPressed)
        {
            var presenter=this.GetVisualDescendants().OfType<TextPresenter>().FirstOrDefault();
            var hit=presenter?.TextLayout.HitTestPoint(e.GetPosition(presenter));
            var block=hit is { IsInside:true } point?_projection.MotionAtDisplay(point.TextPosition):null;
            var menu=new ContextMenu();
            var entries=new List<object>();
            var icons=new List<ContextIconStrip.ActionItem>
            {
                new("Cut",Yoake.UI.Icons.IconGeometries.Cut,CanCut,()=>Cut()),
                new("Copy",Yoake.UI.Icons.IconGeometries.Copy,CanCopy,()=>Copy()),
                new("Paste",Yoake.UI.Icons.IconGeometries.Paste,CanPaste,()=>Paste())
            };
            if(!IsReadOnly&&DataContext is MainWindowViewModel model)
            {
                Focus();
                icons.Add(ContextIconStrip.Command("Furigana",Geometry.Parse("M2,2 H22 V4 H2 Z M5,8 H19 V22 H5 Z M7,10 V20 H17 V10 Z"),model.Actions["text/insert/furigana"]));
                icons.Add(ContextIconStrip.Command("Brackets",Geometry.Parse("M3,2 H10 V4 H5 V20 H10 V22 H3 Z M14,2 H21 V22 H14 V20 H19 V4 H14 Z"),model.Actions["edit/bracket"]));
                icons.Add(ContextIconStrip.Command("Clear tags",Yoake.UI.Icons.IconGeometries.Delete,model.Actions["text/clear/tags"]));
            }
            entries.Add(new MenuItem{StaysOpenOnClick=true,Header=ContextIconStrip.Build(menu,icons)});
            entries.Add(new Separator());
            if(!IsReadOnly&&HitFold(e) is {} fold)
            {
                var edit=new MenuItem{Header="Edit override block"};
                edit.Click+=(_,_)=>ExpandFold(fold);entries.Add(edit);
            }
            if(block is { } motion)
            {
                var request=new MainWindowViewModel.MotionBlockRequest(motion.SourceStart,_projection.Source[motion.SourceStart..motion.SourceEnd]);
                entries.Add(new MenuItem{Header=motion.Collapsed?"Show full motion tracking":"Collapse motion tracking",Command=MotionToggleCommand,CommandParameter=request});
                entries.Add(new MenuItem{Header="Copy motion tracking tags",Command=MotionCopyCommand,CommandParameter=request});
                entries.Add(new Separator());
            }
            var all=new MenuItem{Header="Select All"};all.Click+=(_,_)=>SelectAll();entries.Add(all);
            menu.ItemsSource=entries;
            ContextMenu=menu;
        }
        var font = e.ClickCount == 2 && e.Pointer.Type == PointerType.Mouse &&
            e.GetCurrentPoint(this).Properties.IsLeftButtonPressed && !HasPreedit &&
            Text == _projection.Display && _presenter is { } fontPresenter
            ? fontPresenter.TextLayout.HitTestPoint(e.GetPosition(fontPresenter)) : default;
        var fontRange = font.IsInside ? AssWordNavigation.FontAt(_projection, font.TextPosition) : null;
        base.OnPointerPressed(e);
        if (fontRange is { } range)
        {
            _fontWordDrag = (Text ?? "", range.Start, range.End);
            CaretIndex = range.End;
            SelectionStart = range.Start;
            SelectionEnd = range.End;
        }
    }
    protected override void OnKeyDown(KeyEventArgs e)
    {
        // An Enter still delivered during composition belongs to the IME;
        // never let the multiline TextBox insert a physical newline for it.
        if(e.Key==Key.Enter&&this.GetVisualDescendants().OfType<TextPresenter>().Any(p=>!string.IsNullOrEmpty(p.PreeditText)))return;
        if(!e.Handled&&MoveAtVisualBoundary(e.Key,e.KeyModifiers)){e.Handled=true;return;}
        if (TryHandleInlineFontKey(e)) return;
        if (!e.Handled && e.Key is (Key.Left or Key.Right) &&
            (e.KeyModifiers==KeyModifiers.Control||e.KeyModifiers==(KeyModifiers.Control|KeyModifiers.Shift)))
        {
            if(HasPreedit)return;
            var extend=e.KeyModifiers.HasFlag(KeyModifiers.Shift);
            var anchor=SelectionStart==SelectionEnd?CaretIndex:SelectionStart;
            var position=SelectionStart==SelectionEnd?CaretIndex:SelectionEnd;
            if (Text == _projection.Display && AssWordNavigation.TryMove(_projection, position, e.Key == Key.Right, out var target))
            {
                SetCurrentValue(CaretIndexProperty,target);
                SetCurrentValue(SelectionStartProperty,extend?anchor:target);
                SetCurrentValue(SelectionEndProperty,target);
                e.Handled=true;return;
            }
        }
        if (!e.Handled && !HasPreedit && e.KeyModifiers == KeyModifiers.None && e.Key is (Key.Back or Key.Delete))
            PrepareFontTyping();
        // Preselect exactly the Ctrl-Left range when its boundary is customized.
        // Let TextBox perform the actual deletion, including its undo snapshot,
        // while the projection maps the selected display span back to ASS.
        if (!e.Handled && !HasPreedit && !IsReadOnly &&
            e.Key == Key.Back && e.KeyModifiers == KeyModifiers.Control &&
            SelectionStart == SelectionEnd && Text == _projection.Display &&
            AssWordNavigation.TryMove(_projection, CaretIndex, false, out var previous))
        {
            var end = CaretIndex;
            SetCurrentValue(SelectionStartProperty,end);
            SetCurrentValue(SelectionEndProperty,previous);
        }
        var range = DisplaySelection;
        if (range.Start == range.End && e.Key is Key.Back or Key.Delete && e.KeyModifiers == KeyModifiers.None)
            range = e.Key == Key.Back ? (Math.Max(0, CaretIndex - 1), CaretIndex) : (CaretIndex, Math.Min(Text?.Length ?? 0, CaretIndex + 1));
        _editRange = range;
        try { base.OnKeyDown(e); }
        finally { _editRange = null; }
    }
    public bool MoveAtVisualBoundary(Key key,KeyModifiers modifiers)
    {
        if(key is not Key.Up and not Key.Down||(modifiers&~KeyModifiers.Shift)!=0)return false;
        var presenter=this.GetVisualDescendants().OfType<TextPresenter>().FirstOrDefault();
        if(presenter is null||!string.IsNullOrEmpty(presenter.PreeditText))return false;
        var layout=presenter.TextLayout;var line=layout.GetLineIndexFromCharacterIndex(CaretIndex,true);
        if(key==Key.Up&&line!=0||key==Key.Down&&line!=layout.TextLines.Count-1)return false;
        var target=key==Key.Up?0:Text?.Length??0;
        var anchor=SelectionStart==SelectionEnd?CaretIndex:SelectionStart;
        CaretIndex=target;SelectionStart=modifiers.HasFlag(KeyModifiers.Shift)?anchor:target;SelectionEnd=target;
        return true;
    }
}

public sealed class AssTextPresenter : TextPresenter
{
    public static readonly StyledProperty<bool> SyntaxHighlightingProperty =
        AssTextBox.SyntaxHighlightingProperty.AddOwner<AssTextPresenter>();
    public bool SyntaxHighlighting { get=>GetValue(SyntaxHighlightingProperty);set=>SetValue(SyntaxHighlightingProperty,value); }
    private readonly AssSyntaxDocument _syntax = new();
    private readonly TextRunCache _runs = new();
    private Size _constraint = Size.Infinity;
    private AssEditorProjection? _projection;
    private ColumnAdvances? _columnAdvances;

    internal void SetProjection(AssEditorProjection projection)
    {
        _projection = projection;
        _columnAdvances = null;
        InvalidateTextLayout();
    }
    public AssTextPresenter()
    {
        ActualThemeVariantChanged += (_,_) => InvalidateTextLayout();
        ResourcesChanged += (_,_) => InvalidateTextLayout();
    }
    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == SyntaxHighlightingProperty) InvalidateTextLayout();
    }
    protected override Size MeasureOverride(Size availableSize) { _constraint=availableSize;return base.MeasureOverride(availableSize); }
    protected override Size ArrangeOverride(Size finalSize) { _constraint=new(finalSize.Width,double.PositiveInfinity);return base.ArrangeOverride(finalSize); }
    protected override void InvalidateTextLayout() { _runs.Invalidate();base.InvalidateTextLayout(); }
    protected override TextLayout CreateTextLayout()
    {
        // Avalonia owns combined/preedit text and its underline/caret indices.
        // Color runs resume when composition completes; never mutate preedit.
        if (!string.IsNullOrEmpty(PreeditText)) return base.CreateTextLayout();
        var columns = Text == _projection?.Display ? _projection?.Columns : null;
        if (!SyntaxHighlighting && columns is null) return base.CreateTextLayout();
        _runs.Invalidate();
        var typeface=new Typeface(FontFamily,FontStyle,FontWeight,FontStretch);
        List<ValueSpan<TextRunProperties>> styles=[];
        var start=Math.Min(SelectionStart,SelectionEnd);var end=Math.Max(SelectionStart,SelectionEnd);
        foreach(var token in SyntaxHighlighting ? _syntax.Update(Text??"") : [])
        {
            var brush=SyntaxBrush(token.Kind);
            var left=token.Start;var right=left+token.Length;
            // Selection is a paint operation, not a shaping boundary. In
            // particular a Myanmar syllable may span several code points;
            // keep the complete syntax run shaped together and let the native
            // presenter draw the selection background over the selected range.
            var myanmar=Text!.AsSpan(left,token.Length).IndexOfAnyInRange('\u1000','\u109f')>=0||
                Text.AsSpan(left,token.Length).IndexOfAnyInRange('\uaa60','\uaa7f')>=0||
                Text.AsSpan(left,token.Length).IndexOfAnyInRange('\ua9e0','\ua9ff')>=0;
            if(!myanmar&&ShowSelectionHighlight&&SelectionForegroundBrush is not null&&start<right&&end>left)
            {
                Add(left,Math.Min(start,right),brush);
                Add(Math.Max(left,start),Math.Min(right,end),SelectionForegroundBrush);
                Add(Math.Max(left,end),right,brush);
            }
            else Add(left,right,brush);
        }
        if (columns is { Cells.Length: > 0 } && Text is { } display)
        {
            var key = new ColumnAdvances.Metrics(typeface, FontSize, LetterSpacing, FontFeatures);
            if (_columnAdvances is null || _columnAdvances.Key != key)
                _columnAdvances = new(_projection!, columns, key);
            if (_columnAdvances.Pipes.Count > 0)
            {
                var defaults = new GenericTextRunProperties(typeface, FontSize, foregroundBrush: Foreground, fontFeatures: FontFeatures);
                var properties = new GenericTextParagraphProperties(FlowDirection, TextAlignment,
                    true, false, defaults, TextWrapping, LineHeight, 0, LetterSpacing);
                return new TextLayout(new AssColumnTextSource(display, defaults, styles, _columnAdvances.Pipes),
                    properties, null, _constraint.Width > 0 ? _constraint.Width : double.PositiveInfinity,
                    _constraint.Height > 0 ? _constraint.Height : double.PositiveInfinity, 0, _runs);
            }
        }
        return new TextLayout(Text,typeface,FontSize,Foreground,TextAlignment,TextWrapping,null,null,FlowDirection,
            _constraint.Width>0?_constraint.Width:double.PositiveInfinity,
            _constraint.Height>0?_constraint.Height:double.PositiveInfinity,
            LineHeight,LetterSpacing,0,FontFeatures,styles,_runs);
        void Add(int left,int right,IBrush? brush)
        {
            if(right>left)styles.Add(new(left,right-left,new GenericTextRunProperties(typeface,FontSize,foregroundBrush:brush,fontFeatures:FontFeatures)));
        }
    }
    public IBrush? SyntaxBrush(AssSyntaxKind kind)
    {
        var key="AssSyntax"+kind;
        return this.TryFindResource(key,ActualThemeVariant,out var value)&&value is IBrush brush?brush:Foreground;
    }
}
