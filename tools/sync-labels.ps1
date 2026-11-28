# =============================================================================
# sync-labels.ps1 — 标签体系单一事实源的同步与对账（#582）
#
# 缺口：标签此前只散落在 docs/workflow.md 的一张表里，改标签靠人在 UI 上点，没有一处是
# "事实源"。于是出现真实漂移：.github/dependabot.yml 三处 `labels: ["dependencies"]`
# 引用了一个**仓库里根本不存在**的标签（2026-10-10 实测：gh label list 的 15 个标签中
# 没有它）——依赖 PR 至今一个标签都没打上，而"无标签"类检查只看 issue，看不见 PR。
#
# 本脚本把 .github/labels.json 变成事实源：
#   -Check     对账：清单有仓库无 / 颜色或描述漂移 / 仓库有清单无，三类都报 ERROR
#   -Apply     收敛：逐个 gh label create --force（幂等）。**清单外标签一律不删**——
#              删标签会从所有 issue/PR 上消失，属不可逆动作，须人决定登记还是删除
#   -SelfTest  清单不变量 + 比对函数固定用例 + 与 dependabot.yml 的交叉校验（不联网）
#
# 消费方两处：weekly.yml 的 labels 作业每周 -Check → -Apply 收敛；audit-flywheel.ps1
# 的 B14 只报**清单外标签**（-Apply 修不了、需要人决定的那一类）。
#
# 用法：
#   pwsh tools/sync-labels.ps1 -Check             # 对账（exit 1 = 有漂移）
#   pwsh tools/sync-labels.ps1 -Apply             # 同步（幂等；清单外标签只报告）
#   pwsh tools/sync-labels.ps1 -Check -Json       # 机器可读出口（audit-flywheel.ps1 的 B14 用）
#   pwsh tools/sync-labels.ps1 -SelfTest          # 自检（不联网）
# 前置：GH_TOKEN（CI 由 workflow 注入）；仓库取 GITHUB_REPOSITORY 或 -Repo
# 退出码：0=一致或成功 / 1=有漂移或执行出错
# =============================================================================
param(
    [switch]$Check,
    [switch]$Apply,
    [switch]$SelfTest,
    [switch]$Json,
    [string]$Repo = '',
    [switch]$Quiet
)

$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [System.Text.Encoding]::UTF8

$Root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
. (Join-Path $PSScriptRoot 'gh-invoke.ps1')

$ManifestPath = Join-Path $Root '.github\labels.json'
$DependabotPath = Join-Path $Root '.github\dependabot.yml'

function Read-Utf8([string]$path) { [System.IO.File]::ReadAllText($path, [System.Text.Encoding]::UTF8) }

function Write-Summary([string]$line) {
    if (-not $Quiet) { Write-Host $line }
    if ($env:GITHUB_STEP_SUMMARY) {
        Add-Content -LiteralPath $env:GITHUB_STEP_SUMMARY -Value $line -Encoding UTF8
    }
}

# ---------------------------------------------------------------------------
# 判据（纯函数，自检与主流程共用同一份）
# ---------------------------------------------------------------------------

function Read-Manifest {
    $json = Read-Utf8 $ManifestPath
    $data = $json | ConvertFrom-Json
    $labels = @()
    foreach ($g in @($data.groups)) {
        foreach ($l in @($g.labels)) {
            $labels += [pscustomobject]@{
                Group       = "$($g.id)"
                GroupTitle  = "$($g.title)"
                Name        = "$($l.name)"
                Color       = "$($l.color)"
                Description = "$($l.description)"
                Source      = "$($l.source)"
            }
        }
    }
    return ,$labels
}

# dependabot.yml 里引用的标签必须都登记在清单里——这条交叉校验针对的正是本脚本诞生时
# 那条漂移（dependabot.yml 引用了不存在的 dependencies）。YAML 只做词法扫描，
# 不解析（仓库既定立场「不要用 PowerShell 写 YAML 解析器」，ADR-0017 §快道）。
function Get-DependabotLabels {
    if (-not (Test-Path -LiteralPath $DependabotPath)) { return ,@() }
    $text = Read-Utf8 $DependabotPath
    $names = @()
    foreach ($m in [regex]::Matches($text, 'labels:\s*\[([^\]]*)\]')) {
        foreach ($part in @($m.Groups[1].Value -split ',')) {
            $n = $part.Trim().Trim('"').Trim("'")
            if ($n) { $names += $n }
        }
    }
    return ,@($names | Sort-Object -Unique)
}

function Test-Manifest([object[]]$labels, [string[]]$dependabotLabels) {
    $problems = @()
    if (@($labels).Count -eq 0) { $problems += '清单里一个标签都没有（.github/labels.json 的 groups 为空或结构不对）' }
    $seen = @{}
    foreach ($l in @($labels)) {
        if (-not $l.Name.Trim()) { $problems += '有一条标签没有 name'; continue }
        if ($l.Name -ne $l.Name.Trim()) { $problems += "标签名首尾有空白：「$($l.Name)」（GitHub 上会变成另一个名字）" }
        if ($l.Name.Length -gt 50) { $problems += "标签名超过 50 字符：$($l.Name)" }
        if ($l.Color -notmatch '^[0-9a-fA-F]{6}$') { $problems += "标签 $($l.Name) 的颜色「$($l.Color)」不是 6 位十六进制（不带 #）" }
        if (-not $l.Description.Trim()) { $problems += "标签 $($l.Name) 没有 description（标签选择器里只剩名字，没人知道什么时候用）" }
        if ($l.Description.Length -gt 100) { $problems += "标签 $($l.Name) 的 description 超过 100 字符（GitHub 会拒绝）" }
        if (-not $l.Group.Trim()) { $problems += "标签 $($l.Name) 没有归组（groups[].id）" }
        if ($seen.ContainsKey($l.Name)) { $problems += "标签名重复：$($l.Name)（颜色/描述会以其中一个为准，另一个静默失效）" }
        $seen[$l.Name] = $true
    }
    foreach ($n in @($dependabotLabels)) {
        if (-not $seen.ContainsKey($n)) { $problems += "dependabot.yml 引用了清单里没有的标签「$n」——依赖 PR 打不上标签，且没有任何检查看得见（本脚本诞生时正是这个形态）" }
    }
    return ,$problems
}

function Compare-Labels([object[]]$manifest, [object[]]$actual) {
    $byName = @{}
    foreach ($l in @($actual)) { $byName["$($l.name)"] = $l }
    $manifestNames = @($manifest | ForEach-Object { $_.Name })
    $missing = @(); $drift = @(); $extra = @()
    foreach ($l in @($manifest)) {
        if (-not $byName.ContainsKey($l.Name)) { $missing += $l.Name; continue }
        $a = $byName[$l.Name]
        $reasons = @()
        if ("$($a.color)".ToLower() -ne "$($l.Color)".ToLower()) { $reasons += "颜色 $($a.color) → $($l.Color)" }
        if ("$($a.description)" -ne "$($l.Description)") { $reasons += "描述「$($a.description)」→「$($l.Description)」" }
        if ($reasons.Count -gt 0) { $drift += "$($l.Name)（$($reasons -join '，')）" }
    }
    foreach ($l in @($actual)) {
        if ($manifestNames -notcontains "$($l.name)") { $extra += "$($l.name)" }
    }
    return [pscustomobject]@{ Missing = @($missing); Drift = @($drift); Extra = @($extra) }
}

# ---------------------------------------------------------------------------
# 自检：清单不变量 + 比对函数固定用例 + 交叉校验，不联网
# ---------------------------------------------------------------------------
if ($SelfTest) {
    $fail = @()
    $labels = Read-Manifest
    $dep = Get-DependabotLabels

    # 正向对照：当前这份清单必须**自身合规**（否则同步出去的是一份坏清单）
    # 不加 @()：本函数用 `return ,$problems` 防展开，再套一层会变成「数组里装数组」
    $self = Test-Manifest $labels $dep
    if ($self.Count -gt 0) {
        foreach ($p in $self) { $fail += "真实清单不合规：$p" }
    }
    if (@($labels).Count -lt 10) { $fail += "清单只有 $(@($labels).Count) 条标签，疑似解析失败（.github/labels.json 的嵌套结构变了？）" }
    if (@($dep).Count -eq 0) { $fail += "没从 dependabot.yml 里扫到任何 labels——交叉校验失去了对象（词法扫描的正则坏了？）" }
    if ($labels.Name -notcontains 'dependencies') { $fail += "清单缺少 dependencies——dependabot.yml 正引用它（这正是本脚本要防的漂移）" }

    # 反向对照：每种坏形态都必须报出来
    function New-Label([string]$n, [string]$c, [string]$d, [string]$g = 'type') {
        [pscustomobject]@{ Group = $g; GroupTitle = ''; Name = $n; Color = $c; Description = $d; Source = '' }
    }
    $badCases = @(
        @{ Name = '重名';        Labels = @((New-Label 'dup' 'ffffff' '说明'), (New-Label 'dup' '000000' '另一条说明')); MustReport = '重复' },
        @{ Name = '非法色值';     Labels = @(New-Label 'c1' '#ffffff' '说明');   MustReport = '十六进制' },
        @{ Name = '描述超长';     Labels = @(New-Label 'c2' 'ffffff' ('x' * 101)); MustReport = '100 字符' },
        @{ Name = '无描述';       Labels = @(New-Label 'c3' 'ffffff' '');        MustReport = '没有 description' },
        @{ Name = '无分组';       Labels = @(New-Label 'c4' 'ffffff' '说明' ''); MustReport = '没有归组' },
        @{ Name = '清单为空';     Labels = @();                                  MustReport = '一个标签都没有' }
    )
    foreach ($c in $badCases) {
        $got = Test-Manifest $c.Labels @()
        if (@($got | Where-Object { $_ -like "*$($c.MustReport)*" }).Count -eq 0) {
            $fail += "坏清单「$($c.Name)」未被报出（预期命中「$($c.MustReport)」，实得：$(@($got) -join ' / ')）"
        }
    }
    # 交叉校验的反向对照：引用了清单外的标签必须报
    $x = Test-Manifest @((New-Label 'bug' 'ffffff' '说明')) @('bug', 'not-registered')
    if (@($x | Where-Object { $_ -like '*not-registered*' }).Count -eq 0) {
        $fail += '未登记的 dependabot 标签未被报出（交叉校验失效）'
    }

    # 比对函数：四类形态 + 颜色大小写
    $m = @((New-Label 'bug' 'D73A4A' '说明'), (New-Label 'gone' 'ffffff' '将被删的'))
    $a = @(
        [pscustomobject]@{ name = 'bug'; color = 'd73a4a'; description = '说明' },
        [pscustomobject]@{ name = 'stray'; color = 'cccccc'; description = '仓库里多出来的' }
    )
    $r = Compare-Labels $m $a
    if (@($r.Missing).Count -ne 1 -or $r.Missing[0] -ne 'gone') { $fail += "缺失项判定错：$(@($r.Missing) -join ',')" }
    if (@($r.Drift).Count -ne 0) { $fail += "颜色大小写差异被误判为漂移：$(@($r.Drift) -join ',')" }
    if (@($r.Extra).Count -ne 1 -or $r.Extra[0] -ne 'stray') { $fail += "多余项判定错：$(@($r.Extra) -join ',')" }

    $a2 = @([pscustomobject]@{ name = 'bug'; color = 'ffffff'; description = '改过的说明' })
    $r2 = Compare-Labels @((New-Label 'bug' 'D73A4A' '说明')) $a2
    if (@($r2.Drift).Count -ne 1) { $fail += "颜色/描述漂移未被报出（实得 $(@($r2.Drift).Count) 条）" }
    else {
        if ($r2.Drift[0] -notlike '*颜色*') { $fail += '漂移未区分颜色：' + $r2.Drift[0] }
        if ($r2.Drift[0] -notlike '*描述*') { $fail += '漂移未区分描述：' + $r2.Drift[0] }
    }

    if ($fail.Count -gt 0) {
        Write-Host "自检失败：$($fail.Count) 项不符" -ForegroundColor Red
        foreach ($f in $fail) { Write-Host "  - $f" -ForegroundColor Red }
        exit 1
    }
    Write-Host "自检通过：清单 $(@($labels).Count) 条（$(@($labels | ForEach-Object { $_.Group } | Sort-Object -Unique).Count) 组）+ $($badCases.Count) 个坏清单用例 + 比对函数 + dependabot 交叉校验（$(@($dep) -join ',')）"
    exit 0
}

if (-not $Check -and -not $Apply) {
    Write-Host '::error::需要 -Check（对账）或 -Apply（同步）——不传参数等于什么都没做，不予静默通过'
    exit 1
}

# ---------------------------------------------------------------------------
# 主流程
# ---------------------------------------------------------------------------
$labels = Read-Manifest
$dep = Get-DependabotLabels
$manifestProblems = Test-Manifest $labels $dep
if ($manifestProblems.Count -gt 0) {
    if ($Json) {
        Write-Output ([pscustomobject]@{ error = 'manifest'; problems = @($manifestProblems) } | ConvertTo-Json -Depth 4 -Compress)
        exit 1
    }
    Write-Summary '### 标签清单自身不合规——拒绝同步（坏清单不外溢到仓库）'
    foreach ($p in $manifestProblems) { Write-Summary "- $p" }
    Write-Host '::error::.github/labels.json 不合法，先修清单再同步'
    exit 1
}

if (-not (Get-Command gh -ErrorAction SilentlyContinue)) {
    Write-Host '::error::未找到 gh CLI，无法对账或同步标签'
    exit 1
}
if (-not $Repo) {
    $Repo = if ($env:GITHUB_REPOSITORY) { $env:GITHUB_REPOSITORY } else { 'gozhhu/sidedesk-win' }
}

$raw = Invoke-Gh @('label', 'list', '-R', $Repo, '--limit', '200', '--json', 'name,color,description')
if (-not $raw) {
    Write-Host '::error::读取仓库标签失败（gh 重试后仍无输出）——对账不能静默跳过'
    exit 1
}
$actual = @($raw | ConvertFrom-Json)
$diff = Compare-Labels $labels $actual

# -Json：给 audit-flywheel.ps1 的 B14 用的机器可读出口——B14 要的是"清单外标签"这一类
# 判断，让它解析人看的输出（或自己再写一份比对）都是判据漂移的起点，故由本脚本输出结构化结果。
if ($Json) {
    $payload = [pscustomobject]@{
        manifestCount = @($labels).Count
        actualCount   = @($actual).Count
        missing       = @($diff.Missing)
        drift         = @($diff.Drift)
        extra         = @($diff.Extra)
    }
    Write-Output ($payload | ConvertTo-Json -Depth 4 -Compress)
    if (@($diff.Missing).Count -gt 0 -or @($diff.Drift).Count -gt 0 -or @($diff.Extra).Count -gt 0) { exit 1 }
    exit 0
}

Write-Summary "### 标签清单对账（$Repo，清单 $(@($labels).Count) 条 / 仓库 $(@($actual).Count) 条）"
Write-Summary ''
Write-Summary "清单有仓库无：**$(@($diff.Missing).Count)** 条"
foreach ($n in @($diff.Missing)) { Write-Summary "- $n" }
Write-Summary ''
Write-Summary "颜色/描述漂移：**$(@($diff.Drift).Count)** 条"
foreach ($d in @($diff.Drift)) { Write-Summary "- $d" }
Write-Summary ''
Write-Summary "仓库有清单无：**$(@($diff.Extra).Count)** 条"
foreach ($e in @($diff.Extra)) { Write-Summary "- $e" }

# 注解只报计数：GitHub 会把每条 ::error:: 原样贴成一行注释，把十几条明细塞进去等于没人看
if ($Check) {
    if (@($diff.Missing).Count -gt 0) {
        $more = ''
        if (@($diff.Missing).Count -gt 5) { $more = ' …' }   # 不用三元：自托管节点只有 PowerShell 5.1
        Write-Host "::error::清单有而仓库无 $(@($diff.Missing).Count) 条：$((@($diff.Missing) | Select-Object -First 5) -join '、')$more（-Apply 可补）"
    }
    if (@($diff.Drift).Count -gt 0) { Write-Host "::error::颜色/描述漂移 $(@($diff.Drift).Count) 条（-Apply 可纠，明细见运行摘要与本地 pwsh tools/sync-labels.ps1 -Check）" }
    if (@($diff.Extra).Count -gt 0) { Write-Host "::error::仓库有而清单无 $(@($diff.Extra).Count) 条：$(@($diff.Extra) -join '、')（-Apply 不删标签；要么登记进 labels.json，要么自行删除）" }
    if (@($diff.Missing).Count -eq 0 -and @($diff.Drift).Count -eq 0 -and @($diff.Extra).Count -eq 0) {
        Write-Summary ''
        Write-Summary '结论：**一致**'
        exit 0
    }
    exit 1
}

# -Apply
$fixed = 0; $failed = 0
foreach ($l in @($labels)) {
    $r = Invoke-Gh @('label', 'create', $l.Name, '--color', $l.Color, '--description', $l.Description, '--repo', $Repo, '--force')
    if ($null -eq $r) { Write-Host "::error::同步标签失败：$($l.Name)"; $failed++; continue }
    $fixed++
}
Write-Summary ''
Write-Summary "已同步 $fixed 条标签（缺失补建 / 颜色与描述纠偏，幂等）$(if ($failed -gt 0) { "；失败 $failed 条" })"
if (@($diff.Extra).Count -gt 0) {
    Write-Summary ''
    Write-Summary "⚠️ 仓库有 $(@($diff.Extra).Count) 条清单外标签（$(@($diff.Extra) -join '、')）——**不自动删除**：删标签会从所有 issue/PR 上消失，属不可逆动作。请决定登记进 ``.github/labels.json`` 还是手工删除；审计 B14 会持续报出它们。"
}
if ($failed -gt 0) { exit 1 }
exit 0
