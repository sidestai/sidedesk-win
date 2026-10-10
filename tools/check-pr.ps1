# =============================================================================
# check-pr.ps1 — PR 联动审计（GitHub 内容纳入 CI，[FLY-4]）
# 在 PR 事件时由 ci.yml 调用，用 GITHUB_TOKEN 审计 GitHub 平台内容：
#   [1] PR 正文必含 fixes/closes/关联 #N（防 PR 与 issue 断链）
#   [2] 修改 Framework/ 时 PR diff 须含 docs/decisions/（防架构决策丢失）
#   [3] commit message 里的每个 fixes #N 必须出现在 PR 正文（防 PR 正文过时）
#       ——机械执行"push 后更新 PR 正文"规则，不再依赖人肉记忆
#   [4] PR 正文 fixes #N 虚报检测（声称修复但 commit 历史无对应提交）
#   [5] 分支落点合规（#579）：base=main 只收 dev/release/*/hotfix/*；base 必须是长期分支
#       或工作分支（放行堆叠 PR）
#   [6] 分支命名与基点（#579）：工作分支须带类型前缀（ERROR）、建议带 issue 号（WARN）；
#       落后 base 超阈值 → WARN 提示 rebase
#
# [5]/[6] 的判据是**纯函数**（不碰 API），故可 -SelfTest 阳性对照；无法机械校验的条款
# （Draft 起步 / 转 Ready 时机 / 指定 reviewer）**刻意不进本脚本**——写进 docs/workflow.md
# 当纪律，如实声明抓力边界，不假装门禁能抓。
#
# 前置条件：GH_TOKEN 环境变量已设置（ci.yml 传 GITHUB_TOKEN）
# 用法：powershell -ExecutionPolicy Bypass -File tools/check-pr.ps1 <PR编号>
#       powershell -ExecutionPolicy Bypass -File tools/check-pr.ps1 -SelfTest
# =============================================================================
param([int]$PrNumber, [switch]$SelfTest)

$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [System.Text.Encoding]::UTF8

# gh 调用统一走带重试的入口（#484：出口秒级抖动不该一次即红；顺带绕开
# PS 5.1 下 2>&1 + EAP=Stop 把 gh stderr 升级为终止性错误的陷阱）
. "$PSScriptRoot/gh-invoke.ps1"

# =============================================================================
# [5]/[6] 的判据：纯函数（不碰 API），阳性对照见 -SelfTest
# =============================================================================
# 工作分支的类型前缀白名单（docs/workflow.md「PR 拆分指引」）。会话自动生成的分支名
# （如 claude/xxx）不在其列——这正是本判据要挡的形态（#579）。
$WorkBranchTypes = 'feat|fix|chore|docs|refactor|perf|test|ci'

# 落后 base 多少提交算「该 rebase 了」。dev 每日十余次合并，一周正常漂移约 100；
# 而从 main 切出的分支实测 behind=381（2026-10-10 量），阈值取 100 能把两者分开。
$BehindWarnThreshold = 100

# 落点合规（ERROR 级）：base ↔ head 的组合是否被流程允许
function Get-BranchPlacementError {
    param([string]$Base, [string]$Head)
    if ($Head -match '^dependabot/') { return '' }   # 依赖机器人自开自管（target-branch 由 dependabot.yml 定），不受本仓分支纪律约束
    if ($Base -eq 'main') {
        # main 是发布线：只收 dev（晋升）、release/*（发布分支）、hotfix/*（热修）。
        # 日常开发压 main = 让未验收的分支直接对齐发布线（#579）。
        if ($Head -eq 'dev' -or $Head -match '^release/' -or $Head -match '^hotfix/') { return '' }
        return "base=main 而 head=$Head——main 只收 dev / release/* / hotfix/* 的 PR（晋升与热修）；日常开发请 base=dev"
    }
    if ($Base -match '^release/') { return '' }      # 发布分支收 PR 是发布流程的一部分
    # base 是 dev 或某个工作分支（后者 = 堆叠 PR，docs/workflow.md「堆叠 PR 纪律」明确允许）
    if ($Base -eq 'dev' -or $Base -match "^($WorkBranchTypes)/") { return '' }
    return "base=$Base 既不是长期分支（dev / main / release/*）也不是工作分支——PR 落点不明"
}

# 命名合规：类型前缀缺失 = ERROR（挡会话默认名），issue 号缺失 = WARN（软约定，不判死）
function Get-BranchNamingVerdict {
    param([string]$Head)
    $none = @{ Error = ''; Warn = '' }
    if ($Head -match '^dependabot/') { return $none }
    if ($Head -eq 'dev' -or $Head -eq 'main' -or $Head -match '^(release|hotfix)/') { return $none }
    if ($Head -notmatch "^($WorkBranchTypes)/") {
        return @{ Error = "分支名 $Head 缺类型前缀（feat / fix / chore / docs / refactor / perf / test / ci）——按 docs/workflow.md 分支命名规范改名；会话自动生成的名字（claude/xxx 之类）同样不合规"; Warn = '' }
    }
    if ($Head -notmatch "^($WorkBranchTypes)/(#?\d+)[-_]") {
        return @{ Error = ''; Warn = "分支名 $Head 未带关联 issue 号（形如 feat/574-简述）——建议补上，便于从分支反查 issue" }
    }
    return $none
}

if ($SelfTest) {
    Write-Host '=== 阳性对照（每条判据各必须命中，合法样例必须放行）==='
    $bad = 0

    $placeCases = @(
        @{ name = 'dev ← feat/574-x（常规）'; base = 'dev'; head = 'feat/574-reclaim-failed-runs'; want = '' },
        @{ name = 'dev ← fix/568-x（常规）'; base = 'dev'; head = 'fix/568-checkpr-rest-capture'; want = '' },
        @{ name = 'main ← dev（晋升 PR）'; base = 'main'; head = 'dev'; want = '' },
        @{ name = 'main ← release/1.2（发布分支）'; base = 'main'; head = 'release/1.2'; want = '' },
        @{ name = 'main ← hotfix/urgent（热修）'; base = 'main'; head = 'hotfix/urgent'; want = '' },
        @{ name = 'main ← feat/574-x（日常开发压发布线）— 须报错'; base = 'main'; head = 'feat/574-x'; want = 'ERR' },
        @{ name = 'main ← ci/self-hosted-wine-split（#553 实况）— 须报错'; base = 'main'; head = 'ci/self-hosted-wine-split'; want = 'ERR' },
        @{ name = 'feat/570 ← feat/567（堆叠 PR，须放行）'; base = 'feat/570-rules-consistency-gate'; head = 'feat/567-quality-gates'; want = '' },
        @{ name = 'release/1.2 ← fix/571-y（发布分支收 PR）'; base = 'release/1.2'; head = 'fix/571-y'; want = '' },
        @{ name = 'base 是野分支 — 须报错'; base = 'random-branch'; head = 'feat/574-x'; want = 'ERR' },
        @{ name = 'dependabot PR（两条判据都放行）'; base = 'main'; head = 'dependabot/nuget/x/y'; want = '' }
    )
    foreach ($c in $placeCases) {
        $got = Get-BranchPlacementError -Base $c.base -Head $c.head
        $ok = if ($c.want -eq 'ERR') { -not [string]::IsNullOrEmpty($got) } else { [string]::IsNullOrEmpty($got) }
        if ($ok) {
            Write-Host ("  [绿] {0}" -f $c.name) -ForegroundColor Green
        } else {
            Write-Host ("  [漏] {0} —— 期望「{1}」，实得「{2}」" -f $c.name, $c.want, $got) -ForegroundColor Red
            $bad++
        }
    }

    $namingCases = @(
        @{ name = 'feat/574-reclaim-failed-runs（合规）'; head = 'feat/574-reclaim-failed-runs'; err = $false; warn = $false },
        @{ name = 'fix/568-checkpr-rest-capture（合规）'; head = 'fix/568-checkpr-rest-capture'; err = $false; warn = $false },
        @{ name = 'ci/self-hosted-wine-split（有前缀、无号 → 仅 WARN）'; head = 'ci/self-hosted-wine-split'; err = $false; warn = $true },
        @{ name = 'feat/574（号后无简述 → 仅 WARN）'; head = 'feat/574'; err = $false; warn = $true },
        @{ name = 'claude/pr-ci-failure-reclaim-626da8（会话默认名 → ERROR）'; head = 'claude/pr-ci-failure-reclaim-626da8'; err = $true; warn = $false },
        @{ name = 'feature/123-x（前缀不在白名单 → ERROR）'; head = 'feature/123-x'; err = $true; warn = $false },
        @{ name = 'main（长期分支，两条都放行）'; head = 'main'; err = $false; warn = $false },
        @{ name = 'dependabot/nuget/x（放行）'; head = 'dependabot/nuget/x'; err = $false; warn = $false }
    )
    foreach ($c in $namingCases) {
        $v = Get-BranchNamingVerdict -Head $c.head
        $gotErr = -not [string]::IsNullOrEmpty($v.Error)
        $gotWarn = -not [string]::IsNullOrEmpty($v.Warn)
        if ($gotErr -eq $c.err -and $gotWarn -eq $c.warn) {
            Write-Host ("  [绿] {0}" -f $c.name) -ForegroundColor Green
        } else {
            Write-Host ("  [漏] {0} —— 期望 ERROR={1}/WARN={2}，实得 ERROR={3}/WARN={4}" -f $c.name, $c.err, $c.warn, $gotErr, $gotWarn) -ForegroundColor Red
            $bad++
        }
    }

    if ($bad -gt 0) { Write-Host "阳性对照失败：$bad 项" -ForegroundColor Red; exit 1 }
    Write-Host '阳性对照通过（ERROR/WARN 各判据如期命中，堆叠 PR 与晋升 PR 无误伤）' -ForegroundColor Green
    exit 0
}

if ($PrNumber -le 0) { Write-Host "非 PR 事件，跳过"; exit 0 }

$Repo = $env:GITHUB_REPOSITORY
if (-not $Repo) { Write-Host "非 CI 环境，跳过"; exit 0 }

$errors = New-Object System.Collections.Generic.List[string]

# ---------------------------------------------------------------------------
Write-Host "[1/6] PR 正文 issue 关联检查 ..."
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
Write-Host "[2/6] Framework 变更须有 ADR ..."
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
Write-Host "[3/6] commit 里的 fixes #N 必须同步到 PR 正文 ..."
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
Write-Host "[4/6] PR 正文 fixes #N 虚报检测（声称修复但 commit 历史无对应提交） ..."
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
Write-Host "[5/6] 分支落点合规（#579：dev 是集成分支，main 只收晋升/发布/热修） ..."
# 不用 --jq 拼字符串（PS 5.1 传内嵌双引号给原生命令会弄坏表达式，见 check-cost.ps1 的实测），
# 取原始 JSON 自己解析。
$metaRaw = Invoke-Gh @('api',"repos/$Repo/pulls/$PrNumber")
if ($null -eq $metaRaw) { Write-Host '::error::读取 PR base/head 失败（gh 三次重试后仍失败）'; exit 1 }
$meta = ConvertFrom-Json $metaRaw
$baseRef = [string]$meta.base.ref
$headRef = [string]$meta.head.ref
$headRepo = [string]$meta.head.repo.full_name
$isDraft = [bool]$meta.draft
Write-Host "    base=$baseRef  head=$headRef  head 仓库=$headRepo  Draft=$isDraft"
$placementErr = Get-BranchPlacementError -Base $baseRef -Head $headRef
if ($placementErr) { $errors.Add("[落点] $placementErr") } else { Write-Host "    落点合规" }

# ---------------------------------------------------------------------------
Write-Host "[6/6] 分支命名与基点（#579） ..."
$naming = Get-BranchNamingVerdict -Head $headRef
if ($naming.Error) { $errors.Add("[命名] $($naming.Error)") }
if ($naming.Warn) { Write-Host "::warning::$($naming.Warn)" }
if (-not $naming.Error -and -not $naming.Warn) { Write-Host "    命名合规" }

# 基点只能给「落后多少」这个软信号：严格判定「分支从哪切出」需要创建时的基线，API 不给；
# 但 behind_by 的阈值足以把「从 main 切出」（2026-10-10 实测 381）与「dev 上的正常漂移」
# （十余次合并/日，一周约 100）分开。逐个 PR 按其 base 比较（含堆叠 PR 对上层分支）。
if ($headRepo -ne $Repo) {
    Write-Host "    fork PR（head 仓库 $headRepo）——跳过基点检查（跨仓 compare 语义不同）"
} else {
    $cmpRaw = Invoke-Gh @('api',"repos/$Repo/compare/$baseRef...$headRef")
    if ($null -eq $cmpRaw) {
        Write-Host "::warning::compare $baseRef...$headRef 取材失败（重试后仍失败）——本次跳过基点检查"
    } else {
        $cmp = ConvertFrom-Json $cmpRaw
        $behind = [int]$cmp.behind_by
        Write-Host "    相对 $baseRef：落后 $behind 个提交，领先 $([int]$cmp.ahead_by) 个"
        if ($behind -gt $BehindWarnThreshold) {
            Write-Host "::warning::分支 $headRef 落后 $baseRef 达 $behind 个提交（阈值 $BehindWarnThreshold）——疑似不是从 $baseRef 切出，或久未同步；按流程 git fetch origin && git rebase origin/$baseRef"
        }
    }
}

# ---------------------------------------------------------------------------
Write-Host ''
Write-Host '=== PR 联动审计摘要 ==='
Write-Host ("    ERROR: {0}" -f $errors.Count)
foreach ($e in $errors) { Write-Host "    - $e" }
if ($errors.Count -gt 0) { exit 1 }
exit 0
