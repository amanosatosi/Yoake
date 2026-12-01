param(
  [Parameter(Mandatory = $true)][string]$Executable,
  [string]$MediaFixturesRoot,
  [string]$VerificationRoot,
  [switch]$FullAcceptance
)
$ErrorActionPreference = 'Stop'
$exe = (Resolve-Path -LiteralPath $Executable).Path
if (-not $VerificationRoot) { $VerificationRoot = Join-Path (Split-Path $exe -Parent) '..\ui-startup-verification' }
$root = [IO.Path]::GetFullPath($VerificationRoot)
New-Item -ItemType Directory -Force -Path $root | Out-Null

# Each settings profile gets the real startup smoke probe. The expensive
# media/authoring/Automation suite runs separately, once on a fresh profile.
if ($FullAcceptance -and -not $MediaFixturesRoot) { throw 'Full UI acceptance requires media fixtures.' }
$cases = if ($FullAcceptance) { @('acceptance-clean') } else { @('clean', 'legacy', 'damaged', 'null-collections', 'irrecoverable', 'fatal-diagnostics') }
foreach ($case in $cases) {
  $caseRoot = Join-Path $root ($case + '-' + [Guid]::NewGuid().ToString('N'))
  $profile = Join-Path $caseRoot 'profile'
  $logs = Join-Path $caseRoot 'logs'
  $report = Join-Path $caseRoot 'verification.txt'
  New-Item -ItemType Directory -Force -Path $caseRoot | Out-Null
  if ($case -eq 'fatal-diagnostics') {
    # A file where a profile directory should be forces real logger/bootstrap
    # failure, proving top-level reporting works before a window can be created.
    Set-Content -LiteralPath $profile -Value 'not a directory'
  } else {
    New-Item -ItemType Directory -Force -Path $profile | Out-Null
    $json = switch ($case) {
      'legacy' { '{"schemaVersion":1,"theme":2,"mainSplitRatio":0.5,"gridHeight":230}' }
      'damaged' { '{"theme":2,"gridColumnWidths":["NaN",-5,1000000],"recentFiles":[null,"","test.ass"],"futureField":{"preserve":true}}' }
      'null-collections' { '{"theme":1,"gridColumnWidths":null,"recentFiles":null}' }
      'irrecoverable' { '{broken' }
      default { $null }
    }
    if ($null -ne $json) { Set-Content -LiteralPath (Join-Path $profile 'settings.json') -Value $json -Encoding utf8 }
  }
  $mode = if ($FullAcceptance) { '--verify-ui-acceptance' } else { '--verify-ui-startup' }
  $arguments = @($mode, ('"{0}"' -f $report), '--profile-directory', ('"{0}"' -f $profile), '--diagnostics-directory', ('"{0}"' -f $logs))
  if ($FullAcceptance) { $arguments += @('--verification-media', ('"{0}"' -f ([IO.Path]::GetFullPath($MediaFixturesRoot)))) }
  # Allow the in-process watchdog to write its diagnostic before the outer cap.
  $processTimeout = if ($FullAcceptance) { 310000 } else { 60000 }
  $process = Start-Process -FilePath $exe -ArgumentList $arguments -WorkingDirectory (Split-Path $exe -Parent) -WindowStyle Hidden -PassThru
  try {
    if (-not $process.WaitForExit($processTimeout)) { throw "Packaged UI verification exceeded its startup/acceptance watchdogs: $case" }
    $text = if (Test-Path -LiteralPath $report) { Get-Content -LiteralPath $report -Raw } else { '' }
    if ($case -eq 'fatal-diagnostics') {
      if ($process.ExitCode -eq 0 -or -not $text.StartsWith('FAIL')) { throw 'Expected bootstrap failure did not produce a failing report/exit code.' }
      $crashes = @(Get-ChildItem -LiteralPath $logs -Filter 'crash-*.log')
      if ($crashes.Count -ne 1) { throw 'Fatal bootstrap did not write its independent crash log.' }
      $crash = Get-Content -LiteralPath $crashes[0].FullName -Raw
      foreach ($required in @('Application:', 'Process architecture:', 'OS architecture:', 'Exception type:', 'Desktop startup/dispatcher')) {
        if (-not $crash.Contains($required)) { throw "Crash report is missing: $required" }
      }
      Write-Host 'PASS: fatal bootstrap diagnostics, nonzero exit, independent full crash report.'
    } else {
      if ($process.ExitCode -ne 0 -or -not $text.StartsWith('PASS:')) { throw "Real UI startup failed for $case (exit $($process.ExitCode)):`n$text" }
      $views = Get-Content -LiteralPath ($report + '.views.txt') -Raw
      if (-not $views.Contains('subtitles-only view with unavailable media choices disabled')) {
        throw "Subtitles-only startup workspace was not verified: $case"
      }
      if ($FullAcceptance) {
        if (-not $text.StartsWith('PASS: full acceptance;') -or -not $views.Contains('all four loaded-media views')) {
          throw "Full authoring and loaded audio/video workspace acceptance did not complete: $case"
        }
        $automation = Get-Content -LiteralPath ($report + '.automation.txt') -Raw
        if ([regex]::Matches($automation, '(?m)^PASS:').Count -ne 3) {
          throw "Full packaged Automation and Karaoke Templater verification did not complete: $case"
        }
        Write-Host $automation
      } elseif (-not $text.StartsWith('PASS: profile startup;') -or $views.Contains('all four loaded-media views') -or (Test-Path -LiteralPath ($report + '.automation.txt'))) {
        throw "Profile smoke must exercise startup, not the expensive full acceptance suite: $case"
      }
      Write-Host "$case : $text"
      Write-Host $views
    }
  } catch {
    if (Test-Path -LiteralPath $logs) { Get-ChildItem -LiteralPath $logs -File | ForEach-Object { Write-Host $_.Name; Get-Content -LiteralPath $_.FullName } }
    throw
  } finally {
    if (-not $process.HasExited) { Stop-Process -Id $process.Id -Force; $process.WaitForExit() }
  }
}
