# =============================================================================
# check-pr.ps1 — PR 联动审计（GitHub 内容纳入 CI，[FLY-4]）
# 在 PR 事件时由 ci.yml 调用，用 GITHUB_TOKEN 审计 GitHub 平台内容：
#   [1] PR 正文必含 fixes/closes/关联 #N（防 PR 与 issue 断链）
#   [2] 修改 Framework/ 时 PR diff 须含 docs/decisions/（防架构决策丢失）
#   [3] commit message 里的每个 fixes #N 必须出现在 PR 正文（防 PR 正文过时）
#       ——机械执行"push 后更新 PR 正文"规则，不再依赖人肉记忆
#   [4] PR 正文里的 fixes #N 必须在 commit 历史中有对应（防虚报误关 issue）
# 前置条件：GH_TOKEN 环境变量已设置（ci.yml 传 GITHUB_TOKEN）
# 用法：powershell -ExecutionPolicy Bypass -File tools/check-pr.ps1 <PR编号>
#
# ⚠️ [3]/[4] 曾长期**静默失效**（issue #548）：取 commit 用的字段 `.commits[].message`
#    在现行 gh 上已不存在（keys 只有 messageHeadline / messageBody），取到空数组后
#    走的是「无 fixes 关键字，跳过」分支 —— 与「本来就没写 fixes」外观完全相同。
#    现改为「标题 + 正文」拼接，并且**取不到就报错**，不再静默跳过。
# =============================================================================
param([int]$PrNumber)

$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [System.Text.Encoding]::UTF8

if ($PrNumber -le 0) { Write-Host "非 PR 事件，跳过"; exit 0 }

$Repo = $env:GITHUB_REPOSITORY
if (-not $Repo) { Write-Host "非 CI 环境，跳过"; exit 0 }

$errors = New-Object System.Collections.Generic.List[string]

# ---------------------------------------------------------------------------
Write-Host "[1/4] PR 正文 issue 关联检查 ..."
$body = (gh pr view $PrNumber --repo $Repo --json body -q '.body' 2>$null) -join "`n"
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
Write-Host "[3/4] commit 里的 fixes #N 必须同步到 PR 正文 ..."
# 取 PR 全部 commit message，提取每个 fixes/closes #N，验证出现在 PR 正文中
# 用完整 message 而非 messageHeadline：GitHub 把标题按 ~72 字节截断，中文标题（每字 3 字节）
# 会把尾部的 fixes #N 连字截丢（PR #212 实测：标题带 4 个 fixes 只被读到 2 个 → 误报虚报）。
$commitRaw = gh pr view $PrNumber --repo $Repo --json commits -q '.commits[] | .messageHeadline + "\n\n" + (.messageBody // "")' 2>$null
$ghExit = $LASTEXITCODE
$commitMsgs = @()
if ($ghExit -eq 0 -and $commitRaw) { $commitMsgs = @($commitRaw) }
if ($commitMsgs.Count -eq 0) {
    # 一个 PR 必然有 commit：取到 0 条 = 门禁自身坏了（字段名又变了 / 权限没了 / gh 改了行为）。
    # 必须**响亮失败** —— 否则 [3]/[4] 会像 2026-09 至 10 月那样静默失效而无人察觉（issue #548）。
    $errors.Add("[审计失效] 取不到 PR #$PrNumber 的 commit 列表（gh pr view --json commits 退出码 $ghExit）——[3]/[4] 两道一致性检查因此无输入。这是门禁自身的故障，不是「没什么要查」")
    Write-Host "    ⚠ 取不到 commit 列表（退出码 $ghExit）——按门禁故障处理"
} else {
    Write-Host "    读到 $($commitMsgs.Count) 行 commit 文本（标题+正文拼接，正文自带换行故行数>提交数）"
}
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
$bodyFixNums = New-Object 'System.Collections.Generic.HashSet[int]'
foreach ($m in [regex]::Matches($body, '(?i)(?:fixes|closes|resolves)\s+#(\d+)')) {
    [void]$bodyFixNums.Add([int]$m.Groups[1].Value)
}
# ⚠️ 判据必须挂在**正文**上，不能挂在 commit 上：本仓规范就是把 fixes #N 写在 PR 正文
#    （commit 里不写）—— 若按「commit 有无关键字」决定跑不跑，这条检查对最常见的形态
#    永远走「跳过」分支（2026-10-10 用桩 gh 做阳性测试时实测到，与 #548 是同一类静默失效）。
if ($bodyFixNums.Count -eq 0) {
    Write-Host "    正文无 fixes/closes（如「关联 #N」式 PR），跳过虚报检测"
} else {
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
