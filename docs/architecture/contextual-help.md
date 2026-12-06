# Contextual help

Plain F1 is reserved for contextual help. Releasing it by itself shows the introductory card. Holding it changes the cursor and lets the user inspect a control with a left click. The desktop app installs one set of Avalonia top-level tunnel handlers for windows and popup roots. An inspection consumes both pointer events, even when F1 is released between them. Window deactivation resets the gesture and dismisses any help card.

Set the `ContextHelp.Topic` attached property in XAML or call `ContextHelp.SetTopic` in C# for an explicitly named topic. Lookup starts at the pointer hit and walks out through visual parents, including normal popup hosts. Shared button and menu actions use their registered command IDs. A topic with an ID ending in `/*` can describe a family of related commands. Settings rows already register a label, explanation and editing control. Named settings can add a dedicated `settings.<control name>` topic to replace that default.

Custom surfaces resolve help from the existing layout and mode. Grid headers and rows use the arranged column widths, the audio canvas distinguishes its ruler and karaoke mode, and the video overlay uses its selected visual tool. The subtitle editor recognizes folded blocks and inline font arguments through the same text layout and source mapping used for editing.

Topic content is loaded on first use from embedded `Help/Content/en.tsv`. Each row has a stable ID, title, description, optional instructions, optional example or note, and optional comma-separated command IDs. Preserve the IDs and command references in translations. The selected UI culture overlays the English entries by ID, first by language and then by region. Shortcut labels and gestures are resolved against the live command registry and hotkey profile when the card opens.

The packaged Windows workflow runs `--verify-ui-context-help` against the native build with the existing media fixture.
