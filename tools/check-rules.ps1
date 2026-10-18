# =============================================================================
# check-rules.ps1 — 规范 ↔ CI 门禁一致性门禁（#570）
#
# 为什么需要它：规范散在 AGENTS.md 红线 / docs/*.md / ADR 里，门禁散在
# tools/check-*.ps1。两边此前没有任何机械联系——新增规范没人提醒配门禁，
# 新增门禁没人提醒登记，某条规范长期没有执行方式也无处记录。本门禁焊上这条缝。
#
# 校验（双向 + 完整性）：
#   [1/6] id 唯一性
#   [2/6] 完整性：enforcement 为空却未写 humanReason
#   [3/6] 正查：enforcement 指向的脚本真实存在
#   [4/6] 反查：tools/ 下每个 check-*.ps1 都已登记（防「造了门禁没人知道」）
#   [5/6] 交叉：run-gates $GateCatalog 里的脚本都已登记，且与 /test 技能清单集合相等
#         （防「接线了但没进规范」；#683——旧判据钉的 ci.yml 已在 #611 删除）
#   [6/6] 审计编号不外泄：docs/ 不得复述 audit-flywheel.ps1 的 `# B<N>` 检查项编号
#         （复述即第二份拷贝，#702 实测漂过 6 组，#683 同病）
#
# 全部是文件/路径/字段的存在性判定，不含语义判断——误报代价为零，
# 这也是它能进 gates 而不会变成噪音的原因。
#
# 用法：powershell -ExecutionPolicy Bypass -File tools/check-rules.ps1
#       -SelfTest：只跑判据自身的证伪用例（纯函数、不联网、不扫仓库）
# =============================================================================

param([switch]$SelfTest)

$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [System.Text.Encoding]::UTF8

$Root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$RulesPath = Join-Path $PSScriptRoot 'rules.json'
$CatalogPath = Join-Path $Root 'tools/run-gates.ps1'   # 门禁清单唯一出处（#683：旧判据钉的 ci.yml 已在 #611 删除）

$errors = New-Object System.Collections.Generic.List[string]

function Read-Utf8([string]$path) { [System.IO.File]::ReadAllText($path, [System.Text.Encoding]::UTF8) }
function Rel([string]$full) { $full.Substring($Root.Length + 1).Replace('\', '/') }

# --- [6/6] 判据的判定函数（纯函数，供 -SelfTest 证伪） ---
# docs 不得复述 audit-flywheel.ps1 的 `# B<N>` 检查项编号：编号是脚本的实现标识，
# 复述进文档就是第二份拷贝，会随脚本增删检查项而漂移（#702 实测漂过 6 组，#683 同病）。
# 判得了：文档里是否出现 `B<数字>` 形式的编号（含表格编号列与散落引用）。
# 判不了：语义描述（如「分支生命周期检查」）与脚本注释措辞是否一致——那是描述性文字，
#         漂移不会把读者指到错误的检查项，故不设判据。
function Test-AuditIdLeak([string]$text) {
    # 返回 List 对象本身（不用逗号包装）——包装会让空结果在 @() 下 Count 失真
    $hits = New-Object System.Collections.Generic.List[string]
    foreach ($line in ($text -split "`r?`n")) {
        foreach ($m in [regex]::Matches($line, '\bB\d{1,2}\b')) { [void]$hits.Add($m.Value) }
    }
    return $hits
}
function Test-IsMachineCodeDoc([string]$rel) {
    # 48 B8 是 x86 `mov rax, imm64` 的机器码前缀，不是审计编号
    return $rel -match 'wechat-voice-pipeline\.md$'
}

if ($SelfTest) {
    Write-Host '=== check-rules -SelfTest（[6/6] 审计编号不外泄）==='
    $fail = 0
    $cases = @(
        @{ Name = '散落引用命中'; Text = '周期审计 B8 列出'; Want = @('B8') },
        @{ Name = '组合编号各命中一次'; Text = 'B1/B2 的 finding'; Want = @('B1', 'B2') },
        @{ Name = '语义名不命中'; Text = '审计的分支生命周期检查列出'; Want = @() },
        @{ Name = '占位编号 B2x 不命中（x 使 B2 非独立词）'; Text = '做成一个新判据（B2x）'; Want = @() },
        @{ Name = '分组名 B 组不命中（无数字）'; Text = 'audit-flywheel.ps1 B 组，group B'; Want = @() },
        @{ Name = '表格编号列命中'; Text = '| B7 | stale PR | 开放超 14 天 |'; Want = @('B7') }
    )
    foreach ($c in $cases) {
        $got = Test-AuditIdLeak $c.Text
        $want = @($c.Want)
        # Compare-Object 对空集合会抛错，两侧任一为空时只比计数
        $ok = ($got.Count -eq $want.Count)
        if ($ok -and $want.Count -gt 0) {
            $ok = (@(Compare-Object @($got) $want -SyncWindow 0).Count -eq 0)
        }
        if ($ok) {
            Write-Host ("    [PASS] {0} → [{1}]" -f $c.Name, ($got -join ','))
        } else {
            $fail++
            Write-Host ("    [FAIL] {0} → 实得 [{1}]，期望 [{2}]" -f $c.Name, ($got -join ','), ($want -join ','))
        }
    }
    if ((Test-IsMachineCodeDoc 'docs/wechat-voice-pipeline.md') -and
        -not (Test-IsMachineCodeDoc 'docs/workflow.md')) {
        Write-Host '    [PASS] 机器码文件白名单：wechat-voice-pipeline.md 跳过，workflow.md 不跳过'
    } else {
        $fail++
        Write-Host '    [FAIL] 机器码文件白名单判定不符预期'
    }
    if ($fail -gt 0) { Write-Host "::error::SelfTest 失败 $fail 例"; exit 1 }
    Write-Host '    SelfTest 全绿'
    exit 0
}

Write-Host '=== check-rules ==='

if (-not (Test-Path $RulesPath)) { Write-Host "::error::找不到规范登记表：$RulesPath"; exit 1 }
$doc = (Read-Utf8 $RulesPath) | ConvertFrom-Json
$rules = @($doc.rules)
if ($rules.Count -eq 0) { Write-Host '::error::登记表为空——至少应覆盖现存门禁'; exit 1 }

# ---------------------------------------------------------------------------
Write-Host '[1/6] id 唯一性 ...'
$seen = New-Object 'System.Collections.Generic.HashSet[string]'
foreach ($r in $rules) {
    if ([string]::IsNullOrWhiteSpace([string]$r.id)) { $errors.Add('[登记表] 有规则缺 id 字段'); continue }
    if (-not $seen.Add([string]$r.id)) { $errors.Add("[登记表] id 重复：$($r.id)") }
}
Write-Host ("    {0} 条规则，id 唯一 {1} 条" -f $rules.Count, $seen.Count)

# ---------------------------------------------------------------------------
Write-Host '[2/6] 完整性：enforcement 为空须写明 humanReason ...'
$humanCount = 0
foreach ($r in $rules) {
    $enf = @($r.enforcement | Where-Object { $_ })
    if ($enf.Count -eq 0) {
        if ([string]::IsNullOrWhiteSpace([string]$r.humanReason)) {
            $errors.Add("[登记表] $($r.id) 既无 enforcement 也未写 humanReason——每条规范都要有执行方式：配门禁，或显式说明为何只能人工兜底")
        } else { $humanCount++ }
    }
}
Write-Host "    $humanCount 条标记为人工兜底"

# ---------------------------------------------------------------------------
Write-Host '[3/6] 正查：enforcement 指向的脚本存在 ...'
$registered = New-Object 'System.Collections.Generic.HashSet[string]'
foreach ($r in $rules) {
    foreach ($e in @($r.enforcement | Where-Object { $_ })) {
        $p = [string]$e
        if (-not $registered.Add($p)) { continue }   # 同一脚本被多条规则引用是正常的
        if (-not (Test-Path (Join-Path $Root ($p -replace '/', '\')))) {
            $errors.Add("[登记表] $($r.id) 的 enforcement 指向不存在的脚本：$p")
        }
    }
}
Write-Host "    登记门禁脚本 $($registered.Count) 个"

# ---------------------------------------------------------------------------
Write-Host '[4/6] 反查：tools/ 下每个 check-*.ps1 都已登记 ...'
$scripts = @(Get-ChildItem -Path (Join-Path $Root 'tools') -Recurse -Include 'check-*.ps1' |
    Where-Object { $_.FullName -notmatch '[\\/](bin|obj)[\\/]' } |
    ForEach-Object { Rel $_.FullName })
$unregistered = @($scripts | Where-Object { -not $registered.Contains($_) })
foreach ($u in $unregistered) {
    $errors.Add("[登记表] $u 是门禁脚本但未登记——新增门禁必须同步登记 tools/rules.json，并写清它执行哪条规范")
}
Write-Host "    检出 $($scripts.Count) 个 check-*.ps1，未登记 $($unregistered.Count) 个"

# ---------------------------------------------------------------------------
Write-Host '[5/6] 交叉：run-gates $GateCatalog 与 /test 技能清单 均已登记且互相一致 ...'
# 门禁清单在仓库里有多份拷贝（run-gates.ps1 $GateCatalog / .claude/commands/test.md / 各文档），历史
# 证明它们会各自漂移——2026-10-10 实测 CONTRIBUTING.md 与 test.md 都停在「九道」，
# 且漏了 check-silent-catch（它当时已是第十道）。此处把能机械比对的**两份**钉死：
# $GateCatalog（清单唯一出处）与 /test 技能的脚本清单，二者须集合相等，否则「本地等价命令」
# 已经不等价于 CI —— 这正是「提交前跑 /test 全绿、CI 却红」的成因之一。
$TestSkillPath = Join-Path $Root '.claude/commands/test.md'
# 只取**第一个**代码块：/test 技能里后面还有一个「可选：回收残留进程」的块，那是
# 工具脚本而非门禁，一并算进来会造出假差异（首次实现就踩了，见下方 [5/5] 输出）。
function Get-GateList([string]$path, [string]$pattern) {
    $out = New-Object System.Collections.Generic.List[string]
    $inFence = $false
    foreach ($line in ((Read-Utf8 $path) -split "`n")) {
        if ($line -match '^\s*```') {
            if ($inFence) { break }
            $inFence = $true
            continue
        }
        if (-not $inFence) { continue }
        $m = [regex]::Match($line, $pattern)
        if ($m.Success) { [void]$out.Add($m.Groups[1].Value) }
    }
    return , $out
}
if (-not (Test-Path $CatalogPath)) {
    $errors.Add("[清单] 找不到 $CatalogPath —— 门禁清单唯一出处缺失")
} else {
    $gates = New-Object System.Collections.Generic.List[string]
    $inArray = $false
    foreach ($line in ((Read-Utf8 $CatalogPath) -split "`n")) {
        if ($line -match '\$GateCatalog\s*=\s*@\(') { $inArray = $true; continue }
        if ($inArray) {
            if ($line -match '^\s*\)') { break }
            $m = [regex]::Match($line, "Script\s*=\s*'([^']+\.ps1)'")
            if ($m.Success) { [void]$gates.Add($m.Groups[1].Value) }
        }
    }
    $notReg = @($gates | Where-Object { -not $registered.Contains($_) })
    foreach ($n in $notReg) {
        $errors.Add("[清单] run-gates $GateCatalog 含 $n，但登记表未收录——门禁接了线却没进规范")
    }
    Write-Host "    $GateCatalog $($gates.Count) 项，未登记 $($notReg.Count) 项"

    if (-not (Test-Path $TestSkillPath)) {
        $errors.Add("[test技能] 找不到 $TestSkillPath —— 它是「本地等价命令」的载体，缺了就没法与 CI 对齐")
    } else {
        $skillGates = Get-GateList $TestSkillPath '-File\s+(tools/[^\s]+\.ps1)'
        $onlyInCi = @($gates | Where-Object { $skillGates -notcontains $_ })
        $onlyInSkill = @($skillGates | Where-Object { $gates -notcontains $_ })
        foreach ($x in $onlyInCi) { $errors.Add("[不一致] $x 在 run-gates $GateCatalog 里，却不在 /test 技能清单——本地等价命令与 CI 不等价") }
        foreach ($x in $onlyInSkill) { $errors.Add("[不一致] $x 在 /test 技能清单里，却不在 run-gates $GateCatalog 里") }
        Write-Host "    /test 技能清单 $($skillGates.Count) 项；差异 $($onlyInCi.Count + $onlyInSkill.Count) 项"
    }
}

# ---------------------------------------------------------------------------
Write-Host '[6/6] 审计编号不外泄：docs/ 不得复述 audit-flywheel.ps1 的 # B<N> ...'
# 编号的唯一出处是脚本注释；文档只写「查什么、阈值多少」，改用语义名指代检查项。
# 自检：powershell -File tools/check-rules.ps1 -SelfTest（纯函数、不联网）
$AuditScript = Join-Path $Root 'tools/audit-flywheel.ps1'
if (-not (Test-Path $AuditScript)) {
    $errors.Add("[审计编号] 找不到 $AuditScript——检查项编号的唯一出处缺失")
} else {
    $leaks = 0
    $docsRoot = Join-Path $Root 'docs'
    foreach ($md in (Get-ChildItem -Path $docsRoot -Recurse -Include '*.md')) {
        $rel = Rel $md.FullName
        if (Test-IsMachineCodeDoc $rel) { continue }
        $hits = Test-AuditIdLeak (Read-Utf8 $md.FullName)
        if ($hits.Count -gt 0) {
            $leaks += $hits.Count
            $sample = (@($hits | Select-Object -Unique) -join ',')
            $errors.Add("[审计编号] $rel 复述 $($hits.Count) 个检查项编号（$sample）——编号只在 tools/audit-flywheel.ps1，文档改用语义名（如「分支生命周期检查」）")
        }
    }
    Write-Host "    docs/ 扫描完成，外泄编号 $leaks 处"
}

# ---------------------------------------------------------------------------
Write-Host ''
Write-Host '=== 问题摘要 ==='
Write-Host ("    ERROR: {0}" -f $errors.Count)
foreach ($e in $errors) { Write-Host "    - $e" }
if ($errors.Count -gt 0) { exit 1 }
Write-Host '    规范 ↔ 门禁双向一致'
