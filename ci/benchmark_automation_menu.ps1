param(
  [Parameter(Mandatory = $true)][string]$Executable,
  [Parameter(Mandatory = $true)][string]$Output,
  [ValidateRange(1, 20)][int]$Runs = 3,
  [switch]$StartupOnly
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes, WindowsBase
$exe = (Resolve-Path -LiteralPath $Executable).Path
$folder = (New-Item -ItemType Directory -Force -Path $Output).FullName
$entryId = [System.Windows.Automation.PropertyCondition]::new(
  [System.Windows.Automation.AutomationElement]::AutomationIdProperty, 'AutomationMacroMenu')
$entryName = [System.Windows.Automation.PropertyCondition]::new(
  [System.Windows.Automation.AutomationElement]::NameProperty, 'Automation')
$scope = [System.Windows.Automation.TreeScope]::Descendants
$samples = foreach ($run in 1..$Runs) {
  $instance = (New-Item -ItemType Directory -Force -Path (Join-Path $folder ([guid]::NewGuid().ToString('N')))).FullName
  $profile = (New-Item -ItemType Directory -Path (Join-Path $instance 'profile')).FullName
  $autoload = (New-Item -ItemType Directory -Path (Join-Path $profile 'automation/autoload') -Force).FullName
  $sentinel = Join-Path $instance 'loaded.txt'
  $luaPath = $sentinel.Replace('\', '/').Replace("'", "\'")
  @"
local marker = assert(io.open('$luaPath', 'w'))
marker:write('loaded')
marker:close()
aegisub.register_macro('Automation menu benchmark marker', '', function() end)
"@ | Set-Content -LiteralPath (Join-Path $autoload 'zz-menu-benchmark.lua') -Encoding UTF8
  $arguments = '--profile-directory "{0}" --diagnostics-directory "{1}"' -f $profile, $instance
  $clock = [System.Diagnostics.Stopwatch]::StartNew()
  $process = Start-Process -FilePath $exe -ArgumentList $arguments -WindowStyle Hidden -PassThru
  try {
    $startup = $null
    $loaded = $null
    $path = Join-Path $instance 'startup.log'
    while ($clock.Elapsed.TotalSeconds -lt 30 -and ($null -eq $startup -or $null -eq $loaded)) {
      if ($process.HasExited) { throw "Yoake exited before autoload completed ($($process.ExitCode))." }
      if ($null -eq $startup -and (Test-Path -LiteralPath $path) -and (Select-String -LiteralPath $path -SimpleMatch 'Dispatcher entered' -Quiet)) {
        $startup = $clock.Elapsed.TotalMilliseconds
      }
      if ($null -eq $loaded -and (Test-Path -LiteralPath $sentinel)) { $loaded = $clock.Elapsed.TotalMilliseconds }
      Start-Sleep -Milliseconds 5
    }
    if ($null -eq $startup -or $null -eq $loaded) { throw "Missing startup or script-load marker in '$instance'." }
    [pscustomobject]@{ startup_ms = $startup; profile_autoload_marker_ms = $loaded } |
      ConvertTo-Json | Set-Content -LiteralPath (Join-Path $instance 'startup-sample.json') -Encoding UTF8
    if ($StartupOnly) {
      [pscustomobject]@{ run = $run; startup_ms = $startup; profile_autoload_marker_ms = $loaded }
      continue
    }
    $process.Refresh()
    if ($process.MainWindowHandle -eq [IntPtr]::Zero) { throw 'Yoake has no window handle for UI Automation.' }
    $window = [System.Windows.Automation.AutomationElement]::FromHandle($process.MainWindowHandle)
    $menu = $window.FindFirst($scope, $entryId)
    if ($null -eq $menu) { $menu = $window.FindFirst($scope, $entryName) }
    if ($null -eq $menu) { throw 'Yoake did not expose the Automation menu through UI Automation.' }
    $pattern = $menu.GetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern)
    $child = [System.Windows.Automation.PropertyCondition]::new(
      [System.Windows.Automation.AutomationElement]::NameProperty, 'Automation menu benchmark marker')
    $openings = foreach ($attempt in 1..6) {
      $opening = [System.Diagnostics.Stopwatch]::StartNew()
      $pattern.Expand()
      do {
        $present = $menu.FindFirst($scope, $child)
        if ($null -eq $present) { $present = $window.FindFirst($scope, $child) }
        if ($null -ne $present -and -not $present.Current.IsOffscreen) { break }
        Start-Sleep -Milliseconds 2
      } while ($opening.Elapsed.TotalSeconds -lt 5)
      if ($null -eq $present -or $present.Current.IsOffscreen) { throw 'The opened Automation menu did not expose a visible macro.' }
      $opening.Elapsed.TotalMilliseconds
      $pattern.Collapse()
    }
    [pscustomobject]@{
      run = $run
      startup_ms = $startup
      profile_autoload_marker_ms = $loaded
      menu_first_open_ms = $openings[0]
      menu_repeated_open_ms = @($openings | Select-Object -Skip 1)
    }
  }
  finally {
    if (-not $process.HasExited -and $process.CloseMainWindow()) { $null = $process.WaitForExit(3000) }
    if (-not $process.HasExited) { $process.Kill() }
  }
}
ConvertTo-Json -InputObject @($samples) -Depth 4 | Set-Content -LiteralPath (Join-Path $folder 'samples.json') -Encoding UTF8
$samples | ConvertTo-Json -Depth 4
