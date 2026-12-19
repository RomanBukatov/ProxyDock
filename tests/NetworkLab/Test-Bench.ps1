param([Parameter(Mandatory)][string]$Directory, [switch]$Stability, [switch]$Crash)
$ErrorActionPreference = 'Stop'
$report = & "$PSScriptRoot/Measure-Bench.ps1" -Directory $Directory
$report | Format-Table
$clients = @('baseline-selected','baseline-ordinary','tunnel-selected','tunnel-ordinary','tunnel-second',
             'restored-selected','restored-ordinary')
if ($Stability) { $clients += 'continuity-ordinary' }
if ($Crash) { $clients += @('crash-selected','crash-ordinary','recovered-selected','recovered-ordinary') }
foreach ($client in $clients) {
    $rows = @($report | Where-Object Client -eq $client)
    if ($rows.Count -ne 2) { throw "Missing TCP/UDP evidence for $client" }
    foreach ($row in $rows) {
        $sockets = if ($row.Flow -eq 'https') { 1 } else { 2 }
        if ($client -eq 'crash-selected') {
            if ($row.Failed -ne $row.Total -or $row.Total -lt 3*$sockets) { throw "Unexpected traffic or missing attempts after crash" }
            continue
        }
        $count = if ($client -eq 'continuity-ordinary') { 150 } else { 20 }
        if ($row.Failed -or $row.Total -ne $sockets*$count) { throw "Failed or incomplete probe for $client" }
        if ($client -eq 'continuity-ordinary' -and $row.Endpoints -ne $sockets) { throw 'Socket changed' }
    }
}
$session = Get-Content "$Directory/session.txt"
if ($session[-1] -ne 'done' -or ($Crash -and $session -notcontains 'recover 0')) { throw 'Incomplete session' }
if (@($session | Where-Object { $_ -like 'ProxyDockLab DNS *' }).Count -ne 1) { throw 'Unexpected TUN lifetime' }
$dns = @($session | Where-Object { $_ -like 'Ethernet DNS *' } | Select-Object -Unique)
if ($dns.Count -ne 1) { throw 'Ethernet DNS missing or changed' }
$log = Get-Content "$Directory/upstream.log"
if (@($log | Select-String 'inbound connection to ').Count -ne 2 -or
    @($log | Select-String 'inbound packet connection to ').Count -ne 4) { throw 'Unexpected SOCKS association count' }
