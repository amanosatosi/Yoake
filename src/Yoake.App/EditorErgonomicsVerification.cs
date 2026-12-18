using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Yoake.UI;
using Yoake.UI.Controls;
using Yoake.UI.ViewModels;

namespace Yoake.App;

internal static class EditorErgonomicsVerification
{
    public static async Task VerifyAsync(MainWindow window,MainWindowViewModel model,StartupOptions options)
    {
        var originalShown=model.ShowOriginal;var source=model.ActiveEditor!.Document.Serialize();var undo=model.ActiveEditor.Undo.NextUndoName;
        if(!originalShown)Require(await model.Registry.InvokeAsync("edit/show_original",new(model.ActiveDocumentId)),"Show Original through its semantic action.");
        await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout,DispatcherPriority.Background);
        await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout,DispatcherPriority.Background);
        var original=window.FindControl<TextBox>("OriginalText")!;var edit=window.FindControl<TextBox>("SubtitleText")!;
        Require(original.IsVisible&&original.IsReadOnly&&original.Bounds.Height>=64&&
            Math.Abs(original.Bounds.Height-edit.Bounds.Height)<=1&&Math.Abs(original.Bounds.Width-edit.Bounds.Width)<=1,
            $"Original and edit inputs must have equal real dimensions: {original.Bounds} / {edit.Bounds}.");
        var editors=window.FindControl<Grid>("SubtitleTextEditors")!;
        var editPosition=edit.TranslatePoint(default,editors)!.Value;
        var originalPosition=original.TranslatePoint(default,editors)!.Value;
        var actions=window.FindControl<StackPanel>("OriginalActions")!;
        var actionsPosition=actions.TranslatePoint(default,editors)!.Value;
        Require(actions.IsVisible&&Math.Abs(editPosition.X-originalPosition.X)<=1&&editPosition.Y>originalPosition.Y&&
            originalPosition.Y+original.Bounds.Height<=actionsPosition.Y+1&&
            actionsPosition.Y+actions.Bounds.Height<=editPosition.Y+edit.Bounds.Height+1,
            $"Original, action strip and translation must be vertically stacked with matching input columns: original={original.Bounds} at {originalPosition}, actions={actions.Bounds} at {actionsPosition}, translation={edit.Bounds} at {editPosition}.");
        foreach(var name in new[]{"OriginalRevert","OriginalClear","OriginalClearText","OriginalInsert"})
        {
            var button=window.FindControl<Button>(name)!;
            var point=button.TranslatePoint(default,editors)!.Value;
            AcceptanceUiContract.IconAction(button,name);
            Require(point.X>=originalPosition.X-1&&point.X+button.Bounds.Width<=originalPosition.X+original.Bounds.Width+1&&
                point.Y>=originalPosition.Y+original.Bounds.Height-1&&
                point.Y+button.Bounds.Height<=editPosition.Y+edit.Bounds.Height+1,
                "Original action icons must fit between the stacked inputs: "+name+" "+button.Bounds);
        }
        // Artwork and its internal visual tree are free to change. Keep the
        // real actions, bounds, contrast of the color channels and input QA.
        var colors=window.FindControl<WrapPanel>("FormattingToolbar")!.GetVisualDescendants().OfType<AssColorButton>().ToArray();
        Require(colors.Length==4,"Four subtitle color channels remain available.");
        foreach(var color in colors)
        {
            var button=color.GetVisualDescendants().OfType<Button>().Single();
            Require(color.IsEffectivelyVisible&&color.Bounds.Width>=30&&color.Bounds.Height>=24&&button.Bounds.Height>=20&&button.Command is not null,"Color buttons must remain usable: "+color.Bounds+"; inner button "+button.Bounds);
            var colorGlyph=color.GetVisualDescendants().OfType<AssColorButtonGlyph>().Single();
            Require(colorGlyph.IsEffectivelyVisible&&colorGlyph.Bounds.Width>0&&colorGlyph.Bounds.Height>0&&
                colorGlyph.TranslatePoint(default,color) is {} p&&p.X>=-0.5&&p.Y>=-0.5&&p.X+colorGlyph.Bounds.Width<=color.Bounds.Width+0.5&&p.Y+colorGlyph.Bounds.Height<=color.Bounds.Height+0.5,
                "Original Aegisub color artwork must render without clipping inside its button.");
            Require(colorGlyph.Channel==color.Label&&colorGlyph.Accent is not null&&colorGlyph.Ink is not null&&
                !Equals(colorGlyph.Accent,colorGlyph.Ink)&&!colorGlyph.IsHitTestVisible,
                "ASS color colorGlyph must retain its channel, use the theme primary accent and contrasting ink, and never intercept clicks.");
        }
        await VerifyStableFocusAsync(window,edit,original);
        Require(model.ActiveEditor.Document.Serialize()==source&&model.ActiveEditor.Undo.NextUndoName==undo,"Editor presentation must not change ASS or undo history.");
        using(var bitmap=new RenderTargetBitmap(new PixelSize((int)window.Bounds.Width,(int)window.Bounds.Height),new Vector(96,96)))
        {bitmap.Render(window);bitmap.Save(Path.Combine(options.ProfileDirectory!,"editor-original-and-colors.png"),PngBitmapEncoderOptions.Default);}
        Require(await model.Registry.InvokeAsync("edit/show_original",new(model.ActiveDocumentId)),"Hide Original to verify single-editor layout.");
        await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout,DispatcherPriority.Background);
        await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout,DispatcherPriority.Background);
        Require(!original.IsEffectivelyVisible&&!window.FindControl<StackPanel>("OriginalActions")!.IsEffectivelyVisible&&Math.Abs(edit.Bounds.Width-editors.Bounds.Width)<=1,"Hiding Original returns the entire width to the main editor.");
        if(originalShown)Require(await model.Registry.InvokeAsync("edit/show_original",new(model.ActiveDocumentId)),"Restore the Original visibility preference.");
    }
    private sealed record EditorGeometry(Rect Outer,Rect Border,Rect Presenter,Thickness BorderThickness,Thickness Padding,IBrush? Background,IBrush? BorderBrush);
    private static EditorGeometry CaptureGeometry(TextBox box,Control root)
    {
        var border=box.GetVisualDescendants().OfType<Border>().Single(b=>b.Name=="PART_BorderElement");
        var presenter=box.GetVisualDescendants().OfType<TextPresenter>().Single(p=>p.Name=="PART_TextPresenter");
        Rect Position(Control c)=>new(c.TranslatePoint(default,root)!.Value,c.Bounds.Size);
        return new(Position(box),Position(border),Position(presenter),border.BorderThickness,box.Padding,border.Background,border.BorderBrush);
    }
    private static async Task VerifyStableFocusAsync(MainWindow window,TextBox edit,TextBox original)
    {
        async Task Focus(TextBox box)
        {
            window.Activate();
            Require(box.Focus(),"Editor must accept keyboard focus: "+box.Name);
            await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout,DispatcherPriority.Background);
            await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout,DispatcherPriority.Background);
            Require(box.IsKeyboardFocusWithin,"Focus must reach the actual editor: "+box.Name);
        }
        await Focus(original);
        var editNormal=CaptureGeometry(edit,window);var originalFocused=CaptureGeometry(original,window);
        await Focus(edit);
        var editFocused=CaptureGeometry(edit,window);var originalNormal=CaptureGeometry(original,window);
        Check(editNormal,editFocused,"Translation");
        Check(originalNormal,originalFocused,"Original");
        await Focus(original);
        Check(editNormal,CaptureGeometry(edit,window),"Translation after losing focus",false);
        await Focus(edit);
        Check(originalNormal,CaptureGeometry(original,window),"Original after losing focus",false);
        static void Check(EditorGeometry normal,EditorGeometry actual,string label,bool focused=true)
        {
            Require(normal.Outer==actual.Outer&&normal.Border==actual.Border&&normal.Presenter==actual.Presenter&&
                normal.BorderThickness==new Thickness(1)&&actual.BorderThickness==normal.BorderThickness&&normal.Padding==actual.Padding,
                label+" focus changed editor geometry: "+normal+" / "+actual);
            Require(Equals(normal.Background,actual.Background),label+" focus must not change the background.");
            Require(Equals(normal.BorderBrush,actual.BorderBrush)!=focused,label+" focus must change only the border color and restore it on blur.");
        }
    }
    private static double UiFontSize(MainWindowViewModel model)=>model.UiFontSize??12;
    private static void Require(bool condition,string message){if(!condition)throw new InvalidOperationException(message);}
}
