using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Styling;
using Yoake.UI.Icons;

namespace Yoake.UI.Controls;

// Decorative vector artwork, not an input surface. All SVG layers share
// the original 24-unit viewBox so overlapping parts never drift apart.
public sealed class LayeredPathIcon : Control
{
    public static readonly StyledProperty<string> IconNameProperty =
        AvaloniaProperty.Register<LayeredPathIcon, string>(nameof(IconName), "");
    public string IconName { get => GetValue(IconNameProperty); set => SetValue(IconNameProperty, value); }

    public LayeredPathIcon()
    {
        IsHitTestVisible = false;
        ActualThemeVariantChanged += (_, _) => InvalidateVisual();
    }
    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == IconNameProperty ||
            change.Property == IsEffectivelyEnabledProperty)
            InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        if (Bounds.Width <= 0 || Bounds.Height <= 0 ||
            IconColorCatalog.Get(IconName) is not { } layers) return;
        var scale = Math.Min(Bounds.Width, Bounds.Height) / 24;
        using var transform = context.PushTransform(Matrix.CreateScale(scale, scale) *
            Matrix.CreateTranslation((Bounds.Width - 24 * scale) / 2, (Bounds.Height - 24 * scale) / 2));
        using var opacity = context.PushOpacity(IsEffectivelyEnabled ? 1 : .45);
        var light = ActualThemeVariant == ThemeVariant.Light;
        foreach (var layer in layers)
            context.DrawGeometry(light ? layer.LightFill : layer.DarkFill,
                light ? layer.LightStroke : layer.DarkStroke, layer.Geometry);
    }
}
