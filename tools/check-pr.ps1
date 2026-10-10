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

# 取材走 GitHub REST（#568）：本脚本原先经 tools/gh-invoke.ps1 调 gh CLI，只要
# win-ci 池里有节点没装 gh 二进制，落在它上面的 gates 就必红（DKY 实测），而该
# 步骤只在 PR 事件触发、dev 自身不跑，表现为作者无法自查的随机红灯。改用
# ci.yml 传入的 GH_TOKEN 直连 REST，脱离对节点预装工具的依赖。
#
# 注：gates 跑在 Windows PowerShell 5.1 上，默认安全协议可能过旧，需显式开 TLS 1.2。

if ($PrNumber -le 0) { Write-Host "非 PR 事件，跳过"; exit 0 }

$Repo = $env:GITHUB_REPOSITORY
if (-not $Repo) { Write-Host "非 CI 环境，跳过"; exit 0 }

$errors = New-Object System.Collections.Generic.List[string]

# ---------------------------------------------------------------------------
# REST 取材（#568）：不依赖 gh CLI 二进制
try { [Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12 } catch { }
$ApiBase = "https://api.github.com/repos/$Repo"
$ApiHeaders = @{
    Authorization          = "Bearer $env:GH_TOKEN"
    Accept                 = 'application/vnd.github+json'
    'X-GitHub-Api-Version' = '2022-11-28'
}

# 单次 GET，三次退避重试（2s/4s）；全失败返回 $null，由调用方决定红灯还是跳过
# ——契约与旧的 Invoke-Gh 一致（#484：出口秒级抖动一次即红属可吸收瞬态）。
function Invoke-Api {
    param([Parameter(Mandatory = $true)][string]$Path, [int]$Attempts = 3)
    for ($i = 1; $i -le $Attempts; $i++) {
        try {
            return Invoke-RestMethod -Uri "$ApiBase$Path" -Headers $ApiHeaders -Method Get -TimeoutSec 30
        } catch {
            if ($i -ge $Attempts) { return $null }
            Write-Host "    [api 重试 $i/$Attempts] $Path 失败：$($_.Exception.Message) —— $(2 * $i)s 后重试"
            Start-Sleep -Seconds (2 * $i)
        }
    }
    return $null
}

# 分页取全（每页 100，短页即末页）。任一分页失败返回 $null——宁可红灯，不静默截断。
function Invoke-ApiPaged {
    param([Parameter(Mandatory = $true)][string]$Path)
    $all = @()
    for ($page = 1; ; $page++) {
        $sep = if ($Path.Contains('?')) { '&' } else { '?' }
        $r = Invoke-Api "$Path${sep}per_page=100&page=$page"
        if ($null -eq $r) { return $null }
        $batch = @($r)
        $all += $batch
        if ($batch.Count -lt 100) { return $all }
    }
}

# ---------------------------------------------------------------------------
Write-Host "[1/4] PR 正文 issue 关联检查 ..."
$pr = Invoke-Api "/pulls/$PrNumber"
if ($null -eq $pr) { Write-Host '::error::读取 PR 正文失败（REST 三次重试后仍失败）——网络问题而非 PR 内容问题'; exit 1 }
$body = [string]$pr.body
$hasKeyword = $body -match '(?i)(fixes|closes|resolves|关联)\s+#\d+'
if (-not $hasKeyword) {
    $errors.Add("[PR正文] 缺少 issue 关联关键字（fixes/closes/关联 #N）——每个 PR 必须至少关联一个 issue（异步规范）")
} else {
    $kwCount = ([regex]::Matches($body, '(?i)(fixes|closes|resolves|关联)\s+#\d+')).Count
    Write-Host "    找到 $kwCount 个关联关键字"
}

# ---------------------------------------------------------------------------
Write-Host "[2/4] Framework 变更须有 ADR ..."
$filesRaw = Invoke-ApiPaged "/pulls/$PrNumber/files"
if ($null -eq $filesRaw) { Write-Host '::error::读取 PR 文件清单失败（REST 三次重试后仍失败）'; exit 1 }
$files = @($filesRaw | ForEach-Object { [string]$_.filename })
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
$commitsRaw = Invoke-ApiPaged "/pulls/$PrNumber/commits"
if ($null -eq $commitsRaw) { Write-Host '::error::读取 PR commit 清单失败（REST 三次重试后仍失败）'; exit 1 }
$commitMsgs = @($commitsRaw | ForEach-Object { [string]$_.commit.message })
# #548 的显式告警保留：有提交却提取不到任何 message = 取材契约失效，拒绝静默通过。
# （REST 的 commit.message 是稳定契约，此处告警用于将来字段真被改动时能立刻暴露。）
if (@($commitsRaw).Count -gt 0 -and @($commitMsgs | Where-Object { -not [string]::IsNullOrWhiteSpace($_) }).Count -eq 0) {
    Write-Host '::error::PR 有提交但未提取到任何 commit message——取材字段可能又失效（见 #548），拒绝静默通过'
    exit 1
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
