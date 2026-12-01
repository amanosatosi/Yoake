using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Yoake.Core.Subtitles;

namespace Yoake.UI.Controls;

internal sealed class ChatPhonePreview(ChatAppearance appearance) : Control
{
    private ChatAppearance _appearance = appearance;
    private readonly List<(Rect Bounds, int Surface)> _targets = [];
    private readonly Dictionary<int, Rect> _excluded = [];
    private int _selection;
    public event EventHandler<int>? Selected;

    public void Update(ChatAppearance current, int selected)
    {
        _appearance = current;
        _selection = selected;
        InvalidateVisual();
    }

    public static IBrush Brush(AssColor value) => new SolidColorBrush(Color.FromArgb(value.Opacity, value.Red, value.Green, value.Blue));

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        _targets.Clear(); _excluded.Clear();
        var width = Math.Min(292, Bounds.Width - 12);
        var height = Math.Min(436, Bounds.Height - 6);
        if (width < 150 || height < 240) return;
        var phone = new Rect((Bounds.Width - width) / 2, (Bounds.Height - height) / 2, width, height);
        context.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size));
        var face = phone.Deflate(8);
        var header = new Rect(face.X + 1, face.Y + 15, face.Width - 2, 42);
        context.DrawRectangle(Brushes.Black, new Pen(Brushes.DimGray, 1.5), phone, 28, 28);
        context.DrawRectangle(FindBrush("PanelBrush", Brushes.DimGray), null, face, 20, 20);
        context.DrawRectangle(Brush(_appearance.Panel), null, face, 20, 20);
        context.DrawRectangle(Brush(_appearance.EffectiveHeaderBackground), null, header, 5, 5);
        var title = Text("Sample conversation", _appearance.EffectiveHeaderText, 15);
        var titleOrigin = new Point(header.Center.X - title.Width / 2, header.Center.Y - title.Height / 2);
        context.DrawText(title, titleOrigin);
        var bubbleWidth = Math.Min(face.Width - 22, Math.Max(122, face.Width * 0.76));
        var bubbleHeight = Math.Min(83, (face.Height - 93) / 2);
        var left = new Rect(face.X + 12, header.Bottom + 16, bubbleWidth, bubbleHeight);
        var right = new Rect(face.Right - 12 - bubbleWidth, left.Bottom + 13, bubbleWidth, bubbleHeight);
        Bubble(context, left, _appearance.Left, "Aki", "おはよう · Good morning", 3);
        Bubble(context, right, _appearance.Right, "May", "မင်္ဂလာပါ · Hello", 8);
        var readTarget = new Rect(right.Right - 90, right.Bottom + 2, 90, 27);
        if (_appearance.ReadMark > 0)
        {
            var check = _appearance.ReadMark == 1 ? "✓ Sent" : "✓✓ Read";
            var marker = Text(check, _appearance.EffectiveHeaderBackground, 12);
            context.DrawText(marker, new(readTarget.Right - marker.Width - 4, readTarget.Y + 4));
        }
        _targets.Add((readTarget, 13));
        _targets.Add((new(titleOrigin, new Size(title.Width, title.Height)), 1));
        _targets.Add((header, 2));
        _targets.Add((face, 0));
        var selected = _targets.FirstOrDefault(target => target.Surface == _selection);
        if (selected.Bounds.Width > 0)
            context.DrawRectangle(null, new Pen(FindBrush("VisualToolPrimaryBrush", Brushes.Orange), 1.5, DashStyle.Dash), selected.Bounds.Inflate(2), 5, 5);
    }

    private IBrush FindBrush(string key, IBrush fallback) => this.TryFindResource(key, ActualThemeVariant, out var value) && value is IBrush brush ? brush : fallback;

    private void Bubble(DrawingContext context, Rect box, ChatBubbleStyle bubble, string name, string text, int index)
    {
        var border = bubble.BorderWidth > 0 ? new Pen(Brush(bubble.Border), Math.Min(8, 2 * Math.Log(1 + bubble.BorderWidth))) : null;
        var outline = bubble.OutlineWidth > 0 ? new Pen(Brush(bubble.Outline), Math.Min(3, Math.Log(1 + bubble.OutlineWidth))) : null;
        context.DrawRectangle(Brush(bubble.Background), border, box, 13, 13);
        var nameText = Text(name, bubble.Name, 13);
        var body = Text(text, bubble.Text, 14);
        body.MaxTextWidth = box.Width - 20;
        var namePosition = new Point(box.X + 12, box.Y + 8);
        var bodyPosition = namePosition + new Vector(0, 20);
        context.DrawText(nameText, namePosition);
        PaintText(context, body, outline, bodyPosition);
        _targets.Add((new(namePosition, new Size(nameText.Width + 3, nameText.Height)), index + 1));
        var bodyBounds = new Rect(bodyPosition, new Size(body.Width, body.Height));
        _targets.Add((bodyBounds, index));
        // Give even a zero-width stroke a small selectable edge, without
        // stealing the fill or text target. The inspector also exposes both.
        var outlineHit = Math.Max(3, Math.Min(6, bubble.OutlineWidth));
        _targets.Add((bodyBounds.Inflate(outlineHit), index + 4));
        _excluded[index + 4] = bodyBounds;
        var borderHit = Math.Max(4, Math.Min(8, bubble.BorderWidth));
        _targets.Add((box.Inflate(3), index + 3));
        _excluded[index + 3] = box.Deflate(borderHit);
        _targets.Add((box, index + 2));
    }

    private static FormattedText Text(string value, AssColor color, double size) =>
        new(value, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, Typeface.Default, size, Brush(color));

    private static void PaintText(DrawingContext context, FormattedText text, Pen? outline, Point origin)
    {
        // The miniature uses 14-DIP glyphs, not full script-sized text.
        // Keep the outline behind the shaped glyph fill and scale its width.
        if (outline is not null && text.BuildGeometry(origin) is { } geometry)
            context.DrawGeometry(null, outline, geometry);
        // Paint the original glyphs over the stroke, not the geometry fill.
        context.DrawText(text, origin);
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        var position = e.GetPosition(this);
        foreach (var target in _targets)
        {
            if (!target.Bounds.Contains(position) || (_excluded.TryGetValue(target.Surface, out var inner) && inner.Contains(position))) continue;
            Selected?.Invoke(this, target.Surface);
            e.Handled = true;
            return;
        }
    }
}
