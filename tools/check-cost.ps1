# =============================================================================
# check-cost.ps1 — GitHub 计费面门禁（#374，承接 #372 的 3.64 GB 超配额事故）
#
# 为什么需要它：2026-10-07 盘点发现仓库积压 104 个 artifact / 3.64 GB，而私有仓
# GitHub Free 的共享存储额度只有 500 MB —— 超 7 倍；同日账号 Actions 被计费拦截，
# 自 10-04 起所有作业一律「未启动」（annotation: recent account payments have failed）。
#
# 复盘结论是「没有生命周期」，但更根本的一层是：**没有任何门禁看这件事**。
# 原有八道门的扫描面全都不含 CI 自身（本脚本即第九道）：
#   · check-i18n 看 *.cs / *.xaml        · check-registry 看 *.cs / *.md
#   · 解耦 / 接线 / 皮肤耦合只看 *.cs     · check-ui-yaml 看 resources/ui 与 plugins
# 于是 `.github/workflows/**` 与 `.gitattributes` 是**全部门禁的盲区** ——
# 把 retention-days 删掉、或引入 Git LFS，都不会有红灯。本脚本补这个洞。
#
# ⚠️ 能力边界（诚实声明，照 check-ui-yaml.ps1 的规矩写，不要跳过）：
#   这是**词法扫描，不是 YAML 解析**。仓库既定立场是「不要用 PowerShell 写 YAML 解析器」
#   （ADR-0017 §快道）。本脚本按行扫 workflow 文本，能可靠回答「这个 upload-artifact 块里
#   有没有 retention-days」这类**局部**问题，但不理解 YAML 语义（嵌套、锚点、多文档）。
#   因此块边界按**列表项**判定：从 uses: 行往下，遇到下一条 `- ` 列表项即停（YAML 里一步
#   就是一个列表项）。第一版用固定「向下 12 行」，结果被 build.yml 里 9 行注释顶出窗口，
#   对**自己刚改过的文件**误报 —— 误报比漏报危险，门禁被绕过都是从误报开始积累的。
#
# 判据：
#   [1] 每个 upload-artifact 必须**显式**设 retention-days   ← 缺了就继承仓库默认（90 天），
#                                                              release.yml 正是这样白占 90 天
#   [2] retention-days 不得 > 7 天                          ← 单包 36 MB × dev 每日十次合并
#                                                              = 每日 0.4 GB，额度只有 500 MB
#   [3] 不得配置 Git LFS                                    ← 本仓全历史无 LFS，引入即多一个计费面
#   [4] runner 计费面清点（**WARN，不失败**）                ← 私有仓 Windows 按 2 倍计费、Ubuntu 1 倍
#
# -Api 模式：供 audit-flywheel.ps1 的周期审计调用，查**实际占用**并与额度比对。
#   阈值与静态判据同源放在本文件，避免「两处口径各算各的」。
#
# 阳性对照：powershell -ExecutionPolicy Bypass -File tools/check-cost.ps1 -SelfTest
# 退出码：ERROR>0 → 1（WARN 不失败）
# =============================================================================
param([switch]$SelfTest, [switch]$Api)

$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [System.Text.Encoding]::UTF8

$Root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
function Read-Utf8([string]$path) { [System.IO.File]::ReadAllText($path, [System.Text.Encoding]::UTF8) }
function Rel([string]$full) { $full.Substring($Root.Length + 1).Replace('\', '/') }

# ---------- 判据（集中在此，便于评审） ----------
# 保留期上限：仓库的真实约束是额度算术（500 MB ÷ 36 MB ≈ 13 个包），
# 7 天是「明显过量」的判据线，不是精确配额计算——精确值由 build.yml / release.yml
# 各自的注释承载（那里能写清代价与取舍，这里只留一条线）。
$MaxRetentionDays = 7

# 共享存储额度（私有仓 GitHub Free）：artifact 与 cache **合计**计入。
$StorageQuotaMB = 500
$StorageWarnMB  = 400   # 80% 即告警：留出一次合并潮的余量（dev 单日实测 17 次合并）

$RxUploadArtifact = 'uses:\s*actions/upload-artifact'
$RxRetention      = 'retention-days:\s*(\d+)'
$RxRunOn          = '^\s*runs-on:\s*([A-Za-z0-9._-]+)\s*$'
$RxLfs            = 'filter\s*=\s*lfs'

# ---------- [1][2] artifact 保留期 ----------
function Test-ArtifactRetention {
    param(
        [string]$Rel,
        [string[]]$Lines,
        [System.Collections.Generic.List[string]]$Errs
    )
    for ($i = 0; $i -lt $Lines.Count; $i++) {
        if ($Lines[$i] -notmatch $RxUploadArtifact) { continue }
        # 块边界：下一条列表项即下一步（YAML 的 step 就是一个序列项）。
        # 不用固定行数——注释行数会让窗口失效，且失效方向是**误报**。
        $end = $Lines.Count - 1
        for ($j = $i + 1; $j -lt $Lines.Count; $j++) {
            if ($Lines[$j] -match '^\s*-\s') { $end = $j - 1; break }
        }
        $found = $null
        for ($j = $i; $j -le $end; $j++) {
            $m = [regex]::Match($Lines[$j], $RxRetention)
            if ($m.Success) { $found = [int]$m.Groups[1].Value; break }
        }
        if ($null -eq $found) {
            [void]$Errs.Add("$Rel`:$($i + 1) upload-artifact 未设 retention-days —— 会继承仓库默认（90 天），这正是 #372 事故的直接成因")
        } elseif ($found -gt $MaxRetentionDays) {
            [void]$Errs.Add("$Rel`:$($i + 1) retention-days = $found 天，超过上限 $MaxRetentionDays 天（单包 36 MB × dev 每日约十次合并，额度只有 $StorageQuotaMB MB）")
        }
    }
}

# ---------- [3] Git LFS ----------
function Test-NoLfs {
    param(
        [string]$Rel,
        [string]$Text,
        [System.Collections.Generic.List[string]]$Errs
    )
    if ([string]::IsNullOrWhiteSpace($Text)) { return }
    $lines = $Text -split "`r?`n"
    for ($i = 0; $i -lt $lines.Count; $i++) {
        if ($lines[$i] -match $RxLfs) {
            [void]$Errs.Add("$Rel`:$($i + 1) 出现 LFS 规则（filter=lfs）—— 本仓全历史不用 LFS，引入即多一个按存储与流量计费的计费面；确需大文件请先建 issue 讨论")
        }
    }
}

# ---------- [4] runner 计费面清点 ----------
function Get-RunnerCensus {
    param([System.Collections.Generic.List[object]]$Files)
    $rows = @()
    foreach ($f in $Files) {
        $lines = $f.Text -split "`r?`n"
        for ($i = 0; $i -lt $lines.Count; $i++) {
            $m = [regex]::Match($lines[$i], $RxRunOn)
            if ($m.Success) {
                $rows += [pscustomobject]@{ Rel = $f.Rel; Line = $i + 1; Runner = $m.Groups[1].Value }
            }
        }
    }
    return $rows
}

# =============================================================================
# 阳性对照
# =============================================================================
if ($SelfTest) {
    Write-Host '=== 阳性对照（每条规则各必须变红，合法样例必须无误报）==='
    $bad = 0

    function New-Fixture { param($name, $lines, $lfs)
        [pscustomobject]@{ Name = $name; Lines = $lines; Lfs = $lfs }
    }
    # 注意：夹具用**单引号数组**，不插值不转义，可以原样放 YAML 片段。
    $fixtures = @(
        @{ name = 'upload-artifact 缺 retention-days'; lines = @(
              '- name: Upload artifact',
              '  uses: actions/upload-artifact@v7',
              '  with:',
              '    name: pkg',
              '    path: pkg.zip'
          ); expectErr = $true },
        @{ name = 'retention-days 超上限（90 天）'; lines = @(
              '      - uses: actions/upload-artifact@v4',
              '        with:',
              '          name: rel',
              '          retention-days: 90'
          ); expectErr = $true },
        @{ name = 'retention-days 合法（1 天）'; lines = @(
              '      - uses: actions/upload-artifact@v7',
              '        with:',
              '          name: pkg',
              '          retention-days: 1'
          ); expectErr = $false },
        @{ name = 'retention-days 上方压了 9 行注释（本次误报的复现）'; lines = @(
              '      - name: Upload artifact',
              '        uses: actions/upload-artifact@v7',
              '        with:',
              '          name: pkg',
              '          path: pkg.zip',
              '          if-no-files-found: error',
              '          # 注释 1',
              '          # 注释 2',
              '          # 注释 3',
              '          # 注释 4',
              '          # 注释 5',
              '          # 注释 6',
              '          # 注释 7',
              '          # 注释 8',
              '          # 注释 9',
              '          retention-days: 1',
              '      - name: 下一条步骤',
              '        run: echo hi'
          ); expectErr = $false },
        @{ name = '块边界：retention-days 属于下一步骤，不得算到本步骤头上'; lines = @(
              '      - uses: actions/upload-artifact@v7',
              '        with:',
              '          name: a',
              '      - name: other',
              '        uses: actions/upload-artifact@v4',
              '        with:',
              '          retention-days: 1'
          ); expectErr = $true },
        @{ name = '无 upload-artifact 的工作流'; lines = @(
              'jobs:',
              '  build:',
              '    runs-on: windows-latest'
          ); expectErr = $false }
    )

    foreach ($f in $fixtures) {
        $e = New-Object System.Collections.Generic.List[string]
        Test-ArtifactRetention 'fixture.yml' $f.lines $e
        $gotErr = $e.Count -gt 0
        if ($gotErr -eq $f.expectErr) {
            $tag = if ($gotErr) { '红' } else { '绿' }
            Write-Host ("  [$tag] {0}" -f $f.name) -ForegroundColor Green
        } else {
            Write-Host ("  [漏] {0} —— 期望 {1}，实得 {2}" -f $f.name, $f.expectErr, $gotErr) -ForegroundColor Red
            $bad++
        }
    }

    # LFS 夹具
    $lfsCases = @(
        @{ name = '未配置 LFS'; text = "*.png text`n*.cs text eol=crlf"; expectErr = $false },
        @{ name = '配置了 LFS'; text = "*.psd filter=lfs diff=lfs merge=lfs -text"; expectErr = $true }
    )
    foreach ($c in $lfsCases) {
        $e = New-Object System.Collections.Generic.List[string]
        Test-NoLfs '.gitattributes' $c.text $e
        $gotErr = $e.Count -gt 0
        if ($gotErr -eq $c.expectErr) {
            $tag = if ($gotErr) { '红' } else { '绿' }
            Write-Host ("  [$tag] {0}" -f $c.name) -ForegroundColor Green
        } else {
            Write-Host ("  [漏] {0} —— 期望 {1}，实得 {2}" -f $c.name, $c.expectErr, $gotErr) -ForegroundColor Red
            $bad++
        }
    }

    # runner 清点夹具：必须数出 3 条且标签正确（防"看着有输出其实数错"）
    $censusFiles = New-Object System.Collections.Generic.List[object]
    $censusFiles.Add([pscustomobject]@{ Rel = 'fixture.yml'; Text = "jobs:`n  a:`n    runs-on: windows-latest`n  b:`n    runs-on: ubuntu-latest`n  c:`n    runs-on: windows-latest" })
    $rows = Get-RunnerCensus $censusFiles
    if ($rows.Count -eq 3 -and ($rows | Where-Object { $_.Runner -eq 'windows-latest' }).Count -eq 2) {
        Write-Host '  [绿] runner 清点（3 条 / windows-latest 2 条）' -ForegroundColor Green
    } else {
        Write-Host ("  [漏] runner 清点错误：实得 {0} 条" -f $rows.Count) -ForegroundColor Red
        $bad++
    }

    if ($bad -gt 0) { Write-Host "阳性对照失败：$bad 项" -ForegroundColor Red; exit 1 }
    Write-Host '阳性对照通过（所有夹具如期变红，合法样例无误报）' -ForegroundColor Green
    exit 0
}

# =============================================================================
# -Api 模式：实际占用（供 audit-flywheel.ps1 的周期审计调用）
# =============================================================================
if ($Api) {
    $repo = $env:GITHUB_REPOSITORY
    if ([string]::IsNullOrWhiteSpace($repo)) { $repo = 'gozhhu/sidedesk-win' }
    Write-Host "=== [Api] 实际占用清点（$repo）==="

    $errs = New-Object System.Collections.Generic.List[string]

    # 分页取全：单页上限 100，而积压时条数远超此数（#372 实测 104 个）
    function Get-Artifacts {
        $all = @()
        for ($p = 1; $p -le 20; $p++) {
            # 刻意不用 jq 字符串插值（'.artifacts[] | "\(.x)"'）：PowerShell 5.1 把内嵌双引号
            # 传给原生命令时会弄坏整条表达式（实测 "failed to parse jq expression"）。
            # 纯字段路径没这个坑，gh 会把每个值单独打一行。
            $chunk = gh api "repos/$repo/actions/artifacts?per_page=100&page=$p" --jq '.artifacts[].size_in_bytes' 2>$null
            if (-not $chunk) { break }
            $all += @($chunk)
            if (@($chunk).Count -lt 100) { break }
        }
        return $all
    }

    $artSizes = @(Get-Artifacts)
    $artMB = 0
    foreach ($s in $artSizes) { $artMB += [long]$s }
    $artMB = [math]::Round($artMB / 1MB, 1)

    $cacheSizes = @(gh api "repos/$repo/actions/caches" --jq '.actions_caches[].size_in_bytes' 2>$null)
    $cacheMB = 0
    foreach ($s in $cacheSizes) { $cacheMB += [long]$s }
    $cacheMB = [math]::Round($cacheMB / 1MB, 1)

    $runs = gh api "repos/$repo/actions/runs?per_page=1" --jq '.total_count' 2>$null

    $totalMB = [math]::Round($artMB + $cacheMB, 1)
    Write-Host ("    artifact {0} 个 / {1} MB" -f $artSizes.Count, $artMB)
    Write-Host ("    cache    {0} 个 / {1} MB" -f $cacheSizes.Count, $cacheMB)
    Write-Host ("    合计     {0} MB（额度 {1} MB）" -f $totalMB, $StorageQuotaMB)
    Write-Host ("    运行历史 {0} 次" -f $runs)

    if ($totalMB -gt $StorageWarnMB) {
        [void]$errs.Add("Actions 存储占用 $totalMB MB，已达额度 $StorageQuotaMB MB 的 $([math]::Round(100 * $totalMB / $StorageQuotaMB))%（告警线 $StorageWarnMB MB）——超额度会直接产生费用并在极端情况下冻结全部作业（#372）")
    }

    Write-Host ''
    Write-Host '=== 问题摘要 ==='
    Write-Host ("    ERROR: {0}" -f $errs.Count)
    foreach ($e in $errs) { Write-Host ("    - " + $e) -ForegroundColor Red }
    if ($errs.Count -gt 0) { exit 1 }
    exit 0
}

# =============================================================================
# 主流程
# =============================================================================
$errors = New-Object System.Collections.Generic.List[string]
$warns  = New-Object System.Collections.Generic.List[string]

$wfDir = Join-Path $Root '.github\workflows'
$wfFiles = New-Object System.Collections.Generic.List[object]
foreach ($f in (Get-ChildItem -Path $wfDir -Include '*.yml', '*.yaml' -File -Recurse)) {
    $wfFiles.Add([pscustomobject]@{ Rel = Rel $f.FullName; Text = (Read-Utf8 $f.FullName) })
}

Write-Host ("[1/2] 计费判据（{0} 个工作流）..." -f $wfFiles.Count)

# [1][2] + [3]（workflow 文本里也不该出现 LFS 过滤器）
foreach ($f in $wfFiles) {
    $lines = $f.Text -split "`r?`n"
    Test-ArtifactRetention $f.Rel $lines $errors
    Test-NoLfs $f.Rel $f.Text $errors
}

# [3] .gitattributes（唯一合法的 LFS 落点）
$gaPath = Join-Path $Root '.gitattributes'
if (Test-Path $gaPath) {
    Test-NoLfs '.gitattributes' (Read-Utf8 $gaPath) $errors
} else {
    Write-Host '    .gitattributes 不存在 —— 无 LFS 规则（正常）'
}

# [4] runner 计费面清点：**报告不失败**。
# 理由：Windows runner 是当前 Build/CI/audit/release 的既定选择（自托管节点出口失效时
# 的唯一退路，见 build.yml 的临时切换注释），把它变成硬门禁会逼着人在红灯下绕过门禁。
# 这里只保证「2 倍计费的面有多大」始终可见，供周期审计与评审判断。
$census = Get-RunnerCensus $wfFiles
$winCount = @($census | Where-Object { $_.Runner -like 'windows*' }).Count
$uCount   = @($census | Where-Object { $_.Runner -like 'ubuntu*' }).Count
$selfHost = @($census | Where-Object { $_.Runner -notlike 'windows*' -and $_.Runner -notlike 'ubuntu*' -and $_.Runner -notlike 'macos*' }).Count

Write-Host ''
Write-Host '[2/2] runner 计费面（私有仓：Windows 2 倍 / Ubuntu 1 倍 / 自托管 免费）'
Write-Host ("    Windows 托管 {0} 个作业  ≈ {1} 分钟当量" -f $winCount, ($winCount * 2))
Write-Host ("    Ubuntu  托管 {0} 个作业" -f $uCount)
Write-Host ("    自托管       {0} 个作业" -f $selfHost)
if ($winCount -gt 0) {
    [void]$warns.Add("有 $winCount 个作业跑在 windows-latest（私有仓按 2 倍计费）。自托管 runner 免费，是分钟数的主要出路（切回需唯一标签 = 仓库 admin）")
}
foreach ($r in $census) {
    if ($r.Runner -like 'windows*') { Write-Host ("      {0}:{1}  {2}" -f $r.Rel, $r.Line, $r.Runner) -ForegroundColor DarkGray }
}

Write-Host ''
Write-Host '=== 问题摘要 ==='
Write-Host ("    ERROR: {0}" -f $errors.Count)
foreach ($e in $errors) { Write-Host ("    - " + $e) -ForegroundColor Red }
Write-Host ("    WARN:  {0}" -f $warns.Count)
foreach ($w in $warns) { Write-Host ("    - " + $w) -ForegroundColor Yellow }

if ($errors.Count -gt 0) { exit 1 }
exit 0
