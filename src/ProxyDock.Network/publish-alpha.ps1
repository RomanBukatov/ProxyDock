# x64 Developer PowerShell, Windows SDK and .NET 10.
$ErrorActionPreference = 'Stop'
Push-Location (Join-Path $PSScriptRoot '../..')
try {
    $out = 'artifacts/alpha-network/tools'
    & "$PSScriptRoot/build.ps1"
    dotnet publish src/ProxyDock.Network/ProxyDock.Guest.csproj -c Release -r win-x64 --self-contained -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o $out
    if ($LASTEXITCODE) { throw 'Guest publish failed' }
    Copy-Item artifacts/alpha-network/ProxyDockGuard.exe $out
    cl.exe /nologo /std:c++20 /EHsc /W4 /O2 /MT "/Fo:$out/Stun.obj" "/Fe:$out/Stun.exe" tests/NetworkLab/Stun.cpp
    if ($LASTEXITCODE) { throw 'UDP probe build failed' }
    # Third-party binaries are intentionally installed separately.
} finally { Pop-Location }
