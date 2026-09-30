# =============================================================================
# guard-lost-keys.ps1 - loss guard for the SideDesk i18n toolchain.
#
# langs/*.json are GENERATED artifacts. The persistent sources of truth are:
#   tools/i18n/keymap.json + sources/*.json + translations-override.json
# A key present in langs/zh-CN.json but ABSENT from keymap/canonical was added
# by hand (or referenced from code without entering the toolchain) and WILL be
# wiped the next time gen-dicts.ps1 runs. This guard detects that BEFORE
# regeneration and aborts, so loss surfaces at generation time, not at runtime
# (raw key names showing up in the UI).
#
# Usage:
#   powershell -ExecutionPolicy Bypass -File tools\i18n\guard-lost-keys.ps1
#   powershell -ExecutionPolicy Bypass -File tools\i18n\guard-lost-keys.ps1 -Force
#
# Exit 1 when lost keys are found (unless -Force).
# =============================================================================
param(
    [switch]$Force
)
$ErrorActionPreference = 'Stop'

$dir     = $PSScriptRoot
$zhPath  = Join-Path (Join-Path $dir '..\..') 'langs\zh-CN.json'
$keymapP = Join-Path $dir 'keymap.json'
$canonP  = Join-Path $dir 'canonical.json'

if (-not (Test-Path $zhPath)) { Write-Host '[guard] no langs/zh-CN.json yet, nothing to guard'; exit 0 }

$oldKeys = @(([System.IO.File]::ReadAllText($zhPath, [System.Text.Encoding]::UTF8) | ConvertFrom-Json).PSObject.Properties.Name)
$persist = @{}
$km = [System.IO.File]::ReadAllText($keymapP, [System.Text.Encoding]::UTF8) | ConvertFrom-Json
foreach ($p in $km.PSObject.Properties) { $persist[$p.Value] = $true }
if (Test-Path $canonP) {
    $cn = [System.IO.File]::ReadAllText($canonP, [System.Text.Encoding]::UTF8) | ConvertFrom-Json
    foreach ($p in $cn.PSObject.Properties) { $persist[$p.Name] = $true }
}

$lost = @($oldKeys | Where-Object { -not $persist.ContainsKey($_) })
if ($lost.Count -eq 0) { Write-Host '[guard] OK: every langs/zh-CN.json key exists in persistent sources'; exit 0 }

if ($Force) {
    Write-Host ("[guard] -Force: dropping {0} langs-only key(s):" -f $lost.Count)
    foreach ($k in $lost) { Write-Host ('  - ' + $k) }
    exit 0
}
Write-Host ("[guard] ERROR: {0} key(s) exist in langs/zh-CN.json but NOT in keymap/canonical;" -f $lost.Count)
Write-Host '[guard] they would be WIPED by this gen-dicts run:'
foreach ($k in $lost) { Write-Host ('  - ' + $k) }
Write-Host '[guard] add them to the persistent sources first (tools/i18n/add-keys.ps1),'
Write-Host '[guard] or re-run with -Force if dropping them is intentional.'
exit 1
