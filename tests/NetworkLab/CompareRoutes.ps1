# Requires Windows Sandbox CLI. All network and WFP operations occur in the disposable guest.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$SingBox,
    [Parameter(Mandatory)][string]$Guard,
    [Parameter(Mandatory)][string]$Stun
)
$ErrorActionPreference = 'Stop'
$id = [guid]::NewGuid().ToString()
$root = Join-Path $PSScriptRoot "../../artifacts/alpha-network/$id"
$inputDir = (New-Item -ItemType Directory -Path "$root/input").FullName
$outputDir = (New-Item -ItemType Directory -Path "$root/output").FullName
Copy-Item -LiteralPath $SingBox -Destination "$inputDir/sing-box.exe"
if ((Get-FileHash "$inputDir/sing-box.exe").Hash -ne '60B7336156E510111D69EBE58A82D3CEF4F96450EE1C4AA65927BD2C4BF4F663') {
    throw 'Requires official sing-box 1.14.10 windows-amd64'
}
Copy-Item -LiteralPath $Guard -Destination "$inputDir/guard.exe"
Copy-Item -LiteralPath $Stun -Destination "$inputDir/selected-udp.exe"
Copy-Item -LiteralPath "$PSScriptRoot/guest-routes.cmd" -Destination $inputDir
@{
    inbounds = @(@{type='socks';listen='127.0.0.1';listen_port=11080})
    outbounds = @(@{type='direct';bind_interface='Ethernet'})
} | ConvertTo-Json -Depth 10 | Set-Content "$inputDir/upstream.json" -Encoding ascii
foreach ($mode in 'off','on') {
    @{
        log = @{level='debug'; disabled=$false}
        inbounds = @(@{
            type='tun'; interface_name='ProxyDockLab'; address=@('172.31.255.1/30','fd8d:33ab:4c52::1/126')
            stack='mixed'; auto_route=($mode -eq 'on'); strict_route=$false; dns_mode='disabled'
        })
        outbounds = @(
            @{type='socks';tag='selected';version='5';server='127.0.0.1';server_port=11080}
            @{type='direct';tag='ordinary';bind_interface='Ethernet'}
        )
        route = @{
            rules=@(@{process_path=@('C:\RouteLab\selected.exe','C:\RouteLab\selected-udp.exe');action='route';outbound='selected'})
            final='ordinary'
        }
    } | ConvertTo-Json -Depth 10 | Set-Content "$inputDir/$mode.json" -Encoding ascii
}
$config = '<Configuration><MemoryInMB>4096</MemoryInMB><Networking>Enable</Networking><ClipboardRedirection>Disable</ClipboardRedirection><AudioInput>Disable</AudioInput></Configuration>'
Write-Output "Evidence: $outputDir"
wsb.exe start --id $id --config $config --raw
if ($LASTEXITCODE) { throw 'Sandbox start failed' }
try {
    wsb.exe share --id $id -f $inputDir -s C:\RouteInput
    if ($LASTEXITCODE) { throw 'Sandbox input failed' }
    wsb.exe share --id $id -f $outputDir -s C:\Evidence --allow-write
    if ($LASTEXITCODE) { throw 'Sandbox output failed' }
    $result = wsb.exe exec --id $id -r System -c 'cmd.exe /d /c "C:\RouteInput\guest-routes.cmd > C:\Evidence\result.txt 2>&1"' --raw
    Get-Content "$outputDir/result.txt"
    if (($result | ConvertFrom-Json).ExitCode -ne 0) { throw "Guest failed: $result" }
} finally {
    wsb.exe stop --id $id --raw
}
