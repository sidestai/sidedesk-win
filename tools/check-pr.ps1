# =============================================================================
# check-pr.ps1 — PR 联动审计（GitHub 内容纳入 CI，[FLY-4]）
# 在 PR 事件时由 ci.yml 调用，用 GITHUB_TOKEN 审计 GitHub 平台内容：
#   [1] PR 正文必含 fixes/closes/关联 #N（防 PR 与 issue 断链）
#   [2] 修改 Framework/ 时 PR diff 须含 docs/decisions/（防架构决策丢失）
# 前置条件：GH_TOKEN 环境变量已设置（ci.yml 传 GITHUB_TOKEN）
# 用法：powershell -ExecutionPolicy Bypass -File tools/check-pr.ps1 <PR编号>
# =============================================================================
param([int]$PrNumber)

$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [System.Text.Encoding]::UTF8

if ($PrNumber -le 0) { Write-Host "非 PR 事件，跳过"; exit 0 }

$Repo = $env:GITHUB_REPOSITORY
if (-not $Repo) { Write-Host "非 CI 环境，跳过"; exit 0 }

$errors = New-Object System.Collections.Generic.List[string]

# ---------------------------------------------------------------------------
Write-Host "[1/2] PR 正文 issue 关联检查 ..."
$body = gh pr view $PrNumber --repo $Repo --json body -q '.body' 2>$null
if (-not $body) { $body = "" }
$hasKeyword = $body -match '(?i)(fixes|closes|resolves|关联)\s+#\d+'
if (-not $hasKeyword) {
    $errors.Add("[PR正文] 缺少 issue 关联关键字（fixes/closes/关联 #N）——每个 PR 必须至少关联一个 issue（异步规范）")
} else {
    $kwCount = ([regex]::Matches($body, '(?i)(fixes|closes|resolves|关联)\s+#\d+')).Count
    Write-Host "    找到 $kwCount 个关联关键字"
}

# ---------------------------------------------------------------------------
Write-Host "[2/2] Framework 变更须有 ADR ..."
$files = @(gh pr view $PrNumber --repo $Repo --json files -q '.files[].filename' 2>$null)
$touchesFramework = @($files | Where-Object { $_ -match '^src/SideDesk/Framework/' })
$addsADR = @($files | Where-Object { $_ -match '^docs/decisions/' })
if ($touchesFramework.Count -gt 0 -and $addsADR.Count -eq 0) {
    $fwList = ($touchesFramework | ForEach-Object { Split-Path $_ -Leaf }) -join ', '
    $errors.Add("[ADR] PR 修改了 Framework/（$fwList）但未新增/更新 docs/decisions/ 下的 ADR——架构决策必须持久化")
} elseif ($touchesFramework.Count -gt 0) {
    $adrList = ($addsADR | ForEach-Object { Split-Path $_ -Leaf }) -join ', '
    Write-Host "    Framework 变更：$($touchesFramework.Count) 文件；ADR：$adrList"
} else {
    Write-Host "    未修改 Framework/，跳过"
}

# ---------------------------------------------------------------------------
Write-Host ''
Write-Host '=== PR 联动审计摘要 ==='
Write-Host ("    ERROR: {0}" -f $errors.Count)
foreach ($e in $errors) { Write-Host "    - $e" }
if ($errors.Count -gt 0) { exit 1 }
exit 0
