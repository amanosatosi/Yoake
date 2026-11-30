using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace Yoake.UI.Controls;

// Source-coordinate line artwork, using the theme's three semantic colors.
// Decorative only: the enclosing native button receives every pointer hit.
internal sealed class StyleActionGlyph : Control
{
    public static readonly StyledProperty<IBrush?> PrimaryProperty=AvaloniaProperty.Register<StyleActionGlyph,IBrush?>(nameof(Primary));
    public static readonly StyledProperty<IBrush?> DetailProperty=AvaloniaProperty.Register<StyleActionGlyph,IBrush?>(nameof(Detail));
    public static readonly StyledProperty<IBrush?> WarningProperty=AvaloniaProperty.Register<StyleActionGlyph,IBrush?>(nameof(Warning));
    public IBrush? Primary{get=>GetValue(PrimaryProperty);set=>SetValue(PrimaryProperty,value);}
    public IBrush? Detail{get=>GetValue(DetailProperty);set=>SetValue(DetailProperty,value);}
    public IBrush? Warning{get=>GetValue(WarningProperty);set=>SetValue(WarningProperty,value);}
    private readonly Geometry _first,_second;
    private readonly string _operation;
    public StyleActionGlyph(string operation)
    {
        _operation=operation;IsHitTestVisible=false;
        var (first,second)=operation switch
        {
            "to-script"=>("M2,9 H15","M10,3 L16,9 10,15"),
            "to-library"=>("M16,9 H3","M8,3 L2,9 8,15"),
            "up"=>("M9,16 V3","M3,9 L9,3 15,9"),
            "down"=>("M9,2 V15","M3,9 L9,15 15,9"),
            "top"=>("M3,2 H15","M9,16 V6 M4,11 L9,6 14,11"),
            "bottom"=>("M3,16 H15","M9,2 V12 M4,7 L9,12 14,7"),
            "sort"=>("M2,4 H16 M2,8 H12","M2,12 H8 M2,16 H4"),
            "new"=>("M3,2 H11 L15,6 V16 H3 Z","M11,2 V6 H15 M6,10 H12 M9,7 V13"),
            "duplicate"=>("M2,2 H11 V5 M2,2 V12 H5","M6,6 H16 V16 H6 Z"),
            "delete"=>("M4,5 L5,16 H13 L14,5 M2,4 H16 M7,2 H11","M7,7 V13 M11,7 V13"),
            _=>("M3,3 H15 V15 H3 Z","M5,9 H13")
        };
        _first=Geometry.Parse(first);_second=Geometry.Parse(second);
    }
    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if(change.Property==PrimaryProperty||change.Property==DetailProperty||change.Property==WarningProperty)InvalidateVisual();
    }
    public override void Render(DrawingContext context)
    {
        base.Render(context);
        var first=_operation=="delete"?Warning:_operation is "up" or "down" or "to-library" or "duplicate"?Detail:Primary;
        var second=_operation=="delete"?Primary:_operation is "up" or "down" or "to-library" or "duplicate"?Primary:Detail;
        if(first is not null)context.DrawGeometry(null,new Pen(first,1.6),_first);
        if(second is not null)context.DrawGeometry(null,new Pen(second,1.6),_second);
    }
}
