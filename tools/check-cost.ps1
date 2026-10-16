# =============================================================================
# check-cost.ps1 — GitHub 计费面门禁（#374，承接 #372 的 3.64 GB 超配额事故）
#
# 为什么需要它：2026-10-07 盘点发现仓库积压 104 个 artifact / 3.64 GB，而私有仓
# GitHub Free 的共享存储额度只有 500 MB —— 超 7 倍；同日账号 Actions 被计费拦截，
# 自 10-04 起所有作业一律「未启动」（annotation: recent account payments have failed）。
#
# 复盘结论是「没有生命周期」，但更根本的一层是：**没有任何门禁看这件事**。
# 原有八道门的扫描面全都不含 CI 自身（本脚本补的就是这第十道；第九道 check-silent-catch
# 同样不看 .github/）：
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
#   [4] 托管 runner 作业数棘轮（基线 tools/cost-baseline.json）← 只减不增：超基线 ERROR、低于
#                                                              基线 WARN 提示下调。自托管池免费
#                                                              且不受账号计费拦截影响（#372 实证
#                                                              拦截期托管作业全部「未启动」），托管
#                                                              是退路不是默认（#418）
#   [5] 工作流登记：.github/workflows/** 的每个文件路径必须   ← 新开工作流不登记 = 没有回收入口，
#       出现在 docs/workflow.md 映射表                        文档同步与回收判定都断链（#418）
#   [6] 工作流单一职责面（#611 取代 #427 的「同触发器即合并」）：
#       · 总数棘轮（tools/cost-baseline.json maxWorkflows）    ← 只减不增；上调须显式改基线并附 issue 论证
#       · 每个工作流必须有顶层 name: 且**全局唯一**            ← workflow_run 按 name 引用，重名即歧义
#       · workflow_run.workflows 的每一项必须匹配某个 name     ← 改 name 后引用会**静默失效**（本工作流
#                                                              永不触发且没有任何红灯）——这正是本判据的用途
#       ⚠️ 边界（如实写清）：「单一职责」本身机械判不了——"一个 name 说清的粒度"是评审判断，不是正则
#          能定的。本判据只兜住"引用失效"与"数量膨胀"，职责划分靠评审 + 映射表登记（[5]）+ 文档。
#   [8] 工作流文件完整性最低线（#611 解冲突事故）：          ← 冲突标记（<<<<<<< / ======= / >>>>>>>）
#       文件里出现冲突标记 → ERROR                           必然解析失败；GitHub 只会"这个工作流不跑"，
#                                                              PR 上表现为少几条 check（静默，#590 同族）
#       ⚠️ 这不是 YAML 解析（ADR-0017：不用 PowerShell 写 YAML 解析器）——只兜"最低完整性"（实测
#          踩过：解冲突脚本在 prune.yml 留了一行标记，而十道门禁全绿）。真正的语法校验靠本地工具。
#   [7] 步骤解耦（#605）：run: 块里**多命令**而判据只取最后  ← GitHub 判步骤结论只取动作**最后一条**
#       一条的退出码 / 末行 `exit 0` 显式丢弃结论              的退出码 ⇒ 非最后一条的失败被后面的绿
#                                                              掩盖（同一家族 #595/#596）；显式丢弃
#                                                              必须带「# 结论丢弃: <理由>」豁免标记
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
# runs-on 有两种写法：单标签（ubuntu-latest）与列表（[self-hosted, Windows, win-ci]，#416 起
# 自托管的既定写法）。捕获整行原始值，分类交给 Get-RunnerClass——第一版只认单标签，
# 自托管计数恒 0，棘轮若建在那个数上会把 0 当真值。
$RxRunOn          = '^\s*runs-on:\s*(.+?)\s*$'
$RxLfs            = 'filter\s*=\s*lfs'

# ---------- [7] 步骤解耦（#605） ----------
# 「哪一行是命令调用」用**首 token 白名单** + 排除法判定，不是 PowerShell 解析器（同 §能力边界）。
# 两条判据：
#   [7a] 同一 run: 块内 ≥2 条**有副作用**的命令调用，且前一条之后（到下一条之前）没有
#        $LASTEXITCODE 判定 ⇒ 它的失败会被后面的绿掩盖（GitHub 只取动作最后一条的退出码）。
#   [7b] run: 块末行是 `exit 0` 而块内还有命令调用 ⇒ 结论被显式丢弃、步骤永远绿（哑绿）。
#        有意为之必须写豁免标记「# 结论丢弃: <理由>」（比照 check-silent-catch 的「// 静默: <理由>」）——
#        静默的例外 = 下次会被当 bug 修掉，或者真出问题时没人看得见。
# 排除法（宁可窄也不宽——误报会逼人写豁免，而豁免一多这条判据就死了）：赋值行（`$x = ...` 取的是
# **输出**不是退出码）、控制流/`}`/`[`起始行、cmdlet 调用（Write-Host/Add-Content 等失败不设退出码）。
# 实测对当前树零误报（6 个 workflow 全扫），只命中两处真问题：#605。
$RxRunBlock       = '^(\s*)run:\s*\|\s*$'
$RxControlFlow    = '^(foreach|if|else|elseif|try|catch|finally|while|for|function|param|switch|return|break|continue|exit|throw)\b'
$RxCmdTool        = '^(dotnet|npm|npx|node|gh|git|vpk|python3?|powershell|pwsh|msbuild|tar|robocopy)\b'
$RxCmdPath        = '^[A-Za-z0-9_\-\.]+[\\/][^\s]*\.(ps1|psm1|cmd|bat|exe|sh)\b'
$RxDiscardMarker  = '结论丢弃\s*[:：]'   # 豁免标记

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

# ---------- [4] runner 计费面：清点 + 分类 + 棘轮 ----------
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

function Get-RunnerClass {
    # GitHub 保留标签 self-hosted 即自托管池（免费）；windows*/ubuntu*/macos* 是托管计费类；
    # 其余自定义标签（如 win-ci）只能来自自建池，同样免费。三种之外的值按免费类处理
    # （漏报免费不亏钱，把托管误判成免费才亏——宁可保守）。
    param([string]$Runner)
    $tokens = @((($Runner -replace '^\[', '') -replace '\]$', '') -split ',') | ForEach-Object { $_.Trim() }
    if ($tokens -contains 'self-hosted') { return 'self' }
    foreach ($t in $tokens) {
        if ($t -match '^(windows|ubuntu|macos)-') { return 'hosted' }
    }
    return 'self'
}

function Test-HostedRatchet {
    param(
        [object[]]$HostedRows,
        [int]$Baseline,
        [System.Collections.Generic.List[string]]$Errs,
        [System.Collections.Generic.List[string]]$Warns
    )
    if ($Baseline -lt 0) { return }   # 基线文件缺失/损坏已另行报错
    if ($HostedRows.Count -gt $Baseline) {
        [void]$Errs.Add(("托管 runner 作业 {0} 个，超过基线 {1} 个（tools/cost-baseline.json）——私有仓托管按分钟计费（Windows 2 倍）且受账号计费拦截影响；自托管池免费。迁移参照 docs/workflow.md 工作流生命周期节；确需新增托管作业须显式上调基线并附 issue 论证（#418）" -f $HostedRows.Count, $Baseline))
        foreach ($r in $HostedRows) {
            [void]$Errs.Add(("    {0}:{1}  {2}" -f $r.Rel, $r.Line, $r.Runner))
        }
    } elseif ($HostedRows.Count -lt $Baseline) {
        [void]$Warns.Add(("托管作业已降到 {0} 个（基线 {1}）——请把 tools/cost-baseline.json 的 hostedJobs 下调到 {0}，棘轮只收紧不回弹（#418）" -f $HostedRows.Count, $Baseline))
    }
}

# ---------- [5] 工作流登记 ----------
function Test-WorkflowRegistered {
    param(
        [object[]]$WfFiles,
        [string]$DocText,
        [System.Collections.Generic.List[string]]$Errs
    )
    foreach ($f in $WfFiles) {
        if ($DocText -notmatch [regex]::Escape($f.Rel)) {
            [void]$Errs.Add(("{0} 未登记 docs/workflow.md 映射表——新开工作流必须同步登记（文档联动与回收判定都以该表为入口，#418）" -f $f.Rel))
        }
    }
}

# ---------- [6] 工作流单一职责面（#611） ----------
function Get-WorkflowName {
    # 取工作流顶层 name:（取不到返回空串）
    param([string]$Text)
    foreach ($line in ($Text -split "`r?`n")) {
        if ($line -match '^name:\s*(.+?)\s*$') { return $Matches[1].Trim().Trim("'").Trim('"') }
        if ($line -match '^[a-z_]+:') { break }   # 过了 name 段就不再找
    }
    return ''
}

function Test-WorkflowNameUnique {
    # name 是 workflow_run 的引用键（见下一条），重名即歧义，无名即不可被引用
    param(
        [object[]]$Files,
        [System.Collections.Generic.List[string]]$Errs
    )
    $seen = @{}
    foreach ($f in $Files) {
        $n = Get-WorkflowName $f.Text
        if ([string]::IsNullOrEmpty($n)) {
            [void]$Errs.Add(("{0} 缺顶层 name: —— workflow_run 按 name 引用工作流，无名即无法被引用（#611）" -f $f.Rel))
            continue
        }
        if ($seen.ContainsKey($n)) {
            [void]$Errs.Add(("{0} 与 {1} 的 name 相同（{2}）——重名会让 workflow_run 的引用产生歧义（#611）" -f $f.Rel, $seen[$n], $n))
        } else {
            $seen[$n] = $f.Rel
        }
    }
}

function Test-WorkflowRunReference {
    # workflow_run.workflows 匹配的是工作流的 **name:**（不是文件名）。改 name 即**静默失效**：
    # 被引用的工作流永远不触发，且没有任何红灯——这类"写坏了看不出来"的判据必须由门禁兜住
    # （同 check-pr SelfTest 的存在理由：少一个字符的表现恰好是"今天没有要关的 issue"）。
    param(
        [object[]]$Files,
        [System.Collections.Generic.List[string]]$Errs
    )
    $names = @{}
    foreach ($f in $Files) {
        $n = Get-WorkflowName $f.Text
        if (-not [string]::IsNullOrEmpty($n)) { $names[$n] = $f.Rel }
    }
    foreach ($f in $Files) {
        $lines = $f.Text -split "`r?`n"
        for ($i = 0; $i -lt $lines.Count; $i++) {
            if ($lines[$i] -notmatch '^\s*workflows:\s*\[(.+)\]\s*$') { continue }
            foreach ($raw in ($Matches[1] -split ',')) {
                $ref = $raw.Trim().Trim("'").Trim('"')
                if ([string]::IsNullOrEmpty($ref)) { continue }
                if (-not $names.ContainsKey($ref)) {
                    # 行号先算好再进 -f：`$i + 1` 混在 -f 的参数表里会被数组运算符吃掉，
                    # 表现为「索引超出参数个数」（第一版就这么炸的）。
                    $lineNo = $i + 1
                    $known = ($names.Keys | Sort-Object) -join ' / '
                    [void]$Errs.Add(("{0}:{1} workflow_run 引用了不存在的工作流 name「{2}」——改 name 后引用会静默失效（被引者永不触发、且无红灯）。现有 name：{3}（#611）" -f $f.Rel, $lineNo, $ref, $known))
                }
            }
        }
    }
}

function Test-WorkflowCountRatchet {
    param(
        [int]$Count,
        [int]$Baseline,
        [System.Collections.Generic.List[string]]$Errs,
        [System.Collections.Generic.List[string]]$Warns
    )
    if ($Baseline -lt 0) { return }
    if ($Count -gt $Baseline) {
        [void]$Errs.Add(("工作流总数 {0} 超过基线 {1}（tools/cost-baseline.json maxWorkflows）——工作流越多维护成本越高；新增应出自「单一职责」而非顺手多开一个（#611）" -f $Count, $Baseline))
    } elseif ($Count -lt $Baseline) {
        [void]$Warns.Add(("工作流总数已降到 {0}（基线 {1}）——请把 tools/cost-baseline.json 的 maxWorkflows 下调到 {0}（#611）" -f $Count, $Baseline))
    }
}

# ---------- [7] 步骤解耦（#605） ----------
function Test-ExternalCommand {
    # 这一行是不是「有副作用的命令调用」（失败会设/该设退出码）？取输出式的调用不算：
    # `$x = gh api ...` 关心的是 stdout，它的失败由后面用 $x 的地方自然暴露。
    param([string]$Text)
    $t = $Text.Trim()
    if ([string]::IsNullOrEmpty($t)) { return $false }
    if ($t.StartsWith('#')) { return $false }
    if ($t.StartsWith('$')) { return $false }
    if ($t -match '^[\{\}\)\@]') { return $false }
    if ($t -match $RxControlFlow) { return $false }
    if ($t.StartsWith('&') -or $t.StartsWith('./') -or $t.StartsWith('.\')) { return $true }
    if ($t -match $RxCmdTool) { return $true }
    if ($t -match $RxCmdPath) { return $true }
    return $false
}

function Get-RunBlocks {
    # 抽出每个 `run: |` 块（块体按缩进判定：缩进 ≤ 头部即结束——YAML 块标量的边界）。
    # 返回 @{ Rel; RunLine; Body = @( @{ Line; Text } ) }。
    param([string]$Rel, [string]$Text)
    $lines = $Text -split "`r?`n"
    $blocks = @()
    for ($i = 0; $i -lt $lines.Count; $i++) {
        $m = [regex]::Match($lines[$i], $RxRunBlock)
        if (-not $m.Success) { continue }
        $base = $m.Groups[1].Value.Length
        $body = @()
        for ($j = $i + 1; $j -lt $lines.Count; $j++) {
            $indent = $lines[$j].Length - $lines[$j].TrimStart().Length
            if ($lines[$j].Trim() -ne '' -and $indent -le $base) { break }
            $body += [pscustomobject]@{ Line = $j + 1; Text = $lines[$j].Trim() }
        }
        $blocks += [pscustomobject]@{ Rel = $Rel; RunLine = $i + 1; Body = $body }
    }
    return $blocks
}

function Test-WorkflowFileIntegrity {
    # [8] 冲突标记扫描。为什么值得单列一条判据：#611 解冲突时解冲突脚本在 prune.yml 第 3 行留下
    # 一段 `<<<<<<< HEAD:...` 的文件名片段，**十道门禁全绿**——因为本脚本是词法扫描、其余门禁都不看
    # 工作流，而 GitHub 对坏文件的反应是"这个工作流不跑"：PR 上只是少几条 check（#590 那类静默）。
    # 判据只认 git 写的三种精确形态（列 0 起），**不做 YAML 解析**（ADR-0017 的既定立场）——
    # 脚本里用长等号画横幅之类不会命中。
    param(
        [object[]]$Files,
        [System.Collections.Generic.List[string]]$Errs
    )
    foreach ($f in $Files) {
        $lines = $f.Text -split "`r?`n"
        for ($i = 0; $i -lt $lines.Count; $i++) {
            if ($lines[$i] -match '^(<{7}( |$)|={7}$|>{7}( |$))') {
                # 行号先算好再进 -f：`$i + 1` 混在 -f 的参数表里会被数组运算符吃掉
                # （本文件已经栽过两次，同一个坑）。
                $lineNo = $i + 1
                $marker = $lines[$i].Trim()
                [void]$Errs.Add(("{0}:{1} 含合并冲突标记（{2}）——该文件必然解析失败，GitHub 不会运行这个工作流，PR 上只表现为少几条 check（静默失效）。解冲突后漏删标记即此形态（#611 实测）" -f $f.Rel, $lineNo, $marker))
            }
        }
    }
}

function Test-StepDecoupling {
    param(
        [object[]]$Files,
        [System.Collections.Generic.List[string]]$Errs
    )
    foreach ($f in $Files) {
        foreach ($b in (Get-RunBlocks $f.Rel $f.Text)) {
            $cmds = @($b.Body | Where-Object { Test-ExternalCommand $_.Text })
            if ($cmds.Count -eq 0) { continue }
            # 豁免标记看块体 + 紧邻块头的几行（YAML 注释习惯写在 run: 上方）
            $win = @($b.Body | ForEach-Object { $_.Text })
            $lines = $f.Text -split "`r?`n"
            # 5 行窗口：RunLine 是 1-based 的 run: 行号，上方五行即 [RunLine-6, RunLine-2]。
            # 起点必须 Max(0,...)——夹具文件只有五行，负索引在 PS 里会绕回数组末尾取到别的行。
            $winStart = [Math]::Max(0, $b.RunLine - 6)
            $winEnd = $b.RunLine - 2
            if ($winEnd -ge $winStart -and $winEnd -lt $lines.Count) { $win += @($lines[$winStart..$winEnd]) }
            $marker = ($win -join "`n") -match $RxDiscardMarker

            # [7a] 非最后一条命令必须有退出码判定，否则被后面的绿掩盖
            for ($i = 0; $i -lt $cmds.Count - 1; $i++) {
                $from = $cmds[$i].Line
                $to = $cmds[$i + 1].Line
                $checked = @($b.Body | Where-Object { $_.Line -ge $from -and $_.Line -lt $to -and $_.Text -match 'LASTEXITCODE' }).Count -gt 0
                if (-not $checked) {
                    [void]$Errs.Add(("{0}:{1} 步骤里有多条命令，「{2}」的失败会被后面命令的绿掩盖——GitHub 判步骤结论只取动作**最后一条**的退出码。请按「一步一事」拆成多个步骤（推荐），或在该命令后补 $LASTEXITCODE 判定（#605）" -f $b.Rel, $from, $cmds[$i].Text))
                }
            }

            # [7b] 末行 exit 0 显式丢弃结论 = 哑绿，须豁免标记
            $nonEmpty = @($b.Body | Where-Object { $_.Text -ne '' })
            if ($nonEmpty.Count -gt 0) {
                $last = $nonEmpty[$nonEmpty.Count - 1]
                if ($last.Text -match '^exit\s+0\s*$' -and -not $marker) {
                    [void]$Errs.Add(("{0}:{1} 步骤末行 exit 0 丢弃了前面命令的结论——该步骤永远不会红（哑绿）。有意为之请写显式豁免「# 结论丢弃: <理由>」（比照 check-silent-catch 的「// 静默: <理由>」），否则去掉它让失败显形（#605）" -f $b.Rel, $last.Line))
                }
            }
        }
    }
}

# 只认纯数字行（#711）：`gh api` 失败时（403 权限不足、API 不可达）会把错误 JSON 打进输出流，
# 原样混进尺寸数组，随后 `[long]$s` 转换在 `$ErrorActionPreference = 'Stop'` 下变成终止性错误
# ——而那正好是 audit-flywheel.ps1 的 [Api] 段，一炸就吞掉整份审计报告（findings 与建单全丢）。
# 判据：`^\d{1,18}$` 才算尺寸（18 位封顶，稳在 Int64 内）；其余非空行归 Junk，由调用方报「统计不全」，
# **不得**当成 0 蒙混过关——读不到与确实是 0 必须可区分。
# 纯函数，不碰网络、不碰 env，可直接进阳性对照。
function ConvertTo-SizeBytes {
    param([string[]]$Raw)
    $sizes = New-Object System.Collections.Generic.List[long]
    $junk  = New-Object System.Collections.Generic.List[string]
    foreach ($line in @($Raw)) {
        $t = "$line".Trim()
        if ($t -eq '') { continue }
        if ($t -match '^\d{1,18}$') { [void]$sizes.Add([long]$t); continue }
        [void]$junk.Add($t)
    }
    [pscustomobject]@{ Sizes = $sizes; Junk = $junk }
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

    # runner 清点夹具：必须数出 4 条（含列表形式），防"看着有输出其实数错"
    $censusFiles = New-Object System.Collections.Generic.List[object]
    $censusFiles.Add([pscustomobject]@{ Rel = 'fixture.yml'; Text = "jobs:`n  a:`n    runs-on: windows-latest`n  b:`n    runs-on: ubuntu-latest`n  c:`n    runs-on: windows-latest`n  d:`n    runs-on: [self-hosted, Windows, win-ci]" })
    $rows = Get-RunnerCensus $censusFiles
    # 计数先提变量：Where-Object 单匹配时返回标量，`.Count` 直接接在管道结果上
    # 在 PS5.1 表达式模式里不可靠——旧夹具恰好两个匹配（数组）才一直没炸。
    $nWin  = @($rows | Where-Object { $_.Runner -eq 'windows-latest' }).Count
    $nList = @($rows | Where-Object { $_.Runner -eq '[self-hosted, Windows, win-ci]' }).Count
    if (@($rows).Count -eq 4 -and $nWin -eq 2 -and $nList -eq 1) {
        Write-Host '  [绿] runner 清点（4 条，含列表形式）' -ForegroundColor Green
    } else {
        Write-Host ("  [漏] runner 清点错误：实得 {0} 条 / win {1} / list {2}" -f @($rows).Count, $nWin, $nList) -ForegroundColor Red
        $bad++
    }

    # 分类夹具：列表形式必须归自托管（第一版正则只认单标签，自托管恒 0——
    # 棘轮建在这个数上会把 0 当真值）
    $classCases = @(
        @{ name = '列表 [self-hosted, Windows, win-ci] 归自托管'; runner = '[self-hosted, Windows, win-ci]'; want = 'self' },
        @{ name = 'windows-latest 归托管'; runner = 'windows-latest'; want = 'hosted' },
        @{ name = 'ubuntu-latest 归托管'; runner = 'ubuntu-latest'; want = 'hosted' },
        @{ name = '裸 win-ci（无 self-hosted 令牌）归自托管'; runner = 'win-ci'; want = 'self' },
        @{ name = 'ubuntu-24.04（带版本号）归托管'; runner = 'ubuntu-24.04'; want = 'hosted' }
    )
    foreach ($c in $classCases) {
        $got = Get-RunnerClass $c.runner
        if ($got -eq $c.want) {
            Write-Host ("  [绿] {0}" -f $c.name) -ForegroundColor Green
        } else {
            Write-Host ("  [漏] {0} —— 期望 {1}，实得 {2}" -f $c.name, $c.want, $got) -ForegroundColor Red
            $bad++
        }
    }

    # 棘轮夹具：超基线必须 ERROR、低于基线必须 WARN 而非 ERROR、持平必须两无
    $ratchetRows = @(
        [pscustomobject]@{ Rel = 'a.yml'; Line = 1; Runner = 'windows-latest' },
        [pscustomobject]@{ Rel = 'b.yml'; Line = 2; Runner = 'ubuntu-latest' }
    )
    $e2 = New-Object System.Collections.Generic.List[string]
    $w2 = New-Object System.Collections.Generic.List[string]
    Test-HostedRatchet $ratchetRows 1 $e2 $w2
    # 期望 1 条主 ERROR + 每个超基线作业 1 条明细 = 3
    if ($e2.Count -eq 3 -and $w2.Count -eq 0) {
        Write-Host '  [绿] 棘轮：2 托管 > 基线 1 → ERROR（主检 + 2 明细）' -ForegroundColor Green
    } else {
        Write-Host ("  [漏] 棘轮超基线：期望 3 ERROR，实得 {0} ERROR / {1} WARN" -f $e2.Count, $w2.Count) -ForegroundColor Red
        $bad++
    }
    $e2.Clear(); $w2.Clear()
    Test-HostedRatchet @($ratchetRows[0]) 2 $e2 $w2
    if ($e2.Count -eq 0 -and $w2.Count -eq 1) {
        Write-Host '  [绿] 棘轮：1 托管 < 基线 2 → WARN 提示下调' -ForegroundColor Green
    } else {
        Write-Host ("  [漏] 棘轮低于基线：期望 1 WARN，实得 {0} ERROR / {1} WARN" -f $e2.Count, $w2.Count) -ForegroundColor Red
        $bad++
    }
    $e2.Clear(); $w2.Clear()
    Test-HostedRatchet $ratchetRows 2 $e2 $w2
    if ($e2.Count -eq 0 -and $w2.Count -eq 0) {
        Write-Host '  [绿] 棘轮：2 托管 = 基线 2 → 静默通过' -ForegroundColor Green
    } else {
        Write-Host ("  [漏] 棘轮持平：期望全静默，实得 {0} ERROR / {1} WARN" -f $e2.Count, $w2.Count) -ForegroundColor Red
        $bad++
    }

    # 登记夹具：路径在文档文本中出现才算登记（Escape，路径里的点不当通配符）
    $regCases = @(
        @{ name = '已登记（路径出现在文档中）'; rel = '.github/workflows/notify-pr-clear.yml'; doc = '见 .github/workflows/notify-pr-clear.yml 一行'; wantErr = $false },
        @{ name = '未登记'; rel = '.github/workflows/new-thing.yml'; doc = '文档里没有它'; wantErr = $true },
        @{ name = '前缀相似不算登记（new-thing2 ≠ new-thing）'; rel = '.github/workflows/new-thing.yml'; doc = '登记的是 .github/workflows/new-thing2.yml'; wantErr = $true }
    )
    foreach ($c in $regCases) {
        $e3 = New-Object System.Collections.Generic.List[string]
        Test-WorkflowRegistered @([pscustomobject]@{ Rel = $c.rel }) $c.doc $e3
        $gotErr = $e3.Count -gt 0
        if ($gotErr -eq $c.wantErr) {
            Write-Host ("  [绿] {0}" -f $c.name) -ForegroundColor Green
        } else {
            Write-Host ("  [漏] {0} —— 期望 {1}，实得 {2}" -f $c.name, $c.wantErr, $gotErr) -ForegroundColor Red
            $bad++
        }
    }

    # [6] 工作流总数棘轮夹具
    $e6 = New-Object System.Collections.Generic.List[string]
    $w6 = New-Object System.Collections.Generic.List[string]
    Test-WorkflowCountRatchet 6 5 $e6 $w6
    if ($e6.Count -eq 1 -and $w6.Count -eq 0) { Write-Host '  [绿] 总数棘轮：6 > 基线 5 → ERROR' -ForegroundColor Green }
    else { Write-Host ("  [漏] 总数棘轮超基线：期望 1 ERROR，实得 {0}" -f $e6.Count) -ForegroundColor Red; $bad++ }
    $e6.Clear(); $w6.Clear()
    Test-WorkflowCountRatchet 3 5 $e6 $w6
    if ($e6.Count -eq 0 -and $w6.Count -eq 1) { Write-Host '  [绿] 总数棘轮：3 < 基线 5 → WARN 提示下调' -ForegroundColor Green }
    else { Write-Host ("  [漏] 总数棘轮低于基线：期望 1 WARN，实得 {0}" -f $w6.Count) -ForegroundColor Red; $bad++ }

    # [6] name 唯一 + workflow_run 引用有效性（#611 取代原「同触发器」夹具——那条判据已撤销）
    $nameCases = @(
        @{ name = '[6] 两个工作流同名 → ERROR'; files = @(
              @{ Rel = 'a.yml'; Text = "name: 验证`non:`n  push:" },
              @{ Rel = 'b.yml'; Text = "name: 验证`non:`n  pull_request:" }
          ); wantErr = $true },
        @{ name = '[6] 同名但触发器不同也照样 ERROR（触发器不再参与判据）'; files = @(
              @{ Rel = 'a.yml'; Text = "name: X`non:`n  push:" },
              @{ Rel = 'b.yml'; Text = "name: X`non:`n  schedule:`n    - cron: '0 0 * * *'" }
          ); wantErr = $true },
        @{ name = '[6] 缺顶层 name: → ERROR'; files = @(
              @{ Rel = 'a.yml'; Text = "on:`n  push:" }
          ); wantErr = $true },
        @{ name = '[6] 名称各不相同 → 静默'; files = @(
              @{ Rel = 'a.yml'; Text = "name: 验证`non:`n  push:" },
              @{ Rel = 'b.yml'; Text = "name: 打包`non:`n  pull_request:" }
          ); wantErr = $false },
        @{ name = '[6] workflow_run 引用改坏（name 不存在）→ ERROR'; files = @(
              @{ Rel = 'a.yml'; Text = "name: 验证`non:`n  push:" },
              @{ Rel = 'b.yml'; Text = "name: 回收`non:`n  workflow_run:`n    workflows: [验证, 打包]`n    types: [completed]" }
          ); wantErr = $true },
        @{ name = '[6] workflow_run 引用全部对得上 → 静默'; files = @(
              @{ Rel = 'a.yml'; Text = "name: 验证`non:`n  push:" },
              @{ Rel = 'b.yml'; Text = "name: 打包`non:`n  push:" },
              @{ Rel = 'c.yml'; Text = "name: 回收`non:`n  workflow_run:`n    workflows: [验证, 打包]`n    types: [completed]" }
          ); wantErr = $false }
    )
    foreach ($c in $nameCases) {
        $ef = New-Object System.Collections.Generic.List[string]
        $cf = New-Object System.Collections.Generic.List[object]
        foreach ($fx in $c.files) { $cf.Add([pscustomobject]@{ Rel = $fx.Rel; Text = $fx.Text }) }
        Test-WorkflowNameUnique $cf $ef
        Test-WorkflowRunReference $cf $ef
        if ([bool]($ef.Count -gt 0) -eq $c.wantErr) {
            Write-Host ("  [绿] {0}" -f $c.name) -ForegroundColor Green
        } else {
            Write-Host ("  [漏] {0} —— 期望 ERROR={1}，实得 {2}" -f $c.name, $c.wantErr, $ef.Count) -ForegroundColor Red
            foreach ($m in $ef) { Write-Host ("        - " + $m) -ForegroundColor DarkGray }
            $bad++
        }
    }

    # [7] 步骤解耦夹具。每条判据配一个真阳性 + 一个"合法但形似"的阴性——
    # 只验阳性的话，把排除法写宽（把赋值行也当命令）会全绿却天天误报。
    $stepCases = @(
        @{ name = '[7a] 两条命令、前一条无退出码判定 → ERROR'; lines = @(
              '      - name: sidecar',
              '        run: |',
              '          npm ci',
              '          npm test'
          ); wantErr = 1 },
        @{ name = '[7a] 两条命令、前一条紧跟判定 → 静默'; lines = @(
              '      - name: sidecar',
              '        run: |',
              '          npm ci',
              '          if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }',
              '          npm test',
              '          exit $LASTEXITCODE'
          ); wantErr = 0 },
        @{ name = '[7a] 同一条命令后面缀判定（同行）→ 静默'; lines = @(
              '      - name: build',
              '        run: |',
              '          dotnet build X.slnx; if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }',
              '          git status'
          ); wantErr = 0 },
        @{ name = '[7a] 取输出式调用（$x = gh api ...）不算命令 → 静默'; lines = @(
              '      - name: prune',
              '        run: |',
              '          $before = gh api repos/x/caches --jq ''.total_count''',
              '          $after = gh api repos/x/caches --jq ''.total_count''',
              '          Write-Host "$before $after"'
          ); wantErr = 0 },
        @{ name = '[7a] foreach 里单行调 API 不算命令 → 静默'; lines = @(
              '      - name: prune',
              '        run: |',
              '          foreach ($id in $ids) { gh api -X DELETE "repos/x/caches/$id" }',
              '          Add-Content -Path $env:GITHUB_STEP_SUMMARY -Value "done"'
          ); wantErr = 0 },
        @{ name = '[7b] 末行 exit 0 丢弃结论 → ERROR'; lines = @(
              '      - name: audit',
              '        run: |',
              '          powershell -File tools/audit-flywheel.ps1 -CreateIssue',
              '          exit 0'
          ); wantErr = 1 },
        @{ name = '[7b] 同上但写了豁免标记 → 静默'; lines = @(
              '      # 结论丢弃: 审计脚本 exit 1 表示"有 finding"（正常态），与崩溃同码不可分',
              '      - name: audit',
              '        run: |',
              '          powershell -File tools/audit-flywheel.ps1 -CreateIssue',
              '          exit 0'
          ); wantErr = 0 },
        @{ name = '[7b] exit 0 在 if 分支里（早退）→ 静默'; lines = @(
              '      - name: gate',
              '        run: |',
              '          if ($x) { exit 0 }',
              '          gh api repos/x --jq ''.n'''
          ); wantErr = 0 },
        @{ name = '单命令 + 退出码透传 → 静默'; lines = @(
              '      - name: check',
              '        run: |',
              '          npm run check',
              '          exit $LASTEXITCODE'
          ); wantErr = 0 }
    )
    foreach ($c in $stepCases) {
        $ef = New-Object System.Collections.Generic.List[string]
        Test-StepDecoupling @([pscustomobject]@{ Rel = 'fixture.yml'; Text = ($c.lines -join "`n") }) $ef
        if ($ef.Count -eq $c.wantErr) {
            Write-Host ("  [绿] {0}" -f $c.name) -ForegroundColor Green
        } else {
            Write-Host ("  [漏] {0} —— 期望 {1} ERROR，实得 {2}" -f $c.name, $c.wantErr, $ef.Count) -ForegroundColor Red
            foreach ($m in $ef) { Write-Host ("        - " + $m) -ForegroundColor DarkGray }
            $bad++
        }
    }

    # [8] 冲突标记夹具（#611 实测事故：解冲突脚本在 prune.yml 留了一行标记，而十道门禁全绿）
    $intCases = @(
        @{ name = '[8] <<<<<<< 起始标记 → ERROR'
           text = "name: X`njobs:`n<<<<<<< HEAD`n  a:`n"; wantErr = $true },
        @{ name = '[8] ======= 分隔标记 → ERROR'
           text = "name: X`n=======`n"; wantErr = $true },
        @{ name = '[8] >>>>>>> 结束标记（带文件名后缀）→ ERROR'
           text = "name: X`n>>>>>>> origin/dev:.github/workflows/prune.yml`n"; wantErr = $true },
        @{ name = '[8] 脚本里的长等号横幅不算冲突标记 → 静默'
           text = "name: X`njobs:`n  a:`n    run: |`n      Write-Host '========== 分隔 =========='`n"; wantErr = $false },
        @{ name = '[8] 正常文件 → 静默'
           text = "name: X`njobs:`n  a:`n    runs-on: [self-hosted, Linux]`n"; wantErr = $false }
    )
    foreach ($c in $intCases) {
        $ef8 = New-Object System.Collections.Generic.List[string]
        Test-WorkflowFileIntegrity @([pscustomobject]@{ Rel = 'fixture.yml'; Text = $c.text }) $ef8
        if ([bool]($ef8.Count -gt 0) -eq $c.wantErr) {
            Write-Host ("  [绿] {0}" -f $c.name) -ForegroundColor Green
        } else {
            Write-Host ("  [漏] {0} —— 期望 ERROR={1}，实得 {2}" -f $c.name, $c.wantErr, $ef8.Count) -ForegroundColor Red
            foreach ($m in $ef8) { Write-Host ("        - " + $m) -ForegroundColor DarkGray }
            $bad++
        }
    }

    # [Api] 尺寸行过滤（#711 阳性对照）：403 错误体混进尺寸数组曾在 [long] 转换处炸掉整段审计。
    # 判据两条：数字行照收；非数字行（含 gh 的错误 JSON）归 Junk 且**不得**吞成 0。
    $sizeCases = @(
        @{ name = '[Api] 纯数字尺寸行 → 照收'
           raw = @('1048576', '2048', '0'); wantSizes = 3; wantJunk = 0 },
        @{ name = '[Api] 403 错误 JSON → 全部归 Junk，不崩溃'
           raw = @('{"message":"Resource not accessible by integration","status":"403"}'); wantSizes = 0; wantJunk = 1 },
        @{ name = '[Api] 数字与错误体混杂 → 只收数字，余下计 Junk'
           raw = @('1024', '{"message":"Not Found"}', '4096'); wantSizes = 2; wantJunk = 1 },
        @{ name = '[Api] 空白行与空串 → 一律忽略'
           raw = @('', '   ', "`t", '7'); wantSizes = 1; wantJunk = 0 },
        @{ name = '[Api] 超 Int64 位数的数字串 → 归 Junk（不算尺寸）'
           raw = @('123456789012345678901'); wantSizes = 0; wantJunk = 1 },
        @{ name = '[Api] 带前后空白的数字 → Trim 后照收'
           raw = @('  8192  '); wantSizes = 1; wantJunk = 0 }
    )
    foreach ($c in $sizeCases) {
        $p = ConvertTo-SizeBytes -Raw $c.raw
        $ns = @($p.Sizes).Count
        $nj = @($p.Junk).Count
        if ($ns -eq $c.wantSizes -and $nj -eq $c.wantJunk) {
            Write-Host ("  [绿] {0}" -f $c.name) -ForegroundColor Green
        } else {
            Write-Host ("  [漏] {0} —— 期望 sizes={1}/junk={2}，实得 sizes={3}/junk={4}" -f $c.name, $c.wantSizes, $c.wantJunk, $ns, $nj) -ForegroundColor Red
            $bad++
        }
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

    $artParsed = ConvertTo-SizeBytes -Raw (Get-Artifacts)
    $artMB = 0
    foreach ($s in $artParsed.Sizes) { $artMB += $s }
    $artMB = [math]::Round($artMB / 1MB, 1)

    $cacheParsed = ConvertTo-SizeBytes -Raw (gh api "repos/$repo/actions/caches" --jq '.actions_caches[].size_in_bytes' 2>$null)
    $cacheMB = 0
    foreach ($s in $cacheParsed.Sizes) { $cacheMB += $s }
    $cacheMB = [math]::Round($cacheMB / 1MB, 1)

    # API 读不到 ≠ 占用为 0（#711）：两者都计入 0 MB 会让「清点完成」与「清点失败」不可区分，
    # 而本段存在的理由正是查**跑出来的状态**——静默失败等于没查。
    foreach ($probe in @(
            @{ what = 'artifact 清点'; junk = $artParsed.Junk },
            @{ what = 'cache 清点';    junk = $cacheParsed.Junk })) {
        if (@($probe.junk).Count -eq 0) { continue }
        $head = "$(@($probe.junk)[0])"
        if ($head.Length -gt 80) { $head = $head.Substring(0, 80) + '…' }
        [void]$errs.Add(("{0}未取到数字：{1} 条 API 返回非尺寸内容（首条「{2}」）——多半是 token 缺 actions: read 权限或 API 不可达；本次占用统计不完整，不得当成 0" -f $probe.what, @($probe.junk).Count, $head))
    }

    $runs = gh api "repos/$repo/actions/runs?per_page=1" --jq '.total_count' 2>$null

    $totalMB = [math]::Round($artMB + $cacheMB, 1)
    Write-Host ("    artifact {0} 个 / {1} MB" -f $artParsed.Sizes.Count, $artMB)
    Write-Host ("    cache    {0} 个 / {1} MB" -f $cacheParsed.Sizes.Count, $cacheMB)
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

Write-Host ("[1/6] 计费判据（{0} 个工作流）..." -f $wfFiles.Count)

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

# [4] 托管作业棘轮 + [5] 登记检查。
# 旧版 [4] 只清点不失败，理由是「托管 Windows 是自托管出口失效时的退路」（build.yml 注释）。
# #418 起改棘轮：退路仍然成立，但「有没有增长」必须由门禁回答——只减不增，
# 上调要过评审（显式改基线文件，diff 可见）。
$census = Get-RunnerCensus $wfFiles
$hostedRows = @($census | Where-Object { (Get-RunnerClass $_.Runner) -eq 'hosted' })
$selfCount  = @($census | Where-Object { (Get-RunnerClass $_.Runner) -eq 'self' }).Count

Write-Host ''
Write-Host '[2/6] runner 计费面（私有仓：Windows 2 倍 / Ubuntu 1 倍 / 自托管免费）'
Write-Host ("    托管   {0} 个作业（棘轮基线 tools/cost-baseline.json）" -f $hostedRows.Count)
foreach ($r in $hostedRows) {
    Write-Host ("      {0}:{1}  {2}" -f $r.Rel, $r.Line, $r.Runner) -ForegroundColor DarkGray
}
Write-Host ("    自托管 {0} 个作业" -f $selfCount)

$baselinePath = Join-Path $Root 'tools\cost-baseline.json'
if (Test-Path $baselinePath) {
    try {
        $baseline = [int](ConvertFrom-Json (Read-Utf8 $baselinePath)).hostedJobs
        Test-HostedRatchet $hostedRows $baseline $errors $warns
    } catch {
        [void]$errors.Add("tools/cost-baseline.json 解析失败：$($_.Exception.Message)——棘轮没有可用锚点（#418）")
    }
} else {
    [void]$errors.Add("tools/cost-baseline.json 不存在——托管作业棘轮没有锚点（请新建 { `"hostedJobs`": $($hostedRows.Count) }，#418）")
}

Write-Host ''
Write-Host '[3/6] 工作流登记（docs/workflow.md 映射表）'
Test-WorkflowRegistered $wfFiles (Read-Utf8 (Join-Path $Root 'docs\workflow.md')) $errors

# [6] 工作流总数棘轮 + 同触发器检测
$maxWfBaseline = -1
$baselinePath = Join-Path $Root 'tools\cost-baseline.json'
if (Test-Path $baselinePath) {
    try {
        $bl = ConvertFrom-Json (Read-Utf8 $baselinePath)
        if ($bl.PSObject.Properties['maxWorkflows']) { $maxWfBaseline = [int]$bl.maxWorkflows }
    } catch { }
}
Write-Host ''
Write-Host '[4/6] 工作流单一职责面（name 唯一 / workflow_run 引用有效性 / 总数棘轮）'
Write-Host ("    工作流总数：{0}（基线 maxWorkflows={1}）" -f $wfFiles.Count, $maxWfBaseline)
Test-WorkflowCountRatchet $wfFiles.Count $maxWfBaseline $errors $warns
Test-WorkflowNameUnique $wfFiles $errors
Test-WorkflowRunReference $wfFiles $errors

Write-Host ''
Write-Host '[5/6] 步骤解耦（多命令掩盖失败 / 末行 exit 0 丢弃结论，#605）'
Test-StepDecoupling $wfFiles $errors

Write-Host ''
Write-Host '[6/6] 工作流文件完整性（冲突标记，#611）'
Test-WorkflowFileIntegrity $wfFiles $errors

Write-Host ''
Write-Host '=== 问题摘要 ==='
Write-Host ("    ERROR: {0}" -f $errors.Count)
foreach ($e in $errors) { Write-Host ("    - " + $e) -ForegroundColor Red }
Write-Host ("    WARN:  {0}" -f $warns.Count)
foreach ($w in $warns) { Write-Host ("    - " + $w) -ForegroundColor Yellow }

if ($errors.Count -gt 0) { exit 1 }
exit 0
