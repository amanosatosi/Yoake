# Automation appearances and layout

Open **Automation → Automation Manager…** and select a script to inspect its
compatibility and available skins. **Automatic** uses the first matching
external skin. User skins come before bundled skins, with IDs used for order
within each source. Choose a specific skin or select **Compatibility default**
for the stock appearance. Invalid files are reported in `automation.log`.

The Manager can disable embedded skins, external skins or decorative artwork.
Compact menu uses the standard application menu appearance. Windows High
Contrast uses native menu and dialog colors.

## Embedded skins

Guard appearance registration in the master script so it still runs in Aegisub.

```lua
if yoake and yoake.menu then
    yoake.menu.set_style({ background = "#254244", foreground = "#FAFAF0" })
end
```

Registration returns true for an accepted definition. A failed call retains
the previous valid definition.

| Function | Scope |
|---|---|
| `yoake.menu.set_style(style)` | All entries and dialogs provided by this script |
| `yoake.menu.set_submenu_style(path, style)` | Submenu path and its descendants |
| `yoake.menu.set_macro_style(name, style)` | Full registered macro name, including its slash-separated path |

Save a reusable style as a Lua module in an Automation include directory.
For example, `collection/appearance.lua` can return this table.

```lua
return {
    foreground = "#F1FBF8",
    background = {
        type = "linear-gradient",
        colors = { "#183F40", { color = "#254B4B", offset = 0.64 }, "#17322E" },
        angle = 0
    },
    border = { paint = {type = "linear-gradient", colors = {"#55DED0", "#A7CC7F"}}, width = 1 },
    geometry = {type = "chamfer", top_left = 7, top_right = 3, bottom_left = 3, bottom_right = 7},
    padding = { left = 40, right = 100, top = 3, bottom = 3 },
    icon = {
        svg = [[
            <svg viewBox="0 0 24 24">
                <circle cx="12" cy="12" r="9" fill="#EFD58A"/>
                <path d="M6 14L10 10L14 14L18 10" stroke="#183F40" stroke-width="1.5" fill="none"/>
            </svg>
        ]]
    },
    decoration = {file = "collection/trace.svg", anchor = "right", width = 90, height = 20},
    submenu = {
        width = 32, background = "#31594B", divider = "#8883D5C0",
        arrow_color = "#D3F4C3", decoration = {file = "collection/submenu.svg", width = 28}
    },
    hover = {background = "#31564B"},
    pressed = {background = "#243F38"},
    focused = {border = {color = "#B5E3A8"}},
    disabled = {foreground = "#C8D9CB"},
    open = {submenu = {background = "#4E7961"}},
    dialog = {
        background = "#203830", foreground = "#F1FBF8", input = "#172D26",
        button = "#335145", border = "#769884", focus = "#A7CC7F",
        hover = "#486C56", disabled = "#3A4540", accent = "#80C7AC"
    },
    light = {
        dialog = {background = "#F0F5EC", foreground = "#22352D", input = "#FCFFFA",
            button = "#D8E6D7", hover = "#C9DCC9", disabled = "#DEE6DD"}
    }
}
```

Call it from the master script alongside the usual macro registrations.

```lua
if yoake and yoake.menu then
    yoake.menu.set_style(require("collection.appearance"))
    yoake.menu.set_submenu_style("Timing", {submenu = {arrow_color = "#FFE2A0"}})
    yoake.menu.set_macro_style("Timing/Apply", {foreground = "#FFFBE4"})
end
```

## External skins

Save a UTF-8 `.xml` file in your profile's `automation/appearances` directory.
Use **Open appearances folder** under **Settings → Automation Appearance**
to find it. Yoake detects additions, edits and removals in that folder. Use
**Refresh skins** for referenced SVGs edited in a separate include folder.
Use **Reload** on the script after editing embedded assets or included Lua
modules.

Copy the [appearance schema](../automation/appearance.xsd) to your profile's
`automation` directory. Editors with XSD support can use the relative schema
hint below for validation and completion. Yoake reads the appearance directly
and applies its own resource restrictions.

```xml
<?xml version="1.0" encoding="UTF-8"?>
<skin id="example.timing" name="Timing Tools"
      xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance"
      xsi:noNamespaceSchemaLocation="../appearance.xsd">
    <target package_id="example.timing" author="Example"/>

    <style background="#3D5032" foreground="#F2EFD8">
        <border type="linear-gradient" colors="#9AC4AA #E0D39F" width="1"/>
        <icon>
            <svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 24 24">
                <circle cx="12" cy="12" r="9" fill="#E0D39F"/>
                <path d="M12 7V12L16 14" fill="none" stroke="#283722"/>
            </svg>
        </icon>

        <!-- Share the right-edge tracing artwork with other skins. -->
        <decoration file="timing/trace.svg" width="90" anchor="right"/>
        <dialog background="#283722" input="#1F2A1D" focus="#E0D39F"/>
    </style>

    <submenu path="Timing">
        <submenu divider="#9AC4AA" width="31"/>
    </submenu>

    <macro name="Timing/Apply">
        <hover>
            <background type="radial-gradient">
                <stop color="#58724A" offset="0"/>
                <stop color="#4D623F" offset=".65"/>
                <stop color="#354730" offset="1"/>
            </background>
        </hover>
    </macro>
</skin>
```

Repeat `<target>` to share an appearance across scripts. Each selector
matches all supplied attributes. Pair a display `name` with `author` or a
registered `macro`. `package_id` matches `script_namespace`, including
DependencyControl package namespaces. A target `path` may be absolute or a
suffix with directory components. A selector matching multiple distinct
paths is skipped and logged.

## Global skins

Install a global skin by copying its XML file to the same appearances folder
as script-specific skins. Give it one `<target scope="global"/>` and leave
the script identity attributes off the target.

```xml
<skin id="example.blue-hour" name="Blue Hour">
    <target scope="global"/>
    <style foreground="#FFFFFF">
        <background type="linear-gradient" colors="#493323 #293C4B"/>
        <geometry type="rounded" radius="4"/>
    </style>
</skin>
```

Under **Settings → Automation Appearance**, pick a skin to preview it and
choose how it is applied.

- **Disabled** uses ordinary script appearances.
- **Override All** applies the selected skin to every script.
- **Unskinned Only** applies it to scripts without an applicable embedded
  or external appearance. Compatibility defaults remain eligible.

Enable **Apply global skin to Automation dialogs** to use that mode for
dialog and export-settings colors as well. Apply or OK saves your choices.
Cancel discards unapplied edits. Yoake remembers the skin by its XML ID
across file renames and restarts. A missing or invalid selection falls back
to ordinary appearances and resumes when that ID becomes available again.

The bundled [Unified Dawn](../automation/appearances/unified-dawn.xml) shows
artwork, submenu styling, hover colors and dialog colors in a global skin.

## Skin precedence and properties

An external skin takes precedence over the embedded skin, which takes
precedence over the compatibility appearance. Within a skin, a macro inherits
from the script and each applicable submenu. Under `<skin>`, `<submenu
path="…">` selects entries by their registered submenu path. Inside a style
or override, `<submenu>` sets the appearance of the right-hand extension.
Use `<light>` or `<dark>` for theme-specific variations. XML comments are
allowed throughout the skin.

## Properties

| Field | Values |
|---|---|
| `foreground`, `edge_highlight` | `#RRGGBB` or `#AARRGGBB` |
| `background`, `highlight` | A solid color attribute or a paint element. Solid paint uses `color`. Gradients use 2–8 colors given as a whitespace-separated XML `colors` attribute or as `<stop>` elements. In Lua, use a color or a paint table with `colors` and optional `{color, offset}` stops. Angle is clockwise in degrees from left to right. |
| `border` | Set `width` of 0–4 DIP. XML uses the paint attributes and stops directly on `<border>`. Lua accepts `color` or a `paint` table. |
| `geometry` | `round` or `chamfer`. Set common `radius` or specify `top_left`, `top_right`, `bottom_left` and `bottom_right` up to 16 DIP. |
| `shadow`, `glow` | `color`, `radius` up to 8 DIP, and `x` and `y` offsets up to 4 DIP |
| `padding` | `left`, `right`, `top`, `bottom`. Horizontal padding includes claimed icon or right-side art space. Shortcuts and submenu controls have their own regions. |
| `icon`, `background_art`, `decoration` | Nested `<svg>` or a relative `file` attribute in XML. Lua accepts an `svg` string or a `file` field. Optional `width`, `height`, `anchor` (left, center, right) and `fit` (contain, stretch, tile). |
| `submenu` | `width`, `background`, `slant`, `inset`, `divider`, `arrow_color`, and `decoration` |
| `normal`, `hover`, `pressed`, `focused`, `disabled`, `open` | Visual overlays. Normal sets padding and submenu width for all interaction states. |
| `dialog` | `background`, `foreground`, `input`, `button`, `border`, `focus`, `hover`, `disabled` and `accent`. Colors scope to an invocation or export settings panel. |

SVG files may reside beside the external skin, beside the embedded master or
under a configured include directory. A file such as `collection/trace.svg`
can contain:

```xml
<svg viewBox="0 0 70 18">
  <path d="M2 15H22L32 5H68M34 15H53L59 9H68" fill="none" stroke="#55DED0"/>
  <circle cx="2" cy="15" r="2" fill="#A7CC7F"/>
</svg>
```

SVG supports basic shapes, paths, groups, bounded translate and scale, fills,
strokes, opacities and local gradient IDs. Executable and network content,
XML entities, traversal and symbolic links are rejected. SVGs are limited to
32,768 characters, 128 drawable shapes and 4,096 numeric path values.
Embedded registration caps each payload at 64 KiB of string data and 2,048
fields. External XML is limited to 256 KiB, 32 nested levels and 32 targets per
skin. XML schema hints are for editors. Yoake disables external XML resolution.
Horizontal padding is capped at 192 DIP.

## Organize your menu

Open **Automation → Customize Layout…**. Drag a row by its handle. A line
shows where it will land. Drop in the middle of a group to add it to that
group. **Move up**, **Move down** and **Move to…** provide keyboard alternatives.
For example, create a **Karaoke Effects** group, move the templaters into it
and place a separator before utilities you use less often.

Drag a script-defined submenu as a unit or reorder its children inside it.
The author and compatibility options group currently ungrouped entries.
Apply saves the draft. Cancel keeps the previous arrangement. Deleting a
group returns its entries to the main menu. New entries follow the saved
order. Temporarily missing items resume their saved positions on return.
Use **Reset to alphabetical** to restore the original organization.

## Bundled KFX appearances

| Appearance | Script and published identity |
|---|---|
| Hex Engine | The0x539's Templater, package `0x.KaraTemplater` and author `The0x539`. [Master source](https://github.com/The0x539/Aegisub-Scripts/blob/trunk/src/0x.KaraTemplater.moon) |
| Acoustic Signature | karaOK's `Karaoke Templater mod`, author `Niels Martin Hansen, mods by logarithm`, macro `Apply karaoke template (modded)`. [Master source](https://github.com/lost-logarithm/karaOK/blob/master/autoload/ln.kara-templater-mod.lua) |
| Emerald Alchemy | Kara Effector 3.6, script name `Kara Effector` and author `KaraLaura`. The macro name includes a version and update suffix. [Master source](https://github.com/KaraEffect0r/Kara_Effector/blob/master/Effector-3.6.lua) |

These are unofficial Yoake skins. The palettes, circuit traces, waveform
and sparkles are examples in `automation/appearances`. Install the scripts
from their upstream projects.
