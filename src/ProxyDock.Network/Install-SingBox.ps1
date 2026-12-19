# Run without elevation. Obtain the ZIP digest independently from the official release.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidatePattern('^\d+\.\d+\.\d+$')][string]$Version,
    [Parameter(Mandatory)][ValidatePattern('^[a-fA-F0-9]{64}$')][string]$Sha256
)
$ErrorActionPreference = 'Stop'
$asset = "sing-box-$Version-windows-amd64"
$root = Join-Path $env:LOCALAPPDATA "ProxyDock.Tools"
$target = Join-Path $root $asset
if (Test-Path -LiteralPath $target) { throw "Already installed: $target" }
$stage = Join-Path $root ([guid]::NewGuid().ToString())
New-Item -ItemType Directory -Path $stage | Out-Null
$zip = Join-Path $stage 'release.zip'
Invoke-WebRequest -Uri "https://github.com/SagerNet/sing-box/releases/download/v$Version/$asset.zip" -OutFile $zip
if ((Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash -ne $Sha256) {
    throw "SHA256 mismatch. Archive left unextracted in $stage"
}
Expand-Archive -LiteralPath $zip -DestinationPath $stage
$folder = Join-Path $stage $asset
$exe = Join-Path $folder 'sing-box.exe'
$banner = & $exe version
if ($LASTEXITCODE -or (@($banner)[0].Trim() -cne "sing-box version $Version")) {
    throw "Version mismatch"
}
Get-FileHash -LiteralPath $exe -Algorithm SHA256
[IO.Directory]::Move($folder, $target)
Write-Output "Installed in $target"
