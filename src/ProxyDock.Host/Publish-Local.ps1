# Full Windows payload. No third-party network binaries are redistributed.
param([string]$Version = '0.2.0', [string]$Output = 'publish/v0.2.0',
      [string]$NuGetSource, [string]$StandaloneOutput)
$ErrorActionPreference = 'Stop'
Push-Location (Join-Path $PSScriptRoot '../..')
try {
    if (!(Get-Command cl.exe -ErrorAction SilentlyContinue)) {
        $vs = & "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\vswhere.exe" -latest -products '*' -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
        if (!$vs) { throw 'MSVC x64 required' }
        & "$vs/Common7/Tools/Launch-VsDevShell.ps1" -Arch amd64 -HostArch amd64 -SkipAutomaticLocation
    }
    & ./src/ProxyDock.Network/build.ps1
    $options = @('-c','Release','-r','win-x64','--self-contained','true','-m:1','-p:UseSharedCompilation=false',"-p:ProxyDockVersion=$Version")
    if ($NuGetSource) { $options += @('--source',$NuGetSource,'-p:NuGetAudit=false') }
    $single = @('-p:PublishSingleFile=true','-p:IncludeNativeLibrariesForSelfExtract=true','-p:EnableCompressionInSingleFile=true')
    $native = 'artifacts/alpha-network/native'
    dotnet publish src/ProxyDock.Host/ProxyDock.Host.csproj @options @single -o $native
    if ($LASTEXITCODE) { throw 'Host publish failed' }
    $file = (Resolve-Path "$native/ProxyDock.Host.exe").Path
    $options += @("-p:TunnelHostPath=$file","-p:TunnelHostSha256=$((Get-FileHash $file).Hash)")
    $app = 'src/ProxyDock.App/ProxyDock.App.csproj'
    dotnet publish $app @options -o $Output
    if ($LASTEXITCODE -or (Get-FileHash "$Output/ProxyDock.Host.exe").Hash -ne (Get-FileHash $file).Hash) { throw 'Payload publish failed' }
    if ($StandaloneOutput) {
        dotnet publish $app @options @single -o $StandaloneOutput
        if ($LASTEXITCODE) { throw 'Standalone publish failed' }
    }
} finally { Pop-Location }
