param(
  [Parameter(Mandatory)][string]$Payload,
  [Parameter(Mandatory)][string]$OutputRoot,
  [Parameter(Mandatory)][string]$Compiler,
  [Parameter(Mandatory)][string]$Revision,
  [Parameter(Mandatory)][string]$BuildNumber,
  [switch]$LifecycleFixture
)
$ErrorActionPreference = 'Stop'
$Payload = (Resolve-Path -LiteralPath $Payload).Path
$OutputRoot = (Resolve-Path -LiteralPath $OutputRoot).Path
$repo = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..')).Path
$icon = Join-Path $repo 'artifacts/generated/yoake.ico'
$executable = Join-Path $Payload 'Yoake.exe'
$version = (Get-Item -LiteralPath $executable).VersionInfo
$buildVersion = '{0}.{1}.{2}.{3}' -f $version.FileMajorPart, $version.FileMinorPart, $version.FileBuildPart, $version.FilePrivatePart
$label = '{0}+{1}.{2}' -f $buildVersion, $Revision.Substring(0, 12), $BuildNumber
$installerName = 'Yoake-x64-setup'

if ($LifecycleFixture) {
  $fixture = Join-Path $OutputRoot 'installer-lifecycle-fixture'
  if (Test-Path -LiteralPath $fixture) { throw "Installer fixture path already exists: $fixture" }
  Copy-Item -LiteralPath $Payload -Destination $fixture -Recurse
  $Payload = $fixture
  Set-Content -LiteralPath (Join-Path $Payload 'retired-build-file.txt') -Value 'old payload'
  $buildVersion = '0.0.0.1'
  $label = '0.0.0.1+lifecycle-fixture'
  $installerName = 'Yoake-x64-setup-fixture'
}

$manifestDirectory = Join-Path $OutputRoot $installerName
New-Item -ItemType Directory -Path $manifestDirectory -Force | Out-Null
$manifest = Join-Path $manifestDirectory 'yoake-payload.txt'
$entries = @(Get-ChildItem -LiteralPath $Payload -Recurse -File |
  Where-Object { $_.Name -ne 'yoake.portable' } |
  Sort-Object FullName |
  ForEach-Object {
    $relative = [IO.Path]::GetRelativePath($Payload, $_.FullName)
    if ($relative -match '[|=]' -or $relative.Contains('..')) { throw "Unsupported payload filename: $relative" }
    '{0}|{1}' -f (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash, $relative
  })
$entries | Set-Content -LiteralPath $manifest -Encoding utf8BOM
& $Compiler "/DPayload=$Payload" "/DPayloadManifest=$manifest" "/DOutputDirectory=$OutputRoot" "/DInstallerName=$installerName" `
  "/DApplicationIcon=$icon" "/DBuildVersion=$buildVersion" "/DBuildLabel=$label" (Join-Path $PSScriptRoot 'installer/Yoake.iss')
if ($LASTEXITCODE -ne 0) { throw "Inno Setup compilation failed: $LASTEXITCODE" }
