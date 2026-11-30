using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Yoake.Core.Automation;

namespace Yoake.UI.Controls;

internal static class AutomationMenuDrawing
{
    private sealed record Shape(Geometry Geometry, IBrush? Fill, Pen? Pen, Matrix Transform);
    private static readonly ConditionalWeakTable<AutomationSvg, Shape[]> Artwork = new();
    private static readonly ConditionalWeakTable<AutomationPaint, IBrush> Brushes = new();
    private static readonly Lazy<Bitmap> LegacyIcon = new(() =>
    {
        using var stream = AssetLoader.Open(new Uri("avares://Yoake.UI/Assets/aegisub-3.2.2.png"));
        return new(stream);
    });

    public static void Prepare(AutomationVisual visual)
    {
        _ = Brush(visual.Background);
        _ = Brush(visual.Highlight);
        _ = Brush(visual.Border?.Paint);
        _ = Brush(visual.Submenu?.Background);
        foreach (var artwork in new[] { visual.Icon, visual.Decoration, visual.BackgroundArt, visual.Submenu?.Decoration })
        {
            if (artwork?.Svg is { } svg) _ = Artwork.GetValue(svg, CompileSvg);
            else if (artwork?.BuiltInImage is not null) _ = LegacyIcon.Value;
        }
    }

    private static Shape[] CompileSvg(AutomationSvg svg) => svg.Shapes.Select(shape =>
        new Shape(StreamGeometry.Parse((shape.EvenOdd ? "F0 " : "F1 ") + shape.Path), Brush(shape.Fill),
            shape.Stroke is { } stroke ? new Pen(Brush(stroke), shape.StrokeWidth, lineCap: shape.Round ? PenLineCap.Round : PenLineCap.Flat,
                lineJoin: shape.Round ? PenLineJoin.Round : PenLineJoin.Miter) : null,
            Matrix.CreateScale(shape.ScaleX, shape.ScaleY) * Matrix.CreateTranslation(shape.TranslateX, shape.TranslateY))).ToArray();

    public static IBrush? Brush(AutomationPaint? paint) => paint is null ? null : Brushes.GetValue(paint, CreateBrush);

    private static IBrush CreateBrush(AutomationPaint paint)
    {
        if (paint.Kind == AutomationPaintKind.Solid) return new SolidColorBrush(Color.Parse(paint.Stops[0].Color));
        var stops = new GradientStops();
        foreach (var stop in paint.Stops) stops.Add(new(Color.Parse(stop.Color), stop.Offset));
        if (paint.Kind == AutomationPaintKind.Radial) return new RadialGradientBrush { GradientStops = stops };
        var radians = paint.Angle * Math.PI / 180;
        var x = Math.Cos(radians) * .5; var y = Math.Sin(radians) * .5;
        return new LinearGradientBrush
        {
            StartPoint = new(.5 - x, .5 - y, RelativeUnit.Relative),
            EndPoint = new(.5 + x, .5 + y, RelativeUnit.Relative),
            GradientStops = stops
        };
    }

    public static StreamGeometry ShapeGeometry(Rect bounds, AutomationCorners corners, double slant = 0)
    {
        var left = bounds.Left; var right = bounds.Right; var top = bounds.Top; var bottom = bounds.Bottom;
        var max = Math.Max(0, Math.Min(bounds.Width, bounds.Height) / 2);
        var tl = Math.Min(corners.TopLeft, max);
        var tr = Math.Min(corners.TopRight, max);
        var br = Math.Min(corners.BottomRight, max);
        var bl = Math.Min(corners.BottomLeft, max);
        var geometry = new StreamGeometry();
        using var path = geometry.Open();
        path.BeginFigure(new(left + tl, top));
        path.LineTo(new(right - tr, top));
        Corner(new(right, top), new(right, top + tr));
        path.LineTo(new(right, bottom - br));
        Corner(new(right, bottom), new(right - br, bottom));
        path.LineTo(new(left + bl, bottom));
        Corner(new(left, bottom), new(left, bottom - bl));
        if (slant > 0) path.LineTo(new(left + Math.Min(slant, bounds.Width / 2), bounds.Center.Y));
        path.LineTo(new(left, top + tl));
        Corner(new(left, top), new(left + tl, top));
        path.EndFigure(true);
        return geometry;

        void Corner(Point control, Point end)
        {
            if (corners.Chamfer) path.LineTo(end);
            else path.QuadraticBezierTo(control, end);
        }
    }

    public static void DrawArt(DrawingContext context, AutomationArtwork artwork, Rect slot)
    {
        if (slot.Width <= 0 || slot.Height <= 0) return;
        using var clip = context.PushClip(slot);
        if (artwork.BuiltInImage is not null)
        {
            var image = LegacyIcon.Value;
            var scale = Math.Min(slot.Width / image.Size.Width, slot.Height / image.Size.Height);
            var imageWidth = image.Size.Width * scale; var imageHeight = image.Size.Height * scale;
            context.DrawImage(image, new Rect(Anchor(artwork.Anchor, slot, imageWidth), slot.Center.Y - imageHeight / 2, imageWidth, imageHeight));
            return;
        }
        if (artwork.Svg is not { } svg) return;
        var shapes = Artwork.GetValue(svg, CompileSvg);
        var widthLimit = artwork.Fit == AutomationArtworkFit.Contain ? Math.Min(artwork.Width, slot.Width) : slot.Width;
        var heightLimit = Math.Min(artwork.Height, slot.Height);
        var sx = widthLimit / svg.Width;
        var sy = heightLimit / svg.Height;
        if (artwork.Fit != AutomationArtworkFit.Stretch) sx = sy = Math.Min(sx, sy);
        var width = sx * svg.Width;
        var height = sy * svg.Height;
        var y = slot.Center.Y - height / 2;
        if (artwork.Fit == AutomationArtworkFit.Tile)
        {
            var pitch = Math.Max(8, Math.Min(artwork.Width, width));
            sx = pitch / svg.Width;
            for (var offset = slot.Left; offset < slot.Right; offset += pitch) Draw(offset);
        }
        else Draw(Anchor(artwork.Anchor, slot, width));

        void Draw(double x)
        {
            using var transform = context.PushTransform(Matrix.CreateTranslation(-svg.X, -svg.Y) *
                Matrix.CreateScale(sx, sy) * Matrix.CreateTranslation(x, y));
            foreach (var shape in shapes)
            {
                using var shapeTransform = context.PushTransform(shape.Transform);
                context.DrawGeometry(shape.Fill, shape.Pen, shape.Geometry);
            }
        }
    }

    private static double Anchor(AutomationArtworkAnchor anchor, Rect slot, double width) => anchor switch
    {
        AutomationArtworkAnchor.Left => slot.Left,
        AutomationArtworkAnchor.Right => slot.Right - width,
        _ => slot.Center.X - width / 2
    };

    public static SolidColorBrush LegibleForeground(string? requested, AutomationPaint? background, Color fallbackBackground)
    {
        var color = Color.Parse(requested ?? "#F4F0F4");
        var palette = background?.Stops.Select(stop => Composite(Color.Parse(stop.Color), fallbackBackground)).ToArray() ?? [fallbackBackground];
        if (palette.All(bg => Contrast(Composite(color, bg), bg) >= 4.5)) return new(color);
        return new(palette.Min(bg => Contrast(Colors.White, bg)) >= palette.Min(bg => Contrast(Colors.Black, bg)) ? Colors.White : Colors.Black);
    }

    private static Color Composite(Color foreground, Color background)
    {
        var a = foreground.A / 255d;
        byte Channel(byte fg, byte bg) => (byte)Math.Round(fg * a + bg * (1 - a));
        return Color.FromRgb(Channel(foreground.R, background.R), Channel(foreground.G, background.G), Channel(foreground.B, background.B));
    }

    private static double Contrast(Color a, Color b)
    {
        var x = Luminance(a); var y = Luminance(b);
        return (Math.Max(x, y) + .05) / (Math.Min(x, y) + .05);
    }

    private static double Luminance(Color color)
    {
        static double Linear(byte channel)
        {
            var x = channel / 255d;
            return x <= .04045 ? x / 12.92 : Math.Pow((x + .055) / 1.055, 2.4);
        }
        return .2126 * Linear(color.R) + .7152 * Linear(color.G) + .0722 * Linear(color.B);
    }
}
