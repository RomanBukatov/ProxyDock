param([Parameter(Mandatory)][string]$Directory)
$ErrorActionPreference = 'Stop'
foreach ($file in Get-ChildItem -LiteralPath $Directory -Filter '*.csv') {
    $rows = Import-Csv -LiteralPath $file.FullName
    foreach ($flow in 'https','stun*') {
        $samples = @($rows | Where-Object flow -Like $flow)
        if (!$samples.Count) { continue }
        $warm = @($samples | Where-Object { $_.result -eq 'ok' -and [int]$_.index -gt 0 } |
            ForEach-Object { [double]$_.ms } | Sort-Object)
        $n = $warm.Count
        [pscustomobject]@{
            Client = $file.BaseName
            Flow = $flow
            Total = $samples.Count
            Failed = @($samples | Where-Object result -ne 'ok').Count
            Warm = $n
            MedianMs = if ($n) { ($warm[[math]::Floor(($n-1)/2)] + $warm[[math]::Floor($n/2)]) / 2 }
            P95Ms = if ($n) { $warm[[math]::Ceiling($n * 0.95) - 1] }
            Endpoints = @($samples | Where-Object result -eq 'ok' | Select-Object -ExpandProperty local -Unique).Count
        }
    }
}
