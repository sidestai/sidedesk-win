$ErrorActionPreference = 'SilentlyContinue'
$gh     = 'C:\Program Files\GitHub CLI\gh.exe'
$sha    = '9d93581523f49c3d9665b9e08b90de57c2a29fc8'
$ofile  = '[redacted-local-path]'
$endpoint = "repos/gozhhu/sidedesk-win/commits/$sha/check-runs"

$got = $false
for ($i = 1; $i -le 6; $i++) {
    $out = & $gh api $endpoint --jq '.total_count,(.check_runs[]|"\(.name)|\(.status)|\(.conclusion)")' 2>$null
    if ($LASTEXITCODE -eq 0 -and $out) {
        Set-Content -Path $ofile -Value $out -Encoding UTF8
        Add-Content -Path $ofile "OK_attempt=$i"
        $got = $true
        break
    }
    Start-Sleep -Seconds 3
}
if (-not $got) { Set-Content -Path $ofile -Value "ALL_ATTEMPTS_DENIED" -Encoding UTF8 }
