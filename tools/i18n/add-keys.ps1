# =============================================================================
# add-keys.ps1 - ONE-STOP management entry for SideDesk i18n strings.
#
# NEVER edit langs/*.json by hand: they are generated and manual edits are
# wiped by the next gen-dicts run. Feed keys through this script instead; it
# drives the whole persistent toolchain in one command:
#   [1/5] append entries to new-keys.json
#   [2/5] run add-new-keys.ps1        -> keymap.json + sources/en.json
#   [3/5] insert translations into translations-override.json (11 langs, a-z)
#   [4/5] run gen-dicts.ps1           -> rebuild langs/*.json + _legacy.json
#   [5/5] run check-i18n.ps1          -> consistency report (check-report.md)
#
# Data file (UTF-8 JSON, path via -Data):
# {
#   "keys": [
#     { "zh": "Chinese original", "key": "semantic.key", "en": "English",
#       "langs": { "de": "...", "es": "...", "fr": "...", "it": "...",
#                  "ja": "...", "ko": "...", "pl": "...", "pt-BR": "...",
#                  "ru": "...", "tr": "...", "zh-TW": "..." } }
#   ]
# }
# "langs" is optional per key; missing languages fall back to the English
# placeholder and show up in pending-translations.md.
# Idempotent: entries already present in new-keys / override are skipped.
# Only line-level edits are performed (no whole-file reformat / comma rewrite).
#
# Usage:
#   powershell -ExecutionPolicy Bypass -File tools\i18n\add-keys.ps1 -Data my-keys.json
# =============================================================================
param(
    [Parameter(Mandatory = $true)][string]$Data
)
$ErrorActionPreference = 'Stop'
$dir  = $PSScriptRoot
$utf8 = New-Object System.Text.UTF8Encoding($false)
# NB: param is $Data (string path); parsed payload lives in $spec because
# PowerShell variable names are case-insensitive ($data would collide).
$spec  = [System.IO.File]::ReadAllText($Data, [System.Text.Encoding]::UTF8) | ConvertFrom-Json
$langs11 = @('de','es','fr','it','ja','ko','pl','pt-BR','ru','tr','zh-TW')

function JsonEsc([string]$s) {
    $s = $s.Replace('\', '\\').Replace('"', '\"')
    $s = $s.Replace("`r", '\r').Replace("`n", '\n').Replace("`t", '\t')
    return $s
}

foreach ($k in $spec.keys) {
    if (-not $k.zh -or -not $k.key -or -not $k.en) { throw "entry missing zh/key/en: $($k.key)" }
}

# ---- [1/5] new-keys.json -----------------------------------------------------
$nkP = Join-Path $dir 'new-keys.json'
$nk = New-Object System.Collections.Generic.List[string]
[System.IO.File]::ReadAllLines($nkP, [System.Text.Encoding]::UTF8) | ForEach-Object { $nk.Add($_) }
$closeIdx = -1
for ($i = $nk.Count - 1; $i -ge 0; $i--) { if ($nk[$i].Trim() -eq '}') { $closeIdx = $i; break } }
if ($closeIdx -lt 0) { throw 'new-keys.json: closing brace not found' }
$nkText = [string]::Join("`n", $nk)
$add = @()
foreach ($k in $spec.keys) {
    if ($nkText.Contains('"' + $k.zh + '":')) { Write-Host ('[1/5] skip (already in new-keys): ' + $k.key); continue }
    $add = $add + @($k)
}
if ($add.Count -gt 0) {
    if ($closeIdx -gt 0 -and $nk[$closeIdx - 1].TrimEnd() -notmatch ',$') { $nk[$closeIdx - 1] = $nk[$closeIdx - 1].TrimEnd() + ',' }
    $ins = @()
    for ($j = 0; $j -lt $add.Count; $j++) {
        $line = '  "' + (JsonEsc $add[$j].zh) + '": { "key": "' + (JsonEsc $add[$j].key) + '", "en": "' + (JsonEsc $add[$j].en) + '" }'
        if ($j -lt $add.Count - 1) { $line += ',' }
        $ins = $ins + @($line)
    }
    $nk.InsertRange($closeIdx, [string[]]$ins)
    $joined = [string]::Join("`n", $nk)
    $null = $joined | ConvertFrom-Json
    [System.IO.File]::WriteAllText($nkP, $joined, $utf8)
    Write-Host ('[1/5] new-keys.json += ' + $add.Count + ' entr(ies)')
} else {
    Write-Host '[1/5] new-keys.json: nothing new'
}

# ---- [2/5] keymap + sources/en ----------------------------------------------
& (Join-Path $dir 'add-new-keys.ps1') | Out-Host

# ---- [3/5] translations-override.json (11 langs, alphabetical) ---------------
$ovP = Join-Path $dir 'translations-override.json'
$ov = New-Object System.Collections.Generic.List[string]
[System.IO.File]::ReadAllLines($ovP, [System.Text.Encoding]::UTF8) | ForEach-Object { $ov.Add($_) }
$reBlock = [regex]'^  "([^"]+)":\s*\{\s*$'
$reKey   = [regex]'^    "([^"]+)":'
$reClose = [regex]'^  \},?\s*$'
$pending = @{}
foreach ($k in $spec.keys) {
    if (-not $k.langs) { continue }
    foreach ($ln in $langs11) {
        $v = $k.langs.$ln
        if (-not $v) { continue }
        if (-not $pending.ContainsKey($ln)) { $pending[$ln] = @() }
        $pending[$ln] = $pending[$ln] + @([pscustomobject]@{ key = $k.key; val = $v })
    }
}
foreach ($ln in @($pending.Keys)) { $pending[$ln] = @($pending[$ln] | Sort-Object -Property key) }
$blockLang = $null
$inserted = 0
$out = New-Object System.Collections.Generic.List[string]
foreach ($line in $ov) {
    $mb = $reBlock.Match($line); $mk = $reKey.Match($line); $mc = $reClose.Match($line)
    if ($mb.Success) { $blockLang = $mb.Groups[1].Value }
    if ($mc.Success) {
        if ($blockLang -and $pending.ContainsKey($blockLang) -and $pending[$blockLang].Count -gt 0) {
            if ($out.Count -gt 0 -and $out[$out.Count - 1].TrimEnd() -notmatch ',$') { $out[$out.Count - 1] = $out[$out.Count - 1].TrimEnd() + ',' }
            $rem = $pending[$blockLang]
            for ($j = 0; $j -lt $rem.Count; $j++) {
                $t = '    "' + (JsonEsc $rem[$j].key) + '": "' + (JsonEsc $rem[$j].val) + '"'
                if ($j -lt $rem.Count - 1) { $t += ',' }
                $out.Add($t); $inserted++
            }
            $pending[$blockLang] = @()
        }
        $blockLang = $null
        $out.Add($line); continue
    }
    if ($mk.Success -and $blockLang -and $pending.ContainsKey($blockLang) -and $pending[$blockLang].Count -gt 0) {
        $cur = $mk.Groups[1].Value
        $pending[$blockLang] = @($pending[$blockLang] | Where-Object { $_.key -ne $cur })   # idempotent
        $before = @($pending[$blockLang] | Where-Object { [string]::CompareOrdinal($_.key, $cur) -lt 0 })
        if ($before.Count -gt 0) {
            foreach ($b in $before) { $out.Add('    "' + (JsonEsc $b.key) + '": "' + (JsonEsc $b.val) + '",'); $inserted++ }
            $pending[$blockLang] = @($pending[$blockLang] | Where-Object { [string]::CompareOrdinal($_.key, $cur) -ge 0 })
        }
    }
    $out.Add($line)
}
$leftover = @($pending.Keys | Where-Object { $pending[$_].Count -gt 0 })
if ($leftover.Count -gt 0) { throw 'override blocks missing for: ' + ($leftover -join ', ') }
$joinedOv = [string]::Join("`n", $out)
$null = $joinedOv | ConvertFrom-Json
[System.IO.File]::WriteAllText($ovP, $joinedOv, $utf8)
Write-Host ('[3/5] translations-override.json += ' + $inserted + ' entr(ies)')

# ---- [4/5] rebuild langs -----------------------------------------------------
& (Join-Path $dir 'gen-dicts.ps1') | Out-Host

# ---- [5/5] consistency report ------------------------------------------------
& (Join-Path $dir 'check-i18n.ps1') | Out-Host
Write-Host '[5/5] done. review tools/i18n/check-report.md for remaining debt.'
exit 0
