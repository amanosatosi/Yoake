# Yoake Dawn application theme

Dawn is the built-in light/dark appearance layered on Avalonia Fluent 12.2.0. It keeps native controls, focus/keyboard handling, accessibility roles and existing custom editor templates.

- Normal labels, tab titles and list text remain black or white; disabled text is muted. Selection uses a tinted surface and focus uses a border/indicator. No accent-colored normal text.
- Dawn orange is the primary accent. Sky blue is reserved for informational/progress indicators, sunset red for destructive or error states. Existing syntax/audio/visual-tool resources and user overrides remain separate.
- App-wide Fluent resource overrides are defined in Themes/DawnLight.axaml and DawnDark.axaml. Use dynamic resources and keep script-local Automation appearance overrides intact.
- All Window-derived controls default to the application surface and no separate taskbar entry; MainWindow explicitly opts in. Continue to use ShowDialog(owner) for modal workflows and Show(owner) for modeless tools. Do not replace modal workflows with modeless ones merely to change taskbar behavior.
- Use the accent class only for the primary action. Retain explicit foreground/background where the control previews user-selected paint or functional color data.

First-pass dialog changes cover Yohane, Shift Times, Select Lines, Export and the video utilities. The shared defaults cover other standard-control windows. Individual window density, complete screenshot inspection, native taskbar/Alt-Tab activation, mixed DPI, and high-contrast behavior still require verification. Theme customization of the new generic controls is a later step; existing editing-specific customization remains available.
