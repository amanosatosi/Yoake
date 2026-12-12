# SVG icon system

Functional icon **source of truth is real SVG** under `assets/icons/functional`. The supported monochrome subset is a `0 0 24 24` viewBox containing normalized path geometry, currentColor fills/strokes, nonzero/evenodd fill rules and butt/round/square caps with miter/round/bevel joins. Transforms must be baked at authoring time; raster images, primitive elements, clipping, opacity and literal colors in source SVG paths are rejected. Optional semantic color-layer recipes are supported separately. `tools/generate-icons.py` emits filled paths plus widened stroke geometry into `IconGeometries.g.cs`. Each generated geometry is lazily created on first use, so the app does not parse every icon at startup. The app never parses SVG/XML at runtime and does not need a WebView or SVG dependency.

Avalonia `PathIcon.Foreground` supplies semantic color. Light/Dark dictionaries provide `IconForegroundBrush`; active tools can use `IconAccentBrush`; disabled controls inherit control disabled visuals. Functional icon geometry is theme-neutral: do not create separate light/dark copies merely to change color. One SVG source should recolor through semantic theme resources. Warning/error artwork may later use explicitly documented semantic layers.

The Aegisub-derived timing start/end actions use the dedicated
`IconTimingStartBrush` and `IconTimingEndBrush` theme resources to preserve
the fork's green/red distinction. Audio selection and line playback likewise
use blue/red semantic brushes. The underlying paths remain recolorable.
The command-by-command source trace, compatibility decisions and pending visual
QA are recorded in `aegisub-icon-migration.md`.

This is **not a general SVG renderer**. Future reuse of Aegisub or other sophisticated SVG artwork must either normalize that artwork into the supported subset or deliberately expand the generator with tests for transforms, strokes, fill rules, primitive elements, and multi-layer recoloring. Sol/Luna should never infer “all SVG is supported” from this pipeline.

The application identity SVG is separate under `assets/icons/app`. On Windows, `tools/generate-app-icon.ps1` rasterizes that SVG master into a multi-resolution `.ico` before build; MSBuild uses it as the executable icon and Avalonia includes the same generated icon as the default window icon. Functional icons remain SVG-only.

## Approved layered icon palette

`assets/icons/functional/color-recipes.txt` assigns fill/stroke paint roles and stroke widths to ordered paths in 87 SVG assets. It leaves the original SVG coordinates, cap/join and fill rules intact. The generator validates recipe references and path counts, and emits a separate lazy `IconColorCatalog.g.cs`. `LayeredPathIcon` draws the paths in source paint order in one 24-unit coordinate system; dark/light paint roles are defined in `IconColorArtwork`, and disabled artwork is dimmed. This is native Avalonia vector rendering, with no new dependency. The original monochrome `IconGeometries` catalog stays unchanged for custom and explicitly colored usages. Only plain PathIcon usages are replaced, including drawing workspace and contextual actions; existing colored video, timing, translator, style-action, color-channel and visual-toolbar controls are preserved. Unused candidate artwork is available in the catalog but not wired to imaginary controls. The approved color study supplies paint choices; the original repository SVGs supply precise geometry and existing upstream provenance.
