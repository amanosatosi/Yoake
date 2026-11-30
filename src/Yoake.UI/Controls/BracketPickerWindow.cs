using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Yoake.Core.Subtitles;

namespace Yoake.UI.Controls;

internal sealed class BracketPickerWindow : Window
{
    private sealed record Choice(string Id, string Label)
    {
        public override string ToString() => Label;
    }

    private static readonly Choice[] Brackets = AssInlineInsertion.Brackets.Select(pair => new Choice(pair.Id, pair.Left + " " + pair.Right)).ToArray();
    private static readonly Choice[] Furigana = [new("ruby-reading", "<T|>"), new("ruby-base", "<|T>")];

    public BracketPickerWindow(string? lastPair)
    {
        Name = "BracketPicker";
        Title = "Brackets and Furigana";
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        SizeToContent = SizeToContent.Height;
        Width = 290;
        CanResize = false;
        var list = new ListBox { Name = "BracketPickerChoices", Height = 245, Focusable = true };
        var hint = new TextBlock();
        var accept = new Button { Content = "Insert", IsDefault = true, MinWidth = 70 };
        var cancel = new Button { Content = "Cancel", IsCancel = true, MinWidth = 70 };
        var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8 };
        actions.Children.Add(accept);
        actions.Children.Add(cancel);
        var content = new StackPanel { Margin = new Thickness(12), Spacing = 8 };
        content.Children.Add(list);
        content.Children.Add(hint);
        content.Children.Add(actions);
        var names = new NameScope();
        NameScope.SetNameScope(this, names);
        names.Register(list.Name!, list);
        names.Complete();
        Content = content;

        var bracketIndex = Math.Max(0, Array.FindIndex(Brackets, item => item.Id == (lastPair ?? "double-corner")));
        var furigana = false;
        void ShowChoices()
        {
            list.ItemsSource = furigana ? Furigana : Brackets;
            list.SelectedIndex = furigana ? 0 : bracketIndex;
            if (list.SelectedItem is { } selected) list.ScrollIntoView(selected);
            hint.Text = furigana ? "→ Brackets   Enter to insert" : "← Furigana   Enter to insert";
        }
        void Insert()
        {
            if (list.SelectedItem is Choice choice) Close(choice.Id);
        }
        AddHandler(KeyDownEvent, (_, args) =>
        {
            if (args.KeyModifiers != KeyModifiers.None) return;
            switch (args.Key)
            {
                case Key.Left when !furigana:
                    bracketIndex = list.SelectedIndex;
                    furigana = true;
                    ShowChoices();
                    break;
                case Key.Right when furigana:
                    furigana = false;
                    ShowChoices();
                    break;
                case Key.Up:
                case Key.Down:
                    list.SelectedIndex = (list.SelectedIndex + list.ItemCount + (args.Key == Key.Up ? -1 : 1)) % list.ItemCount;
                    if (list.SelectedItem is { } selected) list.ScrollIntoView(selected);
                    break;
                case Key.Enter: Insert(); break;
                case Key.Escape: Close(null); break;
                default: return;
            }
            args.Handled = true;
        }, RoutingStrategies.Tunnel);
        ShowChoices();
        accept.Click += (_, _) => Insert();
        cancel.Click += (_, _) => Close(null);
        list.DoubleTapped += (_, args) => { if (args.Source is Control) Insert(); };
        Opened += (_, _) => list.Focus();
    }
}
