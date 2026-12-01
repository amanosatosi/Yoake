# Settings reorganization audit

The behavioral references are [Aegisub 3.5.1 at 088ca6c](https://github.com/TypesettingTools/Aegisub/blob/088ca6caa878209e279871f8897273f49342372b/src/preferences.cpp) and [Arch1t3cht Migration Release 06 at aff013f](https://github.com/arch1t3cht/Aegisub/blob/aff013f45d1aeb5ac6d3f6ea9c972278d29eb777/src/preferences.cpp). The audit also used each revision’s `src/libresrc/default_config.json`. The migration fork adds shape-handle sizing, fold-background colors and an experimental wxWidgets dark mode. The wxWidgets restart requirement does not apply to Avalonia’s theme switching.

Yoake serializes preferences and state through `AppSettings` and the source-generated `SettingsStore` model. `Normalize` supplies defaults and bounds. The member-by-member reader rescues valid keys from damaged profiles, and `JsonExtensionData` retains unrecognized keys. Saving replaces the file atomically. `MainWindowViewModel.ApplyOptionsAsync` merges changed preferences into the current profile so unrelated state written while Settings is open survives. The font preview is live, while the current theme and Automation appearance apply through the same settings draft. Changing Automation paths reloads scripts. Changing recovery preferences updates the recovery store and timer.

| Area | Existing behavior and configuration | Settings work |
| --- | --- | --- |
| General and projects | Workspace mode follows available media. Media links and ASS UI state already have owners. Recent subtitle, audio, video, keyframe and timecode paths are retained separately. Pane sizes, split weights, recent paths and document-tool history are persisted state. | Expose linked-file policy, ASS UI-state saving and history limits. Keep passive state independent from category resets. |
| Default Styles | The style library stores named collections as ASS source, including Mangetsu metadata. New documents are created through `AssDocument.CreateNew`. | Read the library for catalog selectors. Use catalogs only for formats with implemented import paths. Preserve the source’s own style definitions when it provides them. |
| Subtitle editing | Better View, the translator’s original-text toggle, grid override modes, multiline grid cells, Mangetsu metadata visibility, folding and the Join Next preview already exist. The ASS editor shapes complex scripts through Avalonia. Search, selection, paste-over, shift and postprocessor options also retain task-specific state. | Move editing and grid settings into their own pages. Make source display preferences independent where they have distinct behavior. Any character metrics must work on grapheme clusters. |
| Audio | The waveform owns scroll, autofocus, cursor/frame/keyframe overlays, inactive line display, boundaries and spectrogram selection. The audio timing model owns snaps, marker grab distance, timing defaults, advance and commit, range gestures and Dialog Time Changer. Toshiki has its own auto-cut setting. FFT quality, scale and tile cache are supported. | Route features to Timing, Display and Karaoke. Put spectrum computation and memory controls under Advanced. Keep playback volume and panel dimensions as playback state. |
| Video | Existing provider owns keyframes, linked video, aspect and frame navigation. The shared presentation model owns default and forced zoom, all seven wheel actions, overscan and visual autohide. Resampling is already a separate explicit command. | Group playback, visual tools and resolution preferences around the existing behavior. Do not offer alternative decode backends or color metadata flags without a supporting provider result. |
| Appearance | `ThemeService` supports system, light and dark variants. `VisualPaletteFile` supplies custom per-variant colors through existing theme resources. `UiFontResources` sets the application family and density. Audio labels already have independent typography. | Keep theme resources, native picker and palette format. Move toolbar visibility and icon appearance away from General. Let users change the colors consumed by each control, with independent light and dark values. |
| Hotkeys | Existing registry editor searches command identifiers, names and assigned gestures. It handles contexts, conflicts and per-binding resets. | Make Hotkeys a top-level page and use the same editor/draft from global search. |
| Backup and recovery | Recovery snapshots already have persisted enable, interval and directory preferences. Capture, restore and retention are owned by the recovery store. | Describe which operation writes the subtitle versus a separate recovery snapshot. Do not present provider imports or runtime state as backup controls. |
| Automation | Autoload/include directories, four compatibility paths and existing XML skin overrides are already implemented. Global skins have a stable ID, three application modes, previews, a folder action, refresh and an independent dialog toggle. | Split loading and appearance. Keep the existing catalog, XML format, compatibility and grouping. |
| Technical preferences | FFMS2 is the supported video/indexing provider. Mangetsu is the default subtitle renderer. Other renderer/audio APIs and the references’ legacy DirectSound, Avisynth and wxWidgets-only options have no corresponding selectable implementations. | Show existing supported controls, active backend information and diagnostics. Do not add selectors for a choice Yoake cannot honor. |

## Settings pages

| Category | Pages |
| --- | --- |
| General | Default Styles |
| Subtitle Editing | Edit Box, Subtitle Grid, Character Counter |
| Audio | Timing, Display, Karaoke |
| Video | Playback & Navigation, Visual Tools, Resolution & Color Matrix |
| Appearance | Themes, Fonts, Colors, Icons & Toolbar |
| Hotkeys | Shortcut editor |
| Backup & Recovery | Automatic save, Automatic backup, Recovery |
| Automation | Script Loading, Script Appearance |
| Advanced | Audio, Video, Renderer, Performance |

Search matches setting names, descriptions, category paths, command identifiers and assigned shortcuts. A result opens the corresponding page and focuses the existing control. Touchpad, pointer and keyboard selection use the same Settings draft. Appearance changes preview immediately. Cancel restores the last applied theme, fonts and colors. Reset supports individual controls, color groups, whole categories and confirmed restoration of all Settings defaults. The separate global timing check box was consolidated into the existing Hotkeys editor.

## Profile and document behavior

- Existing preferences retain their keys. `editorPreferences` stores the new editor and media preferences, `settingsWindow` retains geometry and page selection, and `themeColors` stores light and dark resource overrides. Theme colors reset to the loaded theme resources, including any custom visual palettes already in `themes/visual-tools.json`. Existing theme files are read with their original format. Search and replacement histories have independent MRUs under the same size preference.
- New documents can copy a catalog by its stable ID and use the preferred style name, initially `Main` when that style exists. The built-in style remains the fallback. Configured PlayRes applies to new documents, with an option to take the dimensions from their first video. Startup can optionally reopen the most recent available subtitle after the window appears.
- Matching PlayRes on video open uses the existing undoable resampler. Scripts with geometry warnings retain their existing resolution. Missing LayoutRes can be filled from the video or script. A stored mismatch can prompt based on size or aspect ratio. Accepted PlayRes and LayoutRes changes from one video open commit together.
- Linked media policy covers project links and sibling video discovery. Save project view controls future writes to ASS view metadata. Media references continue to serialize through the existing project link model. Automatic opening of embedded audio preserves explicitly selected separate audio and saved track links.
- The character counter counts Unicode grapheme clusters, excludes closed override and drawing blocks, uses the draft duration and reports the longest displayed line. A zero threshold disables the corresponding check. The main status tooltip retains the previous command status when the counter is displayed.
- Automatic backup copies the previous on-disk subtitle before replacement. Copies are keyed by the source path and named with the subtitle stem. Periodic recovery snapshots retain their existing data, version limits and destination. Relative backup and screenshot paths resolve from the active profile.
- Area font settings apply through Avalonia resources. Zero size and blank family inherit application typography. Japanese and Burmese font selection still uses the native font browser and shaping stack.

## Reference settings without corresponding controls

The current app has no updater, SRT or plain-text subtitle import path, persisted all-tab workspace restoration, spell checker, dictionary integration, or selectable external subtitle-rendering provider. Yoake’s playback output follows the system device. Technical controls are limited to the current FFT quality, frequency mapping, cache budget and application log. Video color-matrix and HDR preferences need reliable source metadata exposed by the video provider.

Existing project recovery and XML Automation appearance settings are carried forward. The Automation path page exposes the implemented autoload and include paths. Additional base path, trace, LuaJIT, export-rescan and staged loading switches require support in the existing loader. Toolbar labels, timing-field overwrite, tag call tips, and additional Fast Actor or playback behaviors are outside the current exposed Settings. The editable palette covers the consumed audio and syntax resources, grid categories, fold markers, CPS status, tool overlays and toolbar icon colors. Additional spectrum palettes, some individual grid states and Automation dialog typography remain open.

## Verification

`ci/acceptance_settings_windows.ps1` starts the packaged Windows app twice with the same profile. The native suite checks search, staged values across pages, invalid input, font fallback, preview rollback, category resets, IME and settings persistence. It captures each page in light and dark and the minimum-size window at 24 DIP. The Windows NativeAOT workflow publishes `Yoake-Windows-Settings-screenshots`. The managed tests cover existing profiles, new preferences, catalog selection and default resolution, PlayRes and LayoutRes updates with undo, startup restoration, Unicode counting, display-only ASS projections, backup and document-owned undo.
