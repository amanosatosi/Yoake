using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using Yoake.Core.Automation;
using Yoake.UI.ViewModels;

namespace Yoake.UI.Controls;

public sealed class AutomationLayoutWindow : Window
{
    private sealed record Row(AutomationLayoutEntry Entry, string Parent, ListBoxItem Item, Border Marker);
    private sealed record Destination(string Id, string Name)
    {
        public override string ToString() => Name;
    }

    private readonly MainWindowViewModel _model;
    private readonly AutomationLayoutDraft _draft;
    private readonly IReadOnlyDictionary<string, AutomationPaletteEntry> _entries;
    private readonly Dictionary<string, AutomationMenuAppearance> _appearances = new(StringComparer.Ordinal);
    private readonly List<Row> _rows = [];
    private readonly ListBox _list = new() { Name = "AutomationLayoutRows" };
    private readonly TextBox _groupName = new() { Name = "AutomationLayoutGroupName", PlaceholderText = "Group name", MaxLength = 100, MinWidth = 135 };
    private readonly ComboBox _destinations = new() { Name = "AutomationLayoutDestinations", MinWidth = 125, PlaceholderText = "Move to…" };
    private readonly Button _rename;
    private readonly Button _delete;
    private readonly Button _up;
    private readonly Button _down;
    private readonly Button _move;
    private Row? _drag;
    private Row? _target;
    private Point _dragStart;
    private bool _dragging;
    private bool _after;
    private bool _into;

    public AutomationLayoutWindow(MainWindowViewModel model)
    {
        _model = model;
        _entries = model.BuildAutomationPalette(model.AutomationMacros).ToDictionary(entry => entry.Layout.Id, StringComparer.Ordinal);
        _draft = new(model.AutomationPreferences.Layout, _entries.Values.Select(entry => entry.Layout).ToArray());
        Name = "AutomationLayout";
        Title = "Customize Automation Layout";
        Width = 740;
        Height = 580;
        MinWidth = 530;
        MinHeight = 400;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        var root = new DockPanel { Margin = new Thickness(10), LastChildFill = true };
        var instruction = new TextBlock
        {
            Text = "Drag the handles to reorder entries. Drop on the center of a group to move an entry into it.",
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 6)
        };
        DockPanel.SetDock(instruction, Dock.Top);
        root.Children.Add(instruction);

        var edit = new StackPanel { Spacing = 5, Margin = new Thickness(0, 6, 0, 0) };
        var groups = new WrapPanel { Orientation = Orientation.Horizontal };
        groups.Children.Add(_groupName);
        Add(groups, "New group", () => Rebuild(_draft.AddGroup(_groupName.Text ?? "")), "AutomationLayoutNewGroup");
        _rename = Add(groups, "Rename", () =>
        {
            if (Selected is not { } row) return;
            _draft.RenameGroup(row.Entry.Id, _groupName.Text ?? "");
            Rebuild(row.Entry.Id);
        });
        _delete = Add(groups, "Delete", () =>
        {
            if (Selected is not { } row) return;
            _draft.Remove(row.Entry.Id);
            Rebuild();
        });
        Add(groups, "Add separator", () =>
        {
            var selected = Selected;
            var parent = selected?.Entry.Kind == AutomationLayoutKind.Group ? selected.Entry.Id : selected?.Parent ?? "";
            if (_rows.Any(row => row.Entry.Id == parent && row.Entry.Kind != AutomationLayoutKind.Group)) parent = "";
            Rebuild(_draft.AddSeparator(parent));
        });
        edit.Children.Add(groups);
        var ordering = new WrapPanel { Orientation = Orientation.Horizontal };
        _up = Add(ordering, "Move up", () => MoveSibling(-1));
        _down = Add(ordering, "Move down", () => MoveSibling(1));
        ordering.Children.Add(_destinations);
        _move = Add(ordering, "Move", () =>
        {
            if (Selected is not { } row || _destinations.SelectedItem is not Destination destination) return;
            if (_draft.Move(row.Entry, destination.Id)) Rebuild(row.Entry.Id);
        }, "AutomationLayoutMove");
        Add(ordering, "Group by author", () => { _draft.GroupUnassigned(true); Rebuild(); });
        Add(ordering, "Group by compatibility", () => { _draft.GroupUnassigned(false); Rebuild(); });
        edit.Children.Add(ordering);
        var actions = new DockPanel { LastChildFill = false };
        var reset = new Button { Content = "Reset to alphabetical" };
        reset.Click += (_, _) => { _draft.Reset(); Rebuild(); };
        actions.Children.Add(reset);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        DockPanel.SetDock(buttons, Dock.Right);
        var apply = new Button { Name = "AutomationLayoutApply", Content = "Apply", IsDefault = true, MinWidth = 72 };
        apply.Click += (_, _) => Close(_draft.Layout);
        var cancel = new Button { Name = "AutomationLayoutCancel", Content = "Cancel", IsCancel = true, MinWidth = 72 };
        cancel.Click += (_, _) => Close();
        buttons.Children.Add(apply);
        buttons.Children.Add(cancel);
        actions.Children.Add(buttons);
        edit.Children.Add(actions);
        DockPanel.SetDock(edit, Dock.Bottom);
        root.Children.Add(edit);
        root.Children.Add(_list);
        Content = root;
        _list.SelectionChanged += (_, _) => SelectionChanged();
        _destinations.SelectionChanged += (_, _) => _move.IsEnabled = _destinations.SelectedItem is Destination;
        Rebuild();
    }

    private Row? Selected => _rows.FirstOrDefault(row => ReferenceEquals(row.Item, _list.SelectedItem));

    private static Button Add(Panel panel, string label, Action action, string? name = null)
    {
        var button = new Button { Name = name, Content = label, Margin = new Thickness(4, 0, 0, 0) };
        button.Click += (_, _) => action();
        panel.Children.Add(button);
        return button;
    }

    private void Rebuild(string? select = null)
    {
        var offset = _list.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault()?.Offset;
        FinishDrag();
        var ordered = _draft.Arrange().ToLookup(item => item.Parent);
        _rows.Clear();
        Append("", 0);
        _list.ItemsSource = _rows.Select(row => row.Item).ToArray();
        _list.SelectedItem = _rows.FirstOrDefault(row => row.Entry.Id == select)?.Item;
        if (offset is { } position && _list.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault() is { } scroll)
            scroll.Offset = position;
        SelectionChanged();

        void Append(string parent, int depth)
        {
            if (depth > 32) return;
            foreach (var (entry, _) in ordered[parent])
            {
                var cell = new Grid
                {
                    ColumnDefinitions = new ColumnDefinitions("24,*"), Margin = new Thickness(Math.Min(depth * 15, 150), 0, 0, 0)
                };
                var handle = new Border
                {
                    Child = new TextBlock { Text = "⠿", VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center },
                    Background = Brushes.Transparent, Cursor = new Cursor(StandardCursorType.SizeAll)
                };
                AutomationProperties.SetName(handle, "Drag " + entry.Name);
                cell.Children.Add(handle);
                Control content;
                if (_entries.TryGetValue(entry.Id, out var palette) && !_model.AutomationPreferences.Compact &&
                    this.GetPlatformSettings()?.GetColorValues().ContrastPreference != Avalonia.Platform.ColorContrastPreference.High)
                {
                    var submenu = entry.Kind == AutomationLayoutKind.ScriptSubmenu;
                    if (!_appearances.TryGetValue(entry.Id, out var appearance))
                    {
                        appearance = new(palette.Script.Compatibility, palette.ScriptPath, submenu, palette.Embedded, palette.External,
                            error => _model.ReportAutomationAppearanceError(palette.Script.Path, error), palette.Global);
                        _appearances.Add(entry.Id, appearance);
                    }
                    content = new AutomationMenuRow(entry.Name, appearance, submenu, _model.AutomationPreferences.Decorations);
                }
                else
                {
                    content = new TextBlock
                    {
                        Text = entry.Kind == AutomationLayoutKind.Group ? "▾  " + entry.Name : entry.Kind == AutomationLayoutKind.Separator ? "────────  Separator" : entry.Name,
                        VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(6, 0)
                    };
                }
                content.IsHitTestVisible = false;
                Grid.SetColumn(content, 1);
                cell.Children.Add(content);
                var marker = new Border { IsHitTestVisible = false, BorderBrush = Brushes.DodgerBlue, BorderThickness = new Thickness(0) };
                Grid.SetColumnSpan(marker, 2);
                cell.Children.Add(marker);
                var item = new ListBoxItem
                {
                    Content = cell, Padding = new Thickness(0, 1), MinHeight = 26,
                    HorizontalContentAlignment = HorizontalAlignment.Stretch
                };
                AutomationProperties.SetName(item, entry.Name);
                var row = new Row(entry, parent, item, marker);
                _rows.Add(row);
                handle.PointerPressed += (_, e) => BeginDrag(row, handle, e);
                handle.PointerMoved += (_, e) => MoveDrag(e);
                handle.PointerReleased += (_, e) => Drop(e);
                handle.PointerCaptureLost += (_, _) => FinishDrag();
                Append(entry.Id, depth + 1);
            }
        }
    }

    private void SelectionChanged()
    {
        var selected = Selected;
        _rename.IsEnabled = selected?.Entry.Kind == AutomationLayoutKind.Group;
        _delete.IsEnabled = selected?.Entry.Kind is AutomationLayoutKind.Group or AutomationLayoutKind.Separator;
        if (selected?.Entry.Kind == AutomationLayoutKind.Group) _groupName.Text = selected.Entry.Name;
        _up.IsEnabled = Sibling(-1) is not null;
        _down.IsEnabled = Sibling(1) is not null;
        _destinations.ItemsSource = selected is { Entry.ScriptParent.Length: 0 } && selected.Entry.Kind != AutomationLayoutKind.Group
            ? new[] { new Destination("", "Main menu") }.Concat(_rows.Where(row => row.Entry.Kind == AutomationLayoutKind.Group)
                .Select(row => new Destination(row.Entry.Id, row.Entry.Name))).Where(item => item.Id != selected.Parent).ToArray()
            : Array.Empty<Destination>();
        _destinations.SelectedIndex = -1;
        _destinations.IsEnabled = _destinations.ItemCount > 0;
        _move.IsEnabled = false;
    }

    private Row? Sibling(int step)
    {
        if (Selected is not { } row) return null;
        var siblings = _rows.Where(candidate => candidate.Parent == row.Parent).ToList();
        var index = siblings.IndexOf(row) + step;
        return index >= 0 && index < siblings.Count ? siblings[index] : null;
    }

    private void MoveSibling(int step)
    {
        if (Selected is not { } row || Sibling(step) is not { } adjacent) return;
        if (_draft.Move(row.Entry, row.Parent, adjacent.Entry.Id, after: step > 0)) Rebuild(row.Entry.Id);
    }

    private void BeginDrag(Row row, Control handle, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(handle).Properties.IsLeftButtonPressed) return;
        _list.SelectedItem = row.Item;
        _drag = row;
        _dragStart = e.GetPosition(_list);
        e.Pointer.Capture(handle);
        e.Handled = true;
    }

    private void MoveDrag(PointerEventArgs e)
    {
        if (_drag is not { } from) return;
        var point = e.GetPosition(_list);
        if (!_dragging && Math.Abs(point.Y - _dragStart.Y) + Math.Abs(point.X - _dragStart.X) < 5) return;
        _dragging = true;
        if (_target is { } old) old.Marker.BorderThickness = new Thickness(0);
        _target = null;
        if (point.X < 0 || point.X >= _list.Bounds.Width || point.Y < 0 || point.Y >= _list.Bounds.Height) return;
        if (_list.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault() is { } scroll)
        {
            var delta = point.Y < 22 ? -16 : point.Y > _list.Bounds.Height - 22 ? 16 : 0;
            if (delta != 0) scroll.Offset = new(scroll.Offset.X, scroll.Offset.Y + delta);
        }
        foreach (var row in _rows)
        {
            if (row == from || row.Item.TranslatePoint(default, _list) is not { } top) continue;
            var at = point.Y - top.Y;
            if (at < 0 || at >= row.Item.Bounds.Height) continue;
            _into = row.Entry.Kind == AutomationLayoutKind.Group && at > row.Item.Bounds.Height * .28 &&
                at < row.Item.Bounds.Height * .72 && _draft.CanMove(from.Entry, row.Entry.Id);
            if (!_into && !_draft.CanMove(from.Entry, row.Parent)) return;
            _after = at > row.Item.Bounds.Height / 2;
            _target = row;
            row.Marker.BorderThickness = _into ? new Thickness(2) : _after ? new Thickness(0, 0, 0, 2) : new Thickness(0, 2, 0, 0);
            return;
        }
    }

    private void Drop(PointerReleasedEventArgs e)
    {
        var source = _drag;
        var target = _target;
        var into = _into;
        var after = _after;
        FinishDrag();
        e.Pointer.Capture(null);
        if (source is null || target is null) return;
        if (_draft.Move(source.Entry, into ? target.Entry.Id : target.Parent, into ? null : target.Entry.Id, after))
            Rebuild(source.Entry.Id);
        e.Handled = true;
    }

    private void FinishDrag()
    {
        if (_target is { } row) row.Marker.BorderThickness = new Thickness(0);
        _target = _drag = null;
        _dragging = false;
    }
}
