param(
  [Parameter(Mandatory)][string]$OutputRoot
)
$ErrorActionPreference = 'Stop'
$OutputRoot = (Resolve-Path -LiteralPath $OutputRoot).Path
$proof = Join-Path $OutputRoot 'distribution-verification'
New-Item -ItemType Directory -Path $proof | Out-Null
$installed = Join-Path $proof 'installed Å 日本語'
$portableOne = Join-Path $proof 'portable one'
$portableTwo = Join-Path $proof 'portable two မြန်မာ'
$setup = Join-Path $OutputRoot 'Yoake-x64-setup.exe'
$oldSetup = Join-Path $OutputRoot 'Yoake-x64-setup-fixture.exe'
$archive = Join-Path $OutputRoot 'Yoake-x64-portable.7z'
. (Join-Path $PSScriptRoot 'portable_archive.ps1')
$appKey = 'HKLM:\Software\Microsoft\Windows\CurrentVersion\Uninstall\{CC6749B5-AB79-4FC5-81A2-1E8056BB56C9}_is1'
$settingsRoot = Join-Path ([Environment]::GetFolderPath('ApplicationData')) 'Yoake'
$localRoot = Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'Yoake'

function Invoke-Setup([string]$File, [string]$Name, [switch]$Uninstall, [switch]$ImportAegisub) {
  $log = Join-Path $proof "$Name.log"
  $arguments = "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /LOG=`"$log`""
  if (-not $Uninstall) { $arguments += " /DIR=`"$installed`" /TASKS=associations"; if ($ImportAegisub) { $arguments += ',inheritance' } }
  $process = Start-Process -FilePath $File -ArgumentList $arguments -PassThru
  try {
    if (-not $process.WaitForExit(90000)) { throw "$Name timed out." }
    if ($process.ExitCode -ne 0) {
      Get-Content -LiteralPath $log -Tail 55
      throw "$Name exited with code $($process.ExitCode)."
    }
  } finally {
    if (-not $process.HasExited) { $process.Kill() }
    $process.Dispose()
  }
}

function Assert-Exists([string]$Path) {
  if (-not (Test-Path -LiteralPath $Path)) { throw "Missing $Path" }
}

function Assert-EqualFile([string]$Path, [string]$Value) {
  if ([IO.File]::ReadAllText($Path) -cne $Value) { throw "Unexpected content in $Path" }
}

function Verify-Launch([string]$Root, [string]$Profile, [string]$Name) {
  $exe = Join-Path $Root 'Yoake.exe'
  $report = Join-Path $proof "$Name.txt"
  $logs = Join-Path $proof "$Name-logs"
  $arguments = '--verify-ui-startup "{0}" --diagnostics-directory "{1}"' -f $report, $logs
  $process = Start-Process -FilePath $exe -ArgumentList $arguments -PassThru
  try {
    if (-not $process.WaitForExit(35000)) { throw "$Name startup timed out" }
    Assert-Exists $report
    $result = Get-Content -LiteralPath $report -Raw
    if ($process.ExitCode -ne 0 -or $result -notmatch '(?m)^PASS:') { throw "$Name startup failed. $result" }
    $startup = Get-Content -LiteralPath (Join-Path $logs 'startup.log') -Raw
    if (!$startup.Contains((Join-Path $Profile 'settings.json')) -or !$startup.Contains('Dynamic code supported: False')) {
      throw "$Name did not use the expected profile and NativeAOT executable."
    }
    $entered = [DateTimeOffset]::Parse([regex]::Match($startup, '(?m)^(.+?) \[\d+\] Program entered').Groups[1].Value)
    $layout = [DateTimeOffset]::Parse([regex]::Match($startup, '(?m)^(.+?) \[\d+\] MainWindow first layout completed').Groups[1].Value)
    [pscustomobject]@{ Distribution = $Name; FirstLayoutMilliseconds = ($layout - $entered).TotalMilliseconds }
  } finally {
    if (-not $process.HasExited) { $process.Kill() }
    $process.Dispose()
  }
}

Invoke-Setup $oldSetup 'clean-install'
Assert-Exists $appKey
Assert-Exists (Join-Path $installed 'retired-build-file.txt')
Assert-Exists 'HKLM:\Software\Classes\Applications\Yoake.exe\SupportedTypes'
if (Test-Path -LiteralPath (Join-Path $installed 'yoake.portable')) { throw 'Installer installed the portable marker.' }

New-Item -ItemType Directory -Path $settingsRoot, $localRoot -Force | Out-Null
if (Test-Path -LiteralPath (Join-Path $settingsRoot 'settings.json')) { throw 'Distribution test requires a clean runner profile.' }
$userData = @{
  (Join-Path $settingsRoot 'settings.json') = '{"toolbarVisible":true,"fixture":"installed"}'
  (Join-Path $settingsRoot 'automation/include/日本語.lua') = 'return {}'
  (Join-Path $settingsRoot 'automation-3.5-above/autoload/yoake-ci-user-modern.moon') = '-- previously inherited, user-edited'
  (Join-Path $settingsRoot 'visual-palette-fixture.txt') = 'appearance'
  (Join-Path $localRoot 'yohane/models-fixture.txt') = 'optional local resources'
  (Join-Path $installed 'user document.ass') = 'unrelated file'
}
foreach ($row in $userData.GetEnumerator()) {
  New-Item -ItemType Directory -Path (Split-Path $row.Key -Parent) -Force | Out-Null
  [IO.File]::WriteAllText($row.Key, $row.Value)
}

# Real installer regression: no folder arguments, detect a registered
# installation in a custom location and the original user's roaming profile.
$aegisubData = Join-Path $proof 'Aegisub Yoake CI fixture'
$aegisubUser = Join-Path ([Environment]::GetFolderPath('ApplicationData')) 'Aegisub Yoake CI fixture'
$aegisubKey = 'HKLM:\Software\Microsoft\Windows\CurrentVersion\Uninstall\YoakeAegisubMigrationFixture'
if ((Test-Path -LiteralPath $aegisubUser) -or (Test-Path -LiteralPath $aegisubKey)) {
  throw 'Aegisub migration fixture already exists.'
}
$fixtureFiles = @{
  (Join-Path $aegisubData 'automation/autoload/yoake-ci-legacy.lua') = '-- installer fixture'
  (Join-Path $aegisubData 'automation/autoload/yoake-ci-modern.lua') = 'local v = aegisub.version'
  (Join-Path $aegisubUser 'automation/autoload/yoake-ci-user.lua') = '-- user fixture'
  (Join-Path $aegisubUser 'automation/autoload/yoake-ci-user-modern.moon') = 'v = aegisub.version'
  (Join-Path $aegisubUser 'yoake-ci-script.conf') = 'script preset'
}
try {
  foreach ($row in $fixtureFiles.GetEnumerator()) {
    New-Item -ItemType Directory -Path (Split-Path $row.Key -Parent) -Force | Out-Null
    [IO.File]::WriteAllText($row.Key, $row.Value)
  }
  # Exercise both scopes against real PE headers without loading the source
  # libraries. The pre-existing script above models an incomplete old import.
  $suffix = 'include/clipper2/clipper2'
  $x64Library = Join-Path $PSScriptRoot '../tests/Yoake.Automation.Tests/Fixtures/clipper2/clipper2.dll'
  $x86Library = Join-Path $env:SystemRoot 'SysWOW64/version.dll'
  foreach ($aegisubRoot in $aegisubData, $aegisubUser) {
    $source = Join-Path $aegisubRoot "automation/$suffix"
    New-Item -ItemType Directory -Path $source -Force | Out-Null
    Copy-Item -LiteralPath $x64Library -Destination (Join-Path $source 'clipper2.dll')
    Copy-Item -LiteralPath $x86Library -Destination (Join-Path $source 'x86.dll')
  }
  New-Item -Path $aegisubKey -Force | Out-Null
  New-ItemProperty -Path $aegisubKey -Name DisplayName -Value 'Aegisub Yoake CI fixture' -PropertyType String | Out-Null
  New-ItemProperty -Path $aegisubKey -Name InstallLocation -Value $aegisubData -PropertyType String | Out-Null
  Invoke-Setup $setup 'upgrade' -ImportAegisub
  Assert-EqualFile (Join-Path $installed 'automation/autoload/yoake-ci-legacy.lua') '-- installer fixture'
  Assert-EqualFile (Join-Path $installed 'automation-3.5-above/autoload/yoake-ci-modern.lua') 'local v = aegisub.version'
  Assert-EqualFile (Join-Path $settingsRoot 'automation/autoload/yoake-ci-user.lua') '-- user fixture'
  Assert-EqualFile (Join-Path $settingsRoot 'automation-3.5-above/autoload/yoake-ci-user-modern.moon') '-- previously inherited, user-edited'
  $nativeHash = (Get-FileHash -LiteralPath $x64Library).Hash
  foreach ($destination in $installed, $settingsRoot) {
    foreach ($engine in 'automation', 'automation-3.5-above') {
      $target = Join-Path $destination "$engine/$suffix"
      if ((Get-FileHash -LiteralPath (Join-Path $target 'clipper2.dll')).Hash -ne $nativeHash) {
        throw "Inherited x64 native dependency did not retain exact bytes: $target"
      }
      if (Test-Path -LiteralPath (Join-Path $target 'x86.dll')) { throw "Inheritance copied an incompatible x86 library: $target" }
    }
  }
  Assert-EqualFile (Join-Path $settingsRoot 'yoake-ci-script.conf') 'script preset'
  foreach ($row in $fixtureFiles.GetEnumerator()) { Assert-EqualFile $row.Key $row.Value }
  foreach ($migrationLog in @((Join-Path $installed 'aegisub-migration.log'), (Join-Path $localRoot 'logs/aegisub-migration.log'))) {
    Assert-Exists $migrationLog
    if ((Get-Content -LiteralPath $migrationLog -Raw) -match 'Error · ') { throw "Migration reported an error: $migrationLog" }
    if ((Get-Content -LiteralPath $migrationLog -Raw) -notmatch 'Skipped incompatible Automation DLL .*x86\.dll') {
      throw "Migration did not explain the x86 rejection: $migrationLog"
    }
  }
} finally {
  if (Test-Path -LiteralPath $aegisubKey) { Remove-Item -LiteralPath $aegisubKey -Recurse -Force }
  if (Test-Path -LiteralPath $aegisubUser) { Remove-Item -LiteralPath $aegisubUser -Recurse -Force }
}
if (Test-Path -LiteralPath (Join-Path $installed 'retired-build-file.txt')) { throw 'Upgrade retained an obsolete shipped file.' }
foreach ($row in $userData.GetEnumerator()) { Assert-EqualFile $row.Key $row.Value }
Expand-YoakeArchive $archive $portableOne
Expand-YoakeArchive $archive $portableTwo
$a = Join-Path $portableOne 'Yoake'
$b = Join-Path $portableTwo 'Yoake'
$hash = (Get-FileHash -LiteralPath (Join-Path $installed 'Yoake.exe')).Hash
if ($hash -ne (Get-FileHash -LiteralPath (Join-Path $a 'Yoake.exe')).Hash) { throw 'Distributions have different executables.' }
foreach ($root in $a, $b) { Assert-Exists (Join-Path $root 'yoake.portable') }
$measurements = @(
  Verify-Launch $installed $settingsRoot 'installed'
  Verify-Launch $a (Join-Path $a 'config') 'portable-one'
  Verify-Launch $b (Join-Path $b 'config') 'portable-two'
)
foreach ($root in $a, $b) { Assert-Exists (Join-Path $root 'local/logs/yoake.log') }
if (Test-Path -LiteralPath (Join-Path $a 'local/yohane/model')) { throw 'Startup installed an optional model.' }

Invoke-Setup $oldSetup 'intentional-downgrade'
Assert-Exists (Join-Path $installed 'retired-build-file.txt')
if ((Get-ItemProperty -LiteralPath $appKey).DisplayVersion -ne '0.0.0.1+lifecycle-fixture') {
  throw 'Windows Installed Apps did not register the selected older version.'
}
$uninstaller = Get-ChildItem -LiteralPath $installed -Filter 'unins*.exe' | Select-Object -First 1
Invoke-Setup $uninstaller.FullName 'uninstall' -Uninstall
if ((Test-Path -LiteralPath $appKey) -or (Test-Path -LiteralPath (Join-Path $installed 'Yoake.exe')) -or
    (Test-Path -LiteralPath 'HKLM:\Software\Classes\Applications\Yoake.exe')) {
  throw 'Uninstall retained installed application files or registration.'
}
foreach ($row in $userData.GetEnumerator()) { Assert-EqualFile $row.Key $row.Value }
$measurements | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $proof 'startup-measurements.json')
$measurements | Format-Table
