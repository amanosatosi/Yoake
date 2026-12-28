param(
  [Parameter(Mandatory = $true)][string]$OutputRoot,
  [ValidateSet('FFmpeg', 'FFMS2', 'Mangetsu', 'Automation', 'Finalize', 'All')][string]$Stage = 'All'
)
$ErrorActionPreference = 'Stop'
$repoRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$OutputRoot = [IO.Path]::GetFullPath($OutputRoot)
$versions = Get-Content -LiteralPath (Join-Path $repoRoot 'third_party\versions.json') -Raw | ConvertFrom-Json
$tempRoot = if ($env:RUNNER_TEMP) { $env:RUNNER_TEMP } else { [IO.Path]::GetTempPath() }
$workRoot = Join-Path $tempRoot 'yoake-native-build'
$binaryCache = Join-Path (Split-Path -Parent $OutputRoot) 'vcpkg-binaries'

function Assert-LastExitCode([string]$operation) {
  if ($LASTEXITCODE -ne 0) { throw "$operation failed with exit code $LASTEXITCODE" }
}
function Set-AutomationLibraryLoader([string]$Source) {
  $sourceDirectory = Join-Path $Source 'src'
  Copy-Item -LiteralPath (Join-Path $repoRoot 'third_party/automation/yoake_windows_library.h') -Destination $sourceDirectory
  foreach ($file in @('lj_clib.c', 'lib_package.c')) {
    $path = Join-Path $sourceDirectory $file
    $text = [IO.File]::ReadAllText($path)
    $call = if ($file -eq 'lj_clib.c') { 'LJ_WIN_LOADLIBA(clib_extname(L, name))' } else { 'LJ_WIN_LOADLIBA(path);' }
    if (!$text.Contains($call) -or !$text.Contains('#include <windows.h>')) { throw "Pinned LuaJIT library loader changed: $file" }
    $text = $text.Replace($call, $call.Replace('LJ_WIN_LOADLIBA', 'yoake_load_utf8_library'))
    $text = $text.Replace('#include <windows.h>', "#include <windows.h>`n#include `"yoake_windows_library.h`"")
    [IO.File]::WriteAllText($path, $text)
  }
}
function Checkout-Pinned([string]$url, [string]$commit, [string]$path, [bool]$versionedRegistry = $false) {
  if (Test-Path -LiteralPath $path) { Remove-Item -LiteralPath $path -Recurse -Force }
  if ($versionedRegistry) {
    git clone --no-checkout $url $path; Assert-LastExitCode "clone $url"
    git -C $path checkout --detach $commit; Assert-LastExitCode "checkout $commit"
  } else {
    New-Item -ItemType Directory -Force -Path $path | Out-Null
    git -C $path init --quiet; Assert-LastExitCode "git init $url"
    git -C $path remote add origin $url; Assert-LastExitCode "git remote $url"
    git -C $path fetch --depth 1 origin $commit; Assert-LastExitCode "git fetch $commit"
    git -C $path checkout --detach FETCH_HEAD; Assert-LastExitCode "git checkout $commit"
  }
  $actual = (git -C $path rev-parse HEAD).Trim(); Assert-LastExitCode "git rev-parse $url"
  if ($actual -ne $commit) { throw "Pinned checkout mismatch for ${url}: expected $commit, got $actual" }
}

function Checkout-LatestBranch([string]$url, [string]$branch, [string]$path) {
  if (Test-Path -LiteralPath $path) { Remove-Item -LiteralPath $path -Recurse -Force }
  git clone --depth 1 --single-branch --branch $branch $url $path
  Assert-LastExitCode "clone latest branch $branch from $url"
  $actual = (git -C $path rev-parse HEAD).Trim()
  Assert-LastExitCode "git rev-parse $url"
  Write-Host "Resolved $url branch '$branch' to $actual"
  return $actual
}

New-Item -ItemType Directory -Force -Path $workRoot, $OutputRoot, $binaryCache | Out-Null
$vcpkgRoot = Join-Path $workRoot 'vcpkg'
$ffmpegInstall = Join-Path $OutputRoot 'ffmpeg'
$ffmpegPrefix = Join-Path $ffmpegInstall 'x64-windows'
$ffmsInstall = Join-Path $OutputRoot 'ffms2'
$mangetsuInstall = Join-Path $OutputRoot 'mangetsu'
$automationInstall = Join-Path $OutputRoot 'automation'

if ($Stage -in @('Automation', 'All')) {
  $luaSource = [IO.Path]::GetFullPath((Join-Path $workRoot 'luajit'))
  if (-not $luaSource.StartsWith([IO.Path]::GetFullPath($workRoot) + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) { throw 'Lua checkout escaped native build root.' }
  Checkout-Pinned $versions.luajit.repository $versions.luajit.commit $luaSource
  Set-AutomationLibraryLoader $luaSource
  Push-Location (Join-Path $luaSource 'src')
  try { & .\msvcbuild.bat; Assert-LastExitCode 'LuaJIT build' } finally { Pop-Location }
  # A separate DLL name prevents the Windows loader from reusing the legacy
  # interpreter when both profiles are active in the same process.
  $modernLuaSource = [IO.Path]::GetFullPath((Join-Path $workRoot 'luajit-modern'))
  if (-not $modernLuaSource.StartsWith([IO.Path]::GetFullPath($workRoot) + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) { throw 'Modern Lua checkout escaped native build root.' }
  Checkout-Pinned $versions.luajit.repository $versions.luajit.commit $modernLuaSource
  Set-AutomationLibraryLoader $modernLuaSource
  $modernBuildScript = Join-Path $modernLuaSource 'src\msvcbuild.bat'
  $modernScriptText = [IO.File]::ReadAllText($modernBuildScript)
  if (!$modernScriptText.Contains('@set LJDLLNAME=lua51.dll') -or !$modernScriptText.Contains('@set LJLIBNAME=lua51.lib')) { throw 'Pinned LuaJIT build script DLL names changed.' }
  $modernScriptText = $modernScriptText.Replace('@set LJDLLNAME=lua51.dll','@set LJDLLNAME=lua52-yoake.dll').Replace('@set LJLIBNAME=lua51.lib','@set LJLIBNAME=lua52-yoake.lib')
  [IO.File]::WriteAllText($modernBuildScript,$modernScriptText)
  Push-Location (Join-Path $modernLuaSource 'src')
  try { & .\msvcbuild.bat lua52compat; Assert-LastExitCode 'Modern LuaJIT build' } finally { Pop-Location }
  $automationVcpkg = [IO.Path]::GetFullPath((Join-Path $workRoot 'vcpkg-automation'))
  if (-not $automationVcpkg.StartsWith([IO.Path]::GetFullPath($workRoot) + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) { throw 'Automation registry escaped native build root.' }
  Checkout-Pinned 'https://github.com/microsoft/vcpkg.git' $versions.vcpkg.commit $automationVcpkg $true
  & (Join-Path $automationVcpkg 'bootstrap-vcpkg.bat') -disableMetrics; Assert-LastExitCode 'Automation vcpkg bootstrap'
  $env:VCPKG_DISABLE_METRICS = '1'
  $env:VCPKG_BINARY_SOURCES = "clear;files,$binaryCache,readwrite"
  Remove-Item Env:VCPKG_ROOT -ErrorAction SilentlyContinue
  # Backport vcpkg's CMake 4.5 source-group fix without changing the pinned
  # Boost.Locale package version or features.
  $automationOverlays = Join-Path $workRoot 'automation-port-overlays'
  $localePort = Join-Path $automationVcpkg 'ports\boost-locale'
  $localeOverlay = Join-Path $automationOverlays 'boost-locale'
  if ((Get-Content -Raw -LiteralPath (Join-Path $localePort 'vcpkg.json') | ConvertFrom-Json).version -ne '1.91.0') {
    throw 'Recheck the Boost.Locale CMake patch when changing the pinned package version.'
  }
  New-Item -ItemType Directory -Force -Path $localeOverlay | Out-Null
  foreach ($name in @('features.cmake', 'vcpkg.json')) {
    Copy-Item -LiteralPath (Join-Path $localePort $name) -Destination $localeOverlay -Force
  }
  $portRecipe = [IO.File]::ReadAllText((Join-Path $localePort 'portfile.cmake'))
  if (!$portRecipe.Contains('    HEAD_REF master')) { throw 'Unexpected Boost.Locale port recipe.' }
  $portRecipe = $portRecipe.Replace('    HEAD_REF master', ('    HEAD_REF master' + [Environment]::NewLine + '    PATCHES fix-source-group.patch'))
  [IO.File]::WriteAllText((Join-Path $localeOverlay 'portfile.cmake'), $portRecipe)
  Copy-Item -LiteralPath (Join-Path $repoRoot 'third_party\automation\boost-locale-fix-source-group.patch') -Destination (Join-Path $localeOverlay 'fix-source-group.patch') -Force
  $automationBuild = Join-Path $workRoot 'automation-bridge'
  cmake -S (Join-Path $repoRoot 'third_party\automation') -B $automationBuild -A x64 "-DLUAJIT_ROOT=$luaSource" "-DCMAKE_TOOLCHAIN_FILE=$(Join-Path $automationVcpkg 'scripts\buildsystems\vcpkg.cmake')" "-DVCPKG_OVERLAY_PORTS=$automationOverlays" -DVCPKG_TARGET_TRIPLET=x64-windows-static
  Assert-LastExitCode 'Automation bridge configure'
  cmake --build $automationBuild --config Release
  Assert-LastExitCode 'Automation bridge build'
  $modernBuild = Join-Path $workRoot 'automation-modern-bridge'
  cmake -S (Join-Path $repoRoot 'third_party\automation') -B $modernBuild -A x64 "-DLUAJIT_ROOT=$modernLuaSource" "-DYOAKE_AUTOMATION_TARGET=yoake-automation-modern" "-DYOAKE_LUAJIT_LIB=lua52-yoake.lib" -DYOAKE_MODERN_AUTOMATION=ON "-DCMAKE_TOOLCHAIN_FILE=$(Join-Path $automationVcpkg 'scripts\buildsystems\vcpkg.cmake')" "-DVCPKG_OVERLAY_PORTS=$automationOverlays" -DVCPKG_TARGET_TRIPLET=x64-windows-static
  Assert-LastExitCode 'Modern Automation bridge configure'
  cmake --build $modernBuild --config Release
  Assert-LastExitCode 'Modern Automation bridge build'
  $bin = Join-Path $automationInstall 'bin'
  $licenses = Join-Path $automationInstall 'licenses'
  New-Item -ItemType Directory -Force -Path $bin, $licenses | Out-Null
  Copy-Item -LiteralPath (Join-Path $luaSource 'src\lua51.dll') -Destination $bin -Force
  Copy-Item -LiteralPath (Join-Path $automationBuild 'Release\yoake-automation.dll') -Destination $bin -Force
  Copy-Item -LiteralPath (Join-Path $modernLuaSource 'src\lua52-yoake.dll') -Destination $bin -Force
  Copy-Item -LiteralPath (Join-Path $modernBuild 'Release\yoake-automation-modern.dll') -Destination $bin -Force
  Copy-Item -LiteralPath (Join-Path $luaSource 'COPYRIGHT') -Destination (Join-Path $licenses 'LuaJIT-MIT.txt') -Force
  Get-ChildItem -LiteralPath (Join-Path $automationBuild 'vcpkg_installed\x64-windows-static\share') -Recurse -File -Filter copyright | ForEach-Object {
    Copy-Item -LiteralPath $_.FullName -Destination (Join-Path $licenses ($_.Directory.Name + '-copyright.txt')) -Force
  }
  foreach ($name in @('LPeg-0.10-MIT.txt','Luabins-MIT.txt','MoonScript-0.2.5-MIT.txt','Aegisub-Automation-ISC.txt')) {
    Copy-Item -LiteralPath (Join-Path $repoRoot "third_party\licenses\$name") -Destination $licenses -Force
  }
  Get-ChildItem -LiteralPath $bin -File | Select-Object Name,Length | ConvertTo-Json | Set-Content (Join-Path $automationInstall 'binary-sizes.json') -Encoding utf8
  New-Item -ItemType File -Force -Path (Join-Path $automationInstall '.complete') | Out-Null
}

if ($Stage -in @('FFmpeg', 'All')) {
  Write-Host "Building pinned FFmpeg $($versions.ffmpeg.version) via vcpkg $($versions.vcpkg.commit)"
  Checkout-Pinned 'https://github.com/microsoft/vcpkg.git' $versions.vcpkg.commit $vcpkgRoot $true
  & (Join-Path $vcpkgRoot 'bootstrap-vcpkg.bat') -disableMetrics; Assert-LastExitCode 'vcpkg bootstrap'
  $env:VCPKG_DISABLE_METRICS = '1'
  Remove-Item Env:VCPKG_ROOT -ErrorAction SilentlyContinue
  $env:VCPKG_BINARY_SOURCES = "clear;files,$binaryCache,readwrite"
  & (Join-Path $vcpkgRoot 'vcpkg.exe') install `
    "--x-manifest-root=$(Join-Path $repoRoot 'third_party\ffmpeg')" `
    "--x-install-root=$ffmpegInstall" --triplet=x64-windows --clean-after-build
  Assert-LastExitCode 'pinned FFmpeg vcpkg install'
  foreach ($required in @('include\libavcodec\avcodec.h','bin\avcodec-61.dll','bin\avformat-61.dll','bin\avutil-59.dll','bin\swresample-5.dll','bin\swscale-8.dll')) {
    if (-not (Test-Path -LiteralPath (Join-Path $ffmpegPrefix $required))) { throw "Pinned FFmpeg stage is missing $required" }
  }
  $licenses = Join-Path $ffmpegInstall 'licenses'; New-Item -ItemType Directory -Force -Path $licenses | Out-Null
  Copy-Item (Join-Path $ffmpegPrefix 'share\ffmpeg\copyright') (Join-Path $licenses 'FFmpeg-COPYRIGHT.txt')
  Copy-Item (Join-Path $ffmpegPrefix 'share\zlib\copyright') (Join-Path $licenses 'zlib-COPYRIGHT.txt')
  New-Item -ItemType File -Force -Path (Join-Path $ffmpegInstall '.complete') | Out-Null
}

$ffmsSource = Join-Path $workRoot 'ffms2-source'
$ffmsBuild = Join-Path $workRoot 'ffms2-build'
if ($Stage -in @('FFMS2', 'All')) {
  if (-not (Test-Path -LiteralPath (Join-Path $ffmpegInstall '.complete'))) { throw 'Restore/build FFmpeg before FFMS2.' }
  Checkout-Pinned 'https://github.com/FFMS/ffms2.git' $versions.ffms2.commit $ffmsSource
  cmake -S (Join-Path $repoRoot 'third_party\ffms2') -B $ffmsBuild -G Ninja `
    -DCMAKE_BUILD_TYPE=Release "-DYOAKE_FFMS2_SOURCE_ROOT:PATH=$ffmsSource" `
    "-DFFMPEG_ROOT:PATH=$ffmpegPrefix" "-DCMAKE_INSTALL_PREFIX:PATH=$ffmsInstall"
  Assert-LastExitCode 'FFMS2 configure'
  cmake --build $ffmsBuild --parallel 2; Assert-LastExitCode 'FFMS2 build'
  cmake --install $ffmsBuild; Assert-LastExitCode 'FFMS2 install'
  if (-not (Test-Path -LiteralPath (Join-Path $ffmsInstall 'bin\ffms2.dll'))) { throw 'FFMS2 stage did not install ffms2.dll' }
  $licenses = Join-Path $ffmsInstall 'licenses'; New-Item -ItemType Directory -Force -Path $licenses | Out-Null
  Copy-Item (Join-Path $ffmsSource 'COPYING') (Join-Path $licenses 'FFMS2-COPYING.txt')
  New-Item -ItemType File -Force -Path (Join-Path $ffmsInstall '.complete') | Out-Null
}

$mangetsuSource = Join-Path $workRoot 'mangetsu-source'
$mangetsuBuild = Join-Path $workRoot 'mangetsu-build'
$mangetsuDist = Join-Path $workRoot 'mangetsu-dist'
if ($Stage -in @('Mangetsu', 'All')) {
  Write-Host "Building latest Mangetsu branch '$($versions.mangetsu.branch)' (fresh renderer; cached static dependencies)"
  Checkout-Pinned 'https://github.com/microsoft/vcpkg.git' $versions.vcpkg.commit $vcpkgRoot $true
  & (Join-Path $vcpkgRoot 'bootstrap-vcpkg.bat') -disableMetrics; Assert-LastExitCode 'vcpkg bootstrap for Mangetsu'
  $env:VCPKG_DISABLE_METRICS = '1'
  Remove-Item Env:VCPKG_ROOT -ErrorAction SilentlyContinue
  # Only cache static dependencies, never the live renderer.
  $mangetsuCache = Join-Path (Split-Path -Parent $OutputRoot) 'mangetsu-vcpkg-binaries'
  New-Item -ItemType Directory -Force -Path $mangetsuCache | Out-Null
  $env:VCPKG_BINARY_SOURCES = "clear;files,$mangetsuCache,readwrite"
  $dependencyTimer = [Diagnostics.Stopwatch]::StartNew()

  $triplet = 'x64-windows-static'
  & (Join-Path $vcpkgRoot 'vcpkg.exe') install freetype fribidi harfbuzz pkgconf --triplet $triplet
  Assert-LastExitCode 'Mangetsu static dependency install'
  $dependencyTimer.Stop()
  $rendererTimer = [Diagnostics.Stopwatch]::StartNew()

  $resolvedMangetsuCommit = Checkout-LatestBranch 'https://github.com/amanosatosi/libassmod.git' $versions.mangetsu.branch $mangetsuSource
  if (Test-Path -LiteralPath $mangetsuBuild) { Remove-Item -LiteralPath $mangetsuBuild -Recurse -Force }
  if (Test-Path -LiteralPath $mangetsuDist) { Remove-Item -LiteralPath $mangetsuDist -Recurse -Force }

  $prefix = Join-Path $vcpkgRoot "installed\$triplet"
  $pkgconf = Join-Path $prefix 'tools\pkgconf\pkgconf.exe'
  if (-not (Test-Path -LiteralPath $pkgconf)) { throw "pkgconf was not installed at $pkgconf" }
  $env:PKG_CONFIG = $pkgconf
  $env:PKG_CONFIG_PATH = "$(Join-Path $prefix 'lib\pkgconfig');$(Join-Path $prefix 'share\pkgconfig')"
  $env:PKG_CONFIG_LIBDIR = $env:PKG_CONFIG_PATH

  $inc = @(
    "/I$prefix\include",
    "/I$prefix\include\freetype2",
    "/I$prefix\include\fribidi",
    "/I$prefix\include\harfbuzz",
    "/I$prefix\include\libpng16"
  ) -join ' '
  $link = "/LIBPATH:$prefix\lib"

  if (-not (Test-Path -LiteralPath (Join-Path $mangetsuSource 'meson.build'))) {
    throw "Mangetsu source checkout is missing meson.build: $mangetsuSource"
  }

  meson setup $mangetsuBuild $mangetsuSource `
    --prefix="$mangetsuDist" `
    -Ddefault_library=shared `
    -Db_vscrt=mt `
    -Dfontconfig=disabled `
    -Dlibunibreak=disabled `
    -Dasm=disabled `
    -Dtest=disabled `
    -Dcompare=disabled `
    -Dprofile=disabled `
    -Dfuzz=disabled `
    -Dcheckasm=disabled `
    -Dc_args="$inc" `
    -Dc_link_args="$link"
  Assert-LastExitCode 'Mangetsu configure'
  $compileTimer = [Diagnostics.Stopwatch]::StartNew()
  meson compile -C $mangetsuBuild; Assert-LastExitCode 'Mangetsu build'
  $compileTimer.Stop()
  meson install -C $mangetsuBuild; Assert-LastExitCode 'Mangetsu install'

  $dll = Get-ChildItem -Path @($mangetsuDist, $mangetsuBuild) -Recurse -Filter '*.dll' -File -ErrorAction SilentlyContinue |
    Where-Object { $_.Name -match '^(ass|libass)([-.].+)?\.dll$' } |
    Select-Object -First 1
  if (-not $dll) { throw 'Mangetsu build did not produce a libass DLL.' }

  $bin = Join-Path $mangetsuInstall 'bin'
  $licenses = Join-Path $mangetsuInstall 'licenses'
  New-Item -ItemType Directory -Force -Path $bin, $licenses | Out-Null
  Copy-Item -LiteralPath $dll.FullName -Destination (Join-Path $bin 'mangetsu.dll') -Force
  Copy-Item -LiteralPath (Join-Path $mangetsuSource 'COPYING') -Destination (Join-Path $licenses 'Mangetsu-LICENSE.txt') -Force
  $resolvedMangetsuCommit | Set-Content -LiteralPath (Join-Path $mangetsuInstall 'resolved-commit.txt') -Encoding ASCII
  New-Item -ItemType File -Force -Path (Join-Path $mangetsuInstall '.complete') | Out-Null
  $rendererTimer.Stop()
  $timing = "Mangetsu dependency installation: {0:N1}s; renderer checkout/configure/build/install: {1:N1}s; compilation/link: {2:N1}s" -f $dependencyTimer.Elapsed.TotalSeconds,$rendererTimer.Elapsed.TotalSeconds,$compileTimer.Elapsed.TotalSeconds
  Write-Host $timing
  if ($env:GITHUB_STEP_SUMMARY) { @('### Mangetsu build timing', '', $timing, "Renderer commit: $resolvedMangetsuCommit") | Add-Content -LiteralPath $env:GITHUB_STEP_SUMMARY -Encoding utf8 }
}

if ($Stage -in @('Finalize', 'All')) {
  foreach ($component in @('ffmpeg','ffms2','mangetsu','automation','motion')) {
    if (-not (Test-Path -LiteralPath (Join-Path $OutputRoot "$component\.complete"))) { throw "Native dependency stage is incomplete: $component" }
  }
  $licenseRoot = Join-Path $OutputRoot 'licenses'
  if (Test-Path $licenseRoot) { Remove-Item $licenseRoot -Recurse -Force }
  New-Item -ItemType Directory -Force -Path $licenseRoot | Out-Null
  foreach ($component in @($ffmpegInstall,$ffmsInstall,$mangetsuInstall,$automationInstall,(Join-Path $OutputRoot 'motion'))) {
    Get-ChildItem (Join-Path $component 'licenses') -File | ForEach-Object { Copy-Item $_.FullName $licenseRoot }
  }
  Copy-Item (Join-Path $repoRoot 'third_party\versions.json') (Join-Path $OutputRoot 'versions.json')
  New-Item -ItemType File -Force -Path (Join-Path $OutputRoot '.complete') | Out-Null
  Write-Host "Native dependency stack finalized at $OutputRoot"
}
