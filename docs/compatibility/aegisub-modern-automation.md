# Aegisub 3.5 Automation and installer repair

Yoake builds two independent bridges. The legacy build retains the 3.2.2 native API. The 3.5 build binds the 3.5.1 Boost.ICU regex and ICU Unicode functions as typed LuaJIT FFI functions. It also exposes the 3.5.1 filesystem interface used by the bundled `aegisub.lfs` MoonScript wrapper. FFI buffers freed by Lua use the Universal CRT used by the Windows LuaJIT build. Each bridge keeps regex and iterator objects paired with its own native destructors. LPeg 0.10 is shared because the 3.5.1 source differs only in its spelling of `luaL_Reg`, which the existing build definition already resolves. Native source and test fixture hashes are recorded in `third_party/automation/modern-native-provenance.json`.

The source loader emits forward-slash Lua templates for upstream `requireffi` and provides a separate `package.cpath` for C-module and FFI resolution. Windows loads fully qualified UTF-8 paths through the wide-character loader, with the DLL's directory, the packaged runtime directory, and System32 available for dependencies. The resolver inspects PE imports and side-by-side dependencies to detect Lua ABI mismatches. A DLL linked to the legacy `lua51.dll` needs a modern build before it can load in a 3.5 interpreter. ABI-independent x64 libraries can load in either profile. Installed and portable profiles retain separate search roots.

Rerun setup with **Automatically import Aegisub Automation scripts, presets and settings** selected to copy missing libraries from the detected source. The installer copies x64 DLLs within the Automation trees and rejects x86 images and reserved runtime names. Existing scripts and configuration files remain in place. Machine and original-user phases continue to use their respective install and profile destinations.

Autoload uses configured search order with user copies first by default. It recognizes identical copies of the same script, including downloads with numbered suffixes, and uses one successfully registered entry for a DependencyControl namespace. Distinct scripts with similar filenames remain separate. Files that initialize without providing a macro or export filter are reported as libraries or empty scripts in the Automation log.

## Aegisub-Motion

The double-quoted trim token pattern occurs in Aegisub-Motion v1.0.4, v1.0.6, and v1.1.0. In MoonScript the double quotes make `#{...}` an interpolation expression and `(.-)` fails expression parsing. Aegisub-Motion v1.1.1 and later use a single-quoted literal. Yoake preserves imported source and annotates this parser failure with the upstream release that fixes it. The regression exercises the exact Aegisub 3.4.2 and 3.5.1 compiler sources with their corresponding LPeg implementation and exercises the successful token substitution in a macro.

The Clipper2 integration fixture pins the published 1.4.0 MoonScript wrapper, Windows DLL and upstream `requireffi` module. It disables DependencyControl updates, loads the modules from disk and verifies the vertices of two intersecting polygons. The installer acceptance exercises migration of that same release DLL in both scopes.

- [Aegisub-Motion v1.1.0 TrimHandler](https://github.com/TypesettingTools/Aegisub-Motion/blob/v1.1.0/src/TrimHandler.moon)
- [Aegisub-Motion v1.1.1 TrimHandler](https://github.com/TypesettingTools/Aegisub-Motion/blob/v1.1.1/src/TrimHandler.moon)
- [Aegisub v3.5.1 MoonScript compiler](https://github.com/TypesettingTools/Aegisub/blob/v3.5.1/automation/include/moonscript.lua)
- [Pinned requireffi implementation](https://github.com/TypesettingTools/ffi-experiments/blob/3d31f77b752a95c1e4186582dcaf39a21301c5a9/requireffi/requireffi.moon)
