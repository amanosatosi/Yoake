# Initialize the runner's installed MSVC x64 environment without a Node action.
# Import only changes made by vcvars64, preserving previous workflow setup.
$ErrorActionPreference = 'Stop'
if (-not $env:GITHUB_ENV -or -not $env:RUNNER_TEMP) {
    throw 'This script must run in a Windows GitHub Actions job.'
}
$vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
if (-not (Test-Path -LiteralPath $vswhere -PathType Leaf)) { throw 'vswhere.exe was not found.' }
$installation = & $vswhere -latest -products '*' -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
if ($LASTEXITCODE -ne 0 -or -not $installation) { throw 'No installed Visual Studio x64 C++ toolset was found.' }
$vcvars = Join-Path $installation 'VC\Auxiliary\Build\vcvars64.bat'
if (-not (Test-Path -LiteralPath $vcvars -PathType Leaf)) { throw "Missing $vcvars" }

$before = @{}
Get-ChildItem Env: | ForEach-Object { $before[$_.Name] = $_.Value }
$stem = Join-Path $env:RUNNER_TEMP ("yoake-msvc-" + [Guid]::NewGuid().ToString('N'))
$batch = "$stem.cmd"
$dump = "$stem.txt"
try {
    $env:YOAKE_VCVARS_FILE = $vcvars
    $env:YOAKE_MSVC_ENV_FILE = $dump
    @'
@echo off
call "%YOAKE_VCVARS_FILE%" || exit /b 1
where cl.exe || exit /b 1
where link.exe || exit /b 1
set > "%YOAKE_MSVC_ENV_FILE%"
'@ | Set-Content -LiteralPath $batch -Encoding ascii
    & $env:ComSpec /d /u /c "call `"$batch`""
    if ($LASTEXITCODE -ne 0 -or -not (Test-Path -LiteralPath $dump)) {
        throw 'MSVC developer environment initialization failed.'
    }
    $after = @{}
    foreach ($line in Get-Content -LiteralPath $dump -Encoding Unicode) {
        $separator = $line.IndexOf('=')
        if ($separator -le 0) { continue }
        $name = $line.Substring(0, $separator)
        $after[$name] = $line.Substring($separator + 1)
    }
    foreach ($required in @('PATH', 'INCLUDE', 'LIB', 'VCToolsInstallDir', 'WindowsSdkDir')) {
        if (-not $after[$required]) { throw "MSVC environment is missing $required" }
    }
    $updates = [System.Collections.Generic.List[string]]::new()
    foreach ($name in $after.Keys) {
        # Runner-owned variables cannot be modified through GITHUB_ENV.
        if ($name -match '^(GITHUB_|RUNNER_|YOAKE_Msvc_ENV_FILE$|YOAKE_VCVARS_FILE$)' -or $name -eq 'NODE_OPTIONS') { continue }
        if ($before.ContainsKey($name) -and $before[$name] -ceq $after[$name]) { continue }
        if ($after[$name] -match '[\r\n]') { throw "Unexpected multiline environment variable: $name" }
        $updates.Add("$name=$($after[$name])")
    }
    [IO.File]::AppendAllLines($env:GITHUB_ENV, $updates, [Text.UTF8Encoding]::new($false))
    Write-Host "Initialized x64 MSVC from $installation"
    Write-Host "VC tools: $($after['VCToolsInstallDir']); Windows SDK: $($after['WindowsSdkDir'])"
}
finally {
    Remove-Item Env:YOAKE_VCVARS_FILE, Env:YOAKE_MSVC_ENV_FILE -ErrorAction SilentlyContinue
    Remove-Item -LiteralPath $batch, $dump -Force -ErrorAction SilentlyContinue
}
