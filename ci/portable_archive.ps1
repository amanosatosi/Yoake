# Build-time tool only; 7-Zip does not ship with Yoake.
function Get-YoakeSevenZip {
  $command = Get-Command 7z.exe -ErrorAction SilentlyContinue
  if ($command) { return $command.Source }
  $installed = Join-Path $env:ProgramFiles '7-Zip\7z.exe'
  if (Test-Path -LiteralPath $installed -PathType Leaf) { return $installed }
  throw '7-Zip is required for Windows portable packaging.'
}
function Expand-YoakeArchive([string]$Archive, [string]$Destination) {
  if (-not (Test-Path -LiteralPath $Archive -PathType Leaf)) { throw "Missing archive: $Archive" }
  if ([IO.Path]::GetExtension($Archive) -ieq '.zip') {
    Expand-Archive -LiteralPath $Archive -DestinationPath $Destination
    return
  }
  if ([IO.Path]::GetExtension($Archive) -ine '.7z') { throw "Unsupported portable archive: $Archive" }
  $sevenZip = Get-YoakeSevenZip
  New-Item -ItemType Directory -Force -Path $Destination | Out-Null
  & $sevenZip x -y -bb0 "-o$Destination" $Archive
  if ($LASTEXITCODE -ne 0) { throw "7-Zip extraction failed: $LASTEXITCODE" }
}
