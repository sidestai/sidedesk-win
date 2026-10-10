# =============================================================================
# check-pr.ps1 — PR 联动审计（GitHub 内容纳入 CI，[FLY-4]）
# 在 PR 事件时由 ci.yml 调用，用 GITHUB_TOKEN 审计 GitHub 平台内容：
#   [1] PR 正文必含 fixes/closes/关联 #N（防 PR 与 issue 断链）
#   [2] 修改 Framework/ 时 PR diff 须含 docs/decisions/（防架构决策丢失）
#   [3] commit message 里的每个 fixes #N 必须出现在 PR 正文（防 PR 正文过时）
#       ——机械执行"push 后更新 PR 正文"规则，不再依赖人肉记忆
# 前置条件：GH_TOKEN 环境变量已设置（ci.yml 传 GITHUB_TOKEN）
# 用法：powershell -ExecutionPolicy Bypass -File tools/check-pr.ps1 <PR编号>
# =============================================================================
param([int]$PrNumber)

$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [System.Text.Encoding]::UTF8

# gh 调用统一走带重试的入口（#484：出口秒级抖动不该一次即红；顺带绕开
# PS 5.1 下 2>&1 + EAP=Stop 把 gh stderr 升级为终止性错误的陷阱）
. "$PSScriptRoot/gh-invoke.ps1"

if ($PrNumber -le 0) { Write-Host "非 PR 事件，跳过"; exit 0 }

$Repo = $env:GITHUB_REPOSITORY
if (-not $Repo) { Write-Host "非 CI 环境，跳过"; exit 0 }

$errors = New-Object System.Collections.Generic.List[string]

# ---------------------------------------------------------------------------
Write-Host "[1/4] PR 正文 issue 关联检查 ..."
$body = Invoke-Gh @('pr','view',"$PrNumber",'--repo',$Repo,'--json','body','-q','.body')
if ($null -eq $body) { Write-Host '::error::读取 PR 正文失败（gh 三次重试后仍失败）——网络问题而非 PR 内容问题'; exit 1 }
if (-not $body) { $body = "" }
$hasKeyword = $body -match '(?i)(fixes|closes|resolves|关联)\s+#\d+'
if (-not $hasKeyword) {
    $errors.Add("[PR正文] 缺少 issue 关联关键字（fixes/closes/关联 #N）——每个 PR 必须至少关联一个 issue（异步规范）")
} else {
    $kwCount = ([regex]::Matches($body, '(?i)(fixes|closes|resolves|关联)\s+#\d+')).Count
    Write-Host "    找到 $kwCount 个关联关键字"
}

# ---------------------------------------------------------------------------
Write-Host "[2/4] Framework 变更须有 ADR ..."
$filesRaw = Invoke-Gh @('pr','view',"$PrNumber",'--repo',$Repo,'--json','files','-q','.files[].filename')
if ($null -eq $filesRaw) { Write-Host '::error::读取 PR 文件清单失败（gh 三次重试后仍失败）'; exit 1 }
$files = @($filesRaw -split "`n" | Where-Object { $_ })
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
Write-Host "[3/4] commit 里的 fixes #N 必须同步到 PR 正文 ..."
# 取 PR 全部 commit message，提取每个 fixes/closes #N，验证出现在 PR 正文中
# 用完整 message 而非 messageHeadline：GitHub 把标题按 ~72 字节截断，中文标题（每字 3 字节）
# 会把尾部的 fixes #N 连字截丢（PR #212 实测：标题带 4 个 fixes 只被读到 2 个 → 误报虚报）。
$commitsRaw = Invoke-Gh @('api',"repos/$Repo/pulls/$PrNumber/commits",'--jq','.[].commit.message')
if ($null -eq $commitsRaw) { Write-Host '::error::读取 PR commit 清单失败（gh 三次重试后仍失败）'; exit 1 }
# #548：gh ≥2.102 的 `pr view --json commits` 不再返回 message 键（此写法取到空串）→ [3]/[4] 静默失效。
# 改走 REST API（commit.message 是 REST 的稳定契约），并补「有提交却提取不到消息」的显式告警防再次静默。
$commitCount = Invoke-Gh @('api',"repos/$Repo/pulls/$PrNumber",'--jq','.commits')
if ($null -ne $commitCount -and [int]$commitCount -gt 0 -and [string]::IsNullOrWhiteSpace($commitsRaw)) {
    Write-Host '::error::PR 有提交但未提取到任何 commit message——取材字段可能又失效（见 #548），拒绝静默通过'
    exit 1
}
$commitMsgs = @($commitsRaw -split "`n" | Where-Object { $_ })
$commitFixNums = New-Object 'System.Collections.Generic.HashSet[int]'
foreach ($msg in $commitMsgs) {
    foreach ($m in [regex]::Matches($msg, '(?i)(?:fixes|closes|resolves)\s+#(\d+)')) {
        [void]$commitFixNums.Add([int]$m.Groups[1].Value)
    }
}
if ($commitFixNums.Count -eq 0) {
    Write-Host "    commit 中无 fixes/closes 关键字，跳过"
} else {
    $missing = @()
    foreach ($n in ($commitFixNums | Sort-Object)) {
        if ($body -notmatch "#$n") {
            $missing += $n
        }
    }
    if ($missing.Count -gt 0) {
        $missList = ($missing | ForEach-Object { "#$_" }) -join ', '
        $errors.Add("[PR正文过时] commit 中有 $missList 但 PR 正文未提及——push 后必须同步更新 PR 正文（机械执行，不再靠记忆）")
    } else {
        Write-Host "    commit 中 $($commitFixNums.Count) 个 fixes/closes 全部已同步到 PR 正文"
    }
}

# ---------------------------------------------------------------------------
Write-Host "[4/4] PR 正文 fixes #N 虚报检测（声称修复但 commit 历史无对应提交） ..."
# 方向与 [3/4] 相反：正文写了 fixes #N 但全部 commit 消息都没提 #N ——
# 合并时 GitHub 会关闭 #N，但代码可能根本不在本 PR（叠加分支拿错基线/复制粘贴错编号）。
# 实例：PR #36 曾误写 fixes #33 而 TempEnv 修复在独立分支上，人工审查发现——本检查把这类误关挡在 CI。
if ($commitFixNums.Count -eq 0) {
    Write-Host "    commit 无 fixes/closes（正文关闭式 PR，如纯文档），跳过虚报检测"
} else {
$bodyFixNums = New-Object 'System.Collections.Generic.HashSet[int]'
foreach ($m in [regex]::Matches($body, '(?i)(?:fixes|closes|resolves)\s+#(\d+)')) {
    [void]$bodyFixNums.Add([int]$m.Groups[1].Value)
}
$falseClaims = @()
foreach ($n in ($bodyFixNums | Sort-Object)) {
    if ($commitFixNums -notcontains $n) {
        $falseClaims += $n
    }
}
if ($falseClaims.Count -gt 0) {
    $fcList = ($falseClaims | ForEach-Object { "#$_" }) -join ', '
    $errors.Add("[fixes虚报] PR 正文声称 $fcList 但 commit 历史无对应修复——移除该行或改用「关联 #N」（防合并误关 issue）")
} else {
    Write-Host "    正文 $($bodyFixNums.Count) 个 fixes/closes 均有 commit 对应"
}
}

# ---------------------------------------------------------------------------
Write-Host ''
Write-Host '=== PR 联动审计摘要 ==='
Write-Host ("    ERROR: {0}" -f $errors.Count)
foreach ($e in $errors) { Write-Host "    - $e" }
if ($errors.Count -gt 0) { exit 1 }
exit 0
