param(
  [Parameter(Mandatory = $true)][string]$Baseline,
  [Parameter(Mandatory = $true)][string]$Candidate,
  [Parameter(Mandatory = $true)][string]$Output,
  [ValidateRange(1, 12)][int]$Runs = 3
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes, WindowsBase
$root = (New-Item -ItemType Directory -Force -Path $Output).FullName
$baselineExe = (Resolve-Path -LiteralPath $Baseline).Path
$candidateExe = (Resolve-Path -LiteralPath $Candidate).Path
$include = Join-Path (Split-Path $candidateExe -Parent) 'automation/include'
$bundled = Join-Path (Split-Path $candidateExe -Parent) 'automation/autoload'
$menuId = [System.Windows.Automation.PropertyCondition]::new(
  [System.Windows.Automation.AutomationElement]::AutomationIdProperty, 'AutomationMacroMenu')
$menuName = [System.Windows.Automation.PropertyCondition]::new(
  [System.Windows.Automation.AutomationElement]::NameProperty, 'Automation')
$macroName = [System.Windows.Automation.PropertyCondition]::new(
  [System.Windows.Automation.AutomationElement]::NameProperty, 'Automation loading benchmark')
$tree = [System.Windows.Automation.TreeScope]::Descendants
$cases = @('empty', 'bundled', 'large', 'cpu', 'mixed', 'slow-dependency', 'broken')
$cpuBody = 'local sum = 0; for i = 1, 4000000 do sum = (sum + i) % 100003 end; assert(sum >= 0)'

function Write-Script([string]$Directory, [string]$Name, [string]$Text) {
  [IO.File]::WriteAllText((Join-Path $Directory $Name), $Text)
}

function Get-LogValue([string]$Text, [string]$Pattern) {
  $match = [regex]::Match($Text, $Pattern, [Text.RegularExpressions.RegexOptions]::Multiline)
  if ($match.Success) { return $match.Groups[1].Value }
  return $null
}

function Get-Elapsed([datetimeoffset]$Start, [string]$Timestamp) {
  if ($Timestamp) { return ([datetimeoffset]::Parse($Timestamp) - $Start).TotalMilliseconds }
  return $null
}

function Invoke-Sample([string]$Case, [string]$Build, [int]$Workers, [int]$Sample) {
  $working = (New-Item -ItemType Directory -Force -Path (Join-Path $root "$Case-$Build-$Workers-$Sample")).FullName
  $profile = (New-Item -ItemType Directory -Force -Path (Join-Path $working 'profile')).FullName
  $scripts = (New-Item -ItemType Directory -Force -Path (Join-Path $working 'scripts')).FullName
  $settings = @{ automationAutoloadDirectories = @($scripts); automationIncludeDirectories = @($include); autosaveEnabled = $false }
  $settings | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $profile 'settings.json') -Encoding utf8
  $firstMarker = (Join-Path $working 'first.txt').Replace('\', '/')
  $lastMarker = (Join-Path $working 'last.txt').Replace('\', '/')
  $dependencyDone = (Join-Path $working 'dependency.txt').Replace('\', '/')
  if ($Case -ne 'empty') {
    Write-Script $scripts '010-fast.lua' @"
aegisub.register_macro('Automation loading benchmark', '', function() end)
local ready = assert(io.open([=[$firstMarker]=], 'w')); ready:close()
"@
    Write-Script $scripts 'zzz-finished.lua' "local done = assert(io.open([=[$lastMarker]=], 'w')); done:close()"
  }
  if ($Case -eq 'bundled') {
    Get-ChildItem -LiteralPath $bundled -File | ForEach-Object { Copy-Item -LiteralPath $_.FullName -Destination $scripts }
  }
  if ($Case -eq 'large') {
    foreach ($index in 1..40) {
      if ($index % 2) {
        Write-Script $scripts "large-$index.lua" "local util = require('aegisub.util'); local re = require('re'); aegisub.register_macro('Lua $index', '', function() end)"
      } else {
        Write-Script $scripts "large-$index.moon" "util = require 'aegisub.util'`nre = require 're'`naegisub.register_macro 'Moon $index', '', -> nil"
      }
    }
  }
  if ($Case -in @('cpu', 'mixed', 'slow-dependency')) {
    $count = if ($Case -eq 'cpu') { 12 } else { 4 }
    foreach ($index in 1..$count) { Write-Script $scripts "cpu-$index.lua" $cpuBody }
  }
  if ($Case -in @('mixed', 'slow-dependency')) {
    $module = (New-Item -ItemType Directory -Path (Join-Path $scripts l0)).FullName
    $body = if ($Case -eq 'slow-dependency') {
      "local ffi = require('ffi'); ffi.cdef('void Sleep(unsigned long);'); ffi.C.Sleep(800); return true"
    } else { "$cpuBody; return true" }
    Write-Script $module 'DependencyControl.lua' $body
    Write-Script $scripts '000-dependency.lua' "local dep = require('l0.DependencyControl'); local marker = assert(io.open([=[$dependencyDone]=], 'w')); marker:close()"
    Write-Script $scripts '001-dependency.lua' "local dep = require('l0.DependencyControl')"
  }
  if ($Case -eq 'broken') {
    Write-Script $scripts '020-parse-error.lua' 'local = invalid'
    Write-Script $scripts '030-runtime-error.lua' "error('benchmark fixture')"
    Write-Script $scripts 'ignored.txt' 'not a script'
  }
  $env:YOAKE_AUTOMATION_LOAD_WORKERS = "$Workers"
  $env:YOAKE_AUTOMATION_LOAD_PROFILE = 'summary'
  $executable = if ($Build -eq 'baseline') { $baselineExe } else { $candidateExe }
  $arguments = '--profile-directory "{0}" --diagnostics-directory "{1}"' -f $profile, $working
  $start = [datetimeoffset]::Now
  $clock = [Diagnostics.Stopwatch]::StartNew()
  $process = Start-Process -FilePath $executable -ArgumentList $arguments -WorkingDirectory (Split-Path $executable -Parent) -WindowStyle Hidden -PassThru
  try {
    $startupLog = Join-Path $working 'startup.log'
    $loadLog = Join-Path $profile 'logs/automation.log'
    if ($Build -eq 'baseline') { $loadLog = Join-Path $profile 'automation.log' }
    $responsive = $null
    $presented = $null
    $firstMacro = $null
    $firstScript = $null
    $ordinaryEnd = $null
    $dependencyFirst = $null
    $menu = $null
    $window = $null
    $expanded = $false
    $loading = ''
    while ($clock.Elapsed.TotalSeconds -lt 35) {
      if ($process.HasExited) { throw "Yoake exited during $Case/$Build ($($process.ExitCode))." }
      if ($null -eq $responsive -and (Test-Path -LiteralPath $startupLog)) {
        $startup = Get-Content -LiteralPath $startupLog -Raw -ErrorAction SilentlyContinue
        if ($startup) {
          $presented = Get-Elapsed $start (Get-LogValue $startup '^([^ ]+) .*MainWindow opened')
          $responsive = Get-Elapsed $start (Get-LogValue $startup '^([^ ]+) .*Dispatcher entered')
        }
      }
      if ($null -eq $firstScript -and (Test-Path -LiteralPath $firstMarker)) { $firstScript = $clock.Elapsed.TotalMilliseconds }
      if ($null -eq $ordinaryEnd -and (Test-Path -LiteralPath $lastMarker)) { $ordinaryEnd = $clock.Elapsed.TotalMilliseconds }
      if ($null -eq $dependencyFirst -and (Test-Path -LiteralPath $dependencyDone)) { $dependencyFirst = $clock.Elapsed.TotalMilliseconds }
      if ($Case -ne 'empty' -and $null -eq $firstMacro -and $null -ne $responsive) {
        try {
          if ($null -eq $window) {
            $process.Refresh()
            if ($process.MainWindowHandle -ne [IntPtr]::Zero) {
              $window = [System.Windows.Automation.AutomationElement]::FromHandle($process.MainWindowHandle)
            }
          }
          if ($null -ne $window -and $null -eq $menu) {
            $menu = $window.FindFirst($tree, $menuId)
            if ($null -eq $menu) { $menu = $window.FindFirst($tree, $menuName) }
          }
          if ($null -ne $menu) {
            if (!$expanded) {
              $expand = $menu.GetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern)
              $expand.Expand()
              $expanded = $true
            }
            $found = $menu.FindFirst($tree, $macroName)
            if ($null -eq $found) { $found = $window.FindFirst($tree, $macroName) }
            if ($null -ne $found -and $found.Current.IsEnabled) { $firstMacro = $clock.Elapsed.TotalMilliseconds }
          }
        } catch [System.Windows.Automation.ElementNotAvailableException] { $menu = $null; $window = $null; $expanded = $false }
        catch [InvalidOperationException] { $menu = $null; $expanded = $false }
      }
      if ($Build -eq 'candidate' -and (Test-Path -LiteralPath $loadLog)) { $loading = Get-Content -LiteralPath $loadLog -Raw -ErrorAction SilentlyContinue }
      $finished = if ($Build -eq 'candidate') { $loading -match 'Automation loading total:' }
        elseif ($Case -eq 'empty') { $null -ne $responsive }
        else { $null -ne $ordinaryEnd }
      $seenMacro = $Case -eq 'empty' -or $null -ne $firstMacro -or ($null -ne $firstScript -and $clock.Elapsed.TotalMilliseconds - $firstScript -gt 1500)
      if ($finished -and $null -ne $responsive -and $seenMacro) { break }
      Start-Sleep -Milliseconds 20
    }
    if (!$finished -or $null -eq $responsive) { throw "Incomplete benchmark: $Case/$Build/$Workers sample $Sample." }
    if ($expanded) { try { $expand.Collapse() } catch [Exception] { } }
    $process.Refresh()
    [pscustomobject]@{
      collection = $Case; build = $Build; workers = $Workers; sample = $Sample
      presentation_ms = $presented; responsive_ms = $responsive; first_macro_ui_ms = $firstMacro
      first_script_marker_ms = $firstScript; ordinary_end_marker_ms = $ordinaryEnd
      first_dependency_marker_ms = $dependencyFirst
      ordinary_stage_ms = Get-LogValue $loading 'Automation loading Ordinary: ([0-9.]+) ms'
      dependency_stage_ms = Get-LogValue $loading 'Automation loading DependencyControl: ([0-9.]+) ms'
      total_loading_ms = Get-LogValue $loading 'Automation loading total: ([0-9.]+) ms'
      loading_end_ms = Get-Elapsed $start (Get-LogValue $loading '^([^ ]+) .*Automation loading total:')
      cpu_ms = $process.TotalProcessorTime.TotalMilliseconds
      peak_mib = $process.PeakWorkingSet64 / 1MB
    } | Tee-Object -Variable row
    $row | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $working 'sample.json') -Encoding utf8
  } finally {
    if (!$process.HasExited -and $process.CloseMainWindow()) { $null = $process.WaitForExit(3000) }
    if (!$process.HasExited) { $process.Kill(); $process.WaitForExit() }
    $process.Dispose()
  }
}

# Warm both packages once. Alternate package order with each repetition.
$null = Invoke-Sample 'empty' 'baseline' 1 0
$null = Invoke-Sample 'empty' 'candidate' 2 0
$samples = foreach ($collection in $cases) {
  foreach ($sample in 1..$Runs) {
    if ($sample % 2) { Invoke-Sample $collection 'baseline' 1 $sample }
    foreach ($workers in 1..4) { Invoke-Sample $collection 'candidate' $workers $sample }
    if (!($sample % 2)) { Invoke-Sample $collection 'baseline' 1 $sample }
  }
}
ConvertTo-Json -InputObject @($samples) -Depth 4 | Set-Content -LiteralPath (Join-Path $root 'samples.json') -Encoding utf8
$fields = @('presentation_ms', 'responsive_ms', 'first_macro_ui_ms', 'first_script_marker_ms', 'ordinary_end_marker_ms',
  'first_dependency_marker_ms', 'ordinary_stage_ms', 'dependency_stage_ms', 'total_loading_ms', 'loading_end_ms', 'cpu_ms', 'peak_mib')
$summary = foreach ($group in ($samples | Group-Object collection, build, workers)) {
  $first = $group.Group[0]
  $median = [ordered]@{ collection = $first.collection; build = $first.build; workers = $first.workers }
  foreach ($field in $fields) {
    $values = @($group.Group | ForEach-Object { if ($null -ne $_.$field) { [double]$_.$field } } | Sort-Object)
    if ($values.Count -gt 0) {
      $low = [int][Math]::Floor(($values.Count - 1) / 2)
      $high = [int][Math]::Ceiling(($values.Count - 1) / 2)
      $median[$field] = [Math]::Round(($values[$low] + $values[$high]) / 2, 2)
    } else { $median[$field] = $null }
  }
  [pscustomobject]$median
}
ConvertTo-Json -InputObject @($summary) -Depth 4 | Set-Content -LiteralPath (Join-Path $root 'medians.json') -Encoding utf8
$summary | Format-Table collection,build,workers,responsive_ms,first_macro_ui_ms,ordinary_stage_ms,dependency_stage_ms,total_loading_ms,loading_end_ms
