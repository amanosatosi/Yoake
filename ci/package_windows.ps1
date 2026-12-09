param(
  [Parameter(Mandatory = $true)][string]$PublishRoot,
  [Parameter(Mandatory = $true)][string]$NativeRoot,
  [Parameter(Mandatory = $true)][string]$OutputRoot
)
$ErrorActionPreference = 'Stop'
$repoRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$PublishRoot = [IO.Path]::GetFullPath($PublishRoot)
$NativeRoot = [IO.Path]::GetFullPath($NativeRoot)
$OutputRoot = [IO.Path]::GetFullPath($OutputRoot)
$portable = Join-Path $OutputRoot 'Yoake'
if (Test-Path -LiteralPath $portable) { Remove-Item -LiteralPath $portable -Recurse -Force }
New-Item -ItemType Directory -Force -Path $portable | Out-Null
Copy-Item (Join-Path $PublishRoot '*') $portable -Recurse -Force

$runtimeRoot = Join-Path $portable 'native\win-x64'
New-Item -ItemType Directory -Force -Path $runtimeRoot | Out-Null
$searchDirectories = @(
  (Join-Path $NativeRoot 'ffms2\bin'),
  (Join-Path $NativeRoot 'ffmpeg\x64-windows\bin'),
  (Join-Path $NativeRoot 'mangetsu\bin'),
  (Join-Path $NativeRoot 'automation\bin'),
  (Join-Path $NativeRoot 'motion\bin')
)
foreach ($directory in @($searchDirectories)) {
  if (-not (Test-Path -LiteralPath $directory)) { throw "Missing native runtime source directory: $directory" }
}

# FFMS2/vcpkg use the dynamic MSVC CRT under the preserved old-Yoake build
# strategy. Treat the Visual C++ redistributable as part of the dependency
# closure when dumpbin reports one of its DLLs; do not copy the whole redist.
#
# Prefer the normal desktop x64 CRT. Visual Studio also ships onecore and
# Spectre variants containing DLLs with the same names; mixing those into the
# lookup makes the dependency closure ambiguous and is incorrect for Yoake's
# ordinary desktop FFMS2/vcpkg build.
$vcRedistRoots = [System.Collections.Generic.List[string]]::new()
if ($env:VCToolsRedistDir) {
  $vcRedistRoots.Add([IO.Path]::GetFullPath($env:VCToolsRedistDir))
}
if ($env:VCINSTALLDIR) {
  $vcRedistRoots.Add([IO.Path]::GetFullPath((Join-Path $env:VCINSTALLDIR 'Redist\MSVC')))
}
if ($env:VSINSTALLDIR) {
  $vcRedistRoots.Add([IO.Path]::GetFullPath((Join-Path $env:VSINSTALLDIR 'VC\Redist\MSVC')))
}

$vcRuntimeDirectories = @()
foreach ($redistRoot in ($vcRedistRoots | Select-Object -Unique)) {
  if (-not (Test-Path -LiteralPath $redistRoot)) { continue }

  # First try the canonical desktop layout directly beneath this toolset.
  $desktopX64Root = Join-Path $redistRoot 'x64'
  if (Test-Path -LiteralPath $desktopX64Root) {
    $desktopRuntimeDirectories = @(
      Get-ChildItem -LiteralPath $desktopX64Root -Directory -Filter 'Microsoft.VC*.CRT' -ErrorAction SilentlyContinue |
        Where-Object { Test-Path -LiteralPath (Join-Path $_.FullName 'VCRUNTIME140.dll') } |
        Sort-Object FullName
    )
    if ($desktopRuntimeDirectories.Count -gt 0) {
      $vcRuntimeDirectories = @($desktopRuntimeDirectories[0].FullName)
    }
  }

  # Fallback for a broader VC\Redist\MSVC root: find a desktop x64 CRT, but
  # explicitly reject onecore and Spectre variants which duplicate DLL names.
  if ($vcRuntimeDirectories.Count -eq 0) {
    $runtimeMatches = @(
      Get-ChildItem -LiteralPath $redistRoot -Recurse -File -Filter 'VCRUNTIME140.dll' -ErrorAction SilentlyContinue |
        Where-Object {
          $_.FullName -match '[\\/]x64[\\/]Microsoft\.VC[^\\/]*\.CRT[\\/]VCRUNTIME140\.dll$' -and
          $_.FullName -notmatch '[\\/](onecore|spectre)[\\/]'
        } |
        Sort-Object FullName -Descending
    )
    if ($runtimeMatches.Count -gt 0) {
      $vcRuntimeDirectories = @($runtimeMatches[0].Directory.FullName)
    }
  }

  if ($vcRuntimeDirectories.Count -gt 0) {
    Write-Host "Resolved desktop Visual C++ runtime directory from '$redistRoot': $($vcRuntimeDirectories[0])"
    break
  }
}

if ($vcRuntimeDirectories.Count -gt 0) {
  $searchDirectories += $vcRuntimeDirectories
} else {
  Write-Warning "Could not locate the desktop x64 VCRUNTIME140.dll in Visual Studio redistributable roots. Native dependency resolution will fail if FFMS2 imports the dynamic MSVC CRT."
}

$dumpbin = Get-Command dumpbin.exe -ErrorAction SilentlyContinue
if (-not $dumpbin) { throw 'dumpbin.exe is required to resolve the portable native runtime dependency closure.' }

$available = @{}
foreach ($directory in $searchDirectories) {
  Get-ChildItem -LiteralPath $directory -Filter '*.dll' -File | ForEach-Object {
    $key = $_.Name.ToLowerInvariant()
    if ($available.ContainsKey($key) -and $available[$key] -ne $_.FullName) {
      throw "Ambiguous native runtime DLL '$($_.Name)' exists in more than one source directory."
    }
    $available[$key] = $_.FullName
  }
}

function Get-ImportedDllNames([string]$BinaryPath) {
  $output = & $dumpbin.Source /nologo /dependents $BinaryPath 2>&1
  if ($LASTEXITCODE -ne 0) { throw "dumpbin failed for '$BinaryPath' with exit code $LASTEXITCODE" }
  foreach ($line in $output) {
    if ($line -match '^\s+([A-Za-z0-9_.+\-]+\.dll)\s*$') {
      $matches[1]
    }
  }
}

$entryDlls = @(
  (Join-Path $NativeRoot 'ffms2\bin\ffms2.dll'),
  (Join-Path $NativeRoot 'mangetsu\bin\mangetsu.dll'),
  (Join-Path $NativeRoot 'automation\bin\yoake-automation.dll'),
  (Join-Path $NativeRoot 'automation\bin\yoake-automation-modern.dll'),
  (Join-Path $NativeRoot 'motion\bin\yoake-motion.dll')
)
foreach ($entryDll in $entryDlls) {
  if (-not (Test-Path -LiteralPath $entryDll)) { throw "Missing native runtime entry DLL: $entryDll" }
}
$queue = [System.Collections.Generic.Queue[string]]::new()
foreach ($entryDll in $entryDlls) { $queue.Enqueue($entryDll) }
$selected = @{}

while ($queue.Count -gt 0) {
  $binary = $queue.Dequeue()
  $name = [IO.Path]::GetFileName($binary)
  $key = $name.ToLowerInvariant()
  if ($selected.ContainsKey($key)) { continue }
  $selected[$key] = $binary

  foreach ($dependency in (Get-ImportedDllNames $binary)) {
    $dependencyKey = $dependency.ToLowerInvariant()
    if ($available.ContainsKey($dependencyKey)) {
      if (-not $selected.ContainsKey($dependencyKey)) {
        $queue.Enqueue($available[$dependencyKey])
      }
      continue
    }
    if ($dependencyKey -match '^(vcruntime140|msvcp140|concrt140|vcomp140).*\.dll$') {
      throw "Required Visual C++ runtime DLL '$dependency' was not found in the resolved Visual Studio redistributable directories."
    }
  }
}

foreach ($key in ($selected.Keys | Sort-Object)) {
  Copy-Item -LiteralPath $selected[$key] -Destination (Join-Path $runtimeRoot ([IO.Path]::GetFileName($selected[$key]))) -Force
}

$manifest = [ordered]@{
  architecture = 'win-x64'
  entrypoints = @('ffms2.dll', 'mangetsu.dll', 'yoake-automation.dll', 'yoake-automation-modern.dll', 'yoake-motion.dll')
  files = @(
    Get-ChildItem -LiteralPath $runtimeRoot -Filter '*.dll' -File | Sort-Object Name | ForEach-Object {
      [ordered]@{
        name = $_.Name
        sha256 = (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
      }
    }
  )
}
$manifest | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath (Join-Path $portable 'native\runtime-manifest.json') -Encoding utf8
Copy-Item -LiteralPath (Join-Path $NativeRoot 'versions.json') -Destination (Join-Path $portable 'native\versions.json')

$licenseTarget = Join-Path $portable 'licenses'
New-Item -ItemType Directory -Force -Path $licenseTarget | Out-Null
if (Test-Path -LiteralPath (Join-Path $NativeRoot 'licenses')) {
  Get-ChildItem -LiteralPath (Join-Path $NativeRoot 'licenses') -File | ForEach-Object {
    Copy-Item -LiteralPath $_.FullName -Destination $licenseTarget -Force
  }
}
Copy-Item -LiteralPath (Join-Path $repoRoot 'third_party\licenses\Avalonia-MIT.txt') -Destination $licenseTarget -Force
Copy-Item -LiteralPath (Join-Path $repoRoot 'third_party\licenses\Aegisub-BSD-3-Clause.txt') -Destination $licenseTarget -Force
Copy-Item -LiteralPath (Join-Path $repoRoot 'third_party\licenses\Aegisub-Karaoke-Matcher-ISC.txt') -Destination $licenseTarget -Force
Copy-Item -LiteralPath (Join-Path $repoRoot 'third_party\licenses\DependencyControl-MIT.txt') -Destination $licenseTarget -Force
Copy-Item -LiteralPath (Join-Path $repoRoot 'src\Yoake.Core\Fonts\Data\Fontconfig-LICENSE.txt') -Destination $licenseTarget -Force
Copy-Item -LiteralPath (Join-Path $repoRoot 'LICENSE') -Destination (Join-Path $portable 'LICENSE') -Force
Copy-Item -LiteralPath (Join-Path $repoRoot 'THIRD_PARTY_NOTICES.md') -Destination (Join-Path $portable 'THIRD_PARTY_NOTICES.md') -Force
Copy-Item -LiteralPath (Join-Path $repoRoot 'automation') -Destination $portable -Recurse -Force
Copy-Item -LiteralPath (Join-Path $repoRoot 'automation-3.5-above') -Destination $portable -Recurse -Force

# Keep the exact published symbols for crash diagnosis, but never ship
# them in the user-facing archive. Preserve their relative paths for lookup.
$symbolsRoot = Join-Path $OutputRoot 'Yoake-Windows-x64-symbols'
if (Test-Path -LiteralPath $symbolsRoot) { Remove-Item -LiteralPath $symbolsRoot -Recurse -Force }
New-Item -ItemType Directory -Force -Path $symbolsRoot | Out-Null
$symbolFiles = @(Get-ChildItem -LiteralPath $portable -Recurse -Force -File -Filter '*.pdb')
$symbolBytes = [long]0
foreach ($file in $symbolFiles) {
  $relative = [IO.Path]::GetRelativePath($portable, $file.FullName)
  $target = Join-Path $symbolsRoot $relative
  New-Item -ItemType Directory -Force -Path ([IO.Path]::GetDirectoryName($target)) | Out-Null
  $symbolBytes += $file.Length
  Move-Item -LiteralPath $file.FullName -Destination $target -Force
}
Write-Host ("Separated {0} PDB files ({1:N2} MiB) from portable runtime." -f $symbolFiles.Count, ($symbolBytes / 1MB))

. (Join-Path $PSScriptRoot 'portable_archive.ps1')
$sevenZip = Get-YoakeSevenZip
$archive = Join-Path $OutputRoot 'Yoake-x64-portable.7z'
[IO.File]::WriteAllText((Join-Path $portable 'yoake.portable'), 'Yoake portable profile' + [Environment]::NewLine)
if (Test-Path -LiteralPath $archive) { Remove-Item -LiteralPath $archive -Force }
function Get-PayloadInventory([string]$Root) {
  @(Get-ChildItem -LiteralPath $Root -Recurse -Force -File | ForEach-Object {
    [ordered]@{
      path = [IO.Path]::GetRelativePath($Root, $_.FullName)
      bytes = $_.Length
      sha256 = (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash
    }
  } | Sort-Object { $_.path })
}
$before = @(Get-PayloadInventory $portable)
$timer = [Diagnostics.Stopwatch]::StartNew()
Push-Location $OutputRoot
try {
  & $sevenZip a -t7z -mx=9 -m0=LZMA2 -md=64m -ms=on -mmt=on -bb0 $archive 'Yoake'
  if ($LASTEXITCODE -ne 0) { throw "7-Zip compression failed: $LASTEXITCODE" }
  & $sevenZip t -bb0 $archive
  if ($LASTEXITCODE -ne 0) { throw "7-Zip archive test failed: $LASTEXITCODE" }
} finally { Pop-Location }
$timer.Stop()
# Verify the exact distributed bytes, then use the extracted tree for the
# existing native closure, installer and GUI acceptance checks.
$extraction = Join-Path $OutputRoot ('.portable-check-' + [Guid]::NewGuid().ToString('N'))
try {
  Expand-YoakeArchive $archive $extraction
  $top = @(Get-ChildItem -LiteralPath $extraction -Force)
  if ($top.Count -ne 1 -or $top[0].Name -cne 'Yoake' -or -not $top[0].PSIsContainer) { throw 'Expected a single top-level Yoake directory.' }
  $extracted = Join-Path $extraction 'Yoake'
  $after = @(Get-PayloadInventory $extracted)
  if ($after.Count -ne $before.Count) { throw 'Portable archive changed the payload file count.' }
  for ($i = 0; $i -lt $before.Count; $i++) {
    if ($before[$i].path -cne $after[$i].path -or $before[$i].bytes -ne $after[$i].bytes -or $before[$i].sha256 -cne $after[$i].sha256) { throw "Portable archive changed $($before[$i].path)." }
    if ($after[$i].path -match '\.pdb$') { throw 'Portable archive contains debug symbols.' }
  }
  if (-not (Test-Path -LiteralPath (Join-Path $extracted 'Yoake.exe') -PathType Leaf)) { throw 'Portable archive is missing Yoake.exe.' }
  Remove-Item -LiteralPath $portable -Recurse -Force
  Move-Item -LiteralPath $extracted -Destination $portable
} finally {
  if (Test-Path -LiteralPath $extraction) { Remove-Item -LiteralPath $extraction -Recurse -Force }
}
$entries = @($before | Sort-Object { $_.bytes } -Descending)
$report = [ordered]@{
  portable_archive_format = '7z'
  portable_archive_bytes = (Get-Item -LiteralPath $archive).Length
  portable_extracted_bytes = [long](($entries | ForEach-Object { $_.bytes } | Measure-Object -Sum).Sum)
  compression_seconds = [Math]::Round($timer.Elapsed.TotalSeconds, 2)
  excluded_symbol_count = $symbolFiles.Count
  excluded_symbol_bytes = $symbolBytes
  files = $entries
}
$report | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath (Join-Path $OutputRoot 'Yoake-Windows-x64-package-size.json') -Encoding utf8
Write-Host ("Portable 7z: {0:N2} MiB; extracted: {1:N2} MiB; compression/test: {2:N1}s" -f ($report.portable_archive_bytes / 1MB), ($report.portable_extracted_bytes / 1MB), $report.compression_seconds)
# Solid archives share compression blocks: report total compressed bytes,
# not misleading individual compressed-file sizes.
if ($env:GITHUB_STEP_SUMMARY) {
  @(
    '### Yoake Windows package size'
    ''
    ("- Portable 7z: {0:N2} MiB" -f ($report.portable_archive_bytes / 1MB))
    ("- Extracted runtime: {0:N2} MiB" -f ($report.portable_extracted_bytes / 1MB))
    ("- Compression and integrity test: {0:N1}s" -f $report.compression_seconds)
    ("- Separate debug symbols: {0:N2} MiB ({1} files)" -f ($symbolBytes / 1MB), $symbolFiles.Count)
    ''
    '| Largest file | Extracted (MiB) |'
    '|---|---:|'
    $($entries | Select-Object -First 15 | ForEach-Object { "| $($_.path) | {0:N2} |" -f ($_.bytes / 1MB) })
  ) | Add-Content -LiteralPath $env:GITHUB_STEP_SUMMARY -Encoding utf8
}
Write-Host 'Portable archive extracted and SHA256-verified for native closure and GUI acceptance.'
Write-Host "Staged $($selected.Count) native runtime DLL(s) in native/win-x64."
Write-Host "Created $archive"
