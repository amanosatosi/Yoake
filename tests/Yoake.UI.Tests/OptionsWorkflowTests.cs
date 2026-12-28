using Xunit;
using Yoake.Core.Automation;
using Yoake.Core.Commands;
using Yoake.Core.Hotkeys;
using Yoake.Core.Settings;
using Yoake.Core.Subtitles;
using Yoake.UI.ViewModels;

namespace Yoake.UI.Tests;

public sealed partial class EditorWorkflowTests
{
    [Fact]
    public async Task FirstDummyVideoInitializesOnlyMissingPlayResAndUndoRestoresUnsetHeaders()
    {
        var baseline = _model.CaptureOptions();
        await _model.ApplyOptionsAsync(baseline, baseline with { EditorPreferences = baseline.EditorPreferences! with
        {
            UseFirstVideoResolution = true, MissingLayoutResolution = MissingLayoutResolutionMode.SetFromVideo
        } });
        var document = _model.ActiveEditor!.Document;
        Assert.Equal("", document.GetScriptInfo("PlayResX"));
        Assert.Equal("", document.GetScriptInfo("PlayResY"));
        var original = document.Serialize();
        Assert.True(await _model.OpenDummyVideoAsync(new() { Width = 640, Height = 360, FrameCount = 12 }));
        Assert.Equal((640, 360), _model.ScriptResolution);
        Assert.Equal("640", document.GetScriptInfo("PlayResX"));
        Assert.Equal("360", document.GetScriptInfo("PlayResY"));
        Assert.Equal("", document.GetScriptInfo("LayoutResX"));
        Assert.Equal("", document.GetScriptInfo("LayoutResY"));
        await Command(CommandIds.EditUndo);
        Assert.Equal(original, document.Serialize());
        Assert.True(await _model.OpenDummyVideoAsync(new() { Width = 320, Height = 180, FrameCount = 12 }));
        Assert.Equal((320, 180), _model.ScriptResolution);
        Assert.Equal("320", document.GetScriptInfo("PlayResX"));
        Assert.Equal("180", document.GetScriptInfo("PlayResY"));
        Assert.Equal("", document.GetScriptInfo("LayoutResX"));
        Assert.Equal("", document.GetScriptInfo("LayoutResY"));
        await Command(CommandIds.EditUndo);
        Assert.Equal(original, document.Serialize());
    }

    [Fact]
    public async Task ExistingSubtitleRetainsPlayResLayoutAndGeometryWhenOpeningDummyVideo()
    {
        var baseline = _model.CaptureOptions();
        await _model.ApplyOptionsAsync(baseline, baseline with { EditorPreferences = baseline.EditorPreferences! with
        {
            ScriptResolutionMismatch = ScriptResolutionMismatchMode.Resample,
            MissingLayoutResolution = MissingLayoutResolutionMode.SetFromScript
        } });
        var path = Path.Combine(_root, "dummy-no-resample.ass");
        var source = AssDocument.CreateNew();
        var editor = new SubtitleEditor(source);
        editor.SetField(source.Events[0], "Text", @"{\pos(40,60)}日本語", "Test position");
        editor.SetScriptInfo(new Dictionary<string, string> { ["PlayResX"] = "1920", ["PlayResY"] = "1080", ["LayoutResX"] = "1280", ["LayoutResY"] = "720" });
        source.Save(path);
        Assert.True(_model.OpenSubtitle(path));
        var original = _model.ActiveEditor!.Document.Serialize();
        var undo = _model.ActiveEditor.Undo.NextUndoName;
        Assert.True(await _model.OpenDummyVideoAsync(new() { Width = 800, Height = 450, FrameCount = 12 }));
        Assert.Equal((1920, 1080), _model.ScriptResolution);
        Assert.Equal("1280", _model.ActiveEditor.Document.GetScriptInfo("LayoutResX"));
        Assert.Equal("720", _model.ActiveEditor.Document.GetScriptInfo("LayoutResY"));
        Assert.Equal(@"{\pos(40,60)}日本語", Assert.Single(_model.Events).Text);
        Assert.Equal(original, _model.ActiveEditor.Document.Serialize());
        Assert.Equal(undo, _model.ActiveEditor.Undo.NextUndoName);
    }

    [Fact]
    public async Task Fixed1080pStyleWorkflowKeepsResolutionWhenOpening360pProxy()
    {
        var baseline = _model.CaptureOptions();
        await _model.ApplyOptionsAsync(baseline, baseline with { EditorPreferences = baseline.EditorPreferences! with
        {
            UseFirstVideoResolution = false, DefaultScriptWidth = 1920, DefaultScriptHeight = 1080,
            ScriptResolutionMismatch = ScriptResolutionMismatchMode.Never,
            MissingLayoutResolution = MissingLayoutResolutionMode.Never
        } });
        await Command(CommandIds.SubtitleNew);
        var document = _model.ActiveEditor!.Document;
        var original = document.Serialize();
        Assert.Equal((1920,1080), _model.ScriptResolution);
        Assert.True(await _model.OpenDummyVideoAsync(new() { Width = 640, Height = 360, FrameCount = 12 }));
        Assert.Equal((1920,1080), _model.ScriptResolution);
        Assert.Equal(original,document.Serialize());
        var source = AssDocument.CreateNew();
        var import = _model.ActiveEditor.PrepareStyleImport(source);
        Assert.Equal((1920,1080),import.SourceResolution);
        Assert.Equal(import.SourceResolution,import.DestinationResolution);
        var imported = _model.ActiveEditor.ApplyStyleImport(import,import.Entries.Select(entry =>
            new StyleImportChoice(entry.Source,entry.Existing is null ? StyleConflictAction.Add : StyleConflictAction.Replace)).ToArray());
        Assert.Single(imported);
        Assert.Equal((1920,1080),_model.ScriptResolution);
    }

    [Fact]
    public async Task StartupPreferenceReopensTheSavedSubtitleThroughItsDocumentSession()
    {
        var baseline = _model.CaptureOptions();
        var path = Path.Combine(_root, "previous.ass");
        AssDocument.CreateNew().Save(path);
        var preference = baseline.EditorPreferences! with { StartupDocument = StartupDocumentMode.ReopenLastSubtitle, LinkedFiles = LinkedFilePolicy.Never };
        var store = new SettingsStore(Path.Combine(_root, "restore-settings.json"));
        store.Save(baseline with { EditorPreferences = preference, RecentFiles = [path] });
        using var fresh = new MainWindowViewModel(new CommandRegistry(), new Yoake.Core.Workspace.WorkspaceManager(), new Yoake.Core.Undo.UndoManager(),
            new Yoake.UI.Services.ThemeService(), store, store.Load());
        Assert.True(await fresh.RestoreStartupSubtitleAsync());
        Assert.Equal(path, fresh.ActiveSubtitlePath);
        Assert.Single(fresh.Tabs);
        Assert.False(await fresh.RestoreStartupSubtitleAsync());
    }

    [Fact]
    public async Task NewDocumentUsesTheSelectedCatalogAndResolutionAndBacksUpTheExistingFile()
    {
        var library = new StyleLibraryStore(_model.StyleLibraryPath);
        var collection = library.Create("Authoring 日本語");
        var style = library.Editor(collection).AddStyle(AssDocument.CreateEmpty().Styles[0]);
        library.Editor(collection).SetField(style, "Name", "Main", "Name catalog style");
        library.Save();
        var baseline = _model.CaptureOptions();
        var edited = baseline with { EditorPreferences = baseline.EditorPreferences! with
        {
            NewDocumentStyleCatalog = collection.Id, UseFirstVideoResolution = false, DefaultScriptWidth = 1280, DefaultScriptHeight = 720,
            AutomaticBackup = true, BackupDirectory = "backups", RecentFilesLimit = 1
        } };
        var old = _model.ActiveEditor!.Document.Serialize();
        await _model.ApplyOptionsAsync(baseline, edited);
        Assert.Equal(old, _model.ActiveEditor.Document.Serialize());
        await Command(CommandIds.SubtitleNew);
        var document = _model.ActiveEditor!.Document;
        Assert.Equal("Main", Assert.Single(document.Events).Style);
        Assert.Equal("1280", document.GetScriptInfo("PlayResX"));
        Assert.Equal("720", document.GetScriptInfo("PlayResY"));
        var path = Path.Combine(_root, "subtitles.ass");
        File.WriteAllText(path, old);
        Assert.True(_model.SaveActiveSubtitle(path));
        var snapshot = Assert.Single(Directory.GetFiles(Path.Combine(_root, "backups"), "*.bak"));
        Assert.Equal(old, File.ReadAllText(snapshot));
        Assert.Contains("PlayResX: 1280", File.ReadAllText(path));
    }
    [Fact]
    public async Task OptionsDraftAppliesTogetherAndSurvivesRestartWithoutChangingDocuments()
    {
        await Command(CommandIds.GridInsertAfter);
        _model.Draft!.Text=@"{\fnSubtitle Font\future(x)}日本語 မြန်မာ é";
        await Command(CommandIds.EditCommit);
        var editor=_model.ActiveEditor!;var source=editor.Document.Serialize();var undo=editor.Undo.NextUndoName;
        _model.Draft.Start="unfinished";var draft=_model.Draft;
        var baseline=_model.CaptureOptions();
        var hotkeys=new HotkeyProfile(_model.HotkeyProfile.Defaults,baseline.HotkeyOverrides);
        hotkeys.Set(HotkeyContext.Default,CommandIds.SubtitleNew,["Ctrl-Alt-K"]);
        var edited=baseline with { UiFontFamily="Noto Sans Myanmar",UiFontSize=17, Theme=ThemePreference.Dark,
            VideoAutoSeek=false,VideoFastJumpStep=25,AudioAutoCommit=true,AudioAutoNext=false,
            AudioSnap=true,AudioSnapDistance=12,AudioLabelFont="Verdana",
            SpectrumQuality=SpectrumQualityMode.High,SpectrumFrequency=SpectrumFrequencyMode.Medium,SpectrumCacheMiB=32,VideoSliderKeyframes=false,VideoVisualAutohide=true,VideoScroll=VideoScrollAction.Pan,
            AudioDefaultDuration=2500,AudioLeadIn=80,AudioLeadOut=200,AudioSpectrum=true,AudioAutoScroll=false,
            ShowOriginal=true,BetterView=false,GridTagDisplay=GridTagDisplayMode.Hidden,
            AutosaveEnabled=false,AutosaveIntervalSeconds=120,RecoveryDirectory="recovery-two",
            HotkeyOverrides=hotkeys.Overrides,GlobalTimingHotkeys=true };
        Assert.NotEqual(edited.UiFontFamily,_model.UiFontFamily);Assert.True(_model.VideoAutoSeek);
        Assert.Equal("Ctrl-N",_model.Actions[CommandIds.SubtitleNew].Shortcut);
        await _model.ApplyOptionsAsync(baseline,edited);
        var saved=new SettingsStore(Path.Combine(_root,"settings.json")).Load();
        Assert.Equal("Noto Sans Myanmar",saved.UiFontFamily);Assert.Equal(17,saved.UiFontSize);
        Assert.Equal(ThemePreference.Dark,saved.Theme);Assert.False(saved.VideoAutoSeek);
        Assert.True(_model.AudioSnap);Assert.Equal(12,saved.AudioSnapDistance);Assert.Equal("Verdana",_model.AudioLabelFont);
        Assert.Equal(SpectrumQualityMode.High,saved.SpectrumQuality);Assert.Equal(SpectrumFrequencyMode.Medium,_model.SpectrumFrequency);Assert.Equal(32,saved.SpectrumCacheMiB);
        Assert.False(_model.VideoSliderKeyframes);Assert.True(_model.VideoVisualAutohide);Assert.Equal(VideoScrollAction.Pan,_model.VideoScroll);
        Assert.Equal(25,saved.VideoFastJumpStep);Assert.Equal(2500,saved.AudioDefaultDuration);
        Assert.Equal(80,saved.AudioLeadIn);Assert.Equal(200,saved.AudioLeadOut);
        Assert.True(_model.AudioAutoCommit);Assert.False(_model.AudioAutoNext);Assert.True(_model.IsAudioSpectrum);
        Assert.False(_model.AudioAutoScroll);Assert.True(_model.ShowOriginal);Assert.False(_model.BetterView);
        Assert.Equal(GridTagDisplayMode.Hidden,_model.GridTagDisplay);Assert.False(_model.AutosaveEnabled);
        Assert.EndsWith("recovery-two",_model.RecoveryDirectory);Assert.Equal(120,_model.AutosaveIntervalSeconds);
        Assert.Equal("Ctrl-Alt-K",_model.Actions[CommandIds.SubtitleNew].Shortcut);
        Assert.Equal("Ctrl-Alt-K",new HotkeyProfile(_model.HotkeyProfile.Defaults,saved.HotkeyOverrides).EffectiveGestures(CommandIds.SubtitleNew,HotkeyContext.Default).Single());
        Assert.Same(draft,_model.Draft);Assert.Equal("unfinished",draft.Start);
        Assert.Same(editor,_model.ActiveEditor);Assert.Equal(source,editor.Document.Serialize());Assert.Equal(undo,editor.Undo.NextUndoName);
    }

    [Fact]
    public async Task OptionsMergePreservesPreferencesChangedOutsideDialogAndRecentFiles()
    {
        var baseline=_model.CaptureOptions();var edited=baseline with { UiFontSize=16 };
        await Command("video/autoseek");await Command("audio/timing/preferences",new AudioTimingPreferencesRequest(4000,50,150));
        var path=Path.Combine(_root,"recent.ass");File.WriteAllText(path,"[Events]\nFormat: "+string.Join(',',AssDocument.EventFormat)+"\n");
        Assert.True(_model.OpenSubtitle(path));
        var notified = new List<string?>();
        _model.PropertyChanged += (_, change) => notified.Add(change.PropertyName);
        await _model.ApplyOptionsAsync(baseline,edited);
        var saved=new SettingsStore(Path.Combine(_root,"settings.json")).Load();
        Assert.False(saved.VideoAutoSeek);Assert.Equal(4000,saved.AudioDefaultDuration);Assert.Contains(path,saved.RecentFiles);Assert.Equal(16,saved.UiFontSize);
        Assert.Contains(nameof(MainWindowViewModel.UiFontSize), notified);
        Assert.DoesNotContain(nameof(MainWindowViewModel.IsAudioSpectrum), notified);
        Assert.DoesNotContain(nameof(MainWindowViewModel.AutomationAutoloadDirectories), notified);
    }

    [Fact]
    public async Task GlobalAutomationSkinApplyRefreshesMacrosWithoutNotifyingForOrdinarySettings()
    {
        var baseline = _model.CaptureOptions();
        var workspace = baseline.AutomationWorkspace ?? new AutomationWorkspacePreferences();
        var changes = new List<string?>();
        _model.PropertyChanged += (_, change) => changes.Add(change.PropertyName);

        await _model.ApplyOptionsAsync(baseline, baseline with
        {
            AutomationWorkspace = workspace with
            {
                GlobalSkin = workspace.GlobalSkin with
                {
                    Mode = AutomationGlobalSkinMode.OverrideAll,
                    SkinId = "settings-notification-test"
                }
            }
        });

        Assert.Contains(nameof(MainWindowViewModel.AutomationPreferences), changes);
        Assert.Contains(nameof(MainWindowViewModel.AutomationMacros), changes);

        changes.Clear();
        baseline = _model.CaptureOptions();
        await _model.ApplyOptionsAsync(baseline, baseline with
        {
            UiFontSize = baseline.UiFontSize == 16 ? 17 : 16
        });

        Assert.DoesNotContain(nameof(MainWindowViewModel.AutomationPreferences), changes);
        Assert.DoesNotContain(nameof(MainWindowViewModel.AutomationMacros), changes);
    }

    [Fact]
    public async Task FailedOptionsWriteDoesNotPublishAnyPreferenceOrBindings()
    {
        var baseline=_model.CaptureOptions();var shortcut=_model.Actions[CommandIds.SubtitleNew].Shortcut;
        var hotkeys=new HotkeyProfile(_model.HotkeyProfile.Defaults,baseline.HotkeyOverrides);
        hotkeys.Set(HotkeyContext.Default,CommandIds.SubtitleNew,["Ctrl-Alt-K"]);
        // A directory occupying the destination reliably fails atomic replacement on all platforms.
        Directory.CreateDirectory(Path.Combine(_root,"settings.json"));
        var failure=await Assert.ThrowsAnyAsync<Exception>(()=>_model.ApplyOptionsAsync(baseline,baseline with {
            UiFontSize=20,VideoAutoSeek=false,AudioLeadIn=500,HotkeyOverrides=hotkeys.Overrides }));
        Assert.True(failure is IOException or UnauthorizedAccessException);
        Assert.Equal(baseline.UiFontSize,_model.UiFontSize);Assert.True(_model.VideoAutoSeek);
        Assert.Equal(100,_model.AudioTimingLeadIn);Assert.Equal(shortcut,_model.Actions[CommandIds.SubtitleNew].Shortcut);
    }
    [Fact]
    public async Task InvalidRecoveryOrAutomationPathCannotPartiallyApplyOtherPreferences()
    {
        var baseline=_model.CaptureOptions();
        await Assert.ThrowsAsync<ArgumentException>(()=>_model.ApplyOptionsAsync(baseline,baseline with { UiFontSize=20,RecoveryDirectory="bad\0path" }));
        Assert.Equal(baseline.UiFontSize,_model.UiFontSize);
        await Assert.ThrowsAsync<ArgumentException>(()=>_model.ApplyOptionsAsync(baseline,baseline with { UiFontSize=20,AutomationIncludeDirectories=["bad\0path"] }));
        Assert.Equal(baseline.UiFontSize,_model.UiFontSize);Assert.False(File.Exists(Path.Combine(_root,"settings.json")));
    }
}
