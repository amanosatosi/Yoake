using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Yoake.Core.Automation;
using Yoake.Core.Hotkeys;
using Yoake.Core.Subtitles;

namespace Yoake.Core.Settings;

public static partial class AegisubInheritance
{
    private static AppSettings MapOptions(JsonNode? source, AppSettings settings, InheritanceCategory categories,
        List<string> report)
    {
        if (source is not JsonObject) return settings;
        var editor = settings.EditorPreferences ?? new();
        var consumed = new HashSet<string>(StringComparer.Ordinal);
        T? Read<T>(string path) where T : struct
        {
            var result = Value<T>(Member(source, path));
            if (result.HasValue)
            {
                consumed.Add(path);
                report.Add("Map option · " + path);
            }
            return result;
        }
        string? ReadString(string path)
        {
            var result = String(Member(source, path));
            if (result is not null)
            {
                consumed.Add(path);
                report.Add("Map option · " + path);
            }
            return result;
        }
        if (categories.HasFlag(InheritanceCategory.Options))
        {
            editor = editor with
            {
                AutomaticBackup = Read<bool>("App/Auto/Backup") ?? editor.AutomaticBackup,
                SaveProjectView = Read<bool>("App/Save UI State") ?? editor.SaveProjectView,
                AutoOpenVideoAudio = Read<bool>("Video/Open Audio") ?? editor.AutoOpenVideoAudio,
                SyntaxHighlighting = Read<bool>("Subtitle/Highlight/Syntax") ?? editor.SyntaxHighlighting,
                HighlightCurrentFrame = Read<bool>("Subtitle/Grid/Highlight Subtitles in Frame") ?? editor.HighlightCurrentFrame,
                ShiftEnterSoftBreak = Read<bool>("Subtitle/Edit Box/Soft Line Break") ?? editor.ShiftEnterSoftBreak,
                DefaultScriptWidth = Read<int>("Subtitle/Default Resolution/Width") ?? editor.DefaultScriptWidth,
                DefaultScriptHeight = Read<int>("Subtitle/Default Resolution/Height") ?? editor.DefaultScriptHeight,
                UseFirstVideoResolution = Read<bool>("Subtitle/Default Resolution/Auto") ?? editor.UseFirstVideoResolution
            };
            var hideOverrides = Read<int>("Subtitle/Grid/Hide Overrides");
            settings = settings with
            {
                ShowOriginal = Read<bool>("Subtitle/Show Original") ?? settings.ShowOriginal,
                ToolbarVisible = Read<bool>("App/Show Toolbar") ?? settings.ToolbarVisible,
                AutosaveEnabled = Read<bool>("App/Auto/Save") ?? settings.AutosaveEnabled,
                AutosaveIntervalSeconds = Read<int>("App/Auto/Save Every Seconds") ?? settings.AutosaveIntervalSeconds,
                VideoOverscan = Read<bool>("Video/Overscan Mask") ?? settings.VideoOverscan,
                VideoAutoSeek = Read<bool>("Video/Subtitle Sync") ?? settings.VideoAutoSeek,
                VideoFastJumpStep = Read<int>("Video/Slider/Fast Jump Step") ?? settings.VideoFastJumpStep,
                VideoSliderKeyframes = Read<bool>("Video/Slider/Show Keyframes") ?? settings.VideoSliderKeyframes,
                AudioSpectrum = Read<bool>("Audio/Spectrum") ?? settings.AudioSpectrum,
                AudioAutoCommit = Read<bool>("Audio/Auto/Commit") ?? settings.AudioAutoCommit,
                AudioAutoScroll = Read<bool>("Audio/Auto/Scroll") ?? settings.AudioAutoScroll,
                AudioSnap = Read<bool>("Audio/Snap/Enable") ?? settings.AudioSnap,
                AudioSnapDistance = Read<int>("Audio/Snap/Distance") ?? settings.AudioSnapDistance,
                AudioMarkerSensitivity = Read<int>("Audio/Start Drag Sensitivity") ?? settings.AudioMarkerSensitivity,
                AudioInactiveLines = Read<int>("Audio/Inactive Lines Display Mode") is >=0 and <=3 and var inactiveMode ? (AudioInactiveLineMode)inactiveMode : settings.AudioInactiveLines,
                AudioInactiveComments = Read<bool>("Audio/Display/Draw/Inactive Comments") ?? settings.AudioInactiveComments,
                AudioAutoNext = Read<bool>("Audio/Next Line on Commit") ?? settings.AudioAutoNext,
                AudioLeadIn = Read<int>("Audio/Lead/IN") ?? settings.AudioLeadIn,
                AudioLeadOut = Read<int>("Audio/Lead/OUT") ?? settings.AudioLeadOut,
                GridTagDisplay = hideOverrides switch
                {
                    0 => GridTagDisplayMode.Full, 1 => GridTagDisplayMode.Simplified,
                    2 => GridTagDisplayMode.Hidden, _ => settings.GridTagDisplay
                }
            };
        }
        if (categories.HasFlag(InheritanceCategory.Appearance))
        {
            editor = editor with
            {
                ToolbarIconSize = Read<int>("App/Toolbar Icon Size") ?? editor.ToolbarIconSize,
                HiddenTagPlaceholder = ReadString("Subtitle/Grid/Hide Overrides Char") ?? editor.HiddenTagPlaceholder,
                EditFont = ReadFont("Subtitle/Edit Box", editor.EditFont),
                GridFont = ReadFont("Subtitle/Grid", editor.GridFont)
            };
            var colors = (settings.ThemeColors ?? []).ToList();
            MapColor("Colour/Subtitle Grid/Background/Background", "SubtitleGridRowBrush");
            MapColor("Colour/Subtitle Grid/Background/Comment", "SubtitleGridCommentBrush");
            MapColor("Colour/Subtitle Grid/Background/Selection", "SubtitleGridSelectionBrush");
            MapColor("Colour/Subtitle Grid/Header", "SubtitleGridHeaderBrush");
            settings = settings with { ThemeColors = colors.ToArray() };

            void MapColor(string path, string brush)
            {
                var raw = String(Member(source, path));
                if (raw is null || !raw.StartsWith("rgb(", StringComparison.OrdinalIgnoreCase) || !raw.EndsWith(')')) return;
                var components = raw[4..^1].Split(',');
                if (components.Length != 3 || !components.All(value => byte.TryParse(value.Trim(), out _))) return;
                var hex = "#FF" + string.Concat(components.Select(value =>
                    byte.Parse(value.Trim(), CultureInfo.InvariantCulture).ToString("X2", CultureInfo.InvariantCulture)));
                colors.RemoveAll(color => color.Key == brush && !color.Dark);
                colors.Add(new(brush, false, hex));
                consumed.Add(path);
                report.Add("Map light-theme color · " + path);
            }
        }
        foreach (var path in Leaves((JsonObject)source, ""))
            if (!consumed.Contains(path) && !path.StartsWith("Path/Automation/", StringComparison.Ordinal))
                report.Add("Unsupported or unselected option · " + path);
        return settings with { EditorPreferences = editor };

        FontAreaPreferences ReadFont(string path, FontAreaPreferences old) =>
            new(ReadString(path + "/Font Face") ?? old.Family, Read<int>(path + "/Font Size") ?? old.Size);
    }

    private static IEnumerable<string> Leaves(JsonObject root, string prefix)
    {
        foreach (var (key, value) in root)
            if (value is JsonObject children)
            {
                foreach (var child in Leaves(children, prefix + key + "/")) yield return child;
            }
            else yield return prefix + key;
    }

    private static AppSettings ImportRecent(JsonNode? mru, AppSettings existing, List<string> report)
    {
        string[] Import(string key, string[]? previous)
        {
            if (Member(mru, key) is not JsonArray list) return previous ?? [];
            var paths = list.Select(String).OfType<string>().Where(Path.IsPathFullyQualified).ToArray();
            report.Add($"Merge recent {key} · {paths.Length} path(s)");
            return Append(previous ?? [], paths);
        }
        return mru is null ? existing : existing with
        {
            RecentFiles = Import("Subtitle", existing.RecentFiles),
            RecentVideo = Import("Video", existing.RecentVideo),
            RecentAudio = Import("Audio", existing.RecentAudio),
            RecentTimecodes = Import("Timecodes", existing.RecentTimecodes),
            RecentKeyframes = Import("Keyframes", existing.RecentKeyframes)
        };
    }

    private static AppSettings ImportHotkeys(JsonNode? source, AppSettings settings, IReadOnlySet<string> commands,
        Dictionary<string, string> scripts, List<string> report)
    {
        if (source is not JsonObject contexts) return settings;
        var bindings = (settings.HotkeyOverrides ?? []).ToList();
        foreach (var (name, value) in contexts)
        {
            var context = name.Replace(" ", "", StringComparison.Ordinal) switch
            {
                "VisualTool" => HotkeyContext.VisualTools, "Video" => HotkeyContext.Video,
                "StylingAssistant" => HotkeyContext.Styling, "TranslationAssistant" => HotkeyContext.Translation,
                "KanjiTiming" => HotkeyContext.KTiming, "Audio" => HotkeyContext.Audio,
                "Default" => HotkeyContext.Default, "Always" => HotkeyContext.Always,
                "SubtitleEditBox" => HotkeyContext.SubtitleEdit, "SubtitleGrid" => HotkeyContext.SubtitleGrid,
                _ => (HotkeyContext?)null
            };
            if (context is null || value is not JsonObject map)
            {
                report.Add("Unsupported hotkey context · " + name);
                continue;
            }
            foreach (var (command, keys) in map)
            {
                var id = AegisubHotkeyDefaults.MapCommand(command);
                if (command.StartsWith("automation/lua/", StringComparison.Ordinal))
                {
                    var parts = command.Split('/', 4);
                    var matches = parts.Length != 4 ? [] : scripts.Where(pair =>
                        Path.GetFileNameWithoutExtension(pair.Key).Equals(parts[2], StringComparison.OrdinalIgnoreCase))
                        .Select(pair => pair.Value).Distinct(Paths).Take(2).ToArray();
                    id = matches.Length == 1 ? AutomationCommandCatalog.CommandId(matches[0], parts[3]) : "";
                }
                else if (!commands.Contains(id)) id = "";
                if (id.Length == 0 || keys is not JsonArray array)
                {
                    report.Add("Unsupported hotkey · " + command);
                    continue;
                }
                var gestures = array.Select(String).OfType<string>().Where(IsGesture).Distinct().ToArray();
                if ((gestures.Length == 0 && array.Count > 0) || bindings.Any(binding =>
                    binding.Context == context.Value && (binding.CommandId == id ||
                        binding.Gestures.Intersect(gestures, StringComparer.OrdinalIgnoreCase).Any())))
                {
                    report.Add("Skipped invalid or conflicting hotkey · " + command);
                    continue;
                }
                bindings.Add(new(context.Value, id, gestures));
                report.Add("Map hotkey · " + command + " → " + id);
            }
        }
        return settings with { HotkeyOverrides = bindings.ToArray(), AudioStopHotkeysMigrated = true };

        static bool IsGesture(string text)
        {
            try { return HotkeyGesture.Parse(text).IsKnownKey; }
            catch (ArgumentException) { return false; }
        }
    }

    private static InheritanceFile? PlanStyles(string user, ApplicationPaths target, List<string> report,
        CancellationToken cancellation)
    {
        var catalog = Path.Combine(user, "catalog");
        if (!Directory.Exists(catalog) || HasReparseAncestor(catalog)) return null;
        var destination = Path.Combine(target.User, "style-library.json");
        if (HasReparseAncestor(destination)) throw new IOException("Yoake style library is a link.");
        var existing = File.Exists(destination) ? Hash(destination, cancellation) : null;
        var data = new StyleLibraryData { Collections = new StyleLibraryStore(destination).Collections.ToList() };
        string? source = null;
        foreach (var file in Directory.EnumerateFiles(catalog, "*.sty").Order(Paths))
        {
            cancellation.ThrowIfCancellationRequested();
            if (HasReparseAncestor(file)) continue;
            var name = Path.GetFileNameWithoutExtension(file);
            if (data.Collections.Any(collection => Paths.Equals(collection.Name, name)))
            {
                report.Add("Conflict · keeping Yoake style catalog " + name);
                continue;
            }
            var text = "[V4+ Styles]\n" + File.ReadAllText(file);
            if (AssDocument.Parse(text).Styles.Count == 0)
            {
                report.Add("Skipped empty or unsupported style catalog · " + file);
                continue;
            }
            source = file;
            data.Collections.Add(new() { Name = name, AssSource = text });
            report.Add("Import style catalog · " + name);
        }
        return source is null ? null : new(source, destination,
            JsonSerializer.Serialize(data, StyleLibraryJsonContext.Default.StyleLibraryData), existing);
    }

    private static void RemapDependencyControl(JsonObject root, Dictionary<string, string> sourceTokens,
        string configDirectory, Dictionary<string, string> scripts, Dictionary<string, string> roots, List<string> report)
    {
        if (root["config"] is not JsonObject config) root["config"] = config = new();
        if (config["paths"] is JsonObject paths)
        {
            paths["config"] = "?user/config";
            paths["log"] = "?local/logs/DependencyControl";
            paths["cache"] = "?local/cache/DependencyControl";
        }
        foreach (var (key, destination) in new[]
        {
            ("configDir", "?user/config"), ("logDir", "?local/logs/DependencyControl"),
            ("cacheDir", "?local/cache/DependencyControl")
        })
            if (config.ContainsKey(key)) config[key] = destination;

        foreach (var section in new[] { "macros", "modules" })
            if (root[section] is JsonObject packages)
                foreach (var (_, record) in packages)
                    if (record is JsonObject package)
                        foreach (var field in new[] { "configFile", "file", "path" })
                            if (String(package[field]) is { } original)
                            {
                                var decoded = AutomationPathResolver.DecodeTokenPath(original, sourceTokens);
                                if (!Path.IsPathFullyQualified(decoded)) continue;
                                if (field == "configFile" && Within(decoded, configDirectory))
                                    package[field] = "?user/config/" + Path.GetRelativePath(configDirectory, decoded).Replace('\\', '/');
                                else if (scripts.TryGetValue(decoded, out var script))
                                    package[field] = AsUserPath(script);
                                else if (roots.Keys.Where(path => Within(decoded, path)).OrderByDescending(path => path.Length)
                                    .FirstOrDefault() is { } sourceRoot)
                                    package[field] = AsUserPath(Path.Combine(roots[sourceRoot], Path.GetRelativePath(sourceRoot, decoded)));
                                else
                                {
                                    package.Remove(field);
                                    report.Add("Unsupported DependencyControl path · " + original);
                                }
                            }
        report.Add("Remap DependencyControl configuration and package paths");

        string AsUserPath(string path)
        {
            var automationRoot = roots.Values.First(root => Within(path, root));
            var userRoot = Path.GetDirectoryName(Path.GetDirectoryName(Path.GetDirectoryName(automationRoot)))!;
            return "?user/" + Path.GetRelativePath(userRoot, path).Replace('\\', '/');
        }
    }
}
