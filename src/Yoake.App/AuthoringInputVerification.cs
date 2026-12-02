using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Yoake.Core.Commands;
using Yoake.Core.Subtitles;
using Yoake.UI;
using Yoake.UI.Controls;
using Yoake.UI.ViewModels;

namespace Yoake.App;

// Exercise the shipping dialog and focused editor across dispatcher/layout ticks.
internal sealed class AuthoringInputVerification(MainWindow window,MainWindowViewModel model,Action<Control,string,double> capture)
{
    private int _stage;
    private Window? _dialog;
    private FontPicker? _font;
    private AssEvent? _line;
    private string _original="",_stable="";
    private DateTime _afterBurst;
    private AssTextBox Text=>window.FindControl<AssTextBox>("SubtitleText")!;
    public bool Tick()
    {
        switch(_stage++)
        {
            case 0:
                _=window.ChooseFontAsync("Arial","60");return false;
            case 1:
                _dialog=window.OwnedWindows.OfType<Window>().Single(w=>w.Name=="SubtitleFontDialog");
                _font=_dialog.GetVisualDescendants().OfType<FontPicker>().Single();
                Require(_font.InstalledFamilies.Count>0,"Shipping font dialog must enumerate installed families.");
                _font.FontName=_font.InstalledFamilies.Last();
                var arrow=_font.GetVisualDescendants().OfType<Button>().Single(b=>b.Name=="BrowseFonts");
                Require(arrow.Bounds.Width>0&&arrow.IsVisible,"Font browse arrow must be visible.");
                arrow.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));return false;
            case 2:
                var list=_font!.BrowserList;
                Require(_font.IsBrowserOpen&&TopLevel.GetTopLevel(list) is not null&&list.Bounds.Width>=260&&list.Bounds.Height>20,"Font browser must have an actual popup visual root and visible dimensions.");
                var rows=list.GetVisualDescendants().OfType<ListBoxItem>().Where(r=>r.Bounds.Height>0&&r.IsVisible&&r.TranslatePoint(default,list) is {} pos&&pos.Y>=0&&pos.Y<list.Bounds.Height).ToArray();
                Require(rows.Length>0&&rows.Any(r=>r.Content as string==_font.FontName)&&list.SelectedItem as string==_font.FontName,"Installed current family must be selected and realized.");
                capture(list,"subtitle-font-browser-visible",1);
                var scrollbar=list.GetVisualDescendants().OfType<Avalonia.Controls.Primitives.ScrollBar>().First(s=>s.IsVisible);
                var root=(Avalonia.Visual)TopLevel.GetTopLevel(list)!;var scrollPointer=new Pointer(414,PointerType.Mouse,true);
                scrollbar.RaiseEvent(new PointerReleasedEventArgs(scrollbar,scrollPointer,root,scrollbar.TranslatePoint(new(2,2),root)!.Value,0,new(RawInputModifiers.None,PointerUpdateKind.LeftButtonReleased),KeyModifiers.None,MouseButton.Left));
                Require(_font.IsBrowserOpen,"Scrollbar release must not choose a font or close the browser.");
                var choice=rows.First(r=>r.Content is string family&&family!=_font.FontName);
                list.SelectedItem=choice.Content;
                var pointer=new Pointer(413,PointerType.Mouse,true);
                choice.RaiseEvent(new PointerReleasedEventArgs(choice,pointer,(Avalonia.Visual)TopLevel.GetTopLevel(list)!,choice.TranslatePoint(new(4,4),(Avalonia.Visual)TopLevel.GetTopLevel(list)!)!.Value,0,new(RawInputModifiers.None,PointerUpdateKind.LeftButtonReleased),KeyModifiers.None,MouseButton.Left));
                Require(!_font.IsBrowserOpen&&_font.FontName==(string)choice.Content!,"Clicking an actual font row must choose its exact family.");
                _font.FontName=_font.InstalledFamilies[0];_font.OpenBrowser();return false;
            case 3:
                Require(_font!.BrowserList.SelectedIndex==0,"Reopened browser must select the exact current family.");
                PressBrowserKey(Key.Down);
                Require(_font.BrowserList.SelectedIndex==1,"Font browser must support actual keyboard navigation.");
                PressBrowserKey(Key.Enter);
                Require(!_font.IsBrowserOpen&&_font.FontName==_font.InstalledFamilies[1],"Enter in font browser must choose.");
                _font.FontName="D F 円楷書 Std W5";_font.OpenBrowser();return false;
            case 4:
                Require(_font!.FontName=="D F 円楷書 Std W5"&&_font.GetVisualDescendants().OfType<TextBlock>().Any(t=>t.IsVisible&&t.Text=="Unavailable family; exact name retained"),"Missing exact family must remain visible and explicitly unavailable.");
                _font.BrowserList.RaiseEvent(new KeyEventArgs{RoutedEvent=InputElement.KeyDownEvent,Source=_font.BrowserList,Key=Key.Escape});
                Require(!_font.IsBrowserOpen,"Escape must close the visible font browser.");_dialog!.Close();
                _line=model.SelectedEvent!;_original=_line.Text;return false;
            case 5:
                window.Activate();Require(Text.Focus()&&Text.IsKeyboardFocusWithin,"Shipping ASS editor must receive keyboard focus.");Text.SetCurrentValue(TextBox.TextProperty,"enter draft");Caret(3,3);PressKey(Key.Enter);
                Require(_line!.Text=="enter draft"&&!ReferenceEquals(model.SelectedEvent,_line)&&!_line.Text.Contains('\n')&&!_line.Text.Contains('\r')&&!_line.Text.Contains(@"\N"),$"Focused plain Enter must commit and advance without any newline (enum alias {Key.Enter}, committed {_line.Text}, draft {Text.Text}, selected {model.SelectedEvent?.Number}, initial {_line.Number}, focus {Text.IsKeyboardFocusWithin}).");
                model.SelectedEvent=_line;return false;
            case 6:
                Text.Focus();Text.SetCurrentValue(TextBox.TextProperty,"ctrl draft");Caret(3,3);PressKey(Key.Enter,KeyModifiers.Control);
                Require(ReferenceEquals(model.SelectedEvent,_line)&&_line!.Text=="ctrl draft","Ctrl+Enter must commit and stay.");
                Text.SetCurrentValue(TextBox.TextProperty,"abcdef");Caret(2,4);PressKey(Key.Enter,KeyModifiers.Shift);
                _stable=@"ab\Nef";
                Require(Text.Text=="ab\nef"&&Text.SourceText==_stable&&Text.CaretIndex==3&&Text.SelectionStart==3&&Text.SelectionEnd==3,"Shift+Enter must replace selection with a displayed hard break and retain ASS source syntax.");
                _afterBurst=DateTime.UtcNow.AddMilliseconds(1150);return false;
            case 7:
                if(DateTime.UtcNow<_afterBurst){_stage--;return false;}
                Require(Text.Text=="ab\nef"&&_line!.Text==_stable,"Hard newline presentation and ASS source must survive the edit-burst timeout.");
                var layout=Text.GetVisualDescendants().OfType<TextPresenter>().Single().TextLayout;
                Require(layout.TextLines.Count>=2&&Text.SourceIndex(3)==4,"Hard breaks must create real layout lines and map second-line offsets.");
                Caret(3,5);PressKey(Key.B,KeyModifiers.Control);
                Require(model.SelectedEvent!.Text.Contains(@"\N{\b1}ef"),$"Formatting the displayed second line must modify the corresponding source text. Source: '{model.SelectedEvent.Text}', model selection {model.TextSelectionStart}:{model.TextSelectionEnd}, display selection {Text.SelectionStart}:{Text.SelectionEnd}.");
                PressKey(Key.Z,KeyModifiers.Control);
                Require(model.Draft!.Text==_stable&&model.Draft.Text[model.TextSelectionStart..model.TextSelectionEnd]=="ef","Formatting undo must restore both source and the selected second-line text.");
                PressKey(Key.Z,KeyModifiers.Control|KeyModifiers.Shift);
                Require(model.Draft!.Text[model.TextSelectionStart..model.TextSelectionEnd]=="ef","Formatting redo must preserve the selected second-line text.");
                Text.SetCurrentValue(AssTextBox.SourceTextProperty,_stable);
                Caret(2,2);PressKey(Key.Enter,KeyModifiers.Shift);Require(Text.Text=="ab\n\nef"&&Text.CaretIndex==3,"Shift+Enter at a caret must insert an immediate visual break.");
                var presenter=Text.GetVisualDescendants().OfType<TextPresenter>().Single();presenter.PreeditText="仮";
                var selected=model.SelectedEvent;var source=model.SelectedEvent!.Text;var draftBefore=Text.Text;PressKey(Key.Enter);
                Require(ReferenceEquals(model.SelectedEvent,selected)&&model.SelectedEvent.Text==source&&Text.Text==draftBefore&&presenter.PreeditText=="仮","Composition Enter must remain owned by IME without commit/navigation.");
                presenter.PreeditText=null;model.CommitDraft();model.ActiveEditor!.SetField(_line!,"Text",_original,"Restore input verification fixture");return false;
            case 8:
                _stable=@"日本語{[yoake motion position]\t(0,100,\pos(~+1,~-2))}\Nမြန်မာ";
                Text.SetCurrentValue(AssTextBox.SourceTextProperty,_stable);
                Require(Text.Text=="日本語{motion tracking}\nမြန်မာ"&&Text.SourceText==_stable,"Better View must compact motion data and display hard line breaks without changing source.");
                var compact=Text.Text!;Text.SetCurrentValue(TextBox.TextProperty,compact.Remove(compact.IndexOf("motion",StringComparison.Ordinal)+2,1));
                Require(Text.Text==compact&&Text.SourceText==_stable,"A partial edit of a compact motion marker must not damage its hidden source.");
                model.Actions["edit/show-motion-data"].Execute(null);
                Require(Text.Text!.Contains("[yoake motion position]")&&Text.SourceText==_stable,"Showing motion data must expose the original editable block.");
                model.Actions["edit/better-view"].Execute(null);
                Require(Text.Text==_stable&&Text.SourceText==_stable,"Disabling Better View must show raw ASS without mutation.");
                model.Actions["edit/better-view"].Execute(null);model.Actions["edit/show-motion-data"].Execute(null);
                model.CommitDraft();model.Actions["grid/display/line-breaks"].Execute(null);
                return false;
            case 9:
                var grid=window.FindControl<ListBox>("SubtitleRows")!;
                var cell=grid.GetVisualDescendants().OfType<SubtitleGridText>()
                    .FirstOrDefault(row=>row.IsVisible&&ReferenceEquals(row.DataContext,model.SelectedEvent)&&row.Bounds.Height>0);
                Require(cell is { MaxLines:0 }&&cell.Text=="日本語{motion tracking}\nမြန်မာ",
                    "The realized grid cell must display native line breaks and collapsed motion data.");
                model.Actions["grid/display/line-breaks"].Execute(null);
                window.Activate();
                Text.Focus();
                Text.SetCurrentValue(AssTextBox.SourceTextProperty,@"{\future(1)\t(0,100,\an3)}日本語\Nမြန်မာ");
                model.CommitDraft();
                _stable=model.SelectedEvent!.Text;
                Caret(Text.Text!.IndexOf("日本語",StringComparison.Ordinal),Text.Text.IndexOf("日本語",StringComparison.Ordinal)+3);
                var chord=KeyModifiers.Control|KeyModifiers.Alt;
                PressKey(Key.Up,chord);PressKey(Key.Left,chord);
                Require(model.SelectedEvent.Text==_stable && window.FindControl<Avalonia.Controls.Primitives.Popup>("AlignmentShortcutPopup")!.IsOpen,
                    "Arrow alignment must preview without modifying text before releasing the modifiers.");
                ReleaseKey(Key.LeftAlt,KeyModifiers.Control);
                Require(model.SelectedEvent.Text.Contains(@"\an7\future(1)\t(0,100,\an3)",StringComparison.Ordinal) &&
                    Text.IsKeyboardFocusWithin && Text.SelectedText=="日本語","Modifier release must align top-left and retain the selected text.");
                PressKey(Key.NumPad6,chord);Require(model.SelectedEvent.Text.StartsWith(@"{\an6",StringComparison.Ordinal),"Numpad alignment must route to the focused editor.");
                PressKey(Key.Enter,chord);Require(model.SelectedEvent.Text.StartsWith(@"{\an5",StringComparison.Ordinal),"Ctrl+Alt+Enter must center the event.");
                PressKey(Key.RightAlt,chord);PressKey(Key.D8,chord);ReleaseKey(Key.RightAlt,KeyModifiers.None);
                Require(model.SelectedEvent.Text.StartsWith(@"{\an5",StringComparison.Ordinal),"AltGr must retain its text-entry role.");
                model.HotkeyProfile.Set(Yoake.Core.Hotkeys.HotkeyContext.SubtitleEdit,"edit/bracket",["F9"]);
                Caret(Text.Text!.Length,Text.Text.Length);PressKey(Key.F9);return false;
            case 10:
                _dialog=window.OwnedWindows.OfType<Window>().Single(w=>w.Name=="BracketPicker");
                var choices=_dialog.FindControl<ListBox>("BracketPickerChoices")!;
                choices.RaiseEvent(new KeyEventArgs { RoutedEvent=InputElement.KeyDownEvent, Source=choices, Key=Key.Left });
                Require(choices.SelectedItem?.ToString()=="<T|>","Left must switch the keyboard picker to furigana delimiters.");
                choices.RaiseEvent(new KeyEventArgs { RoutedEvent=InputElement.KeyDownEvent, Source=choices, Key=Key.Enter });return false;
            case 11:
                Require(model.SelectedEvent!.Text.EndsWith("<|>",StringComparison.Ordinal)&&Text.IsKeyboardFocusWithin&&
                    Text.CaretIndex==Text.Text!.Length-1,"Furigana template insertion must restore focus at the reading delimiter.");
                model.HotkeyProfile.ResetCommand(Yoake.Core.Hotkeys.HotkeyContext.SubtitleEdit,"edit/bracket");
                _stable=@"{\1grd(0,&H00FFFF&,&H4060FF&)\1grds15\future(keep)}日本語 မြန်မာ";
                Text.SetCurrentValue(AssTextBox.SourceTextProperty,_stable);
                model.CommitDraft();Caret(Text.Text!.Length,Text.Text.Length);
                model.Actions["edit/mangetsu/gradient"].Execute(null);return false;
            case 12:
                _dialog=window.OwnedWindows.OfType<Window>().Single(w=>w.Name=="GradientEditor");
                var preview=_dialog.FindControl<StylePreviewControl>("GradientPreview")!;
                Require(preview.LastError is null,"The gradient editor must render its draft with Mangetsu.");
                if(!preview.HasCurrentFrame){_stage--;return false;}
                Require(_dialog.FindControl<TextBox>("GradientArguments")!.Text=="(0,&H00FFFF&,&H4060FF&)","The native editor must load the applicable gradient.");
                _dialog.FindControl<TextBox>("GradientGlobalSlide")!.Text="30";return false;
            case 13:
                Require(model.SelectedEvent!.Text==_stable,"Gradient preview must leave ASS unchanged until Apply.");
                Require(Text.SourceText.Contains(@"\grds30\1grd", StringComparison.Ordinal) &&
                    model.SelectedEvent.DisplayText.Contains(@"\grds30\1grd", StringComparison.Ordinal),
                    "The live gradient must appear in the actual editor and grid before Apply.");
                _dialog!.FindControl<Button>("GradientApply")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Require(model.SelectedEvent.Text.Contains(@"\grds30\1grd",StringComparison.Ordinal)&&model.SelectedEvent.Text.Contains(@"\1grds15\future(keep)",StringComparison.Ordinal),
                    "Apply must change the global slide width and preserve per-target width and unrelated tags.");
                _dialog.Close();return false;
            case 14:
                window.Activate();
                Text.Focus();PressKey(Key.Z,KeyModifiers.Control);
                Require(model.SelectedEvent!.Text==_stable,"One editor Undo must restore the original gradient source.");
                Text.SetCurrentValue(AssTextBox.SourceTextProperty,_original);model.CommitDraft();
                model.Actions["edit/color/control_center"].Execute(null);return false;
            case 15:
                _dialog=window.OwnedWindows.OfType<Window>().Single(w=>w.Name=="GradientEditor");
                var mode=_dialog.FindControl<ComboBox>("ColorCenterMode")!;
                Require(mode.SelectedIndex==0,"Color Control Center must open in raw ASS color insertion mode.");
                Require(_dialog.GetVisualDescendants().OfType<TextBox>().Any(c=>c.Name=="AssHex"&&c.IsEffectivelyVisible),
                    "Raw mode must expose the actual compact color picker.");
                mode.SelectedIndex=2;
                _dialog.FindControl<ComboBox>("GradientFormat")!.SelectedItem=AssGradientFormat.VSFilterMod;
                return false;
            case 16:
                var corners=_dialog!.GetVisualDescendants().OfType<Grid>().Single(c=>c.Name=="CornerFillGrid");
                Require(corners.Children.OfType<Button>().Count()==12,"VSFilterMod editor must retain all twelve Toshi-ban corner and edge fill controls.");
                Require(!_dialog.GetVisualDescendants().OfType<Border>().Any(c=>c.Name=="StyleGradientStrip"&&c.IsEffectivelyVisible),
                    "Four-corner editing must not show a linear strip as its preview.");
                _dialog.Close();return true;
            default:return true;
        }
    }
    private void Caret(int start,int end){Text.CaretIndex=end;Text.SelectionStart=start;Text.SelectionEnd=end;}
    private void PressBrowserKey(Key key)
    {
        var row=_font!.BrowserList.ContainerFromIndex(_font.BrowserList.SelectedIndex) as ListBoxItem;
        Require(row is {IsKeyboardFocusWithin:true,Bounds.Height:>0},"The visible selected font row must own keyboard focus before input.");
        row!.RaiseEvent(new KeyEventArgs{RoutedEvent=InputElement.KeyDownEvent,Source=row,Key=key});
    }
    private void PressKey(Key key,KeyModifiers modifiers=KeyModifiers.None)=>Text.RaiseEvent(new KeyEventArgs{RoutedEvent=InputElement.KeyDownEvent,Source=Text,Key=key,KeyModifiers=modifiers});
    private void ReleaseKey(Key key,KeyModifiers modifiers)=>Text.RaiseEvent(new KeyEventArgs{RoutedEvent=InputElement.KeyUpEvent,Source=Text,Key=key,KeyModifiers=modifiers});
    private static void Require(bool condition,string message){if(!condition)throw new InvalidOperationException(message);}
}
