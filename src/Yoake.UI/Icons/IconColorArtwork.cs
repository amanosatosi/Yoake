using Avalonia.Media;

namespace Yoake.UI.Icons;

// Theme-specific paint roles preserve the approved artwork. No runtime SVG parsing.
internal enum IconPaint { None, Muted, Green, GreenEdge, Blue, BlueEdge, SteelBody, SteelOutline, Red, RedEdge, Paper, Gold, GoldEdge, DeepGreen, Purple, PurpleEdge, GoldBody, GoldOutline, BlueBody, BlueOutline, PurpleBody, PurpleOutline, RedBody, RedOutline, GreenBody }
internal sealed record IconLayer(Geometry Geometry, IBrush? DarkFill, Pen? DarkStroke,
    IBrush? LightFill, Pen? LightStroke);

internal static class IconColorArtwork
{
    private static readonly (IBrush? Dark, IBrush? Light)[] Palette =
    [
        (null, null),
        (Brush("#AABACB"), Brush("#526D85")), // Muted
        (Brush("#82CFA1"), Brush("#24794D")), // Green
        (Brush("#82CFA1"), Brush("#245D3B")), // GreenEdge
        (Brush("#68B6F2"), Brush("#247AAE")), // Blue
        (Brush("#68B6F2"), Brush("#1E577E")), // BlueEdge
        (Brush("#BBCBDB"), Brush("#BBCBDB")), // SteelBody
        (Brush("#40566C"), Brush("#52697D")), // SteelOutline
        (Brush("#F18485"), Brush("#B84453")), // Red
        (Brush("#F18485"), Brush("#843341")), // RedEdge
        (Brush("#E7EFF7"), Brush("#E7EFF7")), // Paper
        (Brush("#F1B95F"), Brush("#B5731E")), // Gold
        (Brush("#F1B95F"), Brush("#80511D")), // GoldEdge
        (Brush("#32664A"), Brush("#245D3B")), // DeepGreen
        (Brush("#C4A5F0"), Brush("#7751AD")), // Purple
        (Brush("#C4A5F0"), Brush("#57397F")), // PurpleEdge
        (Brush("#F1B95F"), Brush("#F1B95F")), // GoldBody
        (Brush("#855B28"), Brush("#80511D")), // GoldOutline
        (Brush("#68B6F2"), Brush("#68B6F2")), // BlueBody
        (Brush("#285C86"), Brush("#1E577E")), // BlueOutline
        (Brush("#C4A5F0"), Brush("#C4A5F0")), // PurpleBody
        (Brush("#6C4C97"), Brush("#57397F")), // PurpleOutline
        (Brush("#F18485"), Brush("#F18485")), // RedBody
        (Brush("#893D48"), Brush("#843341")), // RedOutline
        (Brush("#82CFA1"), Brush("#82CFA1")), // GreenBody
    ];
    private static IBrush Brush(string value) => new SolidColorBrush(Color.Parse(value));

    internal static IconLayer[] Build(params (string Path, IconPaint Fill, IconPaint Stroke,
        double Width, PenLineCap Cap, PenLineJoin Join)[] layers)
    {
        var result = new IconLayer[layers.Length];
        for (var i = 0; i < layers.Length; i++)
        {
            var item = layers[i];
            var fill = Palette[(int)item.Fill];
            var stroke = Palette[(int)item.Stroke];
            Pen? MakePen(IBrush? brush) => brush is null || item.Width == 0 ? null :
                new Pen(brush, item.Width, lineCap: item.Cap, lineJoin: item.Join);
            result[i] = new(Geometry.Parse(item.Path), fill.Dark, MakePen(stroke.Dark),
                fill.Light, MakePen(stroke.Light));
        }
        return result;
    }
}
