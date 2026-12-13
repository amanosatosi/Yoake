using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Media.TextFormatting;
using Avalonia.Styling;
using Avalonia.VisualTree;
using Yoake.Core.Commands;
using Yoake.Core.Logging;
using Yoake.Core.Settings;
using Yoake.Core.Subtitles;
using Yoake.UI;
using Yoake.UI.Controls;
using Yoake.UI.ViewModels;

namespace Yoake.App;

// Runs against the shipping controls after they are opened. DIP geometry is
// checked at two window widths; 96/120/144/192-DPI captures aid visual review.
// Raster captures do not simulate Windows monitor-DPI transitions or real IME.
internal sealed class AuthoringUiVerification(MainWindow window, MainWindowViewModel model, StylesWindow styles, string report, string? mediaFixtures)
{
    private int _stage;
    private int _lastLoggedStage=-1;
    private VisualUiVerification? _visual;
    private AuthoringInputVerification? _input;
    private MotionInputVerification? _motionInput;
    private long _previewRevision;
    private double _normalEditorWidth;
    private double _audioHeight;
    private AssStyle? _first, _second;
    private AssColorDialog? _colors;
    private Task<bool>? _mediaLoading;
    private Task<bool>? _chatEditing;
    private long _chatWaitStarted;
    private AssEvent? _chatLine;
    private const string ChatSource = @"{\chatmode2\msgtitle(Preview)\t(0,500,\msgtitlec&H123456&)}|Aki:\Nおはよう||May:\Nမင်္ဂလာပါ|";
    private long _draftRevision;
    private byte[]? _beforeDraft;
    private string? _committedText;
    private Guid _originalTab;
    private const string Sample = @"{\fad(200,200)\bord3\1c&HFFFFFF&\3c&H000000&}<仮|かり>の糸\N{\k20}こ{\k15}れ{\k30}は{\1grd(0,&HFF0000&,&H0000FF&)}テスト
{\bord2\t(0,500,\bord6\1c&H00FFFF&)}Text\hမြန်မာ é 👩‍👩‍👧‍👦
{\fnArial\future(opaque)\p1}m 0 0 l 20 0 20 20{\p0}";

    public bool Tick()
    {
        var text=window.FindControl<AssTextBox>("SubtitleText")!;
        var loggedStage=Math.Min(_stage,28);
        if(loggedStage!=_lastLoggedStage)
        {
            _lastLoggedStage=loggedStage;
            StartupDiagnostics.Checkpoint($"Authoring acceptance stage {loggedStage}: preview requested {styles.Preview.RequestedRevision}, displayed {styles.Preview.DisplayedRevision}");
        }
        switch(_stage++)
        {
            case 0:
                foreach(var gridSample in new[]{"日本語", "မြန်မာ", "Latin é", "العربية", "👩‍👩‍👧‍👦"})
                {var line=model.ActiveEditor!.Insert(null,false);model.ActiveEditor.SetField(line,"Text",gridSample,"Mixed-script UI fixture");}
                model.ActiveEditor!.ToggleComment([model.Events.Last()]);
                // A non-current row must reveal all optional columns, even when
                // the active editing line has default metadata.
                var metadataRow=model.Events.Last();
                model.ActiveEditor.SetField(model.Events[1],"Name","Dialogue actor","Actor dropdown fixture");
                foreach(var (field,value) in new[]{("Layer","2"),("Name","Grid actor"),("Effect","grid-fx"),("MarginL","12"),("MarginR","34"),("MarginV","56")})
                    model.ActiveEditor.SetField(metadataRow,field,value,"Grid column fixture");
                window.RequestedThemeVariant=styles.RequestedThemeVariant=ThemeVariant.Dark;
                text.SetCurrentValue(TextBox.TextProperty,Sample);
                Invoke(model.Registry,CommandIds.EditCommit);
                text.CaretIndex=text.SelectionStart=text.SelectionEnd=Sample.Length;
                return false;
            case 1:
                if(!VerifyStyleSplitterDrags()){_stage--;return false;}
                Capture(styles,"styles-dark-normal",1);
                CheckGrid();CheckMetadataDropDowns();CheckNavigation(text);CheckStylePaneLayout();CheckStandardStyleVisibility();CheckChrome();
                Capture(window,"editor-default-1440x900",1);
                CheckDefaultWorkspace();
                foreach(var scale in new[]{1d,1.25,1.5,2})Capture(window,$"editor-dark-{scale*100:0}",scale);
                CheckMainFields();CheckSyntax(text);CheckLayerAndCommentControls();
                var font=Named<FontPicker>(styles,"StyleFont");Require(font.InstalledFamilies.Count>0,"Installed font browser must load actual families.");font.OpenBrowser();Require(font.IsBrowserOpen,"Font dropdown must open immediately without requiring a typed search.");
                var restoreMetadata=model.Events.Last();
                model.ActiveEditor!.SetField(model.Events[1],"Name","","Restore actor dropdown fixture");
                foreach(var (field,value) in new[]{("Layer","0"),("Name",""),("Effect",""),("MarginL","0"),("MarginR","0"),("MarginV","0")})
                    model.ActiveEditor!.SetField(restoreMetadata,field,value,"Restore grid fixture");
                _normalEditorWidth=window.FindControl<Grid>("EventEditorRegion")!.Bounds.Width;
                window.RequestedThemeVariant=styles.RequestedThemeVariant=ThemeVariant.Light;
                return false;
            case 2:
                _input??=new(window,model,Capture);if(!_input.Tick()){_stage--;return false;}
                Named<FontPicker>(styles,"StyleFont").CloseBrowser();
                GridLayoutVerification.Verify(window,model.Events);
                Capture(window,"editor-light-normal",1);Capture(styles,"styles-light-normal",1);CheckSyntax(text);
                window.Width=1040;window.Height=760;styles.Width=940;styles.Height=650;
                // Hosted Windows may constrain both requested window sizes to
                // its work area. Also narrow the real splitter pane so reflow
                // is exercised even on that desktop, without a fake window.
                var workspace=window.FindControl<Grid>("UpperWorkspace")!;
                workspace.ColumnDefinitions[0].Width=new GridLength(1,GridUnitType.Star);
                workspace.ColumnDefinitions[2].Width=new GridLength(480);
                return false;
            case 3:
                if(!VerifyStyleSplitterDrags()){_stage--;return false;}
                Capture(window,"editor-light-narrow",1);Capture(styles,"styles-light-narrow",1);CheckMainFields();CheckStylePaneLayout();CheckStandardStyleVisibility();CheckStyleFields();
                Require(window.FindControl<Grid>("EventEditorRegion")!.Bounds.Width<_normalEditorWidth-50,"Responsive verification must exercise a genuinely narrower editor pane.");
                window.RequestedThemeVariant=styles.RequestedThemeVariant=ThemeVariant.Dark;
                return false;
            case 4:
                CheckMainFields();Capture(window,"editor-dark-narrow",1);
                PrepareStyleSwitching();
                return false; // Newly selected library controls need a real layout pass.
            case 5:
                Named<FontPicker>(styles,"StyleFont").GetVisualDescendants().OfType<AutoCompleteBox>().Single().SetCurrentValue(AutoCompleteBox.TextProperty,"Missing 日本 字体");
                FocusSelectedStyle("ScriptStyles");
                return false;
            case 6:
                Require(Named<FontPicker>(styles,"StyleFont").FontName==_first!.Get("Fontname"),"Returning to the already selected script row must activate its inline draft.");
                FocusSelectedStyle("LibraryStyles");
                return false;
            case 7:
                Require(Named<FontPicker>(styles,"StyleFont").FontName=="Missing 日本 字体","Returning to the already selected library row must retain its committed draft.");
                FinishStyleSwitching();
                var sample=Named<TextBox>(styles,"PreviewSample");
                sample.SetCurrentValue(TextBox.TextProperty,"obsolete preview");
                styles.Preview.Clear();
                Require(!styles.Preview.HasFrame&&!styles.Preview.HasCurrentFrame,"Clearing a style selection must remove its old preview.");
                sample.SetCurrentValue(TextBox.TextProperty,@"Yoake 0123\N日本語 テスト\Nမြန်မာ");
                _previewRevision=styles.Preview.RequestedRevision;
                return false;
            case 8:
                Require(window.FindControl<ComboBox>("LineStyle")!.SelectedItem as string==model.Draft!.Style,"Style rename must refresh and select the current style in the main editor.");
                _colors=new AssColorDialog(new AssColor(255,128,192,128),Path.Combine(Path.GetDirectoryName(report)!,"recent-colors.txt")){RequestedThemeVariant=ThemeVariant.Dark};_colors.Show(window);return false;
            case 9:
                Require(_colors is not null,"Canonical color dialog must open.");
                Require(Named<ColorSpectrum>(_colors!,"ColorSpectrum").Bounds.Width>=256&&Named<ColorSpectrum>(_colors!,"ColorSpectrum").Bounds.Height>=256,"Canonical picker must realize a full 2D spectrum.");
                Require(Named<ColorStrip>(_colors!,"ColorHue").Bounds.Height>=256&&Named<ColorStrip>(_colors!,"ColorTransparency").Bounds.Height>=256,"Hue/alpha use dedicated thin-selector strips.");
                Require(!_colors!.GetVisualDescendants().OfType<Slider>().Any(),"Color strips must not contain Fluent slider thumbs.");
                Require(Named<ScreenColorDropper>(_colors!,"ScreenMagnifier").Bounds.Width>=56,"Desktop sampling must have a 7x7 live magnifier.");
                ColorInputVerification.Run(_colors!,Capture);
                Require(Named<StackPanel>(_colors!,"RecentColors").Bounds.Height>0,"Recent colors must have a separate visible area.");Capture(_colors!,"color-picker-dark",1);_colors!.RequestedThemeVariant=ThemeVariant.Light;return false;
            case 10:
                Capture(_colors!,"color-picker-light",1);_colors!.Close();return false;
            case 11:
                Require(mediaFixtures is not null,"Packaged authoring verification requires deterministic media fixtures.");
                AcceptanceUiContract.SetMediaFixtureLayout(model.ActiveEditor!);
                _mediaLoading=model.OpenMediaAsync(Path.Combine(mediaFixtures!,"av.avi"));return false;
            case 12:
                if(!_mediaLoading!.IsCompleted){_stage--;return false;}
                Require(_mediaLoading.Result&&model.VideoFrame is not null,"Real video must load into MainWindow.");
                if(model.WaveformSamples is not {Count:>100}){_stage--;return false;}
                Require(model.ViewMode==WorkspaceViewMode.AudioVideo&&model.ShowAudio&&model.ShowVideo,
                    "Opening combined media must automatically show video and audio.");
                CheckMainFields();
                model.AudioWindowSeconds=2;
                window.FindControl<AudioWaveformControl>("AudioDisplay")!.ViewportStart=0;
                Require(model.FrameTimes.Count==10&&model.Keyframes.Count>0,"FFMS2 must supply actual frame/keyframe metadata.");
                var slider=window.FindControl<VideoFrameSlider>("VideoSeekBar")!;
                Capture(slider,"video-keyframe-ruler",2);
                Require(slider.RenderedKeyframeMarks>0,"Keyframe metadata must reach actual ruler drawing.");
                var snap=slider.FrameAt(slider.Bounds.Width*0.55,true);
                Require(model.Keyframes.Contains(snap),"Shift-click coordinates must snap to an actual FFMS2 keyframe.");
                _committedText=model.SelectedEvent!.Text;_beforeDraft=FramePixels();
                foreach(var value in new[]{"L","Live","{\\an5}Live draft 日本語"})text.SetCurrentValue(TextBox.TextProperty,value);
                _draftRevision=model.PreviewRevision;
                Require(model.SelectedEvent.Text==_committedText&&model.Draft!.IsChanged,"Typing must leave permanent text unchanged before idle commit.");return false;
            case 13:
                if(model.DisplayedPreviewRevision<_draftRevision){_stage--;return false;}
                Require(model.DisplayedPreviewRevision==model.PreviewRevision,"Displayed preview must reflect the latest draft revision.");
                Require(model.Draft!.IsChanged&&model.SelectedEvent!.Text==_committedText,"Mangetsu must show the draft before idle commit.");
                Require(!_beforeDraft!.AsSpan().SequenceEqual(FramePixels()),"Live draft must change actual composited video pixels.");
                Capture(window,"editor-live-draft",1);Invoke(model.Registry,CommandIds.EditCancel);
                Require(model.SelectedEvent!.Text==_committedText&&!model.Draft!.IsChanged,"Escape must revert the entire pending edit burst.");
                window.Width=1440;window.Height=900;
                var defaultWorkspace=window.FindControl<Grid>("UpperWorkspace")!;
                defaultWorkspace.ColumnDefinitions[0].Width=new GridLength(6,GridUnitType.Star);
                defaultWorkspace.ColumnDefinitions[2].Width=new GridLength(7,GridUnitType.Star);
                _visual=new(window,model,Capture,FramePixels);return false;
            case 14:
                if(!_visual!.Tick()){_stage--;return false;}
                // Give the real sash room beyond its minimum in the narrow window.
                var workspaceRoot=(Grid)window.FindControl<Grid>("UpperWorkspace")!.Parent!;
                workspaceRoot.RowDefinitions[2].Height=new GridLength(4,GridUnitType.Star);
                workspaceRoot.RowDefinitions[4].Height=new GridLength(1,GridUnitType.Star);
                _mediaLoading=model.OpenMediaAsync(Path.Combine(mediaFixtures!,"audio.wav"));return false;
            case 15:
                if(!_mediaLoading!.IsCompleted){_stage--;return false;}
                Require(_mediaLoading.Result&&model.WaveformSamples is {Count:>100},"Real audio must generate the signed waveform.");
                Require(model.VideoFrame is null&&model.FrameTimes.Count==0,"Replacing video with audio must clear the old video presentation.");
                Require(model.WaveformSamples!.Envelopes.Min(p=>p.Minimum)<-0.1&&model.WaveformSamples.Envelopes.Max(p=>p.Maximum)>0.1,"Audio fixture must produce both signed extrema.");
                var audio=window.FindControl<AudioWaveformControl>("AudioDisplay")!;model.AudioWindowSeconds=2;audio.ViewportStart=0;
                var originalStart=model.SelectedEvent!.Start;var originalEnd=model.SelectedEvent.End;
                Require(model.BeginGesture("Audio Escape verification"),"Audio timing gesture must begin.");model.UpdateTimingGesture(2,.1);
                audio.RaiseEvent(new KeyEventArgs{RoutedEvent=InputElement.KeyDownEvent,Source=audio,Key=Key.Escape,KeyModifiers=KeyModifiers.Shift});
                Require(!model.HasGesture&&model.SelectedEvent.Start==originalStart&&model.SelectedEvent.End==originalEnd,"Escape must cancel audio timing even while Shift is held.");
                var pane=window.FindControl<Grid>("TemporalTextColumn")!;var heightBefore=pane.RowDefinitions[0].ActualHeight;
                var timeControl=window.FindControl<Slider>("AudioHorizontalZoom")!;var amplitudeControl=window.FindControl<Slider>("AudioIntensity")!;var volumeControl=window.FindControl<Slider>("AudioVolume")!;
                model.AudioVolumeLinked=false;var gain=model.PlaybackVolume;var intensity=model.AudioIntensity;
                timeControl.Value+=5;Require(Math.Abs(audio.VisibleSeconds-model.AudioWindowSeconds)<.001&&model.PlaybackVolume==gain&&model.AudioIntensity==intensity,"Time slider must change horizontal span only.");
                var span=audio.VisibleSeconds;amplitudeControl.Value=60;
                Require(audio.VisibleSeconds==span&&model.PlaybackVolume==gain&&Math.Abs(model.AudioAmplitude-60)<.00001,"Amp slider must change visual amplitude only.");
                volumeControl.Value=.35;Require(model.PlaybackVolume==.35&&audio.VisibleSeconds==span&&Math.Abs(model.AudioAmplitude-60)<.00001,"Vol slider must change playback gain only.");
                Require(pane.RowDefinitions[0].ActualHeight==heightBefore,"Time/Amp/Vol must never resize the audio pane.");
                var mode=window.FindControl<ComboBox>("AudioMode")!;mode.SelectedIndex=1;
                Require(audio.Spectrogram,"Spectrogram selection must reach the visualizer.");
                var spectralSpan=audio.VisibleSeconds;var pannerMode=window.FindControl<Avalonia.Controls.Primitives.ScrollBar>("AudioPanner")!;
                model.AudioWindowSeconds=1;pannerMode.Value=.25;
                Require(Math.Abs(audio.ViewportStart-.25)<.001&&pannerMode.ViewportSize==audio.VisibleSeconds,"Spectrogram panner page must reflect its viewport and pan independently.");mode.SelectedIndex=0;
                Require(!audio.Spectrogram,"Waveform selection must restore the same shared viewport.");
                var volume=model.PlaybackVolume;model.AudioVolumeLinked=false;model.AudioAmplitude=60;
                Require(model.PlaybackVolume==volume,"Unlinked display amplitude must not change playback volume.");
                model.AudioVolumeLinked=true;model.AudioAmplitude=75;
                Require(Math.Abs(model.PlaybackVolume-.75)<.0001&&!window.FindControl<Slider>("AudioVolume")!.IsEnabled,"Linked amplitude must update volume and disable its slider.");
                model.AudioVolumeLinked=false;model.AudioWindowSeconds=1;
                Require(Math.Abs(audio.VisibleSeconds-1)<.001,"Continuous zoom must update the real waveform viewport.");
                var panner=window.FindControl<Avalonia.Controls.Primitives.ScrollBar>("AudioPanner")!;panner.Value=.5;
                Require(Math.Abs(audio.ViewportStart-.5)<.001&&Math.Abs(audio.VisibleSeconds-1)<.001,"Panner must change only viewport start.");
                var sash=window.FindControl<GridSplitter>("AudioSplitter")!;_audioHeight=window.FindControl<Grid>("TemporalTextColumn")!.RowDefinitions[0].ActualHeight;
                sash.Focus();sash.RaiseEvent(new KeyEventArgs{RoutedEvent=InputElement.KeyDownEvent,Source=sash,Key=Key.Down});
                return false;
            case 16:
                var splitter=window.FindControl<GridSplitter>("AudioSplitter")!;
                splitter.RaiseEvent(new KeyEventArgs{RoutedEvent=InputElement.KeyUpEvent,Source=splitter,Key=Key.Down});
                Require(model.AudioDisplayHeight>_audioHeight,"The real audio sash must resize and persist panel height.");
                AudioInputVerification.Run(window,model);
                Capture(window,"editor-signed-waveform",1);
                _originalTab=model.Tabs.Single(t=>t.IsActive).Id;
                Require(model.OpenSubtitle(Path.Combine(mediaFixtures!,"large.ass")),"Large multilingual ASS fixture must open.");return false;
            case 17:
                CheckVirtualizedGrid();model.SelectedEvent=model.Events[^1];return false;
            case 18:
                CheckVirtualizedGrid();Require(window.FindControl<ListBox>("SubtitleRows")!.GetVisualDescendants().OfType<ListBoxItem>().Any(r=>ReferenceEquals(r.DataContext,model.Events[^1])),"Scrolling to the last of 20,000 rows must realize that row.");
                model.SelectedEvent=model.Events[10000];return false;
            case 19:
                CheckVirtualizedGrid();Capture(window,"editor-large-mixed-script",1);
                var activate=model.Registry.InvokeAsync(CommandIds.WorkspaceActivateTab,new(),_originalTab);Require(activate.IsCompletedSuccessfully&&activate.Result,"Return to original editing tab after virtualization probe.");return false;
            case 20:
                _motionInput ??= new(window, model, mediaFixtures!, Capture);
                if (!_motionInput.Tick()) { _stage--; return false; }
                var restore=model.Registry.InvokeAsync(CommandIds.WorkspaceActivateTab,new(),_originalTab);
                Require(restore.IsCompletedSuccessfully&&restore.Result,"Restore the original document after tracking verification.");return false;
            case 21:
                _chatLine=model.Events.First(line=>!line.IsComment);
                model.SelectedEvent=_chatLine;
                Require(ReferenceEquals(model.SelectedEvent,_chatLine)&&model.Draft is not null,"Chat fixture must select an editable dialogue.");
                model.Draft!.Text=ChatSource;
                Require(model.CommitDraft()&&_chatLine.Text==ChatSource,"Chat fixture must commit through the active draft.");
                OpenChatEditor();return false;
            case 22:
            {
                var dialog=window.OwnedWindows.SingleOrDefault(owned=>owned.Name=="MangetsuChatStyle");
                if(dialog is not {IsVisible:true})return WaitForChat("open chat style window",opening:true);
                Require(dialog.FindControl<Control>("ChatPhonePreview") is {Bounds.Height:>=240},"Chat editor needs a usable phone preview.");
                var surface=dialog.FindControl<ComboBox>("ChatSurface")!;
                surface.SelectedItem="Right bubble";
                var color=dialog.FindControl<Button>("ChatColor")!;
                Require(color.Content is Grid,"Chat color must be a swatch, not a text button.");
                Require(dialog.FindControl<Button>("ChatBorderColor")!.IsEffectivelyVisible&&dialog.FindControl<Button>("ChatOutlineColor")!.IsEffectivelyVisible,
                    "A selected bubble must expose border and text outline swatches directly.");
                Require(dialog.FindControl<NumericUpDown>("ChatBorderWidth")!.IsEffectivelyVisible&&dialog.FindControl<NumericUpDown>("ChatOutlineWidth")!.IsEffectivelyVisible,
                    "Independent border and outline widths must be accessible without changing the selected bubble.");
                Capture(dialog,"mangetsu-chat-style",1);
                PressChatButton(dialog,"ChatOk");_chatWaitStarted=Environment.TickCount64;return false;
            }
            case 23:
                if(!_chatEditing!.IsCompleted)return WaitForChat("complete chat style command");
                Require(_chatEditing.Result&&_chatLine!.Text==ChatSource,"Closing unchanged must preserve every source byte.");
                OpenChatEditor();return false;
            case 24:
            {
                var dialog=window.OwnedWindows.SingleOrDefault(owned=>owned.Name=="MangetsuChatStyle");
                if(dialog is not {IsVisible:true})return WaitForChat("open chat style window",opening:true);
                dialog.FindControl<ComboBox>("ChatSurface")!.SelectedItem="Right message";
                PressChatButton(dialog,"ChatColor");_chatWaitStarted=Environment.TickCount64;return false;
            }
            case 25:
            {
                var dialog=window.OwnedWindows.SingleOrDefault(owned=>owned.Name=="MangetsuChatStyle");
                var picker=dialog?.OwnedWindows.OfType<AssColorDialog>().SingleOrDefault();
                if(picker is not {IsVisible:true})return WaitForChat("open nested chat color picker",opening:true);
                var hex=picker.GetVisualDescendants().OfType<TextBox>().Single(input=>input.Name=="HtmlHex");
                hex.Text="#D23861";
                Require(picker.SelectedColor==new AssColor(210,56,97,0),"Nested chat picker must update the actual selected color.");
                var ok=picker.GetVisualDescendants().OfType<Button>().Single(button=>button.IsDefault&&button.Content is "OK");
                Require(ok.Command?.CanExecute(null)==true,"Nested picker must allow accepting valid color.");
                ok.Command!.Execute(ok.CommandParameter);_chatWaitStarted=Environment.TickCount64;return false;
            }
            case 26:
            {
                var dialog=window.OwnedWindows.SingleOrDefault(owned=>owned.Name=="MangetsuChatStyle");
                if(dialog is not {IsVisible:true}||dialog.OwnedWindows.OfType<AssColorDialog>().Any(picker=>picker.IsVisible))return WaitForChat("close nested color picker and return to chat",opening:true);
                var swatch=dialog.FindControl<Button>("ChatColor")!;
                var paint=(Grid)swatch.Content!;
                Require(paint.Children.OfType<Border>().Single().Background is ISolidColorBrush brush&&brush.Color==Color.FromRgb(210,56,97),"Accepted nested picker color must reach the chat swatch.");
                Require(_chatLine!.Text==ChatSource,"Accepting a nested color must update the swatch without applying the subtitle.");
                dialog.FindControl<ComboBox>("ChatSurface")!.SelectedItem="Right bubble";
                dialog.FindControl<NumericUpDown>("ChatBorderWidth")!.Value=3;
                dialog.FindControl<NumericUpDown>("ChatOutlineWidth")!.Value=2;
                dialog.FindControl<ComboBox>("ChatSurface")!.SelectedItem="Read receipt";
                dialog.FindControl<ComboBox>("ChatReceipt")!.SelectedIndex=2;
                dialog.FindControl<NumericUpDown>("ChatReadDelay")!.Value=750;
                Require(_chatLine!.Text==ChatSource,"The phone preview must keep pending edits local.");
                PressChatButton(dialog,"ChatApply");
                Require(_chatLine.Text.Contains(@"\readmark2\readtime750",StringComparison.Ordinal),"Apply must emit the actual Mangetsu receipt syntax.");
                var chat=AssChatStyle.Read(_chatLine.Text,AssChatStyle.Defaults());
                Require(chat.Right.BorderWidth==3&&chat.Right.OutlineWidth==2&&chat.Right.Background==AssChatStyle.DefaultPalette().Right.Background&&chat.Right.Text==new AssColor(210,56,97,0),
                    "Apply must serialize independent stroke widths and the actual default green palette.");
                dialog.FindControl<NumericUpDown>("ChatReadDelay")!.Value=1250;
                PressChatButton(dialog,"ChatCancel");_chatWaitStarted=Environment.TickCount64;return false;
            }
            case 27:
                if(!_chatEditing!.IsCompleted)return WaitForChat("complete chat style command");
                Require(_chatEditing.Result&&_chatLine!.Text.Contains(@"\readtime750",StringComparison.Ordinal),"Cancel must preserve only the applied appearance.");
                Invoke(model.Registry,CommandIds.EditUndo);
                Require(_chatLine.Text==ChatSource,"One undo must restore the exact chat dialogue and transform source.");return false;
            default:
                Require(styles.Preview.LastError is null,"Latest style preview failed: "+styles.Preview.LastError);
                if(!styles.Preview.HasCurrentFrame||styles.Preview.DisplayedRevision<_previewRevision)return false;
                CheckStyleFields();Capture(styles,"styles-dark-narrow",1);
                return true;
        }
    }

    private void OpenChatEditor()
    {
        var context=new CommandContext(model.ActiveDocumentId);
        Require(model.Registry.CanExecute("edit/chat/style",context),
            $"Chat style command must be available: selected {model.SelectedEvent is not null}, gesture {model.HasGesture}, status {model.SubtitleStatus}.");
        _chatWaitStarted=Environment.TickCount64;
        _chatEditing=model.Registry.InvokeAsync("edit/chat/style",context).AsTask();
        Require(!_chatEditing.IsCompleted,
            $"Chat style command completed before opening its modal window: task {_chatEditing.Status}, status {model.SubtitleStatus}.");
    }

    private bool WaitForChat(string operation,bool opening=false)
    {
        if(opening)Require(_chatEditing is {IsCompleted:false},
            $"Cannot {operation}: the chat command already ended ({_chatEditing?.Status}); status {model.SubtitleStatus}.");
        Require(Environment.TickCount64-_chatWaitStarted<5000,
            $"Could not {operation} within 5 seconds: status {model.SubtitleStatus}; owned windows {string.Join(", ",window.OwnedWindows.Select(w=>$"{w.Name}/{w.IsVisible}"))}.");
        _stage--;return false;
    }

    private static void PressChatButton(Window dialog,string name)
    {
        var button=dialog.FindControl<Button>(name)!;
        Require(button.Command?.CanExecute(null)==true,$"{name} must have a usable command.");
        button.Command!.Execute(button.CommandParameter);
    }
    private void CheckVirtualizedGrid()
    {
        Require(model.Events.Count==20000,"Large-file verification must use all 20,000 events.");
        var grid=window.FindControl<ListBox>("SubtitleRows")!;
        var scroll=grid.GetVisualDescendants().OfType<ScrollViewer>().Single();
        var bar=scroll.GetVisualDescendants().OfType<Avalonia.Controls.Primitives.ScrollBar>()
            .Single(b=>b.Orientation==Avalonia.Layout.Orientation.Vertical);
        Require(!scroll.AllowAutoHide&&!scroll.IsDeferredScrollingEnabled&&bar.IsEffectivelyVisible&&bar.IsExpanded&&bar.Maximum>bar.Minimum,
            "Large subtitle documents must have an already-expanded, live vertical scrollbar without hover or release delays.");
        var thumb=bar.GetVisualDescendants().OfType<Avalonia.Controls.Primitives.Thumb>().Single();
        Require(thumb.IsEffectivelyVisible&&thumb.IsHitTestVisible&&thumb.Bounds.Width>0&&thumb.Bounds.Height>0,
            "The scrollbar thumb must be immediately available to drag.");
        var realized=grid.GetVisualDescendants().OfType<ListBoxItem>().ToArray();
        Require(realized.Length>0&&realized.Length<100,"Grid must virtualize the large file instead of realizing every event.");
        AcceptanceUiContract.UniformRows(realized,"Recycled mixed-script rows");
    }
    private byte[] FramePixels()
    {
        using var buffer=model.VideoFrame!.Lock();var pixels=new byte[buffer.RowBytes*buffer.Size.Height];
        System.Runtime.InteropServices.Marshal.Copy(buffer.Address,pixels,0,pixels.Length);return pixels;
    }
    private void CheckChrome()
    {
        if(!OperatingSystem.IsWindows())return;
        Require(window.RedundantCaptionHidden,"The framework caption text must be suppressed above the first tab.");
        var strip=window.FindControl<Border>("TitleTabStrip")!;
        var tabs=window.FindControl<ScrollViewer>("TabScroll")!;
        Require(strip.Padding.Right>0,"Caption buttons must reserve their measured area.");
        var chrome=window.GetVisualAncestors().LastOrDefault()??window;
        var panel=chrome.GetVisualDescendants().OfType<Panel>().First(c=>c.Name=="PART_OverlayPanel");
        var close=panel.Children.OfType<Button>().First(c=>c.Name=="PART_CloseButton");
        Require(Math.Abs(close.Bounds.Height-panel.Bounds.Height)<1,
            "The framework close button must fill the caption strip vertically, including its top edge.");
        var right=tabs.TranslatePoint(new Point(tabs.Bounds.Width,0),window)!.Value.X;
        Require(right<=window.ClientSize.Width-strip.Padding.Right,"Tabs must end before caption buttons.");
    }
    private void CheckStylePaneLayout()
    {
        var layout=Named<Grid>(styles,"StyleManagerLayout");
        var columns=layout.ColumnDefinitions;
        Require(columns.All(c=>c.Width.IsAbsolute),"Style pane widths must be explicit and bounded.");
        Require(Math.Abs(columns.Sum(c=>c.Width.Value)+(columns.Count-1)*layout.ColumnSpacing-layout.Bounds.Width)<=2,
            $"Requested pane tracks must fill the available width: tracks {string.Join(",",columns.Select(c=>c.Width.Value))}, spacing {layout.ColumnSpacing}, root {layout.Bounds}, client {styles.ClientSize}.");
        var editor=Named<Grid>(styles,"StyleEditorPane");var editorRight=editor.TranslatePoint(new Point(editor.Bounds.Width,0),layout)!.Value.X;
        Require(Math.Abs(editorRight-layout.Bounds.Width)<=2,$"Editor must end at the actual layout boundary: {editorRight}, layout {layout.Bounds}.");
        var form=Named<Grid>(styles,"StyleEditorForm");
        Require(form.ColumnDefinitions[0].Width.IsStar&&form.ColumnDefinitions[0].MaxWidth<=340&&form.ColumnDefinitions[1].Width.IsStar,"Standard fields must stay compact; the preview receives surplus horizontal space.");
        var toolbar=Named<StackPanel>(styles,"StyleSharedToolbar");
        Require(columns.Count==6&&Grid.GetColumn(toolbar)==2&&Grid.GetColumn(Named<Border>(styles,"StyleLibrarySplitter"))==1&&Grid.GetColumn(Named<Border>(styles,"StyleEditorSplitter"))==4,
            "Both dividers must have exclusive tracks separate from the shared toolbar.");
        foreach(var name in new[]{"StyleLibrarySplitter","StyleEditorSplitter"})
        {
            var splitter=Named<Border>(styles,name);
            var center=splitter.TranslatePoint(new Point(splitter.Bounds.Width/2,splitter.Bounds.Height/2),styles)!.Value;
            Require(splitter.IsEffectivelyVisible&&splitter.IsHitTestVisible&&splitter.Bounds.Width>0&&splitter.Bounds.Height>0&&ReferenceEquals(styles.InputHitTest(center),splitter),
                name+" must be a real hit-testable divider between content panes.");
        }
        var catalog=Named<Grid>(styles,"StyleCatalog");
        var catalogActions=Named<StackPanel>(styles,"StyleCatalogActions").Children.OfType<Button>().ToArray();
        Require(catalogActions.Select(b=>b.Tag as string).SequenceEqual(new[]{"library/create","library/delete"}),"Catalog must have direct New and Delete buttons, not a separate management expander.");
        var library=Named<ListBox>(styles,"LibraryStyles");var script=Named<ListBox>(styles,"ScriptStyles");
        var catalogPosition=catalog.TranslatePoint(default,layout)!.Value;
        var scriptPosition=script.TranslatePoint(default,layout)!.Value;
        Require(catalogPosition.X+catalog.Bounds.Width>scriptPosition.X&&catalogPosition.Y+catalog.Bounds.Height<scriptPosition.Y,"Catalog must span both lists above their headers.");
        Require(styles.GetVisualDescendants().OfType<TextBlock>().Where(b=>b.Text is "STYLE LIBRARY" or "CURRENT SCRIPT" or "Catalog of available storages").All(b=>b.FontWeight==FontWeight.Normal),"Style Manager labels must use regular weight.");
        var left=library.TranslatePoint(default,layout)!.Value;var right=script.TranslatePoint(default,layout)!.Value;
        Require(Math.Abs(left.Y-right.Y)<=1&&Math.Abs(library.Bounds.Height-script.Bounds.Height)<=1,
            "Library and script lists must start and end on the same rows.");
        var tabs=Named<Avalonia.Controls.Primitives.TabStrip>(styles,"StyleTabs");
        var items=tabs.GetVisualDescendants().OfType<Avalonia.Controls.Primitives.TabStripItem>().ToArray();
        Require(items.Length==5,"All five style tabs must be realized.");
        foreach(var item in items)
        {
            var p=item.TranslatePoint(default,tabs)!.Value;
            Require(item.IsEffectivelyVisible&&item.Bounds.Width>0&&p.X>=-1&&p.X+item.Bounds.Width<=tabs.Bounds.Width+1,
                $"Style tab {item.Content} must remain visible; tab bounds {item.Bounds}, strip {tabs.Bounds}.");
        }
    }

    private int _styleDragStep;
    private long _styleHitDeadline;
    private double[]? _styleDragBaseline;
    private double _styleDragAmount;

    // One gesture per verification tick: UpdateLayout updates Bounds, but
    // the compositor's hit-test snapshot can still describe the old frame.
    // A bounded wait for the real hit-test target is not a skipped assertion.
    private bool VerifyStyleSplitterDrags()
    {
        var root=Named<Grid>(styles,"StyleManagerLayout");
        var names=new[]{"StyleLibrarySplitter","StyleEditorSplitter"};
        bool Ready(string name,out Border splitter,out Point p)
        {
            splitter=Named<Border>(styles,name);
            p=splitter.TranslatePoint(new Point(splitter.Bounds.Width/2,splitter.Bounds.Height/2),styles)!.Value;
            var hit=styles.InputHitTest(p);
            if(splitter.IsEffectivelyVisible&&splitter.IsHitTestVisible&&splitter.Bounds.Width>0&&splitter.Bounds.Height>0&&ReferenceEquals(hit,splitter))return true;
            if(_styleHitDeadline==0)_styleHitDeadline=Environment.TickCount64+3000;
            Require(Environment.TickCount64<_styleHitDeadline,
                $"{name} is not hit-testable after layout publication: step {_styleDragStep}, hit {hit?.GetType().Name}/{(hit as Control)?.Name}, point {p}, splitter {splitter.Bounds}, root {root.Bounds}.");
            return false;
        }
        if(_styleDragStep==4)
        {
            if(!Ready(names[0],out _,out _)||!Ready(names[1],out _,out _))return false;
            _styleDragStep=0;_styleHitDeadline=0;_styleDragBaseline=null;return true;
        }
        int i=_styleDragStep/2;
        bool reverse=_styleDragStep%2==1;
        var name=names[i];
        if(!Ready(name,out var divider,out var point))return false;
        _styleHitDeadline=0;
        double[] Widths()=>new[]{root.ColumnDefinitions[0].ActualWidth,root.ColumnDefinitions[3].ActualWidth,root.ColumnDefinitions[5].ActualWidth};
        double[] minimum=[128,128,570];
        var before=Widths();
        if(!reverse)
        {
            _styleDragBaseline=before;
            _styleDragAmount=before[i+1]-minimum[i+1]>=8?8:before[i]-minimum[i]>=8?-8:0;
            Require(_styleDragAmount!=0,$"{name} has no resize travel at client {styles.ClientSize}; widths {string.Join(",",before)}.");
        }
        var amount=reverse?-_styleDragAmount:_styleDragAmount;
        var pointer=new Pointer(913,PointerType.Mouse,true);
        divider.RaiseEvent(new PointerPressedEventArgs(divider,pointer,styles,point,0,new(RawInputModifiers.LeftMouseButton,PointerUpdateKind.LeftButtonPressed),KeyModifiers.None));
        Require(ReferenceEquals(pointer.Captured,divider),name+" must capture pointer immediately.");
        var end=new Point(point.X+amount,point.Y);
        divider.RaiseEvent(new PointerEventArgs(InputElement.PointerMovedEvent,divider,pointer,styles,end,0,new(RawInputModifiers.LeftMouseButton,PointerUpdateKind.Other),KeyModifiers.None));
        styles.UpdateLayout();
        var during=Widths();
        void CheckWidths(double[] actual,string phase)
        {
            Require(Math.Abs(actual[i]-before[i]-amount)<=1&&Math.Abs(actual[i+1]-before[i+1]+amount)<=1&&Math.Abs(actual[i==0?2:0]-before[i==0?2:0])<=1,
                $"{name} must resize only its neighboring panes {phase}: before {string.Join(",",before)}, actual {string.Join(",",actual)}, drag {amount}.");
        }
        CheckWidths(during,"while the pointer is held");
        divider.RaiseEvent(new PointerReleasedEventArgs(divider,pointer,styles,end,0,new(RawInputModifiers.None,PointerUpdateKind.LeftButtonReleased),KeyModifiers.None,MouseButton.Left));
        Require(pointer.Captured is null,name+" must release capture at the end of each drag.");
        styles.UpdateLayout();
        var after=Widths();CheckWidths(after,"after release");
        if(reverse)Require(after.Zip(_styleDragBaseline!,(actual,expected)=>Math.Abs(actual-expected)<=1).All(equal=>equal),
            name+" must support reverse dragging without accumulating width drift.");
        _styleDragStep++;
        return false;
    }

    private void CheckStandardStyleVisibility()
    {
        var leftScroll=Named<ScrollViewer>(styles,"StyleProperties");
        var rightScroll=Named<ScrollViewer>(styles,"StyleRightProperties");
        var form=Named<Grid>(styles,"StyleEditorForm");
        var names=new[]{"StyleName","StyleFont","StyleFontsize","StylePrimaryColour","StyleSecondaryColour","StyleOutlineColour","StyleBackColour","StyleScaleX","StyleScaleY","StyleSpacing","StyleAngle","StyleMarginL","StyleMarginR","StyleMarginV","StyleEncoding","StyleAlignment","StyleOutline","StyleShadow","StyleWrapMode","StyleTextAlignment"};
        var fields=styles.GetVisualDescendants().OfType<Control>().Where(c=>names.Contains(c.Name)).ToArray();
        Require(names.All(name=>fields.Any(c=>c.Name==name)),"All standard controls and inline text alignment must be realized.");
        foreach(var scroll in new[]{leftScroll,rightScroll})
        {
            Require(scroll.Viewport.Width>0&&scroll.Viewport.Height>0,"Style editor must have a usable property viewport.");
            if(scroll.Extent.Height>scroll.Viewport.Height+2)
            {
                var offset=scroll.Offset;
                scroll.Offset=new Vector(0,scroll.Extent.Height-scroll.Viewport.Height);
                Require(scroll.Offset.Y>0,"Overflowing style properties must be scrollable.");
                scroll.Offset=offset;
            }
        }
        foreach(var field in fields)
        {
            var scroll=field.GetVisualAncestors().OfType<ScrollViewer>().First(s=>s==leftScroll||s==rightScroll);
            var position=field.TranslatePoint(default,(Control)scroll.Content!)!.Value;
            var bounds=field.Bounds;
            Require(field.IsEffectivelyVisible&&bounds.Width>0&&bounds.Height>0&&position.X>=-2&&position.Y>=-2&&position.X+bounds.Width<=scroll.Viewport.Width+2&&position.Y+bounds.Height<=Math.Max(scroll.Extent.Height,scroll.Viewport.Height)+2,
                $"{field.Name} is clipped or unreachable: position {position}, bounds {bounds}, viewport {scroll.Viewport}, extent {scroll.Extent}.");
        }
        var margin=Named<NumericUpDown>(styles,"StyleMarginL");
        var marginRight=Named<NumericUpDown>(styles,"StyleMarginR");
        var marginV=Named<NumericUpDown>(styles,"StyleMarginV");
        var alignment=Named<AssAlignmentPicker>(styles,"StyleAlignment");
        var encoding=Named<ComboBox>(styles,"StyleEncoding");
        Require(encoding.Items.OfType<string>().Contains("128 - Shift_JIS")&&encoding.Items.OfType<string>().Contains("1 - Default"),"Encoding must expose named ASS character sets.");
        var confirmation=styles.GetVisualDescendants().OfType<Button>().Where(b=>b.Tag is string id&&id is "styles/undo" or "styles/redo" or "styles/close" or "styles/cancel" or "styles/apply").ToArray();
        Require(confirmation.Length==5&&confirmation.Select(b=>b.Tag as string).SequenceEqual(new[]{"styles/undo","styles/redo","styles/close","styles/cancel","styles/apply"}),"Style Manager footer must keep Undo, Redo, OK, Cancel and Apply in order.");
        var textAlignment=Named<Avalonia.Controls.Primitives.UniformGrid>(styles,"StyleTextAlignment");
        var ml=margin.TranslatePoint(default,form)!.Value;
        var mr=marginRight.TranslatePoint(default,form)!.Value;
        var mv=marginV.TranslatePoint(default,form)!.Value;
        var an=alignment.TranslatePoint(default,form)!.Value;
        var ta=textAlignment.TranslatePoint(default,form)!.Value;
        Require(ml.X<mr.X&&mr.X<mv.X&&Math.Abs(ml.Y-mr.Y)<2&&Math.Abs(ml.Y-mv.Y)<2&&an.X>=mv.X+marginV.Bounds.Width-2,
            "Margins and the nine-point alignment picker must remain side by side.");
        Require(ta.Y>=ml.Y+margin.Bounds.Height-2&&textAlignment.Children.OfType<Avalonia.Controls.Primitives.ToggleButton>().Select(b=>b.Content as string).SequenceEqual(new[]{"Left","Mid","Right"}),
            "Text alignment must expose Left/Mid/Right beneath the margin inputs.");

        var preview=styles.Preview.TranslatePoint(default,styles)!.Value;
        Require(styles.Preview.Bounds.Width>=200&&styles.Preview.Bounds.Height>=150&&preview.X>=-2&&preview.Y>=-2&&preview.X+styles.Preview.Bounds.Width<=styles.ClientSize.Width+2&&preview.Y+styles.Preview.Bounds.Height<=styles.ClientSize.Height+2,
            $"Preview must remain usable and visible: {preview}, {styles.Preview.Bounds}, client {styles.ClientSize}.");
        var left=Named<TextBox>(styles,"StyleName").TranslatePoint(default,styles)!.Value;
        var right=rightScroll.TranslatePoint(default,styles)!.Value;
        Require(preview.X>left.X+100&&preview.Y>=right.Y+rightScroll.Bounds.Height-2,"Preview must stay below the right properties, not below the left editor.");
        Require(!styles.Preview.GetVisualAncestors().OfType<ScrollViewer>().Any(),"Preview must remain pinned outside both property scroll surfaces.");
    }
    private void CheckGrid()
    {
        var rows=window.FindControl<ListBox>("SubtitleRows")!;
        var containers=rows.GetVisualDescendants().OfType<ListBoxItem>().ToArray();
        Require(containers.Length>=6,"Mixed-script grid fixture must realize all ordinary scripts.");
        AcceptanceUiContract.UniformRows(containers,"Japanese/Burmese/Arabic/Latin/emoji/comment/selected rows");
        foreach(var label in containers.SelectMany(r=>r.GetVisualDescendants().OfType<TextBlock>()).Where(label=>label.IsEffectivelyVisible))
        {
            var row=label.GetVisualAncestors().OfType<ListBoxItem>().First();var top=label.TranslatePoint(default,row)!.Value.Y;
            Require(label.TextLayout.Height<=row.Bounds.Height+.1,$"Grid shaped text must fit the actual row: {label.Text}, text height {label.TextLayout.Height}, row {row.Bounds}.");
            Require(top>=-.1&&top+label.Bounds.Height<=row.Bounds.Height+.1,"Mixed-script marks must fit inside their centered fixed row.");
        }
        GridLayoutVerification.Verify(window,model.Events);
        var header=window.FindControl<Grid>("ColumnHeader")!;
        Require(header.Children.OfType<TextBlock>().All(t=>t.IsVisible),"Populated metadata fixture must expose every grid column.");
        Require(!window.FindControl<Border>("SubtitleGridRegion")!.GetVisualDescendants().OfType<Button>()
            .Any(button=>!button.Classes.Contains("fold-toggle")),"Grid must not have a permanent button toolbar.");
        Require(rows.GetVisualDescendants().OfType<Grid>().Any(g=>g.Classes.Contains("comment")),"Comment state must reach the theme-aware row class.");
    }
    private static void CheckNavigation(AssTextBox text)
    {
        text.CaretIndex=text.SelectionStart=text.SelectionEnd=1;
        Require(text.MoveAtVisualBoundary(Key.Up,KeyModifiers.None)&&text.CaretIndex==0,"Up on first visual line must reach text start.");
        text.CaretIndex=text.SelectionStart=text.SelectionEnd=1;
        Require(text.MoveAtVisualBoundary(Key.Up,KeyModifiers.Shift)&&text.SelectionStart==1&&text.SelectionEnd==0,"Shift+Up must preserve selection anchor.");
        var end=text.Text!.Length;text.CaretIndex=text.SelectionStart=text.SelectionEnd=end-1;
        Require(text.MoveAtVisualBoundary(Key.Down,KeyModifiers.None)&&text.CaretIndex==end,"Down on final visual line must reach text end.");
        text.CaretIndex=text.SelectionStart=text.SelectionEnd=end-1;
        Require(text.MoveAtVisualBoundary(Key.Down,KeyModifiers.Shift)&&text.SelectionStart==end-1&&text.SelectionEnd==end,"Shift+Down must extend selection to end.");
    }

    private void CheckLayerAndCommentControls()
    {
        var layer=window.FindControl<NumericUpDown>("LineLayer")!;
        var toggle=window.FindControl<Avalonia.Controls.Primitives.ToggleButton>("LineCommentToggle")!;
        var line=model.SelectedEvent!;var originalLayer=line.Get("Layer");var originalComment=line.IsComment;
        var source=model.ActiveEditor!.Document.Serialize();
        var up=layer.GetVisualDescendants().OfType<RepeatButton>().Single(b=>b.Name=="PART_IncreaseButton");
        var down=layer.GetVisualDescendants().OfType<RepeatButton>().Single(b=>b.Name=="PART_DecreaseButton");
        Require(layer.Minimum==int.MinValue&&layer.Maximum==int.MaxValue&&layer.Increment==1&&up.IsEffectivelyVisible&&down.IsEffectivelyVisible,
            "Layer spinner must accept signed integers with exactly one unit per step.");
        void TypeLayer(string value)
        {
            layer.SetCurrentValue(NumericUpDown.TextProperty,value);
            Require(model.CommitDraft()&&line.Get("Layer")==value,"Direct signed layer input must commit: "+value);
        }
        void Spin(RepeatButton button,string expected)
        {
            Require(button.IsEnabled,"Layer arrow must remain enabled for signed values.");
            button.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Require(model.CommitDraft()&&line.Get("Layer")==expected,"One layer arrow click must commit exactly "+expected+"; got "+line.Get("Layer"));
        }
        TypeLayer("0");Spin(down,"-1");Spin(up,"0");Spin(up,"1");
        TypeLayer("-12");Spin(up,"-11");Spin(down,"-12");TypeLayer(originalLayer);
        void Toggle()
        {
            window.Activate();Require(toggle.Focus(),"Comment toggle must accept keyboard focus.");
            toggle.RaiseEvent(new KeyEventArgs{RoutedEvent=InputElement.KeyDownEvent,Source=toggle,Key=Key.Enter});
            window.UpdateLayout();
        }
        void CheckEye(bool comment)
        {
            Require(toggle.IsChecked==comment&&window.FindControl<Avalonia.Controls.Shapes.Path>("DialogueEye")!.IsVisible!=comment&&
                window.FindControl<Avalonia.Controls.Shapes.Path>("CommentEye")!.IsVisible==comment&&
                window.FindControl<Avalonia.Controls.Shapes.Path>("CommentEyeSlash")!.IsVisible==comment,
                "Visibility glyph and checked state must follow the actual ASS event kind.");
        }
        CheckEye(originalComment);Toggle();Require(line.IsComment!=originalComment,"Eye toggle must change dialogue/comment kind.");CheckEye(!originalComment);
        Toggle();Require(line.IsComment==originalComment,"Second eye toggle restores event kind.");CheckEye(originalComment);
        Require(model.ActiveEditor.Document.Serialize()==source,"Layer and comment control round trip must preserve the original source.");
        window.FindControl<AssTextBox>("SubtitleText")!.Focus();
    }

    private void CheckMetadataDropDowns()
    {
        var source=model.ActiveEditor!.Document.Serialize();
        foreach(var (field,arrow,expected) in new[]{("LineActor","ActorDropDown","Dialogue actor"),("LineEffect","EffectDropDown","grid-fx")})
        {
            var input=window.FindControl<AutoCompleteBox>(field)!;
            var button=window.FindControl<Button>(arrow)!;
            Require(button.IsEffectivelyVisible&&button.IsEnabled,"Metadata dropdown arrow must be visible: "+arrow);
            var before=input.Text;string[] choices=[];
            EventHandler<PopulatedEventArgs> populated=(_,e)=>choices=e.Data.Cast<string>().ToArray();
            input.Populated+=populated;
            try
            {
                button.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                Require(input.IsDropDownOpen&&choices.Contains(expected)&&input.Text==before,
                    "Explicit metadata dropdown must show document values without changing the draft: "+field);
                if(field=="LineActor")Require(!choices.Contains("Grid actor"),"Ordinary commented actors are not dialogue choices.");
                input.IsDropDownOpen=false;
                Require(input.FilterMode==AutoCompleteFilterMode.StartsWith&&input.MinimumPrefixLength==1,"Closing restores typing filter: "+field);
            }
            finally{input.Populated-=populated;input.IsDropDownOpen=false;}
        }
        Require(model.ActiveEditor.Document.Serialize()==source,"Opening metadata dropdowns must not edit subtitle source.");
    }
    private void CheckMainFields()
    {
        Require(window.FindControl<Avalonia.Controls.Primitives.ToggleButton>("LineCommentToggle") is {IsEffectivelyVisible:true,Content:Control,Bounds.Width:>0,Bounds.Height:>0},"Comment control must be a usable icon-only toggle.");
        foreach(var name in new[]{"LineLayer","MarginLeft","MarginRight","MarginVertical"})
            CheckNumber(window.FindControl<NumericUpDown>(name)!,true);
        foreach(var name in new[]{"LineStart","LineEnd"})
            Require(window.FindControl<TextBox>(name)!.Bounds.Width>=90,$"{name} must retain its time value width.");
        var text=window.FindControl<AssTextBox>("SubtitleText")!;
        Require(text.Bounds.Width>=300&&text.Bounds.Height>=64,"ASS editor must retain useful text space after timing groups reflow.");
        var metadata=window.FindControl<WrapPanel>("MetadataFields")!;
        Require(metadata.TranslatePoint(default,window)!.Value.Y>=text.TranslatePoint(new Point(0,text.Bounds.Height),window)!.Value.Y-1,"Event properties belong below the text editor.");
        var groups=metadata.Children.Where(c=>c.IsVisible).ToArray();
        var requiredWidth=groups.Sum(c=>c.DesiredSize.Width);
        foreach(var group in groups)
        {
            var origin=group.TranslatePoint(default,metadata)!.Value;
            Require(origin.X>=-1&&origin.Y>=-1&&origin.X+group.Bounds.Width<=metadata.Bounds.Width+1&&origin.Y+group.Bounds.Height<=metadata.Bounds.Height+1,
                "Property strip must keep every group within its allocated area: "+group.Name+" "+group.Bounds);
        }
        // Different native controls have slightly different heights. Test
        // whether the groups actually share one row rather than comparing
        // the entire strip to the height of just one timing TextBox.
        if(metadata.Bounds.Width>=requiredWidth+1)
        {
            var top=groups.Max(c=>c.TranslatePoint(default,metadata)!.Value.Y);
            var bottom=groups.Min(c=>c.TranslatePoint(default,metadata)!.Value.Y+c.Bounds.Height);
            Require(bottom>top,"Property groups must occupy one row whenever their measured widths fit.");
        }
        Require(window.GetVisualDescendants().OfType<AssColorButton>().Count(b=>b.Bounds.Width>=30&&b.Bounds.Height>=24&&b.Command is not null)==4,"All four command-backed color swatches must be realized.");
        var audio=window.FindControl<Grid>("AudioRegion")!;var editor=window.FindControl<Grid>("EventEditorRegion")!;
        if (model.ShowAudio)
        {
        Require(window.FindControl<ScrollViewer>("AudioActionScroll")!.Viewport.Height>=24,"Audio toolbar scrolling must leave the full command buttons visible.");
        Require(window.FindControl<ScrollViewer>("AudioActionScroll")!.TranslatePoint(default,window)!.Value.Y>=window.FindControl<AudioWaveformControl>("AudioDisplay")!.TranslatePoint(new Point(0,window.FindControl<AudioWaveformControl>("AudioDisplay")!.Bounds.Height),window)!.Value.Y,"Audio toolbar belongs below the visualization.");
        Require(audio.TranslatePoint(default,window)!.Value.Y<editor.TranslatePoint(default,window)!.Value.Y,"Audio must remain above the edit panel.");
        Require(window.FindControl<Slider>("AudioVolume")!.Bounds.Height>=55&&window.FindControl<Slider>("AudioIntensity")!.Bounds.Height>=55&&window.FindControl<Slider>("AudioHorizontalZoom")!.Bounds.Height>=55,"Horizontal zoom, display amplitude and playback volume need usable vertical travel at the default panel height.");
        Require(window.FindControl<Slider>("AudioSize") is null,"No vertical audio-height slider may remain.");
        Require(window.FindControl<Avalonia.Controls.Primitives.ToggleButton>("AudioVolumeLink")!.Bounds.Width>=40,"Amplitude/volume link must be directly below the sliders.");
        Require(window.FindControl<GridSplitter>("AudioSplitter")!.Bounds.Height>=4,"Audio height must have a real sash.");
        Require(window.FindControl<Avalonia.Controls.Primitives.ScrollBar>("AudioPanner")!.Bounds.Width>200,"Audio must have an attached horizontal panner.");
        }
        if (model.ShowVideo)
        {
        foreach(var name in MainWindowViewModel.VisualToolNames)Require(window.FindControl<Avalonia.Controls.Primitives.ToggleButton>("VisualTool"+name) is {Bounds.Width:>20},"Baseline visual tool must realize: "+name);
        var playback=window.FindControl<Grid>("VideoPlaybackControls")!;
        var tools=window.FindControl<Border>("VisualToolsBar")!;
        var playbackBottom=playback.TranslatePoint(new Point(0,playback.Bounds.Height),window)!.Value.Y;
        var toolsTop=tools.TranslatePoint(default,window)!.Value.Y;
        Require(toolsTop>=playbackBottom&&toolsTop-playbackBottom<12,"Visual tools must immediately follow playback.");
        var primary=window.FindControl<WrapPanel>("VisualPrimaryTools")!;
        Require(primary.Orientation==Avalonia.Layout.Orientation.Horizontal&&primary.Bounds.Height<36,"Primary tools must use a compact horizontal toolbar.");
        Require(window.FindControl<TextBlock>("VisualToolHelp") is null,"Visual help belongs in tooltips, without a permanent workspace row.");
        }
    }

    private void CheckDefaultWorkspace()
    {
        var video=window.FindControl<VisualOverlayControl>("VisualOverlay")!;
        var audio=window.FindControl<AudioWaveformControl>("AudioDisplay")!;
        var text=window.FindControl<AssTextBox>("SubtitleText")!;
        var rows=window.FindControl<ListBox>("SubtitleRows")!;
        File.WriteAllText(Path.Combine(Path.GetDirectoryName(report)!,"workspace-layout.txt"),$"Window: {window.ClientSize}\nVideo: {video.Bounds}\nAudio: {audio.Bounds}\nText: {text.Bounds}\nGrid: {rows.Bounds}\n");
        Require(window.ClientSize.Width>=1438&&window.ClientSize.Height>=898,"Default workspace must be verified in a real 1440x900 window, without desktop clamping.");
        Require(model.ViewMode==WorkspaceViewMode.Default&&!model.ShowVideo&&!model.ShowAudio,
            "New subtitle documents start in subtitles-only view.");
        Require(!window.FindControl<Grid>("VideoRegion")!.IsEffectivelyVisible &&
                !window.FindControl<Grid>("AudioRegion")!.IsEffectivelyVisible,
            "Unloaded media must not reserve visible workspace.");
        Require(window.FindControl<Grid>("AudioRegion")!.RowDefinitions.Count==3&&
            Grid.GetRow(window.FindControl<AudioWaveformControl>("AudioDisplay")!)==0&&
            Grid.GetRow(window.FindControl<Avalonia.Controls.Primitives.ScrollBar>("AudioPanner")!)==1&&
            Grid.GetRow((Control)window.FindControl<ScrollViewer>("AudioActionScroll")!.Parent!)==2,
            "Audio visualization, panner and command/status row must keep the new Aegisub-style order.");
        Require(text.Bounds.Width>=600&&text.Bounds.Height>=140,"Default ASS editor must retain room for tag-heavy multiline editing.");
        Require(rows.Bounds.Height>=270,"Default subtitle grid must retain at least nine dense rows of space.");
        Require(rows.Bounds.Height>window.FindControl<Grid>("UpperWorkspace")!.Bounds.Height,
            "Subtitles-only mode must give the grid more room than the compact editor, as in Aegisub.");
        var fields=window.FindControl<Grid>("MetadataOtherFields")!;
        Require(fields.ColumnSpacing>=2,"Actor input and fast-actor toggle remain separated.");
        var fast=window.FindControl<Avalonia.Controls.Primitives.ToggleButton>("FastActorToggle")!;
        Require(fast.Bounds.Width>=34&&fast.Bounds.Height>=22&&fast.FontSize>=16&&fast.Command is not null,"Fast actor naming must retain a large, centered, usable button.");
        GridLayoutVerification.VerifyTrailingScroll(window);
    }

    private void FocusSelectedStyle(string name)
    {
        // Avalonia keyboard focus belongs to ListBoxItem, not the ListBox
        // container. Exercise the same retained row a user tabs/clicks into.
        var row=Named<ListBox>(styles,name).GetVisualDescendants().OfType<ListBoxItem>().Single(i=>i.IsSelected);
        Require(row.Focus(),$"{name}: the selected style row must accept keyboard focus.");
    }

    private static void CheckNumber(NumericUpDown input,bool compact=false)
    {
        var entry=input.GetVisualDescendants().OfType<TextBox>().Single(t=>t.Name=="PART_TextBox");
        Require(entry.Bounds.Width>=(compact?24:48)&&entry.Bounds.Height>=20,$"{input.Name}: editable numeric area collapsed to {entry.Bounds}.");
        Require(input.Bounds.Width>=(compact?52:86),$"{input.Name}: numeric field width must be usable (field {input.Bounds}, editable area {entry.Bounds}).");
        Require(input.Bounds.Height<=30,$"{input.Name}: compact numeric field must not retain a tall inner Fluent control (field {input.Bounds}, entry {entry.Bounds}).");
    }

    private void CheckStyleFields()
    {
        // Compact fields are intentional. In constrained layouts judge the
        // actual editable area rather than requiring the normal-width design.
        foreach(var input in styles.GetVisualDescendants().OfType<NumericUpDown>())
            CheckNumber(input,input.Bounds.Width<86||input.Name is "StyleFontsize" or "StyleMarginL" or "StyleMarginR" or "StyleMarginV");
        Require(styles.GetVisualDescendants().OfType<FontPicker>().Any(p=>p.Bounds.Width>=120),"Font picker must retain a usable field.");
        Require(styles.GetVisualDescendants().OfType<AssColorField>().Count(p=>p.Compact&&p.Bounds.Width>=38)==4,"Four usable compact color swatches must fit; exact values remain available in their color dialogs.");
        Require(Named<Avalonia.Controls.Primitives.TabStrip>(styles,"StyleTabs").ItemsSource!.Cast<string>().SequenceEqual(new[]{"Main","Furigana","Vertical","Borders","Box"}),"Five inline style pages must be directly accessible.");
        Require(Named<StackPanel>(styles,"StyleSharedToolbar").Children.OfType<Button>().Count()==7,"One shared toolbar must contain both transfers and all five ordering commands.");
        Require(!styles.ShowInTaskbar,"The modal Styles Manager must not create a second taskbar entry.");
        var alignment = Named<AssAlignmentPicker>(styles, "StyleAlignment");
        var targets = alignment.GetVisualDescendants().OfType<Avalonia.Controls.Primitives.ToggleButton>().ToArray();
        Require(alignment.IsEffectivelyVisible && targets.Length == 9 && targets.Count(target => target.IsChecked == true) == 1 &&
            targets.All(target => target.IsEffectivelyVisible && target.Bounds.Width >= 24 && target.Bounds.Height >= 24) &&
            targets.Select(target => (Grid.GetRow(target), Grid.GetColumn(target))).Distinct().Count() == 9,
            $"Alignment must expose nine usable targets in its compact grid (picker {alignment.Bounds}).");
        Require(styles.Preview.Bounds.Width>=200&&styles.Preview.Bounds.Height>=150,"Real Mangetsu preview must have useful bounds at the current window size.");
    }

    private static void CheckSyntax(AssTextBox text)
    {
        var presenter=text.GetVisualDescendants().OfType<AssTextPresenter>().Single();
        Require(presenter.Cursor?.ToString()=="Ibeam","The custom ASS editor must display the native text selection cursor.");
        var categories=AssSyntax.Tokenize(text.Text!).Select(t=>t.Kind).ToHashSet();
        var painted=presenter.TextLayout.TextLines.SelectMany(l=>l.TextRuns).OfType<ShapedTextRun>()
            .Select(r=>(r.Properties.ForegroundBrush as ISolidColorBrush)?.Color).ToHashSet();
        foreach(var kind in Enum.GetValues<AssSyntaxKind>())
        {
            Require(categories.Contains(kind),$"Complex syntax fixture must exercise {kind}.");
            Require(presenter.SyntaxBrush(kind) is ISolidColorBrush brush&&painted.Contains(brush.Color),$"{kind} must reach actual shaped text runs in {text.ActualThemeVariant}.");
        }
        var colors=Enum.GetValues<AssSyntaxKind>().Select(k=>(presenter.SyntaxBrush(k) as ISolidColorBrush)?.Color).ToArray();
        Require(colors.Distinct().Count()==colors.Length,"Syntax categories must have distinct semantic brushes.");
    }

    private void PrepareStyleSwitching()
    {
        _first=model.ActiveEditor!.Document.Styles[0];
        Named<NumericUpDown>(styles,"StyleFontsize").Value=72;
        var color=Named<AssColorField>(styles,"StylePrimaryColour");
        color.GetVisualDescendants().OfType<TextBox>().Single().SetCurrentValue(TextBox.TextProperty,"&H80402010");
        Named<TextBox>(styles,"StyleName").SetCurrentValue(TextBox.TextProperty,_first.Name+" 日本");
        Invoke(styles.Registry,"script/style/new");
        Require(_first.Get("Fontsize")=="72"&&_first.Get("PrimaryColour")=="&H80402010",$"Style selection switch must commit the numeric/color draft exactly (size {_first.Get("Fontsize")}, color {_first.Get("PrimaryColour")}).");
        Require(_first.Name.EndsWith(" 日本",StringComparison.Ordinal)&&model.SelectedEvent!.Style==_first.Name,"The same draft must commit its Unicode rename and update event references before switching.");
        _second=model.ActiveEditor.Document.Styles.Last();
        var scriptList=Named<ListBox>(styles,"ScriptStyles");
        Require(scriptList.SelectedItems?.Count==1&&scriptList.SelectedItem as string==_second.Name,"New style must replace the previous selection with only the created style.");
        Invoke(styles.Registry,"styles/reorder/top");
        Require(ReferenceEquals(model.ActiveEditor.Document.Styles.First(),_second),"Shared reorder toolbar must move the selected script style to the top.");
        Invoke(styles.Registry,"styles/reorder/bottom");
        Require(ReferenceEquals(model.ActiveEditor.Document.Styles.Last(),_second),"Shared reorder toolbar must move the selected script style to the bottom.");
        SelectOne(scriptList,_first.Name);
        Invoke(styles.Registry,"styles/to-library");
        Require(Named<ListBox>(styles,"LibraryStyles").SelectedItems?.Count==1,"Copying one script style must select only its new library preset.");
    }
    private void FinishStyleSwitching()
    {
        var picker=Named<FontPicker>(styles,"StyleFont");
        picker.GetVisualDescendants().OfType<AutoCompleteBox>().Single().SetCurrentValue(AutoCompleteBox.TextProperty,"Missing 日本 字体");
        SelectOne(Named<ListBox>(styles,"ScriptStyles"),_second!.Name);
        var stored=new StyleLibraryStore(model.StyleLibraryPath);
        Require(stored.Editor(stored.Collections[0]).Document.Styles.Any(s=>s.Get("Fontname")=="Missing 日本 字体"),"Library-to-script switching must save the exact missing-font draft.");
        Invoke(styles.Registry,"script/style/delete");
        Require(!model.ActiveEditor!.Document.Styles.Contains(_second)&&model.SelectedEvent!.Style==_first!.Name,"Unused style deletion must succeed without changing event references.");
    }

    private static void SelectOne(ListBox list,string name)
    {
        // Model an ordinary click replacing a multiple selection, without Ctrl.
        list.SelectedItems!.Clear();list.SelectedItem=name;
        Require(list.SelectedItems.Count==1&&list.SelectedItem as string==name,"Style row selection must replace the previous row exactly.");
    }

    private void Capture(Control control,string name,double scale)
    {
        var size=control.Bounds.Size;
        using var bitmap=new RenderTargetBitmap(new PixelSize((int)Math.Ceiling(size.Width*scale),(int)Math.Ceiling(size.Height*scale)),new Vector(96*scale,96*scale));
        bitmap.Render(control);
        var folder=Path.Combine(Path.GetDirectoryName(report)!,"authoring-visuals");Directory.CreateDirectory(folder);
        bitmap.Save(Path.Combine(folder,name+".png"),PngBitmapEncoderOptions.Default);
    }
    private static T Named<T>(Control root,string name) where T:Control=>root.GetVisualDescendants().OfType<T>().Single(c=>c.Name==name);
    private static void Invoke(CommandRegistry registry,string id)
    {
        var result=registry.InvokeAsync(id,new());Require(result.IsCompletedSuccessfully&&result.Result,"Authoring command failed: "+id);
    }
    private static void Require(bool valid,string message){if(!valid)throw new InvalidOperationException(message);}
}
