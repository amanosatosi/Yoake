# Windows distribution and profile boundaries

`ci/package_windows.ps1` resolves the native binary closure and stages the portable archive. It extracts the exact archive again before native and GUI acceptance. Inno Setup uses that extracted payload and omits the portable marker. Neither distribution rebuilds or supplies a second copy of the .NET application. The installed runtime holds the setup mutex for its process lifetime. Inno prompts for ordinary application closure before replacing installed files.

`ApplicationPaths` resolves the executable, roaming, local and temporary roots through the entry point. Portable write probes fail startup if the profile cannot be written. App settings, logs, font storage and Automation tokens consume the resolved roots. An explicitly isolated verification profile remains the existing test entry point.

Aegisub Inheritance separates discovery, preview, copy and activation. Preview generates a file and settings plan on a background worker. File copies stage on the target volume and publish without replacement. The style library merge and preference replacement carry backups. Settings publish last, which prevents a failed copy from activating Automation. The next ordinary launch consumes the saved Automation paths through the existing two-stage loader.

The Windows workflow runs the distribution lifecycle suite against compiled installer executables and the extracted ZIP. It captures time from process entry to first real MainWindow layout for each distribution. Managed tests exercise the core profile and import behavior without requiring native providers. The Automation provider and all other packaged UI verification continue to run independently.
