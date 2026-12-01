param(
  [Parameter(Mandatory = $true)][string]$Executable,
  [Parameter(Mandatory = $true)][string]$VerificationRoot,
  [Parameter(Mandatory = $true)][string]$MediaFixturesRoot
)
$ErrorActionPreference = 'Stop'
$exe = (Resolve-Path -LiteralPath $Executable).Path
$root = [IO.Path]::GetFullPath($VerificationRoot)
$profile = Join-Path $root 'profile'
New-Item -ItemType Directory -Force -Path $profile | Out-Null
foreach ($case in @('fresh', 'restored')) {
  $logs = Join-Path $root ($case + '-logs')
  $report = Join-Path $root ($case + '.txt')
  $arguments = '--verify-ui-options "{0}" --profile-directory "{1}" --diagnostics-directory "{2}" --verification-media "{3}"' -f $report, $profile, $logs, ([IO.Path]::GetFullPath($MediaFixturesRoot))
  $process = Start-Process -FilePath $exe -ArgumentList $arguments -WorkingDirectory (Split-Path $exe -Parent) -WindowStyle Hidden -PassThru
  try {
    if (-not $process.WaitForExit(150000)) { throw "Packaged Settings acceptance timed out: $case" }
    $text = if (Test-Path -LiteralPath $report) { Get-Content -LiteralPath $report -Raw } else { '' }
    if ($process.ExitCode -ne 0 -or -not $text.StartsWith('PASS:')) { throw "Packaged Settings acceptance failed for $case (exit $($process.ExitCode)):`n$text" }
    $screenshots = Get-ChildItem -LiteralPath (Join-Path $root ($case + '-settings')) -Filter '*.png'
    if ($screenshots.Count -ne 58) { throw "Incomplete Settings screenshot set: $case ($($screenshots.Count) images)" }
    Write-Host $text
  } catch {
    Get-ChildItem -LiteralPath $logs -Filter '*.log' -ErrorAction SilentlyContinue | ForEach-Object { Get-Content -LiteralPath $_.FullName -Tail 90 }
    throw
  } finally {
    if (-not $process.HasExited) { $process.Kill(); $process.WaitForExit() }
    $process.Dispose()
  }
}
