using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Yoake.Core.Subtitles;

namespace Yoake.UI.Controls;

/// <summary>ASS timestamp editor with fixed separators and overwrite-style digit entry.</summary>
public sealed class AssTimeBox : TextBox
{
    public static readonly StyledProperty<bool> TimeModeProperty =
        AvaloniaProperty.Register<AssTimeBox, bool>(nameof(TimeMode), true);
    public bool TimeMode { get => GetValue(TimeModeProperty); set => SetValue(TimeModeProperty, value); }
    protected override Type StyleKeyOverride => typeof(TextBox);

    public AssTimeBox()
    {
        PastingFromClipboard += async (_, e) =>
        {
            if (!TimeMode || IsReadOnly || e.Handled) return;
            e.Handled = true;
            var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
            if (clipboard is null) return;
            var before = Text;
            var start = SelectionStart;
            var end = SelectionEnd;
            try
            {
                var value = await clipboard.TryGetTextAsync();
                if (!IsFocused || !TimeMode || IsReadOnly || Text != before ||
                    SelectionStart != start || SelectionEnd != end || string.IsNullOrWhiteSpace(value)) return;
                if (AssTime.TryParse(value, out var time))
                    Replace(AssTime.Format(time), AssTime.Format(time).Length);
                else
                    WriteDigits(value.Trim());
            }
            catch (Exception error) when (error is InvalidOperationException or System.Runtime.InteropServices.COMException)
            {
                // Clipboard access can fail while another process owns it.
            }
        };
    }

    protected override void OnTextInput(TextInputEventArgs e)
    {
        if (!TimeMode || IsReadOnly || e.Handled) { base.OnTextInput(e); return; }
        e.Handled = true;
        if (e.Text is not { Length: > 0 } input) return;
        if (input.Length > 1 && AssTime.TryParse(input, out var time))
        {
            var canonical = AssTime.Format(time);
            Replace(canonical, canonical.Length);
            return;
        }
        if (input is ":" or ".")
        {
            var text = Text ?? "";
            var position = Math.Clamp(CaretIndex, 0, text.Length);
            if (position < text.Length && text[position].ToString() == input) Move(position + 1);
            return;
        }
        WriteDigits(input);
    }

    private void WriteDigits(string input)
    {
        if (input.Length == 0 || input.Any(c => c is < '0' or > '9')) return;
        var text = Text ?? "";
        var position = Math.Min(SelectionStart, SelectionEnd);
        var allSelected = Math.Abs(SelectionEnd - SelectionStart) == text.Length;
        if (allSelected || text.Length == 0)
        {
            text = "0:00:00.00";
            position = 0;
        }
        else if (!IsCanonical(text))
        {
            if (!AssTime.TryParse(text, out var time)) return;
            text = AssTime.Format(time);
        }
        var digits = text.ToCharArray();
        position = NextDigit(digits, Math.Clamp(position, 0, digits.Length));
        foreach (var digit in input)
        {
            if (position >= digits.Length) return;
            digits[position++] = digit;
            position = NextDigit(digits, position);
        }
        var result = new string(digits);
        // Reject invalid minute/second tens instead of shifting digits or
        // permitting a timestamp such as 0:105:00.00.
        if (AssTime.TryParse(result, out _)) Replace(result, position);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (!TimeMode || IsReadOnly || e.Handled || e.KeyModifiers != KeyModifiers.None ||
            e.Key is not (Key.Back or Key.Delete) || !IsCanonical(Text ?? ""))
        {
            base.OnKeyDown(e);
            return;
        }
        var digits = Text!.ToCharArray();
        var start = Math.Min(SelectionStart, SelectionEnd);
        var end = Math.Max(SelectionStart, SelectionEnd);
        if (start == end)
        {
            if (e.Key == Key.Back)
            {
                start = Math.Min(CaretIndex, digits.Length) - 1;
                while (start >= 0 && !char.IsAsciiDigit(digits[start])) start--;
                if (start < 0) { e.Handled = true; return; }
            }
            else start = NextDigit(digits, Math.Clamp(CaretIndex, 0, digits.Length));
            end = Math.Min(digits.Length, start + 1);
        }
        for (var i = start; i < end; i++)
            if (char.IsAsciiDigit(digits[i])) digits[i] = '0';
        Replace(new string(digits), start);
        e.Handled = true;
    }

    private static bool IsCanonical(string text) =>
        AssTime.TryParse(text, out var time) && AssTime.Format(time) == text;
    private static int NextDigit(char[] text, int position)
    {
        while (position < text.Length && !char.IsAsciiDigit(text[position])) position++;
        return position;
    }

    private void Replace(string text, int caret)
    {
        if (Text != text)
        {
            // Use the TextBox editing pipeline so native text undo and the
            // existing two-way draft binding remain intact.
            SelectAll();
            SelectedText = text;
        }
        Move(caret);
    }

    private void Move(int position)
    {
        CaretIndex = Math.Clamp(position, 0, Text?.Length ?? 0);
        SelectionStart = SelectionEnd = CaretIndex;
    }
}
