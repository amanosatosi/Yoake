using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using Avalonia.Threading;
using Yoake.UI.Controls;

namespace Yoake.App;

internal static class ColorInputVerification
{
    public static void Run(AssColorDialog dialog,Action<Control,string,double> capture)
    {
        var pointer=new Pointer(411,PointerType.Mouse,true);
        var hue=Named<ColorStrip>(dialog,"ColorHue");var alpha=Named<ColorStrip>(dialog,"ColorTransparency");
        capture(dialog,"color-picker-before-input",1);
        Require(!dialog.ShowInTaskbar&&dialog.Owner is not null,"Color picker must be owned and absent from the taskbar.");
        Require(dialog.ClientSize.Width<=640&&dialog.ClientSize.Height<=450,$"Compact color picker must fit without wasting space; client {dialog.ClientSize}.");
        var rgb=Named<Grid>(dialog,"RgbAndHex");var groups=Named<Grid>(dialog,"HslHsvGroups");
        Require(rgb.ColumnDefinitions.Count==2&&groups.Children.Count==2,"RGB/hex and HSL/HSV must be grouped side by side.");
        foreach(var name in new[]{"AssHex","HtmlHex"})
        {
            var field=Named<TextBox>(dialog,name);var p=field.TranslatePoint(default,dialog)!.Value;
            Require(field.Bounds.Width>0&&p.X>=0&&p.X+field.Bounds.Width<=dialog.ClientSize.Width+1,name+" must remain reachable without horizontal clipping.");
        }
        Require(ReferenceEquals(dialog.InputHitTest(hue.TranslatePoint(new(12,64),dialog)!.Value),hue),"Hue gradient must route real pointer hits to its selector away from the thin marker.");
        Require(ReferenceEquals(dialog.InputHitTest(alpha.TranslatePoint(new(12,64),dialog)!.Value),alpha),"Alpha gradient must route real pointer hits to its selector away from the thin marker.");
        var original=hue.Value;
        Press(hue,new(12,64));Move(hue,new(12,192));
        Require(Math.Abs(hue.Value-hue.Maximum*.75)<.01,$"Hue strip drag must directly follow pointer position (value {hue.Value}, expected {hue.Maximum*.75}, bounds {hue.Bounds}).");
        pointer.Capture(null);Require(Math.Abs(hue.Value-original)<.01,"Color strip capture loss must restore its initial value.");
        Press(hue,new(12,64));Move(hue,new(12,192));Release(hue,new(12,192));
        Require(Math.Abs(hue.Value-hue.Maximum*.75)<.01,"Hue strip release must keep the chosen value.");
        var transparency=alpha.Value;
        alpha.RaiseEvent(new KeyEventArgs{RoutedEvent=InputElement.KeyDownEvent,Source=alpha,Key=Key.End});
        Require(alpha.Value==255&&dialog.SelectedColor.Transparency==255,"Alpha strip must support exact keyboard endpoints.");
        alpha.RaiseEvent(new KeyEventArgs{RoutedEvent=InputElement.KeyDownEvent,Source=alpha,Key=Key.Home});
        Require(alpha.Value==0&&dialog.SelectedColor.Transparency==0,"Alpha strip Home must reach opaque.");alpha.Value=transparency;
        var exact=Named<TextBox>(dialog,"AssHex");var previous=exact.Text;
        Named<TextBox>(dialog,"HtmlHex").SetCurrentValue(TextBox.TextProperty,"#808080");hue.Value=143.25;
        Require(hue.Value==143.25&&dialog.SelectedColor.Red==128&&dialog.SelectedColor.Green==128&&dialog.SelectedColor.Blue==128,"Hue authoring must remain stable on achromatic colors.");
        exact.SetCurrentValue(TextBox.TextProperty,previous);
        if(OperatingSystem.IsWindows())
        {
            var dropper=Named<ScreenColorDropper>(dialog,"ScreenMagnifier");var button=Named<Button>(dialog,"Eyedropper");
            var color=dialog.SelectedColor;
            var origin=Root(button,new(10,10));
            void ScreenRelease(Point root)=>dropper.RaiseEvent(new PointerReleasedEventArgs(dropper,pointer,dialog,root,0,new(RawInputModifiers.None,PointerUpdateKind.LeftButtonReleased),KeyModifiers.None,MouseButton.Left));
            void Latch()
            {
                Press(button,new(10,10));
                Require(dropper.IsSampling&&dropper.SampledColor.HasValue&&ReferenceEquals(pointer.Captured,dropper),"Eyedropper must capture pointer and sample actual desktop RGB.");
                ScreenRelease(origin);
                pointer.Capture(null); // reproduce MouseDevice release cleanup
                Dispatcher.UIThread.RunJobs();
                Require(dropper.IsSampling&&ReferenceEquals(pointer.Captured,dropper),"Click mode must re-arm capture after button release.");
            }
            Latch();
            Move(dropper,hue.TranslatePoint(new Point(8,32),dropper)!.Value);
            var first=dropper.SampledPixels!.ToArray();
            Move(dropper,hue.TranslatePoint(new Point(8,192),dropper)!.Value);
            Require(dropper.IsSampling&&!first.SequenceEqual(dropper.SampledPixels!), "Magnifier must update during captured movement, not only at release.");
            capture(dialog,"color-picker-live-magnifier",1);
            pointer.Capture(null);Require(!dropper.IsSampling&&dialog.SelectedColor==color,"Unexpected capture loss must cancel without changing color.");
            Latch();
            var destination=Root(hue,new(12,64));
            dropper.RaiseEvent(new PointerPressedEventArgs(dropper,pointer,dialog,destination,0,new(RawInputModifiers.LeftMouseButton,PointerUpdateKind.LeftButtonPressed),KeyModifiers.None));
            ScreenRelease(destination);
            Require(!dropper.IsSampling&&pointer.Captured is null&&dialog.SelectedColor==color,"Desktop click must freeze the magnifier, not change RGB.");
            var pixels=dropper.SampledPixels!;
            Press(dropper,new(13,21));
            Require(dialog.SelectedColor==pixels[15] with{Transparency=color.Transparency},"Noncentral magnified cell must select exact RGB and preserve alpha.");
            var chosen=dialog.SelectedColor;
            Press(button,new(10,10));ScreenRelease(destination);
            Require(!dropper.IsSampling&&dialog.SelectedColor==chosen,"Dragging must freeze without auto-selecting the center.");
            var center=dropper.SampledColor!.Value;
            Press(dropper,new(29,29));
            Require(dialog.SelectedColor==center with{Transparency=color.Transparency},"Center cell must select displayed RGB and preserve alpha.");
            var beforeEscape=dialog.SelectedColor;
            Press(button,new(10,10));dropper.RaiseEvent(new KeyEventArgs{RoutedEvent=InputElement.KeyDownEvent,Source=dropper,Key=Key.Escape});
            Require(!dropper.IsSampling&&dialog.IsVisible&&dialog.SelectedColor==beforeEscape,"Escape cancels capture, not the dialog or chosen color.");
        }
        Point Root(Control control,Point p)=>control.TranslatePoint(p,dialog)!.Value;
        void Press(Control control,Point p)=>control.RaiseEvent(new PointerPressedEventArgs(control,pointer,dialog,Root(control,p),0,new(RawInputModifiers.LeftMouseButton,PointerUpdateKind.LeftButtonPressed),KeyModifiers.None));
        void Move(Control control,Point p)=>control.RaiseEvent(new PointerEventArgs(InputElement.PointerMovedEvent,control,pointer,dialog,Root(control,p),0,new(RawInputModifiers.LeftMouseButton,PointerUpdateKind.Other),KeyModifiers.None));
        void Release(Control control,Point p)=>control.RaiseEvent(new PointerReleasedEventArgs(control,pointer,dialog,Root(control,p),0,new(RawInputModifiers.None,PointerUpdateKind.LeftButtonReleased),KeyModifiers.None,MouseButton.Left));
    }
    private static T Named<T>(Control root,string name) where T:Control=>root.GetVisualDescendants().OfType<T>().Single(c=>c.Name==name);
    private static void Require(bool condition,string message){if(!condition)throw new InvalidOperationException(message);}
}
