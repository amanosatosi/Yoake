using System.Globalization;
using Yoake.Core.Settings;
using Yoake.Core.Subtitles;
using Yoake.UI.Services;

namespace Yoake.UI.ViewModels;

public sealed partial class MainWindowViewModel
{
    private EditorPreferences UserPreferences => _settings.EditorPreferences ?? new();
    public string SettingsLastPage => _settings.SettingsWindow?.Page ?? "General";
    public (double Width, double Height) SettingsWindowSize =>
        (_settings.SettingsWindow?.Width ?? 820, _settings.SettingsWindow?.Height ?? 580);
    public bool GridFocusOnClick => UserPreferences.GridFocusOnClick;
    public bool HighlightCurrentFrame => UserPreferences.HighlightCurrentFrame;
    public bool ShowFoldMarkers => UserPreferences.ShowFoldMarkers;
    public string HiddenTagPlaceholder => UserPreferences.HiddenTagPlaceholder;
    public bool SyntaxHighlighting => UserPreferences.SyntaxHighlighting;
    public bool ShiftEnterSoftBreak => UserPreferences.ShiftEnterSoftBreak;
    public string EditorBreakShortcutTip => ShiftEnterSoftBreak ? "Edit ASS text · Shift+Enter inserts a soft line break" : "Edit ASS text · Shift+Enter inserts a hard line break";
    public bool BreaksInsideOverrides => UserPreferences.BreaksInsideOverrides;
    public bool CompactMotionData => UserPreferences.CompactMotionData;
    public bool ExpandMotionData => ShowMotionData || !CompactMotionData;
    public bool AudioCurrentFrameRange => UserPreferences.AudioCurrentFrameRange;
    public bool AudioPreviousFrameRange => UserPreferences.AudioPreviousFrameRange;
    public bool DialogTimeChangerEnabled => UserPreferences.DialogTimeChanger;
    public bool AudioDragNearestMarker => UserPreferences.AudioDragNearestMarker;
    public int VisualHandleSize => UserPreferences.VisualHandleSize;
    public int ToolbarIconSize => UserPreferences.ToolbarIconSize;
    private (string? Text, int Severity) _characterCounter;
    public string SubtitleStatusDetails => _characterCounter.Text is { } counter ? SubtitleStatus + "\n" + counter : SubtitleStatus;
    public string SubtitleStatusReadout => _characterCounter.Text ?? SubtitleStatus;
    public bool CharacterCounterWarning => _characterCounter.Severity == 1;
    public bool CharacterCounterError => _characterCounter.Severity == 2;

    private void UpdateCharacterCounter()
    {
        var previous = _characterCounter;
        _characterCounter = Count();
        if (_characterCounter == previous) return;
        OnPropertyChanged(nameof(SubtitleStatusDetails));
        OnPropertyChanged(nameof(SubtitleStatusReadout));
        OnPropertyChanged(nameof(CharacterCounterWarning));
        OnPropertyChanged(nameof(CharacterCounterError));
        (string?, int) Count()
        {
            var prefs = UserPreferences.CharacterCounter;
            if (Draft is not { } draft || prefs.MaxLineLength == 0 && prefs.WarningCps == 0 && prefs.ErrorCps == 0) return default;
            var duration = AssTime.TryParse(draft.Start, out var start) && AssTime.TryParse(draft.End, out var end) ? end - start : 0;
            var count = CharacterCounter.Count(draft.Text, duration, prefs);
            var cps = count.CharactersPerSecond;
            var result = cps is { } speed ? $"{count.Characters} chars · {speed:0.0} CPS" : $"{count.Characters} chars";
            if (prefs.MaxLineLength > 0 && count.LongestLine > prefs.MaxLineLength) result += $" · line length {count.LongestLine}";
            if (prefs.ErrorCps > 0 && cps >= prefs.ErrorCps) return (result + " · CPS error", 2);
            if (prefs.WarningCps > 0 && cps >= prefs.WarningCps) return (result + " · CPS warning", 1);
            if (prefs.MaxLineLength > 0 && count.LongestLine > prefs.MaxLineLength) return (result, 1);
            return (result, 0);
        }
    }

    public void PreviewOptions(AppSettings settings)
    {
        if (_theme.Current != settings.Theme) _theme.Apply(settings.Theme);
        UiFontResources.Apply(settings.UiFontFamily, settings.UiFontSize, settings.EditorPreferences);
        if (_theme is ThemeService theme) theme.ApplyColors(settings.ThemeColors);
    }

    public void RestoreOptionsPreview() => PreviewOptions(_settings);

    public async Task<bool> RestoreStartupSubtitleAsync()
    {
        if (_disposed || UserPreferences.StartupDocument == StartupDocumentMode.NewDocument ||
            _workspace.Documents.Count != 1 || _workspace.ActiveDocument is not { Path: null, IsDirty: false })
            return false;
        if (UserPreferences.StartupDocument == StartupDocumentMode.RestoreWorkspace)
            return await RestoreWorkspaceTabsAsync();
        var recent = RecentFiles.FirstOrDefault(File.Exists);
        return recent is not null && await OpenSubtitleForUserAsync(recent);
    }

    internal Avalonia.Media.Color DefaultSettingsColor(ThemeColorRole role, bool dark) =>
        _theme is ThemeService theme ? theme.DefaultColor(role, dark) : ThemeColorCatalog.FallbackColor(role);

    public void RememberSettingsWindow(string page, double width, double height)
    {
        if (_disposed) return;
        var state = new SettingsWindowState(page, width, height).Normalize();
        if (state == _settings.SettingsWindow) return;
        var updated = _settings with { SettingsWindow = state };
        try { _settingsStore.Save(updated); _settings = updated; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        { _registry.ReportFailure("settings/window", error); }
    }

    private string ProfilePath(string path) =>
        Path.GetFullPath(path, Path.GetDirectoryName(Path.GetFullPath(_settingsStore.Path))!);

    private AssDocument CreateConfiguredDocument(out string? warning)
    {
        warning = null;
        var preferences = UserPreferences;
        var editor = new SubtitleEditor(AssDocument.CreateEmpty(preferences.UseFirstVideoResolution));
        if (!preferences.UseFirstVideoResolution) editor.SetScriptInfo(new Dictionary<string, string>
        {
            ["PlayResX"] = preferences.DefaultScriptWidth.ToString(CultureInfo.InvariantCulture),
            ["PlayResY"] = preferences.DefaultScriptHeight.ToString(CultureInfo.InvariantCulture)
        });
        IReadOnlyList<AssStyle> catalogStyles = [];
        if (preferences.NewDocumentStyleCatalog is { } catalogId)
        {
            try
            {
                var library = new StyleLibraryStore(StyleLibraryPath);
                if (library.Collections.FirstOrDefault(item => item.Id == catalogId) is { } catalog)
                {
                    var source = library.Editor(catalog).Document;
                    if (source.Styles.Count > 0)
                    {
                        var import = editor.PrepareStyleImport(source);
                        catalogStyles = editor.ApplyStyleImport(import, import.Entries.Select(entry =>
                            new StyleImportChoice(entry.Source, entry.Existing is null ? StyleConflictAction.Add : StyleConflictAction.Replace)).ToArray());
                    }
                }
                else warning = "The selected style catalog is unavailable; using the built-in style.";
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or
                InvalidOperationException or System.Text.Json.JsonException)
            {
                warning = "The selected style catalog could not be imported; using the built-in style.";
                _registry.ReportFailure("settings/default-styles", error);
            }
        }
        var style = editor.Document.Styles.FirstOrDefault(item =>
            item.Name.Equals(preferences.DefaultSubtitleStyle, StringComparison.OrdinalIgnoreCase)) ??
            catalogStyles.FirstOrDefault() ?? editor.Document.Styles[0];
        var dialogue = editor.Insert(null, true);
        editor.SetField(dialogue, "Style", style.Name, "Set default subtitle style");
        return editor.Document;
    }

    private void BackupBeforeSave(string source)
    {
        if (!UserPreferences.AutomaticBackup || !File.Exists(source)) return;
        var directory = ProfilePath(UserPreferences.BackupDirectory ?? "backup");
        Directory.CreateDirectory(directory);
        var key = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(source.ToUpperInvariant()));
        var destination = Path.Combine(directory, $"{Path.GetFileNameWithoutExtension(source)}-{Convert.ToHexString(key.AsSpan(0, 8))}.bak");
        var temporary = Path.Combine(directory, Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            File.Copy(source, temporary);
            File.Move(temporary, destination, true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
}
