# ASS authoring controls

The ASS editor remains an Avalonia TextBox. Its TextPresenter supplies colored text runs to the same shaping/layout engine, preserving native selection, clipboard, accessibility and IME input. During preedit the presenter delegates layout to Avalonia unchanged. Syntax is presentation only: cached token ranges never rewrite the subtitle source. Theme resources define semantic colors; imperative lookups explicitly pass ActualThemeVariant so dark/light dictionary entries resolve instead of falling back to plain foreground.

The lightweight scanner handles incomplete blocks, nested function arguments, drawing mode, colors, escapes, karaoke and Mangetsu furigana. The tag catalog references Mangetsu parser names and can be extended without changing the text control. Unknown syntax stays editable. Highlighting currently rescans the changed line, with cached results when only selection/layout changes; it does not maintain a document-wide parser.

`AssEditorProjection` maps valid hard `\N` escape tokens outside override blocks
to actual displayed LF characters. Escaped backslashes and override parameters
remain literal. `AssTextBox.SourceText` binds to the lossless ASS draft; native
TextBox.Text, layout, selection and clipboard use displayed coordinates. Only the
changed displayed range is mapped/spliced back into source, encoding intended
clipboard/Shift+Enter hard breaks as `\N`. Soft wrapping changes no text. The
MainWindow boundary translates caret and selection in both directions; formatting,
color/font tools, cursor splitting, search, recovery and karaoke continue to use
source offsets. Weak per-event position snapshots retain caret/selection on row,
document and history changes. Enter/IME routing is unchanged. Grid rows keep their
compact single-line `\N` indication. The existing packaged authoring check verifies
real two-line layout, Shift+Enter, second-line formatting and preedit isolation.
Formatting transactions include their before/after source selection snapshots,
so undo/redo keeps the selected text when tag insertion changes source lengths.

Subtitle color and gradient dialogs preview from a fixed, document-owned draft
snapshot. Color input updates the edit box and grid immediately. The video
preview pump picks up the latest subtitle revision, including temporary text
for other selected rows. These updates pause idle draft commits and leave the
document source and undo history at the last accepted checkpoint. Apply or OK
publishes one editor transaction. Cancel, Escape and window close restore the
last checkpoint, including any draft text and selection that preceded the
dialog. Nested stop and corner pickers restore their parent gradient on
cancellation. Color Control Center starts in raw ASS value mode and replaces
the same value range across adjustments and Apply.

Behavioral reference for the snapshots, range replacement and nested
gradient operations: [Aegisub Toshi-ban, compact Automation loading revision](https://github.com/amanosatosi/Aegisub_Toshi-ban/tree/9cdc102d296ec6135a44283dfc08ee6e38e81f85/src).

Better View is enabled by default and can be toggled from the edit toolbar. It projects complete Yoake and Toshi-ban motion helper blocks as `{motion tracking}` while retaining their exact ASS source. Show motion data exposes the original block for editing and is owned by the tab; disabling Better View shows raw hard-break escapes and all motion text. Caret offsets map to the source boundaries of compact blocks. Partial edits inside a collapsed block are rejected; an explicit whole-block deletion is allowed. Both display switches leave the draft and undo history unchanged. Better View preference is saved with the other source-generated settings.

**Fold ASS Tags** uses the grid's shorthand marker for each complete override
block. Hover shows the exact syntax-colored block; double-click exposes that
block in place until the caret leaves. The draft remains the editable ASS source.
Clipboard operations and editing translate display boundaries to source ranges,
including consecutive markers. A whole-marker deletion enters document undo as
one edit. The fold preference is stored with editor display settings.

The inline font wheel reads shared catalog families and the remembered filters
of the subtitle font picker. The typed argument stays in the line while nearby
families appear above and below its starting position. Up and Down replace the
current argument in the live draft and drive the normal preview pump. Enter
publishes one document edit. Escape, leaving the argument, or losing editor
focus restores the pre-navigation argument. The document owns the idle-commit
pause, so selection, save and other commands cannot publish a wheel candidate.

Mangetsu column parsing classifies separators and hard rows within one event,
respecting override, drawing, escape and furigana tokens. The text presenter
measures displayed cells using the editor typeface and shaping. A mapped drawing
run widens each pipe by the missing column advance and draws the actual symbol
at the aligned stop. There are no spaces to copy, serialize or undo. The same
projection lays out raw, folded and temporarily expanded override blocks.
Subsequent cells can place their leading advance after the previous delimiter
for center or right alignment. The first editable cell starts at the normal text
origin. Preedit temporarily uses the native Avalonia layout and column advances
resume when composition is committed. Preview continues to use Mangetsu's
normal cross-event layout independently of the editor's event-local view.

Formatting commands analyze static overrides and the inherited style, snap selection boundaries to graphemes/ASS escape units, splice only requested tag parameters and restore the previous state after a selection. Transforms and unknown tags remain untouched. Reset inserts ASS reset semantics; it does not destructively strip arbitrary override blocks. Formatting is a semantic document undo operation, separate from committing previously typed text.

Styles Manager keeps its directly editable pane. Standard fields use font, numeric, boolean, color and alignment controls; extra Format fields remain in Advanced. A draft updates live preview and commits on focus loss, selection change or Apply through the command registry and existing document-local style transactions. Rename updates event references; deletion requires a replacement style only when script events reference it.

Style Library stores local named collections in source-generated JSON beside settings. Each collection retains a lossless ASS source document, including extra fields. Copies are independent records. Library editors have their own undo histories. Corrupt library data is reported instead of silently overwritten.

Preview uses the packaged Mangetsu renderer over an opaque checkerboard destination. Debounced, cancellable background jobs serialize native work; the renderer and pixel/bitmap buffers are reused. ASS colors preserve BGR order and inverted alpha. Font names remain editable and missing fonts are indicated without substitution.

Packaged startup verification opens the real Styles Manager, realizes the custom ASS presenter and style controls and waits for an actual Mangetsu preview. This verifies compiled bindings and NativeAOT/native-provider integration; real-device IME, pointer/color interactions and font fallback still need interactive QA.

The compact numeric theme derives from Avalonia’s Fluent numeric/spinner themes, retains NumericUpDown template parts and input handling, and explicitly lays out the native spin buttons. Cross-template style selectors did not override Fluent’s fixed horizontal button widths in the packaged application, so sizing lives in the focused theme instead. Its vertical 18-DIP steppers leave at least 48 DIPs for editable values in the event panel. Timing/margin clusters and formatting groups reflow independently; audio/edit splitter rows have minimum useful heights. Styles Manager uses constrained resizable columns and stable operation grids. These are DIP constraints, not device-pixel assumptions.

`StyleEditSession` owns one validated draft across script, preset and collection selections. Switching commits to the previous target before attaching the next draft; invalid edits keep the original target. Logical focus departure (including leaving composite font/color/numeric controls), Apply and selection changes commit one document transaction. Explicit color acceptance commits once. Library serialization failures remain reportable and retryable.

`AssFormattingState` exposes static caret colors including channel alpha and nullable flag states. Mixed/animated selections are indeterminate rather than asserting a rendered state; swatch tooltips identify their static semantics. Numbered Mangetsu color/alpha gradients share the extensible tag catalog. The TextBox and preedit path are unchanged.

Packaged authoring verification checks the native numeric text part bounds, time fields, reflowed editor, swatches and inline style controls at normal and narrow window sizes. It checks every syntax category reaches real shaped text runs in both themes, tests native formatting selection preservation, commits script/library drafts through shipping controls and waits for the latest requested Mangetsu preview revision. PNGs under `authoring-visuals` capture the real controls at 96/120/144/192 DPI for review. These raster captures do not simulate an OS monitor-DPI transition; real Windows scaling, IME and pointer QA remain manual.

On constrained CI desktops the two requested main-window sizes may be clamped to the same work area. Verification also narrows the real video/editor splitter to the supported 480-DIP editor column and requires a measurable reduction, so responsive checks cannot silently run twice at the same editor width. The multilingual sample renders into a reused 640×300 Mangetsu surface before fitting the preview area, avoiding the default three-line sample clipping.

Style and color text fields observe synchronous TextProperty notifications, not Avalonia’s deferred TextChanged event. This keeps a logical draft current before a command changes selection and prevents queued old-field text events from writing into the next style. Packaged verification changes exact color, numeric size and Unicode name, then switches immediately and checks both serialized values and event references.

The window resolves edit hotkeys through visual ancestry and focused-editor
state across control templates. Avalonia Enter/Return enum aliases map to the
canonical Enter hotkey name; enum ToString is not an input protocol. Enter commits/advances; Ctrl+Enter commits/stays.
`text/insert/hard-newline` replaces the current selection with literal ASS `\N`
in the live draft, updates the caret immediately and joins the normal undoable
edit burst. Active preedit owns Enter in both window routing and AssTextBox;
the TextBox does not insert a physical newline while composition is active.
Packaged verification sends routed keys to the focused shipping editor and
checks text stability beyond 900 ms. Real Windows IME confirmation remains a
manual check because synthetic preedit does not simulate an OS input method.

FontPicker's custom Popup belongs to its logical/control tree. Its installed
family ListBox has an actual popup visual root; loading shows the exact current
family and refreshes an already open list when enumeration finishes. Missing
exact names remain unchanged and explicitly unavailable. Packaged tests open
the Subtitle Font dialog, inspect realized rows/dimensions, and choose by row
release and keyboard rather than relying on IsOpen alone.

Browser opening scrolls and focuses the realized current ListBoxItem after layout.
Avalonia navigation uses the focused container; changing SelectedIndex and sending
a key while the requested row is still virtualized does not exercise that path.
The packaged probe waits for realization, requires row focus and routes Down/Enter
from that row. Loading placeholders cannot be accepted as installed families.
The picker owns Enter/Escape in the list tunnel before Avalonia's row selection
handler consumes Enter. Directional navigation remains native to ListBox.
