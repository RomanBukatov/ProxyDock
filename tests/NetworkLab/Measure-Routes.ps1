# Read-only analysis of a CompareRoutes run. Correlate process path and outbound
# by sing-box connection ID, not by line order or the public address.
param([Parameter(Mandatory)][string]$Evidence)
$ErrorActionPreference = 'Stop'
$lines = (Get-Content -LiteralPath (Join-Path $Evidence 'on.log')) -replace '\x1b\[[0-9;]*m',''
$flows = @{}
foreach ($line in $lines) {
    if ($line -notmatch '\[(\d+) \S+\] (.+)$') { continue }
    $id = $Matches[1]
    $body = $Matches[2]
    if (!$flows.ContainsKey($id)) { $flows[$id] = @{} }
    if ($body -match 'found process path: C:\\RouteLab\\(selected|control)(-udp)?\.exe$') {
        $flows[$id].App = $Matches[1]
        $flows[$id].Transport = if ($Matches[2]) { 'udp' } else { 'tcp' }
    }
    if ($body -match '^outbound/(\w+)\[') { $flows[$id].Outbound = $Matches[1] }
}
function Read-Probe([string]$Name) {
    (Get-Content -LiteralPath (Join-Path $Evidence "$Name.txt") -Raw).Trim()
}
$base = Read-Probe 'baseline-control-tcp'
if ($base -notmatch '^301 (\S+)$') { throw 'Missing healthy baseline' }
$ethernet = $Matches[1]
foreach ($stage in 'baseline','off','off-stopped','on','on-stopped','recovered') {
    foreach ($app in 'selected','control') {
        $tcp = Read-Probe "$stage-$app-tcp"
        $udp = Read-Probe "$stage-$app-udp"
        $received = [regex]::Matches($udp, 'STUN reply matched').Count
        $blocked = $app -eq 'selected' -and $stage -in 'off','off-stopped','on-stopped'
        if ($blocked) {
            if ($tcp -notmatch 'curl: \(7\)' -or [regex]::Matches($udp,'STUN failed').Count -ne 2) {
                throw "Unexpected guard result: $stage $app"
            }
        } else {
            $expected = if ($stage -eq 'on') { '172.31.255.1' } else { $ethernet }
            if ($tcp -ne "301 $expected" -or $received -ne 2) { throw "Inconclusive: $stage $app" }
        }
    }
}
foreach ($app in 'selected','control') {
    foreach ($transport in 'tcp','udp') {
        $outbound = if ($app -eq 'selected') { 'socks' } else { 'direct' }
        $ids = @($flows.Keys | Where-Object {
            $flows[$_].App -eq $app -and $flows[$_].Transport -eq $transport -and $flows[$_].Outbound -eq $outbound
        })
        $required = if ($transport -eq 'tcp') { 1 } else { 2 }
        if ($ids.Count -lt $required) { throw "Missing evidence: $app $transport $outbound" }
        [pscustomobject]@{ Client=$app; Transport=$transport; ViaTun=$true; Outbound=$outbound; FlowIds=$ids -join ',' }
    }
}
Write-Warning 'Control flows traversed the engine. Host isolation requirement FAILED.'
