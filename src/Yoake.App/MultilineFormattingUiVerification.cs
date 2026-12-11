using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input.Raw;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Yoake.Core.Commands;
using Yoake.Core.Subtitles;
using Yoake.UI;
using Yoake.UI.Commands;
using Yoake.UI.Controls;
using Yoake.UI.ViewModels;

namespace Yoake.App;

internal static class MultilineFormattingUiVerification
{
    public static async Task VerifyAsync(MainWindow window,MainWindowViewModel model,StartupOptions options)
    {
        async Task Layout()=>await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout,DispatcherPriority.Background);
        async Task Invoke(string id)=>Require(await model.Registry.InvokeAsync(id,new(model.ActiveDocumentId)),"Bulk formatting command: "+id);
        void Press(Control control)
        {
            Require(control.Focus(),"Bulk formatting action accepts keyboard focus.");
            control.RaiseEvent(new KeyEventArgs { RoutedEvent=InputElement.KeyDownEvent,Key=Key.Enter,Source=control });
        }
        var pointer=new Pointer(723,PointerType.Mouse,true);
        void ClickColor(string channel,bool swatch)
        {
            var surface=window.GetVisualDescendants().OfType<AssColorButton>().Single(c=>c.Label==channel);
            var button=surface.GetVisualDescendants().OfType<Button>().Single();
            var p=button.TranslatePoint(new Point(swatch?button.Bounds.Width-6:8,button.Bounds.Height/2),window)!.Value;
            var hit=window.InputHitTest(p) as Control;
            Require(hit is not null&&(ReferenceEquals(hit,button)||hit.GetVisualAncestors().Contains(button))&&button.IsEffectivelyEnabled,
                $"Color {channel} must receive pointer input on both artwork and swatch; hit {hit?.GetType().Name}.");
            hit!.RaiseEvent(new PointerPressedEventArgs(hit,pointer,window,p,0,new(RawInputModifiers.LeftMouseButton,PointerUpdateKind.LeftButtonPressed),KeyModifiers.None));
            hit.RaiseEvent(new PointerReleasedEventArgs(hit,pointer,window,p,0,new(RawInputModifiers.None,PointerUpdateKind.LeftButtonReleased),KeyModifiers.None,MouseButton.Left));
        }
        var path=Path.Combine(options.ProfileDirectory!,"bulk-formatting.ass");
        File.WriteAllText(path,"[Script Info]\n[Events]\nFormat: "+string.Join(',',AssDocument.EventFormat)+",Unknown\n"+
            "Comment: 0,0:00:00.00,0:00:00.00,Default,,0,0,0,mangetsu-style,{\\future(style)}metadata,style-extra\n"+
            "Comment: 0,0:00:00.00,0:00:00.00,Default,HARU,0,0,0,mangetsu-colorcoding,{\\future(actor)}metadata,actor-extra\n"+
            "Dialogue: 0,0:00:07.00,0:00:08.00,Default,HARU,0,0,0,{uketsugu},{\\future(inherit)}base,inherit-extra\n"+
            "Dialogue: 0,0:00:01.00,0:00:03.00,Default,A,1,2,3,,{\\future(opaque)}日本語 é မြန်မာ,first-extra\n"+
            "Dialogue: 0,0:00:04.00,0:00:06.00,Default,B,4,5,6,,{\\b1\\future(second)}abc 日本,second-extra\n");
        Require(model.OpenSubtitle(path),"Open bulk formatting fixture.");
        var initialMetadataVisibility = model.ShowMangetsuMetadata;
        var sourceBeforeSelection = model.ActiveEditor!.Document.Serialize();
        var grid = window.FindControl<ListBox>("SubtitleRows")!;

        async Task VerifySelectAll(AssEvent[] expected, int count, string state)
        {
            Require(model.Events.Count == 5 && expected.Length == count && model.GridEvents.SequenceEqual(expected),
                $"Only {count} fixture rows should be visible with {state}.");
            var active = model.Events[3];
            model.SelectedEvent = active;
            model.SetSelectedEvents([active]);
            await Layout();
            var row = grid.GetVisualDescendants().OfType<ListBoxItem>().Single(item => ReferenceEquals(item.DataContext, active));
            Require(row.Focus() && grid.IsKeyboardFocusWithin,"The actual subtitle row accepts keyboard focus.");
            var key = new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.A, KeyModifiers = KeyModifiers.Control, Source = row };
            row.RaiseEvent(key);
            await Layout();
            Require(key.Handled && model.SelectedEvents.Count == count && model.SelectedEvents.ToHashSet().SetEquals(expected) &&
                grid.SelectedItems is { } selected && selected.Count == count && selected.OfType<AssEvent>().ToHashSet().SetEquals(expected),
                $"Grid Ctrl+A must select exactly the {count} visible rows with {state}.");
        }

        const string toggleMetadata = "grid/display/mangetsu-metadata";
        if (model.ShowMangetsuMetadata) await Invoke(toggleMetadata);
        Require(!model.ShowMangetsuMetadata,"Mangetsu style metadata must be hidden for the first check.");
        await VerifySelectAll(model.Events.Skip(1).ToArray(), 4, "style metadata hidden");
        await Invoke(toggleMetadata);
        Require(model.ShowMangetsuMetadata,"Mangetsu style metadata must be shown for the second check.");
        await VerifySelectAll(model.Events.ToArray(), 5, "style metadata shown");
        Require(model.ActiveEditor.Document.Serialize() == sourceBeforeSelection,"Changing metadata visibility and selection preserves the exact ASS source.");

        // Fold the two dialogue rows, then restore the fixture for bulk formatting.
        model.SelectedEvent = model.Events[3];
        model.SetSelectedEvents([model.Events[3], model.Events[4]]);
        await Invoke("grid/fold/create");
        await VerifySelectAll(model.Events.Take(4).ToArray(), 4, "a collapsed fold");
        await Invoke(CommandIds.EditUndo);
        Require(model.ActiveEditor.Document.Serialize() == sourceBeforeSelection,"Undo removes the test fold without changing the fixture.");
        await VerifySelectAll(model.Events.ToArray(), 5, "style metadata shown and the fold removed");

        // Focusing a grid row can change the active item; restore its own editor
        // without collapsing the real multi-selection.
        model.SelectedEvent=model.Events[3];await Layout();
        Require(model.SelectedEvents.Count == 5,"Bulk formatting must exercise all five records, including the protected rows.");
        var input=window.FindControl<AssTextBox>("SubtitleText")!;Require(input.Focus(),"Actual editor owns the formatted range.");
        var start=model.Draft!.Text.IndexOf("日本語",StringComparison.Ordinal);
        input.CaretIndex=input.DisplayIndex(start+3);input.SelectionStart=input.DisplayIndex(start);input.SelectionEnd=input.DisplayIndex(start+3);
        var before=model.ActiveEditor!.Document.Serialize();var protectedRows=model.Events.Take(3).Select(e=>e.FieldNames.Select(e.Get).ToArray()).ToArray();
        var nonTextFields=model.Events.Select(e=>e.FieldNames.Where(f=>!f.Equals("Text",StringComparison.OrdinalIgnoreCase)).Select(e.Get).ToArray()).ToArray();
        Require(model.Events.Select(e=>e.Get("Unknown")).SequenceEqual(new[] { "style-extra","actor-extra","inherit-extra","first-extra","second-extra" }),"Fixture must load all five unknown columns.");
        void VerifyNonTextFields()
        {
            Require(model.Events.Count==nonTextFields.Length,"Formatting must retain all records.");
            for(var i=0;i<nonTextFields.Length;i++)
                Require(model.Events[i].FieldNames.Where(f=>!f.Equals("Text",StringComparison.OrdinalIgnoreCase)).Select(model.Events[i].Get).SequenceEqual(nonTextFields[i]),"Formatting changed non-text fields in row "+i);
        }
        var fontTask=model.Registry.InvokeAsync(CommandIds.FormatFont,new(model.ActiveDocumentId));await Layout();
        var font=window.OwnedWindows.Single(w=>w.Name=="SubtitleFontDialog");
        font.FindControl<FontPicker>("SubtitleFontPicker")!.FontName="Subtitle 日本語";font.FindControl<NumericUpDown>("SubtitleFontSize")!.Value=31;
        Press(font.FindControl<Button>("ApplySubtitleFont")!);Require(await fontTask,"Actual font dialog applies across the selected lines.");await Layout();
        Require(model.Events.Skip(3).All(line=>line.Text.Contains(@"\fnSubtitle 日本語",StringComparison.Ordinal)&&line.Text.Contains(@"\fs31",StringComparison.Ordinal)),"Every ordinary selected line receives the font despite different override lengths.");
        for(var i=0;i<3;i++)Require(model.Events[i].FieldNames.Select(model.Events[i].Get).SequenceEqual(protectedRows[i]),"Bulk formatting preserves exact renderer metadata and Effect inheritance.");
        VerifyNonTextFields();
        await Invoke(CommandIds.EditUndo);Require(model.ActiveEditor.Document.Serialize()==before,"One undo restores the complete font batch.");
        await Layout();
        ClickColor("1",false);await Layout();
        var color=window.OwnedWindows.OfType<AssColorDialog>().Single();
        color.GetVisualDescendants().OfType<TextBox>().Single(box=>box.Name=="AssHex").Text="&H44332211";await Layout();
        Require(color.SelectedColor==new AssColor(17,34,51,68),"The actual exact-color input includes ASS alpha.");
        Require(input.SourceText.Contains(@"\1c&H332211&", StringComparison.Ordinal) &&
            model.Events.Skip(3).All(line => line.DisplayText.Contains(@"\1a&H44&", StringComparison.Ordinal)) &&
            model.ActiveEditor.Document.Serialize() == before,
            "Selected rows must preview the picker color and alpha before the batch enters undo history.");
        Press(color.GetVisualDescendants().OfType<Button>().Single(button=>button.Command is RegistryCommand { CommandId:"color/accept" }));
        await Layout();
        Require(!window.OwnedWindows.OfType<AssColorDialog>().Any(),"Actual color button opens and accepts the native dialog.");
        Require(model.Events.Skip(3).All(line=>line.Text.Contains(@"\1c&H332211&",StringComparison.Ordinal)&&line.Text.Contains(@"\1a&H44&",StringComparison.Ordinal)),"Every ordinary selected line receives exact RGB and alpha.");
        for(var i=0;i<3;i++)Require(model.Events[i].FieldNames.Select(model.Events[i].Get).SequenceEqual(protectedRows[i]),"Color application preserves metadata order and properties.");
        VerifyNonTextFields();
        var after=model.ActiveEditor.Document.Serialize();await Invoke(CommandIds.EditUndo);Require(model.ActiveEditor.Document.Serialize()==before,"One undo restores the complete color batch.");
        await Invoke(CommandIds.EditRedo);Require(model.ActiveEditor.Document.Serialize()==after,"One redo restores every selected line.");
        await Layout();
        var verification=GridSaveVerification.Capture(window,model,after);
        await Invoke(CommandIds.SubtitleSave);
        var saved = verification.VerifySaved(model,path,"Bulk formatting save preserves all unknown columns and metadata.");
        VerifyNonTextFields();
        // Exercise actual toolbar input with a still-uncommitted edit. The
        // picker must remain valid even after the normal idle-commit interval.
        model.SetSelectedEvents(new[]{model.Events[3]});model.SelectedEvent=model.Events[3];
        var draft=model.Draft!;var originalText=draft.Text;draft.Text=originalText+" pending";
        await Layout();
        for(var channel=2;channel<=4;channel++)
        {
            ClickColor(channel.ToString(),true);await Layout();
            var picker=window.OwnedWindows.OfType<AssColorDialog>().Single();
            var pickerButtons=picker.GetVisualDescendants().OfType<Button>().ToArray();
            Require(pickerButtons.Any(b=>b.Command is RegistryCommand {CommandId:"color/gradient"}&&b.IsEffectivelyVisible)&&
                pickerButtons.Any(b=>b.Command is RegistryCommand {CommandId:"color/vsfilter-gradient"}&&b.IsEffectivelyVisible),
                "Ordinary channel pickers must expose both gradient editors.");
            Require(!pickerButtons.Any(b=>b.Command is RegistryCommand {CommandId:"color/copy" or "color/paste"}),
                "The color picker must not have redundant clipboard buttons.");
            if(channel==2)
            {
                await Task.Delay(1200);await Layout();
                Require(ReferenceEquals(model.Draft,draft)&&draft.IsChanged&&model.ActiveEditor.Document.Serialize()==saved,
                    "An open color picker must pause the idle commit without losing the pending draft.");
            }
            Press(picker.GetVisualDescendants().OfType<Button>().Single(button=>button.Command is RegistryCommand {CommandId:"color/cancel"}));await Layout();
            Require(!window.OwnedWindows.OfType<AssColorDialog>().Any()&&ReferenceEquals(model.Draft,draft)&&draft.Text==originalText+" pending",
                $"Canceling toolbar color {channel} must retain the pending draft.");
        }
        draft.Text=originalText;
        // Both real formatting buttons share the compact popup builder.
        // Exercise their context-request routes and inspect actual arranged
        // controls, rather than asserting only the declared resource values.
        foreach(var (name,title) in new[]{("SubtitleUnderlineButton","Underline"),("SubtitleStrikeoutButton","Strikeout")})
        {
            var anchor=window.FindControl<ToggleButton>(name)!;
            var popup=window.FindControl<Popup>("DecorationPopup")!;
            var context=new ContextRequestedEventArgs();
            anchor.RaiseEvent(context);
            await Layout();
            Require(context.Handled&&popup.IsOpen&&ReferenceEquals(popup.PlacementTarget,anchor),
                title+" must open the anchored decoration flyout.");
            var content=popup.Child!;
            var fields=content.GetVisualDescendants().OfType<TextBox>()
                .Where(box=>box.Tag is string tag&&tag.StartsWith("DecorationNumber:",StringComparison.Ordinal)).ToArray();
            var sliders=content.GetVisualDescendants().OfType<Slider>()
                .Where(slider=>slider.Tag is string tag&&tag.StartsWith("DecorationSlider:",StringComparison.Ordinal)).ToArray();
            var suffixes=new[]{"t","y","pad","a","bord","ba"};
            Require(fields.Length==suffixes.Length&&fields.Select(box=>((string)box.Tag!)["DecorationNumber:".Length..])
                    .ToHashSet(StringComparer.Ordinal).SetEquals(suffixes)&&
                sliders.Length==suffixes.Length&&sliders.Select(slider=>((string)slider.Tag!)["DecorationSlider:".Length..])
                    .ToHashSet(StringComparer.Ordinal).SetEquals(suffixes),
                title+" retains all six numeric controls for thickness, offsets, padding, alpha, and border width.");
            Require(fields.All(box=>Math.Abs(box.Bounds.Height-24)<1),
                title+" numeric fields must remain single-line 24 DIP controls.");
            foreach(var slider in sliders)
            {
                var thumb=slider.GetVisualDescendants().OfType<Thumb>().Single();
                Require(Math.Abs(slider.Bounds.Height-24)<1&&Math.Abs(thumb.Bounds.Width-6)<1&&Math.Abs(thumb.Bounds.Height-18)<1,
                    title+" slider must use the compact vertical thumb.");
            }
            Require(content.Bounds.Height>0&&content.Bounds.Height<390,title+" flyout must remain compact.");
            popup.IsOpen=false;await Layout();
        }
        Require(model.ActiveEditor.Document.Serialize()==saved,"Opening and dismissing compact flyouts must not change subtitle source.");
        if (model.ShowMangetsuMetadata != initialMetadataVisibility) await Invoke(toggleMetadata);
        Console.WriteLine("PASS: real grid multi-selection, native font/color dialogs and all four toolbar pointer routes, pending draft retention, mapped Unicode selections, protected metadata/inheritance, exact alpha and one-step batch undo/redo/save.");
    }
    private static void Require(bool condition,string message){if(!condition)throw new InvalidOperationException(message);}
}
