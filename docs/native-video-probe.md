# Experimental native video surface (Windows)

Yoake retains the Avalonia video host by default. To compare Aegisub-style direct WGL presentation with the existing backend, start the same build from PowerShell:

```powershell
$env:YOAKE_NATIVE_VIDEO="1"
.\Yoake.exe
```

Load a video, pause it, and choose the default crosshair. In this mode the native child owns a separate WGL context, uploads each newly published BGRA frame once, draws two inverted lines and cached glyphs, and swaps directly from the Win32 mouse handler. It does not request a decoded frame or call the Avalonia compositor on mouse movement. Double-click positioning uses the existing visual tool. The existing video image and visual overlay remain underneath.

This is a deliberately limited latency probe, not a completed replacement video backend. Playback, other visual tools and overscan use the original host. Native right-click menus, middle-button panning, wheel zoom, focus/hotkey routing, drag-and-drop and mixed-DPI/reparenting behavior are not yet ported/verified for the probe. Exit and unset the environment variable to restore the normal input and rendering path:

```powershell
Remove-Item Env:YOAKE_NATIVE_VIDEO -ErrorAction SilentlyContinue
.\Yoake.exe
```

Compare on the same paused frame, monitor, and zoom. The startup log reports native WGL initialization or fallback. No acceleration or latency claim is established until tested on actual hardware. The low-latency DXGI experiment remains unchanged for the rest of the UI.

## Hosted Windows acceptance

The separate packaged keyboard and editor acceptance step uses `YOAKE_WIN32_COMPOSITION=default`. GitHub-hosted Windows runners returned `E_ACCESSDENIED` from `CreateSwapChainForHwnd` during the media-ownership and video-presentation suites with the low-latency DXGI path. The standard Avalonia compositor runs the same windows, media and input assertions for these suites. The packaged startup, full authoring and contextual help checks exercise Yoake's usual composition preference. Check detailed low-latency behavior on a physical Windows desktop.
