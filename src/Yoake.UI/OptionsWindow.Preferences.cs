using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Yoake.Core.Settings;
using Yoake.Core.Subtitles;
using Yoake.UI.Controls;
using Yoake.UI.ViewModels;

namespace Yoake.UI;

public sealed partial class OptionsWindow
{
    private sealed record CatalogChoice(Guid? Id, string Name)
    {
        public override string ToString() => Name;
    }

    private static EditorPreferences Preferences(AppSettings settings) => settings.EditorPreferences ?? new();
    private static AppSettings Edit(AppSettings settings, Func<EditorPreferences, EditorPreferences> edit) =>
        settings with { EditorPreferences = edit(Preferences(settings)) };

    private void AddOrganizedPreferences(AppSettings defaults)
    {
        void TogglePreference(string page, string label, string description, string name,
            Func<EditorPreferences, bool> read, Func<EditorPreferences, bool, EditorPreferences> write) =>
            Toggle(page, label, description, name, s => read(Preferences(s)), (s, value) => Edit(s, prefs => write(prefs, value)), defaults);
        void NumberPreference(string page, string label, string description, string name, int min, int max,
            Func<EditorPreferences, int> read, Func<EditorPreferences, int, EditorPreferences> write) =>
            Number(page, label, description, name, min, max, s => read(Preferences(s)), (s, value) => Edit(s, prefs => write(prefs, (int)value)), defaults);
        void TextPreference(string page, string label, string description, string name,
            Func<EditorPreferences, string?> read, Func<EditorPreferences, string, EditorPreferences> write) =>
            TextSetting(page, label, description, name, s => read(Preferences(s)) ?? "", (s, value) => Edit(s, prefs => write(prefs, value)), defaults);
        void ChoicePreference<T>(string page, string label, string description, string name, (T Value, string Text)[] values,
            Func<EditorPreferences, T> read, Func<EditorPreferences, T, EditorPreferences> write) where T : Enum
        {
            var choices = values.Select(item => new LabeledChoice<T>(item.Value, item.Text)).ToArray();
            ChoiceSetting(page, label, description, name, choices,
                s => choices.First(item => Equals(item.Value, read(Preferences(s)))),
                (s, choice) => Edit(s, prefs => write(prefs, choice.Value)), defaults);
        }

        const string general = "General";
        ChoicePreference<StartupDocumentMode>(general, "On startup", "After the window opens, start blank, reopen the latest subtitle or restore the previous saved tabs.",
            "StartupDocument", [(StartupDocumentMode.NewDocument, "New subtitle"), (StartupDocumentMode.ReopenLastSubtitle, "Reopen last subtitle"), (StartupDocumentMode.RestoreWorkspace, "Restore previous workspace")],
            p => p.StartupDocument, (p, value) => p with { StartupDocument = value });
        ChoiceSetting(general, "Automatically load linked files", "Subtitle project video, audio, timecodes and keyframes on open.", "LinkedFiles",
            Enum.GetValues<LinkedFilePolicy>(), s => Preferences(s).LinkedFiles, (s, value) => Edit(s, prefs => prefs with { LinkedFiles = value }), defaults);
        TogglePreference(general, "Save project view in subtitle files", "Write the active line, grid scroll and video position, zoom and aspect on save.",
            "SaveProjectView", p => p.SaveProjectView, (p, value) => p with { SaveProjectView = value });
        NumberPreference(general, "Undo history limit", "Maximum number of undo operations retained per document. Zero is unlimited.",
            "UndoLimit", 0, 10000, p => p.UndoLimit, (p, value) => p with { UndoLimit = value });
        NumberPreference(general, "Recent files limit", "Entries kept in each subtitle and media history. Zero disables the lists.",
            "RecentFilesLimit", 0, 100, p => p.RecentFilesLimit, (p, value) => p with { RecentFilesLimit = value });
        NumberPreference(general, "Find / Replace history limit", "Entries kept in each search history. Zero disables both histories.",
            "FindReplaceHistoryLimit", 0, 100, p => p.FindReplaceHistoryLimit, (p, value) => p with { FindReplaceHistoryLimit = value });

        const string styles = "General/Default Styles";
        var catalogs = new List<CatalogChoice> { new(null, "Built-in style") };
        try { catalogs.AddRange(new StyleLibraryStore(_model.StyleLibraryPath).Collections.Select(item => new CatalogChoice(item.Id, item.Name))); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        { AddInformation(styles, "Style library", "The style library could not be read. " + error.Message); }
        if (Preferences(_draft).NewDocumentStyleCatalog is { } savedId && catalogs.All(choice => choice.Id != savedId))
            catalogs.Add(new(savedId, "Unavailable catalog"));
        ChoiceSetting(styles, "New subtitle catalog", "Copy styles and associated Mangetsu declarations from the selected catalog when creating a document.",
            "NewDocumentStyleCatalog", catalogs.ToArray(), s => catalogs.FirstOrDefault(choice => choice.Id == Preferences(s).NewDocumentStyleCatalog) ?? catalogs[0],
            (s, value) => Edit(s, prefs => prefs with { NewDocumentStyleCatalog = value.Id }), defaults);
        TextPreference(styles, "Default subtitle style", "Use this style for the first line when available in the new document.",
            "DefaultSubtitleStyle", p => p.DefaultSubtitleStyle, (p, value) => p with { DefaultSubtitleStyle = value });

        const string edit = "Subtitle Editing/Edit Box";
        TogglePreference(edit, "Syntax highlighting", "Color ASS tags, parameters and other syntax in the subtitle and original text editors.",
            "SyntaxHighlighting", p => p.SyntaxHighlighting, (p, value) => p with { SyntaxHighlighting = value });
        TogglePreference(edit, "Shift+Enter inserts a soft line break", "Use the ASS soft newline instead of a hard newline for the default shortcut.",
            "ShiftEnterSoftBreak", p => p.ShiftEnterSoftBreak, (p, value) => p with { ShiftEnterSoftBreak = value });
        TogglePreference(edit, "Display line breaks inside override blocks", "Better View displays hard line breaks found inside overrides.",
            "BreaksInsideOverrides", p => p.BreaksInsideOverrides, (p, value) => p with { BreaksInsideOverrides = value });
        TogglePreference(edit, "Compact motion-data display", "Better View collapses recognized motion-data blocks in the editor and grid.",
            "CompactMotionData", p => p.CompactMotionData, (p, value) => p with { CompactMotionData = value });

        const string grid = "Subtitle Editing/Subtitle Grid";
        TogglePreference(grid, "Focus grid on click", "Move keyboard focus from the editor to the subtitle grid when clicking a row.",
            "GridFocusOnClick", p => p.GridFocusOnClick, (p, value) => p with { GridFocusOnClick = value });
        TogglePreference(grid, "Highlight subtitles visible in the current frame", "Mark dialogue active at the current video position.",
            "HighlightCurrentFrame", p => p.HighlightCurrentFrame, (p, value) => p with { HighlightCurrentFrame = value });
        TogglePreference(grid, "Show line fold markers", "Show the fold controls beside line numbers. Existing folds and commands remain available.",
            "ShowFoldMarkers", p => p.ShowFoldMarkers, (p, value) => p with { ShowFoldMarkers = value });
        Toggle(grid, "Show Mangetsu metadata", "Display the initial Mangetsu style declarations without editing the script.",
            "ShowMangetsuMetadata", s => s.ShowMangetsuMetadata, (s, value) => s with { ShowMangetsuMetadata = value }, defaults);
        TextPreference(grid, "Hidden tag placeholder", "Text shown in place of each override block in Hidden mode. Leave blank to omit the block entirely.",
            "HiddenTagPlaceholder", p => p.HiddenTagPlaceholder, (p, value) => p with { HiddenTagPlaceholder = value });

        const string counter = "Subtitle Editing/Character Counter";
        void CounterNumber(string label, string description, string name, Func<CharacterCounterPreferences, int> read,
            Func<CharacterCounterPreferences, int, CharacterCounterPreferences> write) =>
            NumberPreference(counter, label, description, name, 0, 999, p => read(p.CharacterCounter),
                (p, value) => p with { CharacterCounter = write(p.CharacterCounter, value) });
        CounterNumber("Maximum characters per line", "Warn when a visual line exceeds this number of characters. Zero disables this warning.",
            "MaxLineLength", p => p.MaxLineLength, (p, value) => p with { MaxLineLength = value });
        CounterNumber("Characters per second warning", "Warn at this reading speed. Zero disables this warning.",
            "WarningCps", p => p.WarningCps, (p, value) => p with { WarningCps = value });
        CounterNumber("Characters per second error", "Flag this reading speed as an error. Zero disables this check.",
            "ErrorCps", p => p.ErrorCps, (p, value) => p with { ErrorCps = value });
        TogglePreference(counter, "Ignore whitespace", "Do not count spaces, nonbreaking spaces or tabs toward length or reading speed.",
            "CounterIgnoreWhitespace", p => p.CharacterCounter.IgnoreWhitespace,
            (p, value) => p with { CharacterCounter = p.CharacterCounter with { IgnoreWhitespace = value } });
        TogglePreference(counter, "Ignore punctuation", "Exclude Unicode punctuation such as Japanese brackets and Myanmar punctuation.",
            "CounterIgnorePunctuation", p => p.CharacterCounter.IgnorePunctuation,
            (p, value) => p with { CharacterCounter = p.CharacterCounter with { IgnorePunctuation = value } });

        TogglePreference("Audio/Display", "Current frame range", "Shade the duration of the current video frame on the audio timeline.",
            "AudioCurrentFrameRange", p => p.AudioCurrentFrameRange, (p, value) => p with { AudioCurrentFrameRange = value });
        TogglePreference("Audio/Display", "Previous frame range", "Shade the preceding video frame on the audio timeline.",
            "AudioPreviousFrameRange", p => p.AudioPreviousFrameRange, (p, value) => p with { AudioPreviousFrameRange = value });
        TogglePreference("Audio/Timing", "Enable Dialog Time Changer", "Use Shift+left-drag to trim, split or move the boundary between events.",
            "DialogTimeChanger", p => p.DialogTimeChanger, (p, value) => p with { DialogTimeChanger = value });
        TogglePreference("Audio/Timing", "Left-drag adjusts the nearest marker", "Start a dialogue timing drag outside the marker’s grab area.",
            "AudioDragNearestMarker", p => p.AudioDragNearestMarker, (p, value) => p with { AudioDragNearestMarker = value });
        TogglePreference("Video/Playback & Navigation", "Automatically open audio with video", "Load embedded audio when the active document has no audio provider.",
            "AutoOpenVideoAudio", p => p.AutoOpenVideoAudio, (p, value) => p with { AutoOpenVideoAudio = value });
        NumberPreference("Video/Playback & Navigation", "Decoded frame cache (MiB)",
            "RAM limit for recently decoded video frames. Zero disables the cache; subtitle rendering remains live.",
            "VideoFrameCacheMiB", 0, 1024, p => p.VideoFrameCacheMiB, (p, value) => p with { VideoFrameCacheMiB = value });
        TextPreference("Video/Playback & Navigation", "Screenshot directory", "Directory for PNG snapshots. Leave blank to use the existing video or subtitle location.",
            "ScreenshotDirectory", p => p.ScreenshotDirectory, (p, value) => p with { ScreenshotDirectory = value });
        NumberPreference("Video/Visual Tools", "Shape handle size", "Visual handle diameter in logical pixels. The hit area grows with the handle.",
            "VisualHandleSize", 4, 24, p => p.VisualHandleSize, (p, value) => p with { VisualHandleSize = value });
        const string resolution = "Video/Resolution & Color Matrix";
        TogglePreference(resolution, "Use resolution of first video opened", "When enabled, new scripts have no PlayRes until a video is opened. Disable to keep a fixed script resolution for style templates and proxy video.",
            "UseFirstVideoResolution", p => p.UseFirstVideoResolution, (p, value) => p with { UseFirstVideoResolution = value });
        NumberPreference(resolution, "Default script width", "PlayResX for new subtitle documents.", "DefaultScriptWidth",
            1, 16384, p => p.DefaultScriptWidth, (p, value) => p with { DefaultScriptWidth = value });
        NumberPreference(resolution, "Default script height", "PlayResY for new subtitle documents.", "DefaultScriptHeight",
            1, 16384, p => p.DefaultScriptHeight, (p, value) => p with { DefaultScriptHeight = value });
        ChoicePreference<ScriptResolutionMismatchMode>(resolution, "Match video resolution on open", "Never preserves an existing PlayRes. Ask offers keeping, setting headers only, or resampling. Exact integer multiples are preserved.",
            "ScriptResolutionMismatch", [(ScriptResolutionMismatchMode.Never, "Never"), (ScriptResolutionMismatchMode.Ask, "Ask"), (ScriptResolutionMismatchMode.Set, "Always set"), (ScriptResolutionMismatchMode.Resample, "Always resample (ask if aspect ratio changes)")],
            p => p.ScriptResolutionMismatch, (p, value) => p with { ScriptResolutionMismatch = value });
        ChoicePreference<MissingLayoutResolutionMode>(resolution, "Set missing layout resolution", "Supply LayoutRes when it is absent.",
            "MissingLayoutResolution", [(MissingLayoutResolutionMode.Never, "Never"), (MissingLayoutResolutionMode.Ask, "Ask"),
                (MissingLayoutResolutionMode.SetFromVideo, "Use video resolution"), (MissingLayoutResolutionMode.SetFromScript, "Use script resolution")],
            p => p.MissingLayoutResolution, (p, value) => p with { MissingLayoutResolution = value });
        ChoicePreference<LayoutResolutionMismatchMode>(resolution, "Ask about layout resolution mismatch", "Confirm before replacing a stored LayoutRes with the video dimensions.",
            "LayoutResolutionMismatch", [(LayoutResolutionMismatchMode.Never, "Never"), (LayoutResolutionMismatchMode.AspectRatioChanges, "When aspect ratio changes"),
                (LayoutResolutionMismatchMode.Always, "Always")], p => p.LayoutResolutionMismatch, (p, value) => p with { LayoutResolutionMismatch = value });

        AddFontArea("Subtitle edit box", "EditFont", p => p.EditFont, (p, font) => p with { EditFont = font }, defaults);
        AddFontArea("Subtitle grid", "GridFont", p => p.GridFont, (p, font) => p with { GridFont = font }, defaults);
        AddFontArea("Original-text editor", "OriginalFont", p => p.OriginalFont, (p, font) => p with { OriginalFont = font }, defaults);
        AddColorPreferences();
        NumberPreference("Appearance/Icons & Toolbar", "Toolbar icon size", "Main toolbar icon width and height in logical pixels.",
            "ToolbarIconSize", 12, 28, p => p.ToolbarIconSize, (p, value) => p with { ToolbarIconSize = value });

        const string recovery = "Backup & Recovery";
        TogglePreference(recovery, "Back up existing subtitle files on save", "Keep a copy of the last saved file before overwriting it.",
            "BackupEnabled", p => p.AutomaticBackup, (p, value) => p with { AutomaticBackup = value });
        TextPreference(recovery, "Backup directory", "Relative paths are resolved from this profile. Leave blank for the profile's backup directory.",
            "BackupDirectory", p => p.BackupDirectory, (p, value) => p with { BackupDirectory = value });
        AddCommandLink(recovery, "Manage recovery files", "Open, restore or discard recovery snapshots.", "RecoveryManager", "subtitle/open/autosave");
        AddInformation("Advanced/Audio", "Audio backends", "FFMS2 decodes audio. Yoake uses the system output device for playback.");
        AddInformation("Advanced/Video", "Video backend", "FFMS2 provides video indexing and decoding.");
        AddInformation("Advanced/Renderer", "Subtitle renderer", "Mangetsu renders ASS subtitles and native Mangetsu extensions.");
        AddCommandLink("Advanced/Performance", "Open application log", "Inspect startup and operation diagnostics.", "OptionsApplicationLog", "app/log");
    }

    private sealed record LabeledChoice<T>(T Value, string Title)
    {
        public override string ToString() => Title;
    }

    private void AddFontArea(string label, string name, Func<EditorPreferences, FontAreaPreferences> read,
        Func<EditorPreferences, FontAreaPreferences, EditorPreferences> write, AppSettings defaults)
    {
        const string category = "Appearance/Fonts";
        var font = new FontPicker { Name = name + "Family", Catalog = _model.FontCatalog };
        Add(category, label + " font", "Choose an installed family. A blank value follows the application font.", font,
            () => font.FontName = read(Preferences(_draft)).Family ?? "",
            () => _draft = Edit(_draft, p => write(p, read(p) with { Family = null })));
        font.PropertyChanged += (_, change) =>
        {
            if (change.Property != FontPicker.FontNameProperty || _loading) return;
            _draft = Edit(_draft, p => write(p, read(p) with { Family = font.FontName }));
            PreviewAppearance();
        };
        Number(category, label + " font size", "Zero follows the application font size.", name + "Size", 0, 48,
            s => read(Preferences(s)).Size, (s, size) => Edit(s, p => write(p, read(p) with { Size = (int)size })), defaults);
    }

    private void AddInformation(string page, string label, string detail) =>
        Add(page, label, detail, new TextBlock { Text = detail, TextWrapping = TextWrapping.Wrap }, () => { }, () => { });

    private void AddCommandLink(string page, string label, string detail, string name, string id)
    {
        if (!_model.Actions.TryGetValue(id, out var command)) return;
        var button = new Button { Name = name, Content = "Open…", Command = command };
        Add(page, label, detail, button, () => { }, () => { });
    }

    private Button BuildResetMenu()
    {
        var category = new MenuItem { Header = "Reset this category", Name = "ResetSettingsCategory" };
        Register(category);
        category.Click += (_, _) =>
        {
            if (CurrentSettingsPage == "Hotkeys")
            {
                _hotkeys.ResetAll();
                _draft = _draft with { GlobalTimingHotkeys = false, HotkeyOverrides = _hotkeys.Overrides };
                RefreshBindings();
            }
            else
                foreach (var row in _rows.Where(row => row.Category == CurrentSettingsPage)) row.Reset();
            Reload();
        };
        var all = new MenuItem { Header = "Restore all defaults…", Name = "RestoreAllSettingsDefaults" };
        Register(all);
        all.Click += async (_, _) =>
        {
            if (!await ConfirmResetAsync()) return;
            foreach (var row in _rows) row.Reset();
            _hotkeys.ResetAll();
            _draft = _draft with { GlobalTimingHotkeys = false, HotkeyOverrides = _hotkeys.Overrides };
            RefreshBindings();
            Reload();
        };
        var menu = new MenuFlyout();
        menu.Items.Add(category);
        menu.Items.Add(all);
        var button = new Button { Name = "RestoreOptionsDefaults", Content = "Reset…", Flyout = menu };
        Register(button);
        return button;
    }

    private async Task<bool> ConfirmResetAsync()
    {
        var prompt = new Window { Title = "Restore Settings defaults", Width = 390, SizeToContent = SizeToContent.Height,
            CanResize = false, WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false };
        var cancel = new Button { Content = "Cancel", IsCancel = true, IsDefault = true };
        var reset = new Button { Content = "Restore defaults" };
        cancel.Click += (_, _) => prompt.Close(false);
        reset.Click += (_, _) => prompt.Close(true);
        prompt.Content = new StackPanel { Margin = new Thickness(16), Spacing = 12, Children =
        {
            new TextBlock { Text = "Reset all Settings preferences, including custom shortcuts? Changes are staged until you apply them.", TextWrapping = TextWrapping.Wrap },
            new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8, Children = { cancel, reset } }
        } };
        return await prompt.ShowDialog<bool>(this);
    }
}
