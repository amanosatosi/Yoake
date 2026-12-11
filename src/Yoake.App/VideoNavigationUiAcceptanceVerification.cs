using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls.Presenters;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Yoake.Core.Commands;
using Yoake.Core.Hotkeys;
using Yoake.Core.Logging;
using Yoake.Core.Media;
using Yoake.Core.Subtitles;
using Yoake.UI;
using Yoake.UI.Controls;
using Yoake.UI.ViewModels;
using KeyModifiers = Avalonia.Input.KeyModifiers;

namespace Yoake.App;

internal sealed class VideoNavigationUiAcceptanceVerification(IClassicDesktopStyleApplicationLifetime desktop,
    MainWindow window,MainWindowViewModel model,StartupOptions options)
{
    private readonly DispatcherTimer _timer=new(){Interval=TimeSpan.FromMilliseconds(100)};
    private bool _ready,_ticking;private int _stage;private Task<bool>? _media;
    private AssEvent[] _rows=[];private string _source="";private int _frame;private Guid? _document;
    private object? _frames,_samples,_keys;private FrameTiming? _map;private int _waiting;
    private Control Video=>window.FindControl<VisualOverlayControl>("VisualOverlay")!;
    private Control Grid=>window.FindControl<ListBox>("SubtitleRows")!;
    public void Start(){window.LayoutUpdated+=(_,_)=>_ready=window.IsVisible&&window.Bounds.Width>0;_timer.Tick+=Tick;_timer.Start();}
    private async void Tick(object? sender,EventArgs args)
    {
        if(!_ready||_ticking)return;_ticking=true;
        try
        {
            switch(_stage++)
            {
                case 0:
                    Require(!model.Actions["video/play"].CanExecute(null)&&!model.Actions["video/jump"].CanExecute(null),"Video commands require video.");
                    var path=Path.Combine(options.ProfileDirectory!,"video-navigation.ass");
                    File.WriteAllText(path,"[Script Info]\nPlayResX: 384\nPlayResY: 288\n[Events]\nFormat: "+string.Join(',',AssDocument.EventFormat)+"\nDialogue: 0,0:00:00.20,0:00:00.80,Default,A,0001,0002,0003,fx,{\\future(x)\\distort(1,2,3,4,5,6,7,8)}日本語\nComment: 0,0:00:01.00,0:00:01.20,Default,B,0,0,0,,မြန်မာ\nDialogue: 0,0:00:01.40,0:00:01.80,Default,C,0,0,0,,last\n");
                    Require(model.OpenSubtitle(path),"Open navigation fixture.");_media=model.OpenMediaAsync(Path.Combine(options.VerificationMedia!,"av.avi"));return;
                case 1:
                    if(_media?.IsCompleted!=true){_stage--;return;}Require(await _media,"Native video navigation media must load.");await Invoke(CommandIds.ViewAudioVideo);
                    _rows=model.Events.ToArray();_source=model.ActiveEditor!.Document.Serialize();_document=model.ActiveDocumentId;
                    _frames=model.FrameTimes;_samples=model.WaveformSamples;_keys=model.Keyframes;_map=new(model.FrameTimes,24);
                    // Use a known sorted external key list; command fallback remains the
                    // video's EOF, including a native provider with no later cut.
                    var keys=Path.Combine(options.ProfileDirectory!,"navigation-keys.txt");File.WriteAllText(keys,"# keyframe format v1\nfps 0\n0\n4\n8\n");await Invoke("keyframe/open",keys);
                    var positionBox=window.FindControl<Border>("VideoPositionBox")!;
                    var offsetBox=window.FindControl<Border>("VideoOffsetBox")!;
                    await Seek(1);window.UpdateLayout();
                    Require(!model.IsCurrentVideoKeyframe&&!positionBox.Classes.Contains("keyframe"),"An ordinary frame must not highlight the time/frame readout.");
                    var normalBackground=positionBox.Background;var offsetBackground=offsetBox.Background;
                    await Seek(4);window.UpdateLayout();
                    Require(model.IsCurrentVideoKeyframe&&positionBox.Classes.Contains("keyframe")&&!Equals(normalBackground,positionBox.Background)&&Equals(offsetBackground,offsetBox.Background),"Only the time/frame readout highlights on an exact keyframe.");
                    await Seek(5);window.UpdateLayout();
                    Require(!model.IsCurrentVideoKeyframe&&!positionBox.Classes.Contains("keyframe")&&Equals(normalBackground,positionBox.Background),"The keyframe highlight clears on the next ordinary frame.");
                    await Seek(4);Press(Video,Key.Right,KeyModifiers.Shift);Require(model.CurrentFrame==8,"Actual Video Shift-Right reaches the strictly next keyframe.");
                    Press(Video,Key.Right,KeyModifiers.Shift);Require(model.CurrentFrame==model.FrameTimes.Count-1,"Next keyframe after the final cut reaches EOF.");
                    Press(Video,Key.Left,KeyModifiers.Shift);Require(model.CurrentFrame==8,"Actual Video Shift-Left chooses the preceding cut.");
                    Press(Grid,Key.Left,KeyModifiers.Shift);Require(model.CurrentFrame==4,"Grid Shift-Left uses its exact shipped context binding.");
                    await Invoke("keyframe/close");_keys=model.Keyframes;await Seek(1);
                    Press(Video,Key.Right,KeyModifiers.Alt);Require(model.CurrentFrame==Math.Min(11,model.FrameTimes.Count-1),"Alt-Right jumps the exact default ten frames.");
                    await Invoke("video/preferences/fast-step",3);await Seek(4);Press(Video,Key.Left,KeyModifiers.Alt);Require(model.CurrentFrame==1,"Alt-Left uses configured frame step.");
                    var wasAutoSeek=model.VideoAutoSeek;if(wasAutoSeek)await Invoke("video/autoseek");
                    await Seek(0);DoubleClickRow(0);Require(model.CurrentFrame==Start(0),"Double-clicking a subtitle row jumps to its first visible frame even with autoseek disabled.");
                    if(wasAutoSeek)await Invoke("video/autoseek");
                    await Seek(0);Press(Video,Key.Right,KeyModifiers.Control);Require(model.CurrentFrame==Start(0),"Ctrl-Right first reaches current subtitle START frame.");
                    Press(Video,Key.Right,KeyModifiers.Control);Require(model.CurrentFrame==End(0),"Next boundary uses END frame at the exact subtitle endpoint.");
                    Press(Video,Key.Right,KeyModifiers.Control);Require(ReferenceEquals(model.SelectedEvent,_rows[1])&&model.CurrentFrame==Start(1),"Next boundary changes to the next actual row including comments.");
                    Press(Video,Key.Left,KeyModifiers.Control);Require(ReferenceEquals(model.SelectedEvent,_rows[0])&&model.CurrentFrame==End(0),"Previous boundary changes to previous row END.");
                    Press(Video,Key.D1,KeyModifiers.Control);Require(model.CurrentFrame==Start(0),"Default Ctrl-1 seeks START frame.");
                    Press(Video,Key.D2,KeyModifiers.Control);Require(model.CurrentFrame==End(0),"Default Ctrl-2 seeks END frame rather than next frame at the endpoint.");
                    await Invoke("settings/hotkeys/set",new HotkeyChange(HotkeyContext.Default,"video/focus_seek",["F10"]));
                    Press(Grid,Key.F10);Require(window.FindControl<VideoFrameSlider>("VideoSeekBar")!.IsKeyboardFocusWithin,"Focus-seek enters the actual video slider.");
                    Press(window.FindControl<VideoFrameSlider>("VideoSeekBar")!,Key.F10);Require(Grid.IsKeyboardFocusWithin,"Focus-seek returns to the previously focused input.");
                    var timingSource=model.ActiveEditor!.Document.Serialize();var timingUndo=model.ActiveEditor.Undo.NextUndoName;
                    var timingLine=model.SelectedEvent!;var startText=timingLine.Start;var endText=timingLine.End;
                    var timeRadio=window.FindControl<RadioButton>("TimingByTime")!;
                    var frameRadio=window.FindControl<RadioButton>("TimingByFrame")!;
                    var startField=window.FindControl<TextBox>("LineStart")!;
                    var endField=window.FindControl<TextBox>("LineEnd")!;
                    var durationField=window.FindControl<TextBox>("LineDuration")!;
                    Require(frameRadio.IsEnabled&&frameRadio.IsEffectivelyVisible&&timeRadio.IsEffectivelyVisible,"Real time/frame controls must be available with loaded media.");
                    Press(frameRadio,Key.Space);
                    await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout,DispatcherPriority.Background);
                    var first=_map!.FrameAtMilliseconds(timingLine.StartMilliseconds!.Value,FrameTimeKind.Start);
                    var last=_map.FrameAtMilliseconds(timingLine.EndMilliseconds!.Value,FrameTimeKind.End);
                    Require(model.TimingByFrames&&frameRadio.IsChecked==true&&timeRadio.IsChecked==false&&
                        model.Draft!.TimingStart==first.ToString()&&startField.Text==first.ToString()&&
                        endField.Text==last.ToString()&&durationField.Text==Math.Max(0L,(long)last-first+1).ToString(),
                        $"Frame radio must project all actual VFR fields: mode={model.TimingByFrames}, checked={frameRadio.IsChecked}, draft={model.Draft?.TimingStart}, start={startField.Text}, end={endField.Text}, duration={durationField.Text}, expected={first}/{last}.");
                    Require(model.ActiveEditor.Document.Serialize()==timingSource&&model.ActiveEditor.Undo.NextUndoName==timingUndo&&model.Draft?.IsChanged==false,"Frame projection must not modify source, draft or undo.");
                    Press(timeRadio,Key.Space);
                    await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout,DispatcherPriority.Background);
                    Require(!model.TimingByFrames&&timeRadio.IsChecked==true&&frameRadio.IsChecked==false&&
                        startField.Text==startText&&endField.Text==endText&&model.Draft?.IsChanged==false&&
                        model.ActiveEditor.Document.Serialize()==timingSource&&model.ActiveEditor.Undo.NextUndoName==timingUndo,
                        $"Time radio restores exact ASS timing without mutation: {startField.Text}/{endField.Text}, expected {startText}/{endText}.");
                    var startReadout=window.FindControl<Button>("VideoStartOffset")!;var endReadout=window.FindControl<Button>("VideoEndOffset")!;
                    Require(startReadout.ContextMenu is not null&&endReadout.ContextMenu is not null,"Both relative timing readouts expose fade menus.");
                    Require(window.FindControl<TextBox>("ExactTime") is null,"Video toolbar must not contain a permanent seek input.");
                    var transport=window.FindControl<StackPanel>("VideoTransportButtons")!;
                    var actions=transport.GetVisualDescendants().OfType<Button>().ToArray();
                    foreach(var id in new[]{"video/play","video/play/line","video/stop","video/autoseek"})
                        AcceptanceUiContract.IconAction(actions.Single(b=>ReferenceEquals(b.Command,model.Actions[id])),id);
                    Require(actions.All(b=>!ReferenceEquals(b.Command,model.Actions["video/frame/previous"])&&!ReferenceEquals(b.Command,model.Actions["video/frame/next"])),"Video transport must not contain previous/next frame buttons.");
                    var utility=window.FindControl<StackPanel>("VideoUtilityButtons")!;
                    var motion=window.FindControl<Button>("VisualMotionTrack")!;
                    var visualLock=window.FindControl<Avalonia.Controls.Primitives.ToggleButton>("VideoVisualLock")!;
                    var speed=window.FindControl<ComboBox>("VideoPlaybackSpeed")!;
                    Require(utility.Children.SequenceEqual(new Control[]{motion,visualLock})&&Avalonia.Controls.Grid.GetColumn(utility)+1==Avalonia.Controls.Grid.GetColumn(speed),"Motion tracking and LOCK must be immediately left of playback speed.");
                    Require(ReferenceEquals(motion.Command,model.Actions["video/motion-track"])&&ReferenceEquals(visualLock.Command,model.Actions["video/visual/lock"]),"Video utility controls must invoke the real commands.");
                    var boundary=window.FindControl<StackPanel>("VideoBoundaryButtons")!;
                    var expectedBoundary=new[]{"timing/jump-start","time/snap/start_video","time/snap/end_video","timing/jump-end"};
                    Require(boundary.Children.OfType<Button>().Select(button=>button.Command).SequenceEqual(expectedBoundary.Select(id=>model.Actions[id])),
                        "Boundary actions must appear in go-start, set-start, set-end, go-end order.");
                    foreach(var button in boundary.Children.OfType<Button>()) Require(button.IsEffectivelyVisible && button.Bounds.Width>=24,
                        "All boundary buttons must remain visible in the actual video layout.");
                    var row=window.FindControl<Grid>("VideoPlaybackControls")!;
                    var aligned=new Control[]{transport,motion,visualLock,speed,window.FindControl<VideoZoomControl>("VideoZoom")!};
                    var center=aligned[0].TranslatePoint(new Point(0,aligned[0].Bounds.Height/2),row)!.Value.Y;
                    Require(aligned.All(control=>Math.Abs(control.TranslatePoint(new Point(0,control.Bounds.Height/2),row)!.Value.Y-center)<=1),"Video controls must share a vertical center.");
                    _frame=model.CurrentFrame;Press(Video,Key.G,KeyModifiers.Control);return;
                case 2:
                    var jump=window.OwnedWindows.OfType<VideoJumpWindow>().Single();var input=jump.FindControl<TextBox>("JumpFrame")!;
                    Require(input.IsKeyboardFocusWithin&&input.Text==_frame.ToString(),"Actual jump dialog initially focuses and selects current frame.");
                    input.Text="invalid";Press(jump.FindControl<Button>("JumpConfirm")!,Key.Enter);
                    Require(window.OwnedWindows.Contains(jump)&&model.CurrentFrame==_frame,"Invalid jump input cannot close the dialog or seek.");
                    input.Text="2";Require(jump.FindControl<TextBox>("JumpTime")!.Text==AssTime.Format((long)Math.Round(model.FrameTimes[2]*1000)),"Frame input updates VFR time display.");
                    Require(input.Focus()&&input.IsKeyboardFocusWithin,"The actual jump input must own focus before IME composition starts.");
                    var presenter=input.GetVisualDescendants().OfType<TextPresenter>().First();presenter.PreeditText="日本";Press(input,Key.Enter);
                    Require(presenter.PreeditText=="日本","Jump Enter preserves active IME composition.");presenter.PreeditText=null;
                    Require(window.OwnedWindows.Contains(jump),"IME Enter cannot accept the jump dialog.");
                    Press(jump.FindControl<Button>("JumpConfirm")!,Key.Enter);return;
                case 3:
                    Require(!window.OwnedWindows.OfType<VideoJumpWindow>().Any()&&model.CurrentFrame==2&&window.FindControl<VideoFrameSlider>("VideoSeekBar")!.IsKeyboardFocusWithin,"Accepted jump seeks exact frame and restores slider focus.");
                    Press(Video,Key.G,KeyModifiers.Control);return;
                case 4:
                    var cancel=window.OwnedWindows.OfType<VideoJumpWindow>().Single();cancel.FindControl<TextBox>("JumpTime")!.Text="0:00:00.50";
                    Require(cancel.FindControl<TextBox>("JumpFrame")!.Text==_map!.FrameAtMilliseconds(500).ToString(),"Time input updates exact VFR frame index.");
                    Press(cancel.FindControl<Button>("JumpCancel")!,Key.Enter);return;
                case 5:
                    Require(model.CurrentFrame==2&&!window.OwnedWindows.OfType<VideoJumpWindow>().Any(),"Canceled jump preserves current frame.");
                    // Start/stop happen in the same input turn, before an audio device
                    // opens. This proves routing/range without claiming audible output.
                    Press(Video,Key.Space);Require(model.IsPlaying&&model.Actions["video/play"].IsChecked&&window.FindControl<MenuItem>("VideoPlayMenu")!.IsChecked,"Real Video Space publishes shared play/menu state.");
                    Press(Video,Key.Escape);Require(!model.IsPlaying&&!model.Actions["video/play"].IsChecked,"Video Escape stops central AV playback.");
                    await Invoke("time/lead/out");var range=model.PrimaryAudioRange!.Value;
                    var expected=FrameNavigation.LineRange(_map!,model.FrameTimes,range.StartMilliseconds,range.EndMilliseconds,model.VideoDurationSeconds)!.Value;
                    Press(window.FindControl<TextBox>("VideoPosition")!,Key.Space,KeyModifiers.Shift);
                    Require(!model.IsPlaying,"Space typing in a focused Video text input must not invoke play-line.");
                    Press(Video,Key.Space,KeyModifiers.Shift);Require(model.IsPlaying&&model.ActiveVideoPlaybackEndSeconds==expected.End&&Math.Abs(model.CurrentTimeSeconds-expected.Start)<.000001,"Real Video Shift-Space play-line starts at the pending primary START frame.");
                    var playingLine=model.SelectedEvent;var playbackEnd=model.ActiveVideoPlaybackEndSeconds;
                    model.SelectedEvent=_rows.First(row=>!ReferenceEquals(row,playingLine));
                    Require(model.IsPlaying&&model.ActiveVideoPlaybackEndSeconds==playbackEnd&&!model.HasPendingAudioTiming,"Changing selected rows during line playback retains the captured endpoint but discards pending timing.");
                    model.SelectedEvent=playingLine;Require(model.IsPlaying&&model.ActiveVideoPlaybackEndSeconds==playbackEnd,"Returning to the played row must not interrupt playback.");
                    Press(Video,Key.Escape);Require(model.ActiveEditor!.Document.Serialize()==_source,"Play-line and Stop preserve source/undo.");
                    await Invoke("time/lead/out");
                    Require(!await model.Registry.InvokeAsync("video/jump",new(Guid.NewGuid()),new VideoJumpRequest(Frame:10)),"Foreign-document seek is rejected.");
                    using(var c=new CancellationTokenSource()){c.Cancel();Require(!await model.Registry.InvokeAsync("video/jump",new(_document),new VideoJumpRequest(Frame:10),c.Token),"Canceled jump is rejected before changing frame.");}
                    Require(ReferenceEquals(_frames,model.FrameTimes)&&ReferenceEquals(_samples,model.WaveformSamples)&&ReferenceEquals(_keys,model.Keyframes)&&!model.ActiveEditor.Undo.CanUndo,"Navigation retains actual providers/timeline/history.");
                    Require(StartupDiagnostics.BindingWarningCount==0&&StartupDiagnostics.FrameworkErrorCount==0,"Navigation must not introduce native binding/layout errors.");
                    var shortMap=Path.Combine(options.ProfileDirectory!,"short-video.txt");
                    File.WriteAllText(shortMap,"# timecode format v2\n"+string.Join('\n',Enumerable.Range(0,10).Select(i=>i*100))+"\n");await Invoke("timecode/open",shortMap);
                    Require(model.VideoDurationSeconds<model.MediaDurationSeconds,"Video EOF stays independent of the longer audio timeline.");
                    Press(Video,Key.Space);Require(model.ActiveVideoPlaybackEndSeconds==model.VideoDurationSeconds,"Full video play captures video EOF rather than combined duration.");Press(Video,Key.Escape);
                    Press(Video,Key.Space,KeyModifiers.Shift);Require(model.ActiveVideoPlaybackEndSeconds==model.VideoDurationSeconds,"Play-line clips its final frame span to video EOF.");Press(Video,Key.Escape);
                    var longMap=Path.Combine(options.ProfileDirectory!,"long-video.txt");
                    File.WriteAllText(longMap,"# timecode format v2\n"+string.Join('\n',Enumerable.Range(0,10).Select(i=>i*400))+"\n");await Invoke("timecode/open",longMap);await Seek(8);
                    Require(model.CurrentTimeSeconds>2&&model.VideoDurationSeconds>model.CurrentTimeSeconds,"The deterministic tail begins after this fixture's audio EOF without opening an output device.");
                    var audioDisplay=window.FindControl<AudioWaveformControl>("AudioDisplay")!;
                    model.AudioWindowSeconds=.5;audioDisplay.ViewportStart=0;_audioViewportBeforeVideo=audioDisplay.ViewportStart;
                    Press(Video,Key.Space);Require(model.IsPlaying&&model.ActiveVideoPlaybackEndSeconds==model.VideoDurationSeconds,"Real tail playback begins at the loaded video frame.");return;
                case 6:
                    if(model.CurrentTimeSeconds<=3.3){Require(++_waiting<30,"Video clock must advance after audio EOF.");_stage--;return;}
                    Require(model.IsPlaying&&model.CurrentTimeSeconds>=3.3,"Audio EOF must not immediately stop video or rewind the clock.");
                    Require(window.FindControl<AudioWaveformControl>("AudioDisplay")!.ViewportStart==_audioViewportBeforeVideo,"Video playback must not pan the waveform.");_waiting=0;return;
                case 7:
                    if(model.IsPlaying){Require(++_waiting<40,"Tail playback must stop at video EOF.");_stage--;return;}
                    Require(Math.Abs(model.CurrentTimeSeconds-model.VideoDurationSeconds)<.000001&&model.ActiveVideoPlaybackEndSeconds is null,"The same central clock stops at the exact video endpoint.");
                    await Invoke("timecode/close");Require(ReferenceEquals(_frames,model.FrameTimes)&&ReferenceEquals(_samples,model.WaveformSamples)&&ReferenceEquals(_keys,model.Keyframes)&&model.ActiveEditor!.Document.Serialize()==_source&&!model.ActiveEditor.Undo.CanUndo,"EOF tests retain native providers and lossless source/undo.");
                    _timer.Stop();options.FinishVerification("PASS: separate real-window Video navigation acceptance; actual Video/Grid keyframe routing and EOF fallback; configured frame-based Alt steps; exact START/END subtitle boundary traversal including comment rows; Ctrl-1/Ctrl-2; seek-focus return; Ctrl-G real frame/time dialog synchronization, invalid/cancel and IME Enter isolation; Video Space/Escape shared playback state; Video Shift-Space pending-aware frame-bounded play-line; video EOF independent of longer audio; real clock continuation and bounded stop when started after audio EOF without opening an output device; foreign/canceled requests; native providers/frame-map/source/undo retention. Audible output and hardware playback latency remain manual QA.\n");StartupDiagnostics.Complete();desktop.Shutdown(0);return;
            }
        }
        catch(Exception exception){_timer.Stop();Program.Fatal("Packaged Video navigation acceptance at stage "+(_stage-1),exception);desktop.Shutdown(1);}
        finally{_ticking=false;}
    }
    private int Start(int row)=>Math.Clamp(_map!.FrameAtMilliseconds(_rows[row].StartMilliseconds!.Value,FrameTimeKind.Start),0,model.FrameTimes.Count-1);
    private int End(int row)=>Math.Clamp(_map!.FrameAtMilliseconds(_rows[row].EndMilliseconds!.Value,FrameTimeKind.End),0,model.FrameTimes.Count-1);
    private async Task Seek(int frame)=>await Invoke("video/seek/frame",frame);
    private async Task Invoke(string id,object? parameter=null)=>Require(await model.Registry.InvokeAsync(id,new(model.ActiveDocumentId),parameter),"Video navigation preparation: "+id);
    private void DoubleClickRow(int index)
    {
        var list=(ListBox)Grid;var row=list.ContainerFromIndex(index) as Control;
        Require(row is {Bounds.Height:>0},"The clicked subtitle row must be realized.");
        var top=TopLevel.GetTopLevel(row!)!;var point=row!.TranslatePoint(new Point(10,10),top)!.Value;
        var pointer=new Pointer(837,PointerType.Mouse,true);
        row.RaiseEvent(new PointerPressedEventArgs(row,pointer,top,point,0,new(RawInputModifiers.LeftMouseButton,PointerUpdateKind.LeftButtonPressed),KeyModifiers.None,2));
    }
    private double _audioViewportBeforeVideo;
    private static void Press(Control control,Key key,KeyModifiers modifiers=KeyModifiers.None)
    {
        if(control is ListBox list)
        {
            var row=list.ContainerFromIndex(Math.Max(0,list.SelectedIndex)) as Control;
            Require(row is {Bounds.Height:>0},"A realized interactive subtitle row must exist before keyboard input.");control=row!;
        }
        (TopLevel.GetTopLevel(control) as Window)?.Activate();Require(control.Focus()&&control.IsKeyboardFocusWithin,"Actual navigation control must own focus: "+control.Name);control.RaiseEvent(new KeyEventArgs{RoutedEvent=InputElement.KeyDownEvent,Source=control,Key=key,KeyModifiers=modifiers});
        if(key==Key.Space&&control is Button)
            control.RaiseEvent(new KeyEventArgs{RoutedEvent=InputElement.KeyUpEvent,Source=control,Key=key,KeyModifiers=modifiers});
    }
    private static void Require(bool condition,string message){if(!condition)throw new InvalidOperationException(message);}
}
