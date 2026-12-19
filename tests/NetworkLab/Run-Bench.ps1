# No network changes on the host. Start a new Windows Sandbox for each run.
param([Parameter(Mandatory)][string]$SingBox, [switch]$Crash, [switch]$Stability)
$ErrorActionPreference='Stop'
if ($Crash -and $Stability) { throw 'Run crash and stability separately' }
$id=[guid]::NewGuid().ToString()
$root=Join-Path $PSScriptRoot "../../artifacts/alpha-network/$id"
$inputDir=(New-Item -ItemType Directory "$root/input").FullName
$outputDir=(New-Item -ItemType Directory "$root/output").FullName
Copy-Item "$PSScriptRoot/../../artifacts/alpha-network/native/Bench.exe","$PSScriptRoot/../../artifacts/alpha-network/native/ProxyDock.Host.exe" $inputDir
Copy-Item -LiteralPath $SingBox -Destination "$inputDir/sing-box.exe"
if ((Get-FileHash "$inputDir/sing-box.exe").Hash -ne '60B7336156E510111D69EBE58A82D3CEF4F96450EE1C4AA65927BD2C4BF4F663') {throw 'Invalid test engine'}
$proxy=@{
    log=@{level='info';output='C:/Evidence/upstream.log'}
    inbounds=@(@{type='socks'; listen='127.0.0.1'; listen_port=11080})
    outbounds=@(@{type='direct';bind_interface='Ethernet'})
}
if ($Stability) { $proxy.inbounds[0].users=@(@{username="fixture";password="bench-only"}) }
$proxy | ConvertTo-Json -Depth 6 | Set-Content "$inputDir/upstream.json" -Encoding ascii
Write-Output "Evidence: $outputDir"
wsb.exe start --id $id --config '<Configuration><MemoryInMB>4096</MemoryInMB><Networking>Enable</Networking><ClipboardRedirection>Disable</ClipboardRedirection><AudioInput>Disable</AudioInput></Configuration>' --raw
if ($LASTEXITCODE) {throw 'Sandbox unavailable'}
try {
    wsb.exe share --id $id -f $inputDir -s C:\Input
    if ($LASTEXITCODE) {throw 'Share input failed'}
    wsb.exe share --id $id -f $outputDir -s C:\Evidence --allow-write
    if ($LASTEXITCODE) {throw 'Share output failed'}
    $flag=if ($Crash) {'crash'} elseif ($Stability) {'stability'} else {''}
    $cmd='cmd.exe /d /c "mkdir C:\Bench\Tools && cd /d C:\Bench && copy C:\Input\*.exe . >NUL && copy C:\Input\upstream.json . >NUL && copy sing-box.exe Tools\sing-box.exe >NUL && copy sing-box.exe upstream.exe >NUL && Bench.exe '+$flag+'"'
    $result=wsb.exe exec --id $id -r System -c $cmd --raw
    Get-Content "$outputDir/session.txt"
    if (($result | ConvertFrom-Json).ExitCode -ne 0) {throw "Bench failed: $result"}
} finally {
    wsb.exe stop --id $id --raw
}
& "$PSScriptRoot/Test-Bench.ps1" -Directory $outputDir -Crash:$Crash -Stability:$Stability
