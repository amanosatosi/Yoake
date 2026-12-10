# Windows installation and Aegisub Inheritance

Download `Yoake-x64-setup.exe` directly from Actions (no outer ZIP) for a machine-wide Windows x64 installation. Setup defaults to `C:\Program Files\Yoake` and offers a different folder on the first install. Close installed Yoake normally before setup or uninstallation so you can save work. Setup uses the same Installed Apps entry across builds. Run another version's setup over the existing directory to upgrade or intentionally downgrade. Uninstall first if you want to change the installation directory.

Setup creates a Start menu shortcut. Its optional desktop shortcut and **Open with** registration can be selected on the Tasks page. Windows manages the default app for each file type. An unattended install can use `/VERYSILENT /SUPPRESSMSGBOXES /NORESTART` with optional `/DIR="D:\Apps\Yoake"` and `/TASKS=desktopicon,associations`. Uninstall through **Settings → Apps → Installed apps** or run the installed uninstaller with the same silent switches.

Download `Yoake-x64-portable.7z` directly from Actions and use 7-Zip or another compatible extractor to extract the entire `Yoake` directory to a writable folder. Keep `yoake.portable` next to `Yoake.exe`. To update an extracted copy, close Yoake and extract the new package to a new folder, then copy your `config` and `local` directories across. Each extracted copy has its own profile. The archives share the same NativeAOT application and native dependencies. A separate .NET installation and Yohane downloads are unnecessary.

| Data | Installed | Portable |
| --- | --- | --- |
| Settings, scripts, themes, style catalogs and recovery | `%AppData%\Yoake` | `config\` |
| Logs, font cache and Yohane runtime/model defaults | `%LocalAppData%\Yoake` | `local\` |
| Temporary files used through Automation | Windows user's temporary directory | `local\temp\` |

Setup keeps AppData on upgrade, downgrade and uninstall. The installer removes obsolete files listed in the previous installation inventory when their content matches what setup originally installed. It keeps files created independently in the installation folder. User Automation paths can refer to external folders when explicitly configured.

## Import from Aegisub

Select **Automatically import Aegisub Automation scripts, presets and settings** in Windows Setup. Setup detects registered installations, standard Aegisub folders, and portable copies in common user locations. It copies machine-level scripts under the Yoake installation and runs profile inheritance as the original Windows user.

Run setup again with the same task selected to repair an older inheritance. This fills in missing compatible DLLs and other files while retaining existing files and presets. Migration logs are written next to the installed app and to `%LocalAppData%\Yoake\logs`. [Automation compatibility and installer repair](compatibility/aegisub-modern-automation.md)

Inherited entry points use the appropriate legacy or modern autoload directories. The Automation paths editor accepts directories on separate lines or separated with `|` and offers folder browsing. Base directories are searched in order for subtitle-attached scripts. Script-relative requires and includes use the script's directory.

### Configuration mappings

| Aegisub keys | Yoake destinations |
| --- | --- |
| `App/Show Toolbar`, `App/Save UI State` | Toolbar visibility and saved project view |
| `App/Auto/Backup`, `App/Auto/Save`, `App/Auto/Save Every Seconds` | Automatic backup, recovery and interval |
| `Video/Open Audio`, `Video/Subtitle Sync`, `Video/Overscan Mask`, `Video/Slider/*` | Linked audio, autoseek, overscan, keyframe marks and fast-jump step |
| `Audio/Spectrum`, `Audio/Auto/Commit`, `Audio/Auto/Scroll`, `Audio/Next Line on Commit`, `Audio/Lead/IN`, `Audio/Lead/OUT` | Corresponding waveform and timing controls |
| `Subtitle/Show Original`, `Subtitle/Highlight/Syntax`, `Subtitle/Default Resolution/*` | Original pane, syntax highlighting and script resolution |
| `Subtitle/Grid/Hide Overrides`, `Highlight Subtitles in Frame`, `Subtitle/Edit Box/Soft Line Break` | Tag display, active-frame highlighting and soft break preference |
| `Subtitle/Edit Box/Font Face`, `Font Size`, `Subtitle/Grid/Font Face`, `Font Size` | Edit and grid fonts |
| `Subtitle/Grid/Hide Overrides Char`, `App/Toolbar Icon Size`, selected `Colour/Subtitle Grid` RGB colors | Override placeholder, icon size and light-theme grid colors |
| `hotkey.json` | Registered commands through Yoake's Aegisub command map, plus Automation macro IDs when one imported script matches the original basename |
| `mru.json` | Subtitle, video, audio, timecode and keyframe histories |
| `catalog/*.sty` | Named style catalogs |

### Compatibility limits

- Aegisub renderer, media provider, plugin and legacy native libraries stay in the original installation. System fonts remain managed by Windows. Font names in styles and mapped font settings are imported.
- Lua and MoonScript compatibility depends on the script and its dependencies. Yoake's bundled compatibility modules take precedence for reserved module names. Imports preserve the nested module paths and script resources. DependencyControl package/configuration entries under known source paths are rebased. Absolute paths outside the selected source roots may need manual edits.
- Inheritance scans registered and common Aegisub locations when the setup task is selected. An unregistered portable copy outside the common user locations may require copying its package files into Yoake's Automation folders. Conflicting files remain at their existing destinations.
- The first-run offer operates in Yoake under the interactive user's profile. Installers and dedicated verification runs bypass the offer.

### Source references

- [Aegisub 3.2.2 startup and portable data selection](https://github.com/Aegisub/Aegisub/blob/v3.2.2/src/main.cpp)
- [Aegisub 3.2.2 path decoder](https://github.com/Aegisub/Aegisub/blob/v3.2.2/libaegisub/common/path.cpp)
- [Aegisub 3.5 Automation include, autoload and base paths](https://github.com/TypesettingTools/Aegisub/blob/v3.5.0/src/auto4_base.cpp)
- [Aegisub 3.5 path decoder](https://github.com/TypesettingTools/Aegisub/blob/v3.5.0/libaegisub/common/path.cpp)
- [Toshi-ban Automation worker and load context](https://github.com/amanosatosi/Aegisub_Toshi-ban/blob/master/src/auto4_base.cpp)
- [DependencyControl package layout and configuration](https://github.com/TypesettingTools/DependencyControl/blob/main/README.md)
- [DependencyControl grouped configuration schema](https://github.com/TypesettingTools/DependencyControl/blob/main/schemas/config/v0.7.0.json)
