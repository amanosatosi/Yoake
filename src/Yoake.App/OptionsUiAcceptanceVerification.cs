using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls.Presenters;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Yoake.Core.Settings;
using Yoake.Core.Logging;
using Yoake.UI;
using Yoake.UI.Controls;
using Yoake.UI.ViewModels;

namespace Yoake.App;

// Runs against the shipping controls in a native window, then repeats in a
// second process using the same profile to verify actual restart persistence.
internal sealed class OptionsUiAcceptanceVerification(IClassicDesktopStyleApplicationLifetime desktop,
    MainWindow window, MainWindowViewModel model, StartupOptions options)
{
    private bool _shortcutSearchChecked;
    private readonly DispatcherTimer _timer=new() { Interval=TimeSpan.FromMilliseconds(180) };
    private OptionsWindow? _dialog;
    private int _stage;private bool _ticking;private bool _initialAudioLockScroll;
    private double? _initialSize;
    private string _source="";
    private T Get<T>(string name) where T:Control => _dialog!.FindControl<T>(name) ?? throw new InvalidOperationException("Missing Options control: "+name);
    public void Start() { _timer.Tick+=Tick;window.Opened+=(_,_)=>_timer.Start(); }
    private async void Tick(object? sender,EventArgs args)
    {
        if(_ticking)return;_ticking=true;options.MarkStartupVerified();
        try
        {
            switch(_stage++)
            {
                case 0:
                    _initialSize=model.UiFontSize;
                    _initialAudioLockScroll=model.AudioLockScroll;
                    if(File.Exists(Path.Combine(options.ProfileDirectory!,"options-tested")))Require(_initialSize==15,"Font size must persist across process restart.");
                    _source=model.ActiveEditor!.Document.Serialize();
                    Open();return;
                case 1:
                    Require(!Get<TreeView>("OptionsCategories").Items.OfType<TreeViewItem>().Any(item=>Equals(item.Tag,"External tools")),"Retired external tools category must not appear.");
                    Require(!Get<Button>("OptionsApply").IsEnabled,"Apply starts disabled with an unchanged draft.");
                    Require(!model.Actions.ContainsKey("tool/assdraw"),"Retired standalone drawing command must not be registered.");
                    if(!_shortcutSearchChecked){Get<TextBox>("OptionsSearch").Text="assistant translation";_stage=11;return;}
                    Require(_dialog!.TryGetPlatformHandle() is { Handle:not 0 }&&!_dialog.ShowInTaskbar,"Options must be a real owned native window without a separate taskbar entry.");
                    _dialog!.SelectSettingsPage("Appearance/Fonts");
                    Get<NumericUpDown>("UiFontSize").Value=24;Get<FontPicker>("UiFontFamily").OpenBrowser();return;
                case 2:
                    if(Get<FontPicker>("UiFontFamily").InstalledFamilies.Count==0){_stage--;return;}
                    Require(Get<FontPicker>("UiFontFamily").BrowserList.Items.Count>0,"The installed-font browser must populate real families.");
                    Get<FontPicker>("UiFontFamily").CloseBrowser();
                    Require((double)Application.Current!.Resources["YoakeUiFontSize"]! == 24,"Font preview must update application resources.");
                    Require(model.UiFontSize==_initialSize,"Preview must not publish settings.");
                    Require(window.FindControl<MenuItem>("EditMenu")!.FontSize==24,"Menus must receive live typography.");
                    Require(window.FindControl<MenuItem>("EditMenu")!.Bounds.Height>=26,"The menu row must reflow with enlarged fonts.");
                    var gridRow=window.FindControl<ListBox>("SubtitleRows")!.ContainerFromIndex(0) as Control;
                    Require(gridRow is { Bounds.Height:>=40 },"Subtitle grid containers must reflow with enlarged fonts.");
                    Require(window.FindControl<TextBox>("LineStart")!.Bounds.Width>=180,"Timing fields must expand with UI typography.");
                    _dialog!.Width=620;_dialog.Height=360;return;
                case 3:
                    foreach(var name in new[] { "RestoreOptionsDefaults","OptionsApply","OptionsOk","OptionsCancel" })
                    {
                        var button=Get<Button>(name);var origin=button.TranslatePoint(default,_dialog!);
                        Require(button.IsEffectivelyVisible&&button.Bounds.Width>0&&origin is {} point&&point.X>=0&&point.Y>=0&&point.X+button.Bounds.Width<=_dialog!.ClientSize.Width+.5&&point.Y+button.Bounds.Height<=_dialog.ClientSize.Height+.5,
                            "Every footer action must fit inside the compact client area at 24pt: "+name+" · "+origin+" · "+button.Bounds+" · "+_dialog!.ClientSize+" · root "+(_dialog.Content as Control)?.Bounds+" · children "+string.Join(";",(_dialog.Content as Grid)!.Children.Select(c=>c.GetType().Name+" "+c.Bounds+" desired "+c.DesiredSize))+" · default font "+Avalonia.Media.FontManager.Current.DefaultFontFamily.Name);
                    }
                    Require(_dialog!.ClientSize.Height<=360&&Get<ScrollViewer>("OptionsContent").Viewport.Height>=80,"Minimum-size Settings must leave a usable scrolling preference viewport.");
                    Capture(Path.ChangeExtension(options.VerificationReport!, ".compact.png"));
                    Press(Get<Button>("OptionsCancel"));return;
                case 4:
                    var appliedFamily=Application.Current!.Resources["YoakeUiFontFamily"];
                    Get<FontPicker>("UiFontFamily").FontName="Yoake discarded late preview 日本語";Get<NumericUpDown>("UiFontSize").Value=24;
                    Require(ReferenceEquals(appliedFamily,Application.Current.Resources["YoakeUiFontFamily"]),"Closed Options controls must not overwrite the restored family through a late update.");
                    Require((double)Application.Current!.Resources["YoakeUiFontSize"]! == (_initialSize??12),"Cancel restores the applied font.");
                    Require(model.UiFontSize==_initialSize,"Cancel must not save the font.");
                    Open();return;
                case 5:
                    Get<TextBox>("OptionsSearch").Text="lead-out";return;
                case 6:
                    NavigateResult("Lead-out");
                    Require(_dialog!.CurrentSettingsPage=="Audio/Timing"&&Get<NumericUpDown>("AudioLeadOut").IsEffectivelyVisible,"Search navigates to the actual setting on its page.");
                    Require(!Get<NumericUpDown>("UiFontSize").IsEffectivelyVisible,"Search must hide unrelated settings.");
                    Get<NumericUpDown>("AudioLeadOut").Value=425;
                    _dialog.SelectSettingsPage("Hotkeys");
                    Get<CheckBox>("GlobalTimingHotkeysEditor").IsChecked=true;
                    Get<TextBox>("OptionsSearch").Text="global timing";
                    NavigateResult("Global timing keypad overrides");
                    Require(Get<CheckBox>("GlobalTimingHotkeysEditor").IsChecked==true,"Search must retain the staged shortcut value.");
                    _dialog.SelectSettingsPage("Backup & Recovery");
                    Get<NumericUpDown>("AutosaveInterval").Value=90;
                    _dialog!.SelectSettingsPage("Audio");
                    Require(Get<CheckBox>("AudioLinkVolume").IsEffectivelyVisible,"Audio options expose the amplitude/volume link.");
                    Get<CheckBox>("AudioLinkVolume").IsChecked=true;
                    _dialog.SelectSettingsPage("Audio/Display");
                    Get<CheckBox>("AudioWheelZoom").IsChecked=true;
                    Get<CheckBox>("AudioDialogueKeyframes").IsChecked=false;
                    Get<NumericUpDown>("AudioBoundaryThickness").Value=4;
                    Get<ComboBox>("AudioInactiveLines").SelectedItem=AudioInactiveLineMode.PreviousAndNext;
                    // This acceptance runs again against the profile written by
                    // its first pass. Toggle a real setting on every pass so
                    // Apply remains enabled even when the other values already
                    // match the restored profile.
                    Get<CheckBox>("AudioLockScroll").IsChecked=!_initialAudioLockScroll;
                    _dialog!.SelectSettingsPage("Appearance/Fonts");
                    Get<NumericUpDown>("UiFontSize").Value=null;Press(Get<Button>("OptionsApply"));
                    Require(model.UiFontSize==_initialSize&&model.AudioLockScroll==_initialAudioLockScroll,"An incomplete numeric setting must not partially save any category.");
                    Get<NumericUpDown>("UiFontSize").Value=15;
                    Get<NumericUpDown>("EditFontSize").Value=19;
                    Get<FontPicker>("UiFontFamily").FontName="Yoake missing test font 日本語";
                    _dialog.SelectSettingsPage("Appearance/Themes");
                    Get<ComboBox>("ThemePreference").SelectedItem=ThemePreference.Dark;
                    Press(Get<Button>("OptionsApply"));return;
                case 7:
                    Require(model.UiFontSize==15&&model.AutosaveIntervalSeconds==90&&model.GlobalTimingHotkeys&&model.AudioVolumeLinked&&!model.IsVolumeIndependent,"Apply must publish all categories together, including linked volume.");
                    Require(model.AudioWheelZoom&&!model.AudioDialogueKeyframes&&model.AudioBoundaryThickness==4&&model.AudioInactiveLines==AudioInactiveLineMode.PreviousAndNext&&model.AudioLockScroll!=_initialAudioLockScroll,"Aegisub audio preferences must publish to the live runtime.");
                    Require(Application.Current!.ActualThemeVariant==Avalonia.Styling.ThemeVariant.Dark,"Applying dark appearance must update the real native window theme.");
                    Require(model.UiFontFamily=="Yoake missing test font 日本語","Missing families must retain the requested name with fallback rendering.");
                    var saved=new SettingsStore(Path.Combine(options.ProfileDirectory!,"settings.json")).Load();
                    Require(saved.UiFontSize==15&&saved.AutosaveIntervalSeconds==90&&saved.AudioLeadOut==425&&saved.EditorPreferences?.EditFont.Size==19,"Apply must persist all categories.");
                    Require(saved.AudioWheelZoom==true&&saved.AudioDialogueKeyframes==false&&saved.AudioBoundaryThickness==4&&saved.AudioInactiveLines==AudioInactiveLineMode.PreviousAndNext&&saved.AudioLockScroll==!_initialAudioLockScroll,"Audio preferences must persist.");
                    Require(!Get<Button>("OptionsApply").IsEnabled,"Apply disables after a successful commit.");
                    _dialog!.SelectSettingsPage("Appearance/Fonts");
                    Get<MenuItem>("ResetSettingsCategory").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));return;
                case 8:
                    Require(Get<NumericUpDown>("UiFontSize").Value==12,"Restore category defaults resets appearance draft.");
                    _dialog!.SelectSettingsPage("Backup & Recovery");
                    Require(Get<NumericUpDown>("AutosaveInterval").Value==90,"Restore defaults must preserve other categories.");
                    Get<TextBox>("RecoveryDirectory").Focus();return;
                case 9:
                    var presenter=Get<TextBox>("RecoveryDirectory").GetVisualDescendants().OfType<TextPresenter>().Single();
                    presenter.PreeditText="မြန်မာ";Key(Get<TextBox>("RecoveryDirectory"),Avalonia.Input.Key.Escape);
                    Require(_dialog!.IsVisible&&presenter.PreeditText=="မြန်မာ","IME preedit Escape must not close Options.");
                    presenter.PreeditText=null;
                    _dialog.SelectSettingsPage("Appearance/Themes");
                    Get<ComboBox>("ThemePreference").SelectedItem=ThemePreference.Light;
                    Require(Application.Current!.ActualThemeVariant==ThemeVariant.Light,"Theme previews before Apply.");
                    Press(Get<Button>("OptionsCancel"));return;
                case 10:
                    Require(model.UiFontSize==15&&model.AutosaveIntervalSeconds==90,"Cancel after Apply keeps the applied values and discards later resets.");
                    Require(_source==model.ActiveEditor!.Document.Serialize(),"Settings must preserve exact subtitle source.");
                    Require(Application.Current!.ActualThemeVariant==ThemeVariant.Dark,"Cancel restores the last applied theme.");
                    Open();
                    Require(_dialog!.CurrentSettingsPage=="Appearance/Themes","Reopening Settings restores the selected page.");
                    _dialog.Width=820;_dialog.Height=580;
                    _stage=13;return;
                case 11:
                    NavigateResult("Translation Assistant");return;
                case 12:
                    Require(_dialog!.CurrentSettingsPage=="Hotkeys"&&Get<TextBox>("HotkeyFilter").Text=="assistant translation","Shortcut search must navigate without losing the query.");
                    Require(Get<ListBox>("HotkeyCommands").Items.Cast<object>().Any(item=>item.ToString()!.EndsWith(" · tool/translation_assistant",StringComparison.Ordinal)),"Multi-word shortcut filtering must find the actual Translation Assistant command.");
                    _shortcutSearchChecked=true;_stage=1;return;
                case 13:
                    _timer.Stop();
                    await CapturePagesAsync();
                    _dialog!.Close();
                    File.WriteAllText(Path.Combine(options.ProfileDirectory!,"options-tested"),"passed");
                    options.FinishVerification("PASS: Native Settings navigation and search, shared draft, compact layout, fonts, theme preview and rollback, scoped defaults, IME, profile restart, and both theme screenshot sets.\n");
                    StartupDiagnostics.Complete();desktop.Shutdown(0);return;
            }
        }
        catch(Exception error) { _timer.Stop();Program.Fatal("Options acceptance stage "+_stage,error);desktop.Shutdown(1); }
        finally { _ticking=false; }
        await Task.CompletedTask;
    }
    private void NavigateResult(string label)
    {
        var results = Get<ListBox>("OptionsSearchResults");
        Require(results.IsEffectivelyVisible, "Search results must be visible.");
        var match = results.Items.FirstOrDefault(item => item?.ToString()?.StartsWith(label, StringComparison.OrdinalIgnoreCase) == true);
        Require(match is not null, "Search result is missing: " + label);
        results.SelectedItem = match;
        Key(results, Avalonia.Input.Key.Enter);
    }

    private async Task CapturePagesAsync()
    {
        var directory = Path.Combine(Path.GetDirectoryName(options.VerificationReport!)!, Path.GetFileNameWithoutExtension(options.VerificationReport!) + "-settings");
        Directory.CreateDirectory(directory);
        string[] pages =
        [
            "General", "General/Default Styles", "Subtitle Editing", "Subtitle Editing/Edit Box", "Subtitle Editing/Subtitle Grid",
            "Subtitle Editing/Character Counter", "Audio", "Audio/Timing", "Audio/Display", "Audio/Karaoke", "Video",
            "Video/Playback & Navigation", "Video/Visual Tools", "Video/Resolution & Color Matrix", "Appearance",
            "Appearance/Themes", "Appearance/Fonts", "Appearance/Colors", "Appearance/Icons & Toolbar", "Hotkeys",
            "Backup & Recovery", "Automation", "Automation/Script Loading", "Automation/Script Appearance", "Advanced",
            "Advanced/Audio", "Advanced/Video", "Advanced/Renderer", "Advanced/Performance"
        ];
        foreach (var (theme, name) in new[] { (ThemeVariant.Light, "light"), (ThemeVariant.Dark, "dark") })
        {
            _dialog!.RequestedThemeVariant = theme;
            Get<ComboBox>("OptionsColorScheme").SelectedIndex = theme == ThemeVariant.Dark ? 1 : 0;
            foreach (var page in pages)
            {
                _dialog.SelectSettingsPage(page);
                await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
                Require(_dialog.CurrentSettingsPage == page, "Cannot open Settings page: " + page);
                Require(_dialog.ActualThemeVariant == theme, "Settings screenshot must use the requested theme.");
                var file = page.Replace("/", "-").Replace(" & ", "-").Replace(" ", "-").ToLowerInvariant();
                Capture(Path.Combine(directory, name + "-" + file + ".png"));
            }
        }
    }

    private void Capture(string path)
    {
        var size = _dialog!.ClientSize;
        using var capture = new RenderTargetBitmap(new PixelSize((int)Math.Ceiling(size.Width), (int)Math.Ceiling(size.Height)), new Vector(96, 96));
        capture.Render(_dialog);
        capture.Save(path);
    }

    private void Open() { _dialog=new(model);_dialog.Show(window); }
    private static void Press(Control control) { Require(control.Focus(),"Options action must be focusable.");Key(control,Avalonia.Input.Key.Enter); }
    private static void Key(Control control,Key key) => control.RaiseEvent(new KeyEventArgs { RoutedEvent=InputElement.KeyDownEvent,Key=key,Source=control });
    private static void Require(bool condition,string message) { if(!condition)throw new InvalidOperationException(message); }
}
