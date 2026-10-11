# =============================================================================
# reclaim-stale-runs.ps1 — PR 转绿即回收该 PR 此前的失败 run（#574）
#
# 为什么需要它：CI 每失败一次就留一条 run（含日志，计入 Actions 存储），而唯一的回收口
# prune.yml（拆文件前是 weekly.yml）只按「创建时间 > 14 天 + 始终保留最近 30 次」清 —— 失败 run 平均挂两周。
# 一旦该 PR 转绿，此前的失败 run 就没有消费方了：结论被绿 run 取代、日志失去诊断价值，
# 却继续占着私有仓 GitHub Free 的 500 MB 共享额度（#372 的原病：创建有、回收无）。
#
# 判定「这个 PR 现在绿了」不在本脚本里，而在调用方 .github/workflows/reclaim.yml 的 reclaim
# 作业：它 needs 三个主作业全 success 才调用本脚本。本脚本只管「删什么、不删什么」这层
# 判据，因此可 -SelfTest 阳性对照、可 -DryRun 预演。
#
# 判据（**全部**满足才删。保守优先——删 run 是不可逆动作，误删会吃掉排查与审计的证据）：
#   ① run id ≠ 本次绿 run       绿 run 是本机制的前提，绝不删
#   ② workflow_id = 本次 run 的  只碰 CI 自己，不越界到别的工作流
#   ③ 结论属失败类               success 一律保留——绿 run 是合并与审计的依据，本机制
#                               不得制造任何「洗白」（红着合并的证据链不能被它抹掉）
#   ④ created_at 早于本次 run    更新的 run 不碰（可能正被重跑或人工排查）
#   ⑤ pull_requests 含本 PR 号   按 PR 关联核对，防同名分支复用时误删别人的 run
#
# 能力边界（照本仓规矩如实写清，不装作判据比实际更强）：
#   · 本次 run 自身的 conclusion 在调用时刻**必然为 null**——本脚本就跑在它里面，它还没
#     completed。故「本次 run 是绿的」由调用方的 needs 条件承担，无法在此用 conclusion 复核；
#   · 判据 ⑤ 依赖 GitHub 的 PR 关联字段，而 PR 关闭后该字段可能被清空：那类 run 本脚本
#     **跳过不删**（保守），交 prune.yml 的周期回收按天兜底；
#   · 本仓的 artifact 只产在 dev/main（package.yml 的上传步骤带 ref 判定），PR 上的 run 没有
#     artifact，故本机制回收的主体是**日志**；将来 PR 若也开始上传，weekly 的 artifact
#     回收仍能兜底；
#   · 不认识的值一律不删：结论不在失败类集合里（含 null）就不碰。
#
# 用法：
#   ./tools/reclaim-stale-runs.ps1 -PullNumber 574 -CurrentRunId <run id> [-DryRun]
#   ./tools/reclaim-stale-runs.ps1 -SelfTest
# 退出码：0 = 成功（含「无可回收」）；1 = 有 run 删除失败（是否判死由调用方决定——reclaim.yml
#         用作业级 continue-on-error，回收失败不判 PR 红）；2 = 入参/取数失败
# =============================================================================
[CmdletBinding()]
param(
    [int]$PullNumber = 0,
    [long]$CurrentRunId = 0,
    [string]$Repo = '',
    # 判据 ② 的白名单（工作流文件名，如 verify.yml / package.yml，#611）。
    # 为什么需要它：原实现的判据 ② 是「workflow_id = 本次 run 的」——它隐含假设「本次 run 就是
    # 生产失败 run 的那个工作流」。拆文件后回收**自己**在 reclaim.yml 里，而要回收的失败 run 属于
    # 验证链（verify / package）；不显式传白名单就会变成「只删 reclaim.yml 自己的 run」（等于不干活）
    # 或「越界删别的工作流」（删 run 不可逆）。传空 = 退回旧行为（只认本次 run 的工作流）。
    [string[]]$WorkflowFile = @(),
    [switch]$DryRun,
    [switch]$SelfTest
)

$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [System.Text.Encoding]::UTF8
. (Join-Path $PSScriptRoot 'gh-invoke.ps1')

# 判据 ③ 的失败类集合。cancelled 是 concurrency 的 cancel-in-progress 顶替下来的
# （验证链两个工作流都开了 cancel-in-progress），同样没有诊断价值；后两个是「工作流/作业没能跑起来」
# 的失败形态。刻意不写成「非 success 即删」：那样会把 neutral / skipped / 未来新出现的
# 结论一起吞掉，判据就从白名单退化成黑名单。
$FailConclusions = @('failure', 'cancelled', 'timed_out', 'startup_failure')

# ---------- 判据（集中在此，便于评审与阳性对照） ----------
function Get-RunVerdict {
    param(
        $Run,
        [long]$CurrentRunId,
        [int[]]$WorkflowIds,
        [datetime]$CurrentCreatedAt,
        [int]$PullNumber
    )
    if ([long]$Run.id -eq $CurrentRunId) { return '本次绿 run 自身' }
    if ($WorkflowIds -notcontains [int]$Run.workflow_id) { return '非验证链工作流' }
    if ($script:FailConclusions -notcontains ([string]$Run.conclusion)) { return '结论非失败类' }
    if ([datetime]$Run.created_at -ge $CurrentCreatedAt) { return '晚于本次 run' }
    $prNums = @($Run.pull_requests | ForEach-Object { [int]$_.number })
    if ($prNums -notcontains $PullNumber) { return '无本 PR 关联' }
    return 'reclaimable'
}

# =============================================================================
# 阳性对照：每条排除理由各必须命中（判据写反 = 误删，代价不可逆），合法样例必须回收
# =============================================================================
function New-RunFixture {
    param([long]$Id, [int]$WorkflowId, [string]$Conclusion, [string]$CreatedAt, [int[]]$PrNumbers)
    $prs = @()
    if ($PrNumbers -and $PrNumbers.Count -gt 0) {
        $prs = @($PrNumbers | ForEach-Object { [pscustomobject]@{ number = $_ } })
    }
    return [pscustomobject]@{
        id = $Id; workflow_id = $WorkflowId; conclusion = $Conclusion
        created_at = $CreatedAt; pull_requests = $prs
    }
}

if ($SelfTest) {
    Write-Host '=== 阳性对照（每条排除理由各必须命中，合法样例必须回收）==='
    $bad = 0
    $curId = 900
    # 验证链白名单（#611）：verify 与 package 两个工作流都在内，别的（如 reclaim 自己 / weekly）不在。
    $wfIds = @(111, 222)
    $curAt = [datetime]'2026-10-10T12:00:00Z'
    $curPr = 574

    $cases = @(
        @{ name = '正例：早于本次、同工作流、属本 PR 的失败 run'
           run = (New-RunFixture 901 111 'failure' '2026-10-10T11:00:00Z' @(574)); want = 'reclaimable' },
        @{ name = '被 cancel-in-progress 顶替的 cancelled（同样无诊断价值）'
           run = (New-RunFixture 902 111 'cancelled' '2026-10-10T11:10:00Z' @(574)); want = 'reclaimable' },
        @{ name = '本次绿 run 自身（哪怕它结论是 failure）'
           run = (New-RunFixture 900 111 'failure' '2026-10-10T11:55:00Z' @(574)); want = '本次绿 run 自身' },
        @{ name = 'success 结论——绿 run 是审计依据，绝不删'
           run = (New-RunFixture 903 111 'success' '2026-10-10T11:00:00Z' @(574)); want = '结论非失败类' },
        @{ name = '尚未结束的 run（conclusion 为空）'
           run = (New-RunFixture 904 111 '' '2026-10-10T11:00:00Z' @(574)); want = '结论非失败类' },
        @{ name = 'skipped 结论'
           run = (New-RunFixture 905 111 'skipped' '2026-10-10T11:00:00Z' @(574)); want = '结论非失败类' },
        @{ name = '晚于本次 run 的失败（可能正被重跑/排查）'
           run = (New-RunFixture 906 111 'failure' '2026-10-10T12:30:00Z' @(574)); want = '晚于本次 run' },
        @{ name = '白名单里的另一个工作流（package）同样可回收'
           run = (New-RunFixture 907 222 'failure' '2026-10-10T11:00:00Z' @(574)); want = 'reclaimable' },
        @{ name = '白名单外的工作流（如 reclaim 自身 / weekly）不越界'
           run = (New-RunFixture 910 333 'failure' '2026-10-10T11:00:00Z' @(574)); want = '非验证链工作流' },
        @{ name = '同名分支复用：run 挂的是别的 PR'
           run = (New-RunFixture 908 111 'failure' '2026-10-10T11:00:00Z' @(999)); want = '无本 PR 关联' },
        @{ name = 'PR 关联字段为空（PR 关闭后可能被清空）'
           run = (New-RunFixture 909 111 'failure' '2026-10-10T11:00:00Z' @()); want = '无本 PR 关联' }
    )

    foreach ($c in $cases) {
        $got = Get-RunVerdict -Run $c.run -CurrentRunId $curId -WorkflowIds $wfIds -CurrentCreatedAt $curAt -PullNumber $curPr
        if ($got -eq $c.want) {
            Write-Host ("  [绿] {0} → {1}" -f $c.name, $got) -ForegroundColor Green
        } else {
            Write-Host ("  [漏] {0} —— 期望「{1}」，实得「{2}」" -f $c.name, $c.want, $got) -ForegroundColor Red
            $bad++
        }
    }

    if ($bad -gt 0) { Write-Host "阳性对照失败：$bad 项" -ForegroundColor Red; exit 1 }
    Write-Host '阳性对照通过（每条排除理由都如期命中，合法样例无误判）' -ForegroundColor Green
    exit 0
}

# =============================================================================
# 主流程
# =============================================================================
if ([string]::IsNullOrWhiteSpace($Repo)) {
    $Repo = $env:GITHUB_REPOSITORY
    if ([string]::IsNullOrWhiteSpace($Repo)) { $Repo = 'gozhhu/sidedesk-win' }
}
if ($CurrentRunId -le 0 -and $env:GITHUB_RUN_ID) { $CurrentRunId = [long]$env:GITHUB_RUN_ID }
if ($PullNumber -le 0) { Write-Host '::error::-PullNumber 必填（本 PR 号）'; exit 2 }
if ($CurrentRunId -le 0) { Write-Host '::error::-CurrentRunId 必填（或设环境变量 GITHUB_RUN_ID）'; exit 2 }

Write-Host "=== 回收 PR #$PullNumber 此前的失败 run（repo=$Repo，本次 run=$CurrentRunId）==="

$currentRaw = Invoke-Gh @('api', "repos/$Repo/actions/runs/$CurrentRunId")
if ($null -eq $currentRaw) { Write-Host "::error::取本次 run（$CurrentRunId）失败，无法确定判据基线"; exit 2 }
$current = ConvertFrom-Json $currentRaw

# 分支名从 run 对象里自取，不由调用方传：ref 名允许 `$` 与引号，插进命令行就是注入面。
$branch = [string]$current.head_branch
if ([string]::IsNullOrWhiteSpace($branch)) { Write-Host '::error::本次 run 无 head_branch（非分支事件？），无法定位候选'; exit 2 }
$curWorkflowId = [int]$current.workflow_id
$curCreatedAt = [datetime]$current.created_at

# 判据 ② 的工作流白名单：显式传了 -WorkflowFile 就按它解析成 id（拆文件后必需，见 param 注释），
# 否则退回旧行为（只认本次 run 的工作流）。解析失败即退出——**删 run 不可逆**，
# 白名单解析不出来时宁可什么都不删，也不能退化成"更大范围"。
$workflowIds = @($curWorkflowId)
if ($WorkflowFile.Count -gt 0) {
    $workflowIds = @()
    foreach ($wfFile in $WorkflowFile) {
        $wfRaw = Invoke-Gh @('api', "repos/$Repo/actions/workflows/$wfFile")
        if ($null -eq $wfRaw) { Write-Host "::error::解析工作流 $wfFile 失败（-WorkflowFile）——拒绝在判据不全的情况下删 run"; exit 2 }
        $wfId = [int](ConvertFrom-Json $wfRaw).id
        if ($wfId -le 0) { Write-Host "::error::工作流 $wfFile 的 id 解析为 $wfId，不合法"; exit 2 }
        $workflowIds += $wfId
    }
    Write-Host ("  验证链白名单：{0} → workflow_id {1}" -f ($WorkflowFile -join ', '), ($workflowIds -join ', '))
}

# 列该分支的 run（分页取全；上限 10 页 = 1000 条，超过说明该分支 run 堆积异常，交 weekly 兜底）
$allRuns = @()
$truncated = $false
for ($page = 1; $page -le 10; $page++) {
    $raw = Invoke-Gh @('api', "repos/$Repo/actions/runs?branch=$branch&per_page=100&page=$page")
    if ($null -eq $raw) { Write-Host "::error::列 run 失败（第 $page 页）"; exit 2 }
    $batch = @((ConvertFrom-Json $raw).workflow_runs)
    $allRuns += $batch
    if ($batch.Count -lt 100) { break }
    if ($page -eq 10) { $truncated = $true }
}

$targets = @()
$skipped = @{}
foreach ($run in $allRuns) {
    $verdict = Get-RunVerdict -Run $run -CurrentRunId $CurrentRunId -WorkflowIds $workflowIds `
                              -CurrentCreatedAt $curCreatedAt -PullNumber $PullNumber
    if ($verdict -eq 'reclaimable') {
        $targets += $run
    } else {
        if (-not $skipped.ContainsKey($verdict)) { $skipped[$verdict] = @() }
        $skipped[$verdict] = $skipped[$verdict] + @($run.id)
    }
}

Write-Host "  分支 $branch：扫描 $($allRuns.Count) 个 run，可回收 $($targets.Count) 个"
if ($truncated) { Write-Host '::warning::候选已达分页上限（1000 条），本次只处理前 1000 条——剩余交 weekly 兜底' }
foreach ($reason in ($skipped.Keys | Sort-Object)) {
    $ids = @($skipped[$reason])
    $head = (@($ids | Select-Object -First 8) -join ', ')
    $tail = if ($ids.Count -gt 8) { " 等共 $($ids.Count) 个" } else { '' }
    Write-Host "    [跳过] $reason：$head$tail"
}

if ($DryRun) {
    foreach ($run in @($targets | Sort-Object created_at)) {
        Write-Host "    [DryRun] 应删 run $($run.id)（$($run.conclusion)，$($run.created_at)）"
    }
    Write-Host '[DryRun] 未执行任何删除'
    exit 0
}

$deleted = 0
$failed = 0
foreach ($run in @($targets | Sort-Object created_at)) {
    # gh api -X DELETE 成功时无输出：Invoke-Gh 返回空串成功、$null 才是失败（3 次重试后）
    $res = Invoke-Gh @('api', '-X', 'DELETE', "repos/$Repo/actions/runs/$($run.id)")
    if ($null -eq $res) {
        Write-Host "::warning::删除 run $($run.id) 失败（重试后仍未成功）——该 run 交 prune.yml 的周期回收兜底"
        $failed++
    } else {
        $deleted++
        Write-Host "    已删 run $($run.id)（$($run.conclusion)，$($run.created_at)）"
    }
}

Write-Host "=== 回收摘要：删除 $deleted 个，失败 $failed 个（PR #$PullNumber，分支 $branch）==="

if ($env:GITHUB_STEP_SUMMARY) {
    $lines = @('### PR 失败 run 回收（#574）', '',
        "- PR #$PullNumber，分支 ``$branch``",
        "- 扫描 $($allRuns.Count) 个 run；可回收 $($targets.Count) 个",
        "- **已删除 $deleted 个**，失败 $failed 个",
        '',
        '| run id | 结论 | 创建时间 |', '|---|---|---|')
    foreach ($run in @($targets | Select-Object -First 20)) {
        $lines += "| $($run.id) | $($run.conclusion) | $($run.created_at) |"
    }
    if ($targets.Count -gt 20) { $lines += "| … | 共 $($targets.Count) 条，其余略 | |" }
    if ($failed -gt 0) { $lines += '', "> $failed 个删除失败，交 prune.yml 的周期回收兜底。" }
    Add-Content -Path $env:GITHUB_STEP_SUMMARY -Value ($lines -join "`n")
}

if ($failed -gt 0) { exit 1 }
exit 0
