# =============================================================================
# audit-flywheel.ps1 — 飞轮健康审计（[FLY-5] 周期层）
# 检查飞轮各环节的健康度，发现缺口输出报告；供 CI 周期任务或手动执行。
# 输出：控制台报告 + 建议创建的 issue 清单
# 退出码：0=健康 / 1=有缺口（不阻断 CI，仅报告——缺口由人或定时任务转 issue）
# =============================================================================
param([switch]$CreateIssue)

$ErrorActionPreference = 'Continue'
[Console]::OutputEncoding = [System.Text.Encoding]::UTF8

$Root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$Repo = if ($env:GITHUB_REPOSITORY) { $env:GITHUB_REPOSITORY } else { 'gozhhu/sidedesk-win' }

$findings = New-Object System.Collections.Generic.List[string]
$suggestions = New-Object System.Collections.Generic.List[string]

function Read-Utf8([string]$path) { [System.IO.File]::ReadAllText($path, [System.Text.Encoding]::UTF8) }

# ---------------------------------------------------------------------------
Write-Host "=== [A] 磁盘一致性（复用现有门禁） ==="
$regResult = & powershell -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot 'check-registry.ps1') 2>&1
$i18nResult = & powershell -ExecutionPolicy Bypass -File (Join-Path $Root 'tools\i18n\check-i18n.ps1') 2>&1
$regErr = ($regResult | Select-String 'ERROR: (\d+)').Matches[0].Groups[1].Value
$i18nErr = ($i18nResult | Select-String 'ERROR: (\d+)').Matches[0].Groups[1].Value
Write-Host "    registry ERROR=$regErr / i18n ERROR=$i18nErr"
if ([int]$regErr -gt 0) { $findings.Add("注册表门禁有 $regErr 个 ERROR（main 分支上不应存在）") }
if ([int]$i18nErr -gt 0) { $findings.Add("i18n 门禁有 $i18nErr 个 ERROR（main 分支上不应存在）") }

# ---------------------------------------------------------------------------
Write-Host "=== [B] GitHub 内容健康 ==="
if (Get-Command gh -ErrorAction SilentlyContinue) {
    # B1: open issue 无里程碑
    $noMilestone = @(gh issue list -R $Repo --state open --json number,milestone -q '.[] | select(.milestone == null) | .number' 2>$null)
    if ($noMilestone.Count -gt 0) {
        $findings.Add("$($noMilestone.Count) 个 open issue 无里程碑归属（#$( $noMilestone -join ', #' )）")
        $suggestions.Add("为上述 issue 归入里程碑或创建新里程碑")
    }

    # B2: open issue 无标签
    $noLabel = @(gh issue list -R $Repo --state open --json number,labels -q '.[] | select((.labels | length) == 0) | .number' 2>$null)
    if ($noLabel.Count -gt 0) {
        $findings.Add("$($noLabel.Count) 个 open issue 无标签（#$( $noLabel -join ', #' )）")
        $suggestions.Add("为上述 issue 打标签（P0-P3 / bug / enhancement）")
    }

    # B3: 里程碑完结但无回顾 issue
    $milestones = @(gh api repos/$Repo/milestones --jq '.[] | select(.open_issues == 0 and .state == "open") | .title' 2>$null)
    foreach ($ms in $milestones) {
        $hasRetro = gh issue list -R $Repo --state all --search "回顾 $ms" --json number -q 'length' 2>$null
        if ([int]$hasRetro -eq 0) {
            $findings.Add("里程碑「$ms」已完结但无回顾 issue")
            $suggestions.Add("创建回顾 issue：$ms 什么靠人肉？什么该升为门禁？")
        }
    }

    # B4: open PR 超 7 天
    $oldPRs = @(gh pr list -R $Repo --state open --json number,createdAt --jq '.[] | select(.createdAt < (now - 7*24*3600*1000)) | .number' 2>$null)
    if ($oldPRs.Count -gt 0) {
        $findings.Add("$($oldPRs.Count) 个 open PR 超过 7 天未合并（#$($oldPRs -join ', #')）——PR 应小而短命")
        $suggestions.Add("催审或拆分为小 PR")
    }

    # B5: Environments 是否已建
    $envs = @(gh api repos/$Repo/environments --jq '.environments[].name' 2>$null)
    if ($envs -notcontains 'staging' -or $envs -notcontains 'production') {
        $findings.Add("GitHub Environments staging/production 未创建——release.yml 审批门仍为注释态")
        $suggestions.Add("管理员在 settings → Environments 创建 staging 和 production")
    }
    # B4: stale PR（开放但超 14 天无更新——审查队列积压信号）
    $stalePrs = @(gh pr list -R $Repo --state open --json number,updatedAt -q '.[] | select((now - (.updatedAt | fromdateiso8601)) > 1209600) | .number' 2>$null)
    if ($stalePrs.Count -gt 0) {
        $findings.Add("$($stalePrs.Count) 个 PR 开放超 14 天未更新（#$($stalePrs -join ', #')）——审查队列积压，考虑批量处理")
    }

    # B5: 分支生命周期（已合并未删 / 无开放 PR 挂靠的孤儿）
    $mergedHeads = @{}
    foreach ($pr in @(gh pr list -R $Repo --state merged --json headRefName -q '.[].headRefName' 2>$null | Select-Object -First 30)) {
        $mergedHeads[$pr] = $true
    }
    $openHeads = @{}
    foreach ($pr in @(gh pr list -R $Repo --state open --json headRefName -q '.[].headRefName' 2>$null)) {
        $openHeads[$pr] = $true
    }
    $staleBranches = @(); $orphanBranches = @()
    foreach ($br in @(git ls-remote --heads origin 2>$null | ForEach-Object { ($_ -split 'refs/heads/')[1] })) {
        if ($br -in @('main', 'dev')) { continue }
        if ($mergedHeads.ContainsKey($br)) { $staleBranches += $br; continue }
        if (-not $openHeads.ContainsKey($br)) { $orphanBranches += $br }
    }
    if ($staleBranches.Count -gt 0) {
        $findings.Add("$($staleBranches.Count) 个已合并未删分支（$($staleBranches -join ', ')）——零风险清理；owner 开 Automatically delete head branches 一劳永逸")
    }
    if ($orphanBranches.Count -gt 0) {
        $findings.Add("$($orphanBranches.Count) 个无 PR 挂靠的孤儿分支（$($orphanBranches -join ', ')）——要么补 PR 要么删除")
    }

    # B7: 语言规范——issue/PR 标题必须中文（conventions.md 语言规范；#38 英文标题教训）
    $badTitles = @()
    foreach ($t in @(gh issue list -R $Repo --state all --limit 20 --json number,title -q '.[] | "#\(.number) \(.title)"' 2>$null)) {
        if ($t -notmatch '[一-鿿]') { $badTitles += $t }
    }
    # PR 排除 bot 作者（Dependabot 自动 PR 标题英文且不可控，不在规范范围）
    foreach ($t in @(gh pr list -R $Repo --state all --limit 20 --json number,title,author -q '.[] | select(.author.__typename != "Bot" or .author.login != "dependabot[bot]") | "PR#\(.number) \(.title)"' 2>$null)) {
        if ($t -notmatch '[一-鿿]') { $badTitles += $t }
    }
    if ($badTitles.Count -gt 0) {
        $findings.Add("$($badTitles.Count) 个 issue/PR 标题无中文（$($badTitles -join '；')）——仓库协作内容必须中文（conventions.md 语言规范）")
    }

    # B6: 飞轮断链——open issue 超 7 天且无任何 PR 正文引用（僵尸候选）
    $referenced = @{}
    foreach ($prBody in @(gh pr list -R $Repo --state all --json body -q '.[].body' 2>$null)) {
        foreach ($m in [regex]::Matches(($prBody -join ' '), '#(\d+)')) { $referenced[[int]$m.Groups[1].Value] = $true }
    }
    $zombieIssues = @()
    foreach ($iss in @(gh issue list -R $Repo --state open --json number,createdAt -q '.[] | select((now - (.createdAt | fromdateiso8601)) > 604800) | .number' 2>$null)) {
        if (-not $referenced.ContainsKey([int]$iss)) { $zombieIssues += $iss }
    }
    if ($zombieIssues.Count -gt 0) {
        $findings.Add("$($zombieIssues.Count) 个 open issue 超 7 天无任何 PR 引用（#$($zombieIssues -join ', #')）——deferred 的打标签声明，其余该排期")
    }
} else {
    Write-Host "    gh CLI 不可用，跳过 GitHub 内容检查"
}

# ---------------------------------------------------------------------------
Write-Host "=== [C] 飞轮规则完备性 ==="
# C1: workflow.md 是否有规则但没有对应 CI 检查
$rules = @(
    @{ DocRule = 'PR 正文必含 fixes/closes'; CICheck = 'check-pr.ps1 [1]'; ScriptExists = (Test-Path (Join-Path $Root 'tools\check-pr.ps1')) },
    @{ DocRule = 'Framework 变更须 ADR'; CICheck = 'check-pr.ps1 [2]'; ScriptExists = (Test-Path (Join-Path $Root 'tools\check-pr.ps1')) },
    @{ DocRule = 'commit fixes #N 同步 PR 正文'; CICheck = 'check-pr.ps1 [3]'; ScriptExists = (Test-Path (Join-Path $Root 'tools\check-pr.ps1')) },
    @{ DocRule = '新对象登记 registry'; CICheck = 'check-registry.ps1 [1-3]'; ScriptExists = (Test-Path (Join-Path $Root 'tools\check-registry.ps1')) },
    @{ DocRule = '文档路径引用有效'; CICheck = 'check-registry.ps1 [5]'; ScriptExists = (Test-Path (Join-Path $Root 'tools\check-registry.ps1')) }
)
foreach ($r in $rules) {
    if (-not $r.ScriptExists) {
        $findings.Add("规则「$($r.DocRule)」在 workflow.md 有规定但 $($r.CICheck) 脚本不存在")
    }
}

# C2: MY-NOTES.md 是否被 gitignore（防误提交）
$gitignore = Read-Utf8 (Join-Path $Root '.gitignore')
if ($gitignore -notmatch 'MY-NOTES') {
    $findings.Add("MY-NOTES.md 未在 .gitignore 中——个人笔记可能被误提交")
}

# ---------------------------------------------------------------------------
Write-Host ''
Write-Host '=========================================='
Write-Host "飞轮健康审计报告"
Write-Host "=========================================="
Write-Host ("发现: {0} 项" -f $findings.Count)
foreach ($f in $findings) { Write-Host "  ⚠ $f" -ForegroundColor Yellow }
Write-Host ("建议: {0} 项" -f $suggestions.Count)
foreach ($s in $suggestions) { Write-Host "  → $s" -ForegroundColor Cyan }
if ($findings.Count -eq 0) { Write-Host "  ✅ 全部健康" -ForegroundColor Green }
Write-Host "=========================================="

# ---------------------------------------------------------------------------
# 流转：发现 > 0 且 -CreateIssue 时自动建 [AUDIT] issue（本地/CI 同一逻辑，单一事实源）
# （此前建 issue 逻辑只在 audit.yml 内联——本地跑脚本=报告断头，流转从不发生）
if ($CreateIssue -and $findings.Count -gt 0 -and (Get-Command gh -ErrorAction SilentlyContinue)) {
    $existing = gh issue list -R $Repo --state open --search "[AUDIT]" --json number -q 'length' 2>$null
    if ([int]($existing | Select-Object -First 1) -eq 0) {
        $reportText = ($findings | ForEach-Object { "- $_" }) -join "`n"
        $suggText = ($suggestions | ForEach-Object { "- $_" }) -join "`n"
        gh issue create -R $Repo --title "[AUDIT] 飞轮健康审计——$($findings.Count) 项发现" `
            --body "自动化飞轮审计报告（$($findings.Count) 项发现）。`n`n## 发现`n$reportText`n`n## 建议`n$suggText`n`n_由 audit-flywheel.ps1 -CreateIssue 自动创建（规则见 docs/conventions.md 语言规范节）_" --label "P2" | Out-Null
        Write-Host "[AUDIT] issue 已创建（流转闭环）"
    } else {
        Write-Host "[AUDIT] issue 已存在，跳过（防重复）"
    }
}

if ($findings.Count -gt 0) { exit 1 }
exit 0
