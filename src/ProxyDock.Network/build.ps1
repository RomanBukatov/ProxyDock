# Run from Developer PowerShell for VS (x64).
$ErrorActionPreference = 'Stop'
$out = Join-Path $PSScriptRoot '../../artifacts/alpha-network'
New-Item -ItemType Directory -Path $out -Force | Out-Null
Push-Location $out
try {
    cl.exe /nologo /std:c++20 /EHsc /W4 /O2 /MT /guard:cf /Fe:ProxyDockGuard.exe "$PSScriptRoot/Guard.cpp" /link /guard:cf
    if ($LASTEXITCODE) { throw "Guard build failed" }
} finally { Pop-Location }
