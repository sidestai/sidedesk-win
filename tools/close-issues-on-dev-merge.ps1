# =============================================================================
# close-issues-on-dev-merge.ps1 — PR 合入 dev 时自动闭环 issue（#109）
#
# 缺口：GitHub 的 `fixes/closes #N` **只在合入默认分支（main）时**才自动关 issue，
# 而本仓库日常合并走 dev —— 关键字全是空转，issue 只能人工补关。
#   · #109 实测（2026-09-22）：一轮合入 16 个 PR、引用 12 个 issue、自动关闭 0 个
#   · 2026-10-01 复核：dev 历史里带 fixes 关键字的 #185/#187/#188/#189 四个 issue
#     工作早已合入，仍全部开着，是人工逐个核实后补关的
#
# 本脚本补的正是"合并那一刻把 dev 上的工作闭环"这半步：
#   取 PR 正文 + 全部 commit message 里的**关闭关键字** → 对应 issue 若仍 open →
#   留言（写明 PR 与合并提交）并关闭（reason: completed）。
#
# 为什么只认关闭关键字、不认「关联 #N」：关联是引用，不是修复承诺。这条边界必须与
# check-pr.ps1 [3]/[4] 完全一致——**那边放行的集合，就是这边会关闭的集合**。正则只写
# 一份（$CloseKeywordPattern），SelfTest 的固定用例守着它。
#
# 为什么自带 SelfTest：这是"静默失效看不出来"的一类代码——正则少写一个字符就永远
# 匹配不到，而"匹配不到"的正常表现恰好是"今天没有要关的 issue"。verify.yml 的 gates 作业
# 每次跑一遍自检（不联网、毫秒级），改动这条正则会立刻显形。
#
# 用法：
#   pwsh tools/close-issues-on-dev-merge.ps1 -PrNumber 191            # 真关
#   pwsh tools/close-issues-on-dev-merge.ps1 -PrNumber 191 -DryRun    # 只打印将关谁
#   pwsh tools/close-issues-on-dev-merge.ps1 -SelfTest                # 自检（不联网）
# 前置：GH_TOKEN（CI 由 workflow 注入）；仓库取 GITHUB_REPOSITORY 或 -Repo
# 退出码：0=完成（含无事可做）/ 1=真出错——不静默吞失败，静默失败就是下一个 #109
# =============================================================================
param(
    [string]$PrNumber = '',
    [string]$Repo = '',
    [switch]$DryRun,
    [switch]$SelfTest
)

$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [System.Text.Encoding]::UTF8

# gh 调用统一走带重试的入口（#484：出口秒级抖动不该一次即红；顺带绕开
# PS 5.1 下 2>&1 + EAP=Stop 把 gh stderr 升级为终止性错误的陷阱——issue 关闭一步实锤）
. "$PSScriptRoot/gh-invoke.ps1"

# 关闭关键字：与 check-pr.ps1 [3]/[4] 同一条（漂移会导致「CI 放行的关不掉 / 关错」）
$CloseKeywordPattern = '(?i)(?:fixes|closes|resolves)\s+#(\d+)'

function Get-CloseTargets([string]$text) {
    $set = New-Object 'System.Collections.Generic.HashSet[int]'
    if ($text) {
        foreach ($m in [regex]::Matches($text, $CloseKeywordPattern)) { [void]$set.Add([int]$m.Groups[1].Value) }
    }
    return $set
}

function Write-Summary([string]$line) {
    Write-Host $line
    if ($env:GITHUB_STEP_SUMMARY) {
        Add-Content -LiteralPath $env:GITHUB_STEP_SUMMARY -Value $line -Encoding UTF8
    }
}

# ---------------------------------------------------------------------------
# 自检：固定用例，不联网。改这条正则必须同步改用例，否则 CI 立刻红。
# ---------------------------------------------------------------------------
if ($SelfTest) {
    $cases = @(
        @{ Text = 'fixes #188';                  Expect = @(188); Why = '基本形态' },
        @{ Text = 'closes #7，resolves #8';      Expect = @(7, 8); Why = '多个关键字' },
        @{ Text = 'FIXES #12';                   Expect = @(12); Why = '大小写不敏感' },
        @{ Text = "fixes`n#14";                  Expect = @(14); Why = '关键字与编号间可跨行' },
        @{ Text = '本层 closes：`fixes #188`';   Expect = @(188); Why = '反引号包裹（PR 正文的常见写法）' },
        @{ Text = '关联 #187';                   Expect = @(); Why = '「关联」只引用不关（与 check-pr.ps1 的边界一致）' },
        @{ Text = 'issue #188 与 PR #191';       Expect = @(); Why = '裸 #N 不关' },
        @{ Text = '正文对 #187 声明了关闭关键字'; Expect = @(); Why = '提到关键字但无编号，不误伤' },
        @{ Text = 'fixes #N';                    Expect = @(); Why = '占位符不关' },
        @{ Text = '无关键字的普通正文';          Expect = @(); Why = '空输入' }
    )
    $bad = @()
    foreach ($c in $cases) {
        $gotStr = (@((Get-CloseTargets $c.Text) | Sort-Object) -join ',')
        $expStr = (@($c.Expect) -join ',')
        if ($gotStr -ne $expStr) {
            $bad += "「$($c.Text)」期望 [$expStr] 实得 [$gotStr]（$($c.Why)）"
        }
    }
    if ($bad.Count -gt 0) {
        Write-Host "自检失败：$($bad.Count)/$($cases.Count) 个用例不符" -ForegroundColor Red
        foreach ($b in $bad) { Write-Host "  - $b" -ForegroundColor Red }
        Write-Host "正则（$CloseKeywordPattern）被改坏了——改它等于改「哪些 issue 会被自动关闭」"
        exit 1
    }
    Write-Host "自检通过：$($cases.Count) 个用例（关闭关键字解析）"
    exit 0
}

# ---------------------------------------------------------------------------
# 主流程
# ---------------------------------------------------------------------------
$prNum = 0
if ($PrNumber -match '^\d+$') { $prNum = [int]$PrNumber }
if ($prNum -le 0) {
    Write-Host '未提供有效 PR 编号（-PrNumber），无事可做'
    exit 0
}

if (-not (Get-Command gh -ErrorAction SilentlyContinue)) {
    Write-Host '::error::未找到 gh CLI，无法闭环 issue'
    exit 1
}
if (-not $Repo) {
    $Repo = if ($env:GITHUB_REPOSITORY) { $env:GITHUB_REPOSITORY } else { 'gozhhu/sidedesk-win' }
}

Write-Summary "### 合并进 dev 自动闭环 issue（PR #$prNum）"
Write-Summary ''

$prJson = Invoke-Gh @('pr','view',"$prNum",'--repo',$Repo,'--json','number,state,mergeCommit,body,commits')
if ($null -eq $prJson -or -not $prJson) {
    Write-Host "::error::读取 PR #$prNum 失败（gh 三次重试后仍失败）"
    exit 1
}
$pr = $prJson | ConvertFrom-Json

# 关闭 ≠ 合并：被放弃的 PR 不该关掉任何 issue（判据与 notify-pr-clear.yml 的 gate 一致）
if ("$($pr.state)" -ne 'MERGED') {
    Write-Summary "- PR #$prNum 状态为 $($pr.state)（未合并）——不关任何 issue"
    exit 0
}

$text = "$($pr.body)"
# #616：与头部注释 / docs/workflow.md / check-pr.ps1 的「全部 commit message」口径对齐——
# 连 messageBody 一起读，fixes #N 写在 commit 正文（而非标题行）也能闭环（#601 曾因此被误挡）。
foreach ($c in $pr.commits) { $text += "`n" + $c.messageHeadline + "`n" + $c.messageBody }

$targets = @((Get-CloseTargets $text) | Sort-Object)
if ($targets.Count -eq 0) {
    Write-Summary "- PR #$prNum 无关闭关键字（fixes/closes/resolves #N）——无事可做"
    exit 0
}

$sha = ''
if ($pr.mergeCommit -and $pr.mergeCommit.oid) { $sha = ("$($pr.mergeCommit.oid)").Substring(0, 7) }

$closedCount = 0; $skipped = 0; $failed = 0
foreach ($n in $targets) {
    $stateRaw = Invoke-Gh @('issue','view',"$n",'--repo',$Repo,'--json','state','-q','.state')
    if ($null -eq $stateRaw -or -not $stateRaw.Trim()) {
        Write-Summary "- #$n 读取失败（编号可能不是 issue）——跳过"
        $skipped++
        continue
    }
    $state = $stateRaw.Trim()
    if ($state -ne 'OPEN') {
        Write-Summary "- #$n 已是 $state（人工关过或本就无关）——跳过"
        $skipped++
        continue
    }
    if ($DryRun) {
        Write-Summary "- #$n 将被关闭（dry-run，未执行）"
        $closedCount++
        continue
    }

    $comment = @"
已由 #$prNum 合入 dev（合并提交 $sha），按 #109 的机制自动闭环。

自动闭环的依据只是「PR 声明了 fixes #$n」——若该修复实际未生效，重开本 issue 并说明。
注意：**合入 dev ≠ 已发布**，发布随 dev→main 晋升（见 docs/workflow.md 闭环与回收节）。
"@
    $commentRes = Invoke-Gh @('issue','comment',"$n",'--repo',$Repo,'--body',$comment)
    if ($null -eq $commentRes) { Write-Summary "- #$n 留言失败（gh 三次重试后仍失败）"; $failed++; continue }

    $closeRes = Invoke-Gh @('issue','close',"$n",'--repo',$Repo,'--reason','completed')
    if ($null -eq $closeRes) { Write-Summary "- #$n 关闭失败（gh 三次重试后仍失败）"; $failed++; continue }

    Write-Summary "- #$n 已关闭"
    $closedCount++
}

Write-Summary ''
$mode = if ($DryRun) { '（dry-run，未真正执行）' } else { '' }
Write-Summary "关闭 $closedCount 个 / 跳过 $skipped 个 / 失败 $failed 个（PR #$prNum）$mode"
if ($failed -gt 0) {
    Write-Host "::error::有 $failed 个 issue 未能闭环"
    exit 1
}
exit 0
