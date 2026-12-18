using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls.Presenters;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Yoake.Core.Commands;
using Yoake.Core.Logging;
using Yoake.Core.Subtitles;
using Yoake.UI;
using Yoake.UI.ViewModels;

namespace Yoake.App;

// Separate native process, shipping menus/keyboard/dialog/clipboard, no mocks.
internal sealed class OriginalAndPasteUiAcceptanceVerification(IClassicDesktopStyleApplicationLifetime desktop,
    MainWindow window,MainWindowViewModel model,StartupOptions options)
{
    private readonly DispatcherTimer _timer=new(){Interval=TimeSpan.FromMilliseconds(100)};
    private int _stage;private bool _ticking;private Task<bool>? _opening;
    private PasteOverWindow? _dialog;private AssEvent[] _rows=[];
    private string _original="",_source="";private object? _draft,_times,_samples;private Guid? _document;
    private bool _prepareOriginalInsert,_pasteGridRestored;
    private bool _checkEmptySelection;
    private string _insertSelection="";
    private Task<bool>? _cancelCommand;
    private CancellationTokenSource? _pasteCancellation;
    private TextBox Text=>window.FindControl<TextBox>("SubtitleText")!;
    private T Field<T>(string name)where T:Control=>_dialog!.FindControl<T>(name)??throw new InvalidOperationException("Missing paste control: "+name);
    public void Start(){_timer.Tick+=Tick;_timer.Start();}
    private async void Tick(object? sender,EventArgs args)
    {
        if(_ticking||!window.IsVisible||window.Bounds.Width<=0)return;_ticking=true;options.MarkStartupVerified();
        try
        {
            switch(_stage++)
            {
                case 0:
                    Require(window.TryGetPlatformHandle() is {Handle:not 0},"Acceptance needs a real native window.");
                    var path=Path.Combine(options.ProfileDirectory!,"original-paste.ass");
                    File.WriteAllText(path,"[Script Info]\nPlayResX: 320\nPlayResY: 180\n[Events]\r\nFormat: "+string.Join(',',AssDocument.EventFormat)+",Unknown\n"+
                        "Dialogue: 0,0:00:00.00,0:00:01.00,Default,A,01,02,03,fx,{\\future(x)\\distort(1,2)}原文 é\\Nb,opaque\n"+
                        "; untouched\rDialogue: 1,0:00:01.00,0:00:02.00,Default,B,04,05,06,fx,second,raw\n"+
                        "Comment: 2,0:00:02.00,0:00:03.00,Default,C,07,08,09,fx,third,keep\n");
                    Require(model.OpenSubtitle(path),"Open fixture.");_rows=model.Events.ToArray();_original=model.OriginalText;_document=model.ActiveDocumentId;
                    Require(model.IsDefaultView && !model.Actions[CommandIds.ViewAudioVideo].CanExecute(null),
                        "Original/Paste starts in subtitles-only view.");_opening=model.OpenMediaAsync(Path.Combine(options.VerificationMedia!,"av.avi"));return;
                case 1:
                    if(!_opening!.IsCompleted){_stage--;return;}Require(await _opening,"Native media fixture.");
                    Require(model.IsAudioVideoView && model.Actions[CommandIds.ViewAudioVideo].CanExecute(null),
                        "Opening native media selects Audio + Video.");_times=model.FrameTimes;_samples=model.WaveformSamples;
                    Press(window.FindControl<CheckBox>("ShowOriginalToggle")!,Key.Space);return;
                case 2:
                    var original=window.FindControl<TextBox>("OriginalText")!;
                    Require(model.ShowOriginal&&original.IsReadOnly&&original.IsVisible&&original.Text==new AssEditorProjection(_original,model.BetterView,true).Display,"Visible read-only Original snapshot uses the same hard-break projection.");
                    var editors=window.FindControl<Grid>("SubtitleTextEditors")!;
                    var large=window.FindControl<TextBox>("LargeSubtitleText")!;
                    var left=Text.TranslatePoint(default,editors)!.Value;var top=original.TranslatePoint(default,editors)!.Value;var right=large.TranslatePoint(default,editors)!.Value;
                    Require(original.Bounds.Height>=64&&Text.Bounds.Height>=64&&Math.Abs(left.X-top.X)<=1&&left.Y>=top.Y+original.Bounds.Height-1,"Original is stacked above editable translation.");
                    Require(large.IsVisible&&!large.IsReadOnly&&right.X>=left.X+Text.Bounds.Width-1&&Math.Abs(right.Y-top.Y)<=1&&large.Bounds.Height>=original.Bounds.Height+Text.Bounds.Height,"Large right editor spans both comparison fields.");
                    var actions=window.FindControl<StackPanel>("OriginalActions")!;
                    Require(actions.Children.OfType<Button>().Select(button=>button.Name).SequenceEqual(new[]{"OriginalRevert","OriginalClear","OriginalClearText","OriginalInsert","OriginalJoinLast","OriginalJoinNext"}),"Original actions follow translation workflow order.");
                    foreach(var name in new[]{"OriginalRevert","OriginalClear","OriginalClearText","OriginalInsert","OriginalJoinLast","OriginalJoinNext"})
                    {
                        var button=window.FindControl<Button>(name)!;var point=button.TranslatePoint(default,editors)!.Value;
                        AcceptanceUiContract.IconAction(button,name);
                        Require(!button.Focusable,"Translator actions must not steal editor focus: "+name);
                        Require(point.Y>=top.Y+original.Bounds.Height-1&&point.Y+button.Bounds.Height<=left.Y+1,"Original actions sit between stacked comparison inputs.");
                        Within(button,window);
                    }
                    Within(original,window);Within(Text,window);Within(window.FindControl<Button>("OriginalInsert")!,window);
                    Require(window.FindControl<MenuItem>("ShowOriginalMenu")!.IsChecked,"Show Original menu reflects toggle.");
                    large.Focus();large.Text="translated";Require(model.Draft!.Text=="translated","The large editor updates the shared draft.");await Invoke(CommandIds.EditCommit);await Invoke(CommandIds.EditUndo);await Invoke(CommandIds.EditRedo);
                    Require(model.OriginalText==_original,"Typing, commit, undo and redo keep Original stable.");
                    _prepareOriginalInsert=true;return;
                case 3:
                    if(_prepareOriginalInsert)
                    {
                        Require(Text.Text=="translated"&&window.FindControl<TextBox>("LargeSubtitleText")?.Text=="translated","Both editors reflect the shared undo/redo state.");
                        Text.Focus();Text.SelectAll();
                        Require(model.TextSelectionStart==0&&model.TextSelectionEnd==model.Draft!.Text.Length,"Native Select All must reach the semantic editor selection.");
                        _insertSelection=$"UI {Text.SelectionStart}:{Text.SelectionEnd}, model {model.TextSelectionStart}:{model.TextSelectionEnd}";
                        _prepareOriginalInsert=false;ClickTranslator("OriginalInsert");_stage--;return;
                    }
                    Require(model.Draft!.Text==_original,$"Actual Insert Original button replaces the current selection. Before: {_insertSelection}; after UI {Text.SelectionStart}:{Text.SelectionEnd}, model {model.TextSelectionStart}:{model.TextSelectionEnd}; expected '{_original}', actual '{model.Draft.Text}'.");
                    model.Draft.Text="{\\future(x)}visible{\\p1}m 0 0 l 5 5{\\p0}";
                    ClickTranslator("OriginalClearText");return;
                case 4:
                    Require(model.Draft!.Text=="{\\future(x)}{\\p1}m 0 0 l 5 5{\\p0}","Clear Text retains tags and drawings.");
                    ClickTranslator("OriginalClear");return;
                case 5:
                    Require(model.Draft!.Text=="","Clear removes all line text.");ClickTranslator("OriginalRevert");return;
                case 6:
                    Require(model.Draft!.Text==_original&&model.OriginalText==_original,"Revert restores stable Original.");
                    model.Draft.Start="invalid";model.SelectedEvent=_rows[1];Require(ReferenceEquals(model.SelectedEvent,_rows[0])&&model.OriginalText==_original,"Validation failure must retain snapshot and active line.");
                    await Invoke(CommandIds.EditCancel);_source=model.ActiveEditor!.Document.Serialize();
                    await window.WriteClipboardAsync("[Events]\nFormat: Text,End,Actor,Start,Future\r\nComment: 日本語, comma,0:00:00.50,new actor,0:00:00.00,incoming\rDialogue: မြန်မာ,0:00:01.50,other,0:00:01.00,extra\n");
                    window.FindControl<MenuItem>("EditMenu")!.IsSubMenuOpen=true;Press(window.FindControl<MenuItem>("PasteOverMenu")!,Key.Enter);return;
                case 7:
                    _dialog=window.OwnedWindows.OfType<PasteOverWindow>().SingleOrDefault();if(_dialog is null){_stage--;return;}
                    Require(_dialog.IsVisible&&_dialog.TryGetPlatformHandle() is {Handle:not 0},"Paste Over opens a real native modal dialog.");
                    foreach(var c in _dialog.GetVisualDescendants().OfType<Control>().Where(c=>c is Button or CheckBox))Within(c,_dialog);
                    Press(Field<Button>("PastePresetAll"),Key.Enter);Require(Checks()==11,"All preset selects every field.");
                    Press(Field<Button>("PastePresetNone"),Key.Enter);Require(Checks()==0,"None preset.");
                    Press(Field<Button>("PastePresetTimes"),Key.Enter);Require(Checks()==2&&Field<CheckBox>("PasteFieldStart").IsChecked==true&&Field<CheckBox>("PasteFieldEnd").IsChecked==true,"Times preset.");
                    Press(Field<Button>("PastePresetText"),Key.Enter);Require(Checks()==1&&Field<CheckBox>("PasteFieldText").IsChecked==true,"Text preset.");
                    Press(Field<Button>("PasteConfirm"),Key.Enter);return;
                case 8:
                    if(window.OwnedWindows.OfType<PasteOverWindow>().Any()){_stage--;return;}
                    Require(_rows[0].Text=="日本語, comma"&&_rows[1].Text=="မြန်မာ"&&_rows[2].Text=="third","Single selection pastes downward, respecting clipboard count.");
                    Require(_rows[0].Actor=="A"&&!_rows[0].IsComment&&_rows[0].Get("Unknown")=="opaque"&&_rows[0].MarginL=="01","Unselected fields and unknown columns remain exact.");
                    Require(model.OriginalText==_original&&ReferenceEquals(model.FrameTimes,_times)&&ReferenceEquals(model.WaveformSamples,_samples),"Original and independent media stay unchanged.");
                    await Invoke(CommandIds.EditUndo);Require(model.ActiveEditor!.Document.Serialize()==_source,"One undo restores exact source.");
                    await window.WriteClipboardAsync("first\r\nlast\nignored");model.SetSelectedEvents([_rows[0],_rows[2]]);
                    Text.Focus();var presenter=Text.GetVisualDescendants().OfType<TextPresenter>().Single();presenter.PreeditText="にほん";Press(Text,Key.V,KeyModifiers.Control|KeyModifiers.Shift);presenter.PreeditText="";return;
                case 9:
                    Require(!window.OwnedWindows.OfType<PasteOverWindow>().Any()&&model.ActiveEditor!.Document.Serialize()==_source,"IME preedit protects Paste Over shortcut.");
                    Press(Text,Key.V,KeyModifiers.Control|KeyModifiers.Shift);return;
                case 10:
                    _dialog=window.OwnedWindows.OfType<PasteOverWindow>().SingleOrDefault();if(_dialog is null){_stage--;return;}
                    Require(Field<CheckBox>("PasteFieldText").IsChecked==true&&Checks()==1,"Successful field choices persist in NativeAOT settings.");
                    Press(Field<Button>("PasteConfirm"),Key.Enter);return;
                case 11:
                    if(window.OwnedWindows.OfType<PasteOverWindow>().Any()){_stage--;return;}
                    Require(_rows[0].Text=="first"&&_rows[1].Text=="second"&&_rows[2].Text=="last","Ctrl-Shift-V uses only the sorted multiple selection.");
                    await Invoke(CommandIds.EditUndo);Require(model.ActiveEditor!.Document.Serialize()==_source,"Multi-row undo is atomic.");
                    model.Draft!.Text="pending draft";_draft=model.Draft;
                    Press(Text,Key.V,KeyModifiers.Control|KeyModifiers.Shift);return;
                case 12:
                    _dialog=window.OwnedWindows.OfType<PasteOverWindow>().SingleOrDefault();if(_dialog is null){_stage--;return;}
                    Press(Field<Button>("PasteCancel"),Key.Enter);return;
                case 13:
                    if(window.OwnedWindows.OfType<PasteOverWindow>().Any()){_stage--;return;}
                    if(!_checkEmptySelection)
                    {
                        Require(ReferenceEquals(model.Draft,_draft)&&model.Draft!.Text=="pending draft"&&model.ActiveEditor!.Document.Serialize()==_source,"Cancel preserves uncommitted draft and source.");
                        await Invoke(CommandIds.EditCancel);model.SetSelectedEvents([]);
                        // MenuItem combines CanExecute with IsEnabledCore and
                        // evaluates commands only when its parent menu is open.
                        window.FindControl<MenuItem>("EditMenu")!.IsSubMenuOpen=true;_checkEmptySelection=true;_stage--;return;
                    }
                    var pasteMenu=window.FindControl<MenuItem>("PasteOverMenu")!;
                    Require(model.SelectedEvents.Count==0&&!model.Actions["edit/line/paste/over"].CanExecute(null)&&pasteMenu.IsEffectivelyVisible&&!pasteMenu.IsEffectivelyEnabled,"No selection disables the actual visible Paste Over menu.");
                    window.FindControl<MenuItem>("EditMenu")!.IsSubMenuOpen=false;
                    model.SetSelectedEvents([_rows[0]]);await window.WriteClipboardAsync("Dialogue: malformed");Require(!await model.Registry.InvokeAsync("edit/line/paste/over",new(model.ActiveDocumentId)),"Malformed clipboard is UI-safe failure.");
                    Require(model.ActiveEditor!.Document.Serialize()==_source&&!window.OwnedWindows.OfType<PasteOverWindow>().Any(),"Malformed data cannot open a publication dialog or alter source.");
                    await window.WriteClipboardAsync("cancelled replacement");_pasteCancellation=new CancellationTokenSource();
                    _cancelCommand=model.Registry.InvokeAsync("edit/line/paste/over",new(model.ActiveDocumentId),cancellationToken:_pasteCancellation.Token).AsTask();return;
                case 14:
                    _dialog=window.OwnedWindows.OfType<PasteOverWindow>().SingleOrDefault();if(_dialog is null){_stage--;return;}
                    Require(_dialog.IsVisible,"Cancellation must operate on the real modal field dialog.");_pasteCancellation!.Cancel();return;
                case 15:
                    if(!_pasteGridRestored)
                    {
                        if(!_cancelCommand!.IsCompleted||window.OwnedWindows.OfType<PasteOverWindow>().Any()){_stage--;return;}
                        Require(!await _cancelCommand&&model.ActiveEditor!.Document.Serialize()==_source&&model.OriginalText==_original,"Scoped cancellation closes the native dialog without publishing or changing Original.");
                        _pasteCancellation!.Dispose();
                        await Invoke(CommandIds.SubtitleNew);await Invoke(CommandIds.GridInsertAfter);Require(model.OriginalText=="","New document owns its own Original.");await Invoke(CommandIds.WorkspaceActivateTab,_document);
                        _pasteGridRestored=true;_stage--;return;
                    }
                    Require(model.OriginalText==_original&&ReferenceEquals(model.FrameTimes,_times),"Tab switching restores original owner and media.");
                    var lyricsGrid=window.FindControl<ListBox>("SubtitleRows")!;
                    window.Activate();
                    var selectedIndex=model.SelectedEvent is null?-1:model.Events.ToList().IndexOf(model.SelectedEvent);
                    if(selectedIndex<0){_stage--;return;}
                    var selectedRow=lyricsGrid.ContainerFromIndex(selectedIndex) as Control;
                    if(!window.IsActive||!lyricsGrid.IsEffectivelyVisible||lyricsGrid.Bounds.Width<=0||lyricsGrid.Bounds.Height<=0||
                        selectedRow is not {IsEffectivelyVisible:true}||selectedRow.Bounds.Width<=0||selectedRow.Bounds.Height<=0){_stage--;return;}
                    await window.WriteClipboardAsync("<思|おも>い\r\n\r\n{\\bord2}きっと\\N続く\nမြန်မာ");
                    Press(selectedRow!,Key.V,KeyModifiers.Control);return;
                case 16:
                    if(model.Events.Count!=_rows.Length+3){_stage--;return;}
                    Require(model.SelectedEvents.OrderBy(line=>line.Number).Select(line=>line.Text)
                        .SequenceEqual(["<思|おも>い", "{\\bord2}きっと\\N続く", "မြန်မာ"]),
                        "Grid Ctrl+V creates and selects separate events, preserving literal ASS and ruby.");
                    await Invoke(CommandIds.EditUndo);Require(model.ActiveEditor!.Document.Serialize()==_source,"Grid paste undoes in one operation.");
                    model.SelectedEvent=_rows[0];Text.Focus();ClickTranslator("OriginalJoinNext");
                    Require(model.Events.Count==_rows.Length-1&&ReferenceEquals(model.SelectedEvent,_rows[0]),"Join Next performs its action while editor focus stays put.");
                    await Invoke(CommandIds.EditUndo);
                    model.SelectedEvent=_rows[1];Text.Focus();ClickTranslator("OriginalJoinLast");
                    Require(model.Events.Count==_rows.Length-1&&ReferenceEquals(model.SelectedEvent,_rows[1]),"Join Last performs its action while editor focus stays put.");
                    await Invoke(CommandIds.EditUndo);
                    Require(model.ActiveEditor!.Document.Serialize()==_source,"Both joins undo exactly.");
                    _timer.Stop();options.FinishVerification("PASS: separate native Original/Paste Over acceptance; multiline grid Ctrl+V and undo; real toggle, read-only snapshot, insert/revert/clear buttons, stable undo/redo/validation lifecycle; actual native dialog/menu/keyboard/clipboard; all field presets; custom Format Unicode and comments; single/multiple target rules; one-step exact-source undo; persisted fields; button and scoped native-dialog cancellation/draft retention; IME isolation; empty selection and malformed clipboard failure; independent media and document switching.\n");StartupDiagnostics.Complete();desktop.Shutdown(0);return;
            }
        }
        catch(Exception error){_timer.Stop();Program.Fatal("Packaged Original/Paste Over acceptance at stage "+(_stage-1),error);desktop.Shutdown(1);}
        finally{_ticking=false;}
    }
    private int Checks()=>_dialog!.GetVisualDescendants().OfType<CheckBox>().Count(c=>c.IsChecked==true);
    private async Task Invoke(string id,object? parameter=null)=>Require(await model.Registry.InvokeAsync(id,new(model.ActiveDocumentId),parameter),"Preparation command: "+id);
    private void ClickTranslator(string name)
    {
        var button=window.FindControl<Button>(name)!;
        Require(Text.Focus()&&Text.IsKeyboardFocusWithin,"Editor owns focus before translator click.");
        var point=button.TranslatePoint(new Point(button.Bounds.Width/2,button.Bounds.Height/2),window)!.Value;
        var pointer=new Pointer(945,PointerType.Mouse,true);
        button.RaiseEvent(new PointerPressedEventArgs(button,pointer,window,point,0,new(RawInputModifiers.LeftMouseButton,PointerUpdateKind.LeftButtonPressed),KeyModifiers.None));
        Require(Text.IsKeyboardFocusWithin&&!button.IsKeyboardFocusWithin,"Translator press preserves focus: "+name);
        button.RaiseEvent(new PointerReleasedEventArgs(button,pointer,window,point,0,new(RawInputModifiers.None,PointerUpdateKind.LeftButtonReleased),KeyModifiers.None,MouseButton.Left));
        Require(Text.IsKeyboardFocusWithin&&!button.IsKeyboardFocusWithin,"Translator click preserves focus: "+name);
    }
    private static void Press(Control control,Key key,KeyModifiers modifiers=KeyModifiers.None)
    {
        (TopLevel.GetTopLevel(control) as Window)?.Activate();Require(control.Focus()&&control.IsKeyboardFocusWithin,"Shipping control must receive keyboard focus: "+control.Name);
        control.RaiseEvent(new KeyEventArgs{RoutedEvent=InputElement.KeyDownEvent,Source=control,Key=key,KeyModifiers=modifiers});
        if(key==Key.Space)control.RaiseEvent(new KeyEventArgs{RoutedEvent=InputElement.KeyUpEvent,Source=control,Key=key,KeyModifiers=modifiers});
    }
    private static void Within(Control control,Window owner)
    {
        var point=control.TranslatePoint(new Point(0,0),owner);
        Require(point is {} p&&control.Bounds.Width>0&&control.Bounds.Height>0&&p.X>=-1&&p.Y>=-1&&p.X+control.Bounds.Width<=owner.ClientSize.Width+1&&p.Y+control.Bounds.Height<=owner.ClientSize.Height+1,"Control fits native window: "+control.Name);
    }
    private static void Require(bool condition,string message){if(!condition)throw new InvalidOperationException(message);}
}
