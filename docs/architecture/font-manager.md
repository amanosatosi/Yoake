# Font Manager

Open **Tools → Font Manager** to browse installed fonts and attachments in the
active script. Combine a collection or Favorites with a writing system,
language, and a name or style search. Select multiple families with Ctrl or
Shift to organize them together. Use **Custom order** and the arrow buttons to
reorder the selected families globally or in the current collection. **Recently
added** sorts by when Yoake first saw the family after its initial catalog scan.
Deleting a collection only removes the collection record.

Style Manager, the subtitle font dialog (including `\fn`), and font settings
share the font picker. Open its arrow menu to use **Filters** or **Preview…**.
The writing-system and language dropdowns provide search and star buttons.
Each favorite list is shared across all pickers in the profile. The two lists
are independent of each other and of favorite font families. The last writing
system and language, including the All options, are saved separately for each
field. The full Font Manager has its own context. A picker and its Preview
window share a context. Applying a filter preserves the field's current
value. ASS selectors publish a family name, while settings can still use an
empty or explicitly typed value. Mangetsu's furigana uses the underlying
subtitle font. ASS family names and override syntax are preserved.

## Discovery and analysis

`FontCatalogService` owns installed-font discovery for a settings profile.
Quick family discovery uses Avalonia's system collection. Detailed analysis
uses the Collector's Windows DirectWrite system collection and local loader.
It also enumerates desktop GDI families and resolves each full name through
a selected HDC and DirectWrite's GDI interop, following the behavior of
Mangetsu's Windows provider. It verifies resolved names before adding the
source, and also reads both machine and per-user font registrations.
File identity groups discovery results while collection indices preserve each
face and its localized aliases. Private resources with no local path may
supply an exact DirectWrite font stream. Linux uses the optional
`fc-list` command for file paths. Avalonia can also supply exact-face OpenType
tables for platform or private faces without paths. No probing is required to
start Yoake.

The shared SFNT reader inspects TrueType and CFF OpenType files, collection
members, and variable default faces. For ASS attachments it works from
immutable source snapshots and never adds an attachment to the system or
application-wide font collection. Mangetsu receives decoded attachments in
its own per-renderer library. A changed font section replaces that library,
while ordinary text edits reuse it. Unknown OpenType names can still be entered
explicitly. Fonts are organized by family name, so an installed family and an
attachment with the same name share organization and show separate faces.

Coverage uses each face's Unicode cmap, excluding glyph zero and out-of-range
glyph IDs. A language requires the face to cover the full published Fontconfig
orthography. Japanese requires kana and its prescribed ideographs. Simplified
and Traditional Chinese have separate orthographies. A writing-system match
means at least one matching orthography for that system. Coverage and shaping
checks must pass on one face even when both filters are set. For complex scripts
with OpenType layout requirements, the classifier looks for active script
features. Burmese supplements Fontconfig with Unicode virama, asat, medials,
and dependent vowel signs. It also requires Myanmar syllable substitutions or
the composition and mark-positioning features used by older Unicode fonts.
This is a conservative capability check, not a proof of correct rendering of
all sequences or regional CJK variants.

The preview opens the requested face only. A private preview alias bypasses
normal family-name resolution, including for localized names with punctuation.
Windows resources with an exact byte stream use the same loader as files.
If Avalonia cannot open or shape a face, the preview reports that limitation.
A Mangetsu preview selected only by name could substitute a face, so it
requires a reliable exact-face render contract before it can be used here. For files and attachments it uses a
temporary Avalonia collection scoped to the selection, isolating the selected
member of a TrueType/OpenType collection when required. The existing Avalonia
shaping pipeline handles mixed scripts, direction, and language. Yoake checks
sample glyph coverage and withholds output if any glyph run uses fallback.
Font axes are identified, and the default instance of a variable face is
previewed. Axis sliders and arbitrary variation instances are outside the
current picker.

## Storage, performance, and licensing

The analysis and metadata cache uses a versioned, source-generated JSON
format. File entries are keyed by path, size, and timestamps. Platform entries
without a path are checked by hashing the coverage and shaping tables of the
exact face. Manual **Refresh** reruns source discovery and reuses valid
entries. Refresh replaces the quick family view with the fresh inventory,
including removals. Reopening a browser with a coverage filter rechecks stale results.
Discovery, metadata inspection, I/O, and face loading run on demand in
background tasks. Catalog scans, previews, and script snapshots honor
cancellation. The result list uses Avalonia's virtualized ListBox and only the
selected face loads a preview. Organization is stored separately from the
rebuildable cache using atomically replaced files.

The only catalog dataset copied from an external project is Fontconfig
2.17.1's permissively licensed `fc-lang` data. The source revision,
generator, and licenses are tracked in the repository. KDE Plasma was reviewed
as a workflow reference. Yoake's catalog, UI, and classification logic are
original BSD-3-Clause code.
