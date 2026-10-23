# =============================================================================
# check-selftest.ps1 — 门禁脚本必须自带阳性对照（2026-10-18 立，#769）
#
# 判据：每个门禁脚本（tools/check-*.ps1、tools/i18n/check-*.ps1）必须
#   【A】声明 -SelfTest 开关（param 里有 [switch]$SelfTest）
#   【B】在 -SelfTest 分支里真的跑对照（不是空壳）
#   【C】同时写了阳性与阴性两类对照
#
# 为什么要有这道门禁：
#   「新判据必须带阳性对照」在此之前只靠惯例——run-gates 的 -SelfTest 只会跑已实现的
#   脚本，没有 -SelfTest 的就被静默跳过，于是「判据本身有没有被验证过」零约束。
#
#   2026-10 连续三轮踩到同一个形状（判据写错了，但它自己不会红）：
#     · #760 首版 return ,$list 让整个 List 当单个元素返回 —— 「ADR 中文 1 份」（实际 36）
#     · #760 报错文本变成 List 类型名
#     · #763 if/continue 早退让第二条判据永远看不到样本，只报出第一条
#     · #602 孤儿检测在 Linux 下路径分隔符不归一，恒为「零孤儿」静默全绿
#   共同点：只有「合法输入零报错 + 非法输入必须报错」两条同时在，才能发现。
#   只写阴性对照时，「判据恒返回错误」或「判据恒返回空」都能骗过。
#
# 判据为什么是结构性的而不是「跑一遍看退出码」：
#   run-gates 已经会跑已实现的 -SelfTest（管「已实现的是否通过」）。本门禁补的是
#   「是否实现」这一层——缺失本身要红。两件事不重复，缺任何一层都留有静默口。
#
# 已知边界（有意为之，不是漏）：
#   · 判不了对照写得对不对——源码里有断言，不代表断言的是真阳性。这层只能靠 review。
#   · 判不了覆盖率——10 条判据只给 1 条写对照也算过。
#   · 只看形状不看语义：阳性断言写成恒真也判不出来（要判这个只能执行并注入变异）。
#   · 词法扫描可能误认注释里提到的 -SelfTest——故先剥注释再判（本文件头部就是例子）。
#
# 退出码：存在违规 → 1；否则 0
# 用法：
#   powershell -ExecutionPolicy Bypass -File tools/check-selftest.ps1
#   powershell -ExecutionPolicy Bypass -File tools/check-selftest.ps1 -SelfTest
# =============================================================================
param([switch]$SelfTest)

$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [System.Text.Encoding]::UTF8

$Root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path

function Read-Utf8([string]$path) { [System.IO.File]::ReadAllText($path, [System.Text.Encoding]::UTF8) }

# 词法剥离：块注释与行注释 → 空格（保留换行）。不剥的话，注释里写「-SelfTest 用于…」
# 会被当成「已实现」——本脚本自己的头部注释正是这种形状。
function Remove-Comments([string]$text) {
    $strip = { param($m) ($m.Value -replace '[^\n]', ' ') }
    $noBlock = [regex]::Replace($text, '(?s)<#.*?#>', $strip)
    return [regex]::Replace($noBlock, '(?m)#[^\n]*', '')
}

# 判据（纯函数，供 -SelfTest 直接驱动）：返回该脚本的违规清单。
# 返回数组（不是逗号包装的 List）——#760 / #720 都在这个坑上摔过。
function Get-SelfTestViolations {
    param([string]$Text, [string]$RelPath)

    $out = New-Object System.Collections.Generic.List[string]
    $code = Remove-Comments $Text

    # 【A】声明了 -SelfTest 开关
    $hasSwitch = $code -match '\[switch\]\s*\$SelfTest'
    if (-not $hasSwitch) {
        $out.Add('[A] {0} 没有 -SelfTest 开关 —— 门禁必须自带证伪入口（param 里加 [switch]$SelfTest）' -f $RelPath)
        return $out.ToArray()
    }

    # 定位 -SelfTest 分支起点
    $branchMatch = [regex]::Match($code, '(?s)if\s*\(\s*\$SelfTest\s*\)\s*\{')
    if (-not $branchMatch.Success) {
        $out.Add('[B] {0} 声明了 $SelfTest 却没有分支 —— 开关是空壳' -f $RelPath)
        return $out.ToArray()
    }
    $branch = $code.Substring($branchMatch.Index)

    # 【B】分支里必须真有语句：至少三行以 Write-Host / if / foreach / 断言 / 赋值 开头
    $meaningful = [regex]::Matches($branch, '(?m)^\s*(?:Write-Host|if|foreach|Assert|\$fail|\$bad|\$errors?)')
    if ($meaningful.Count -lt 3) {
        $out.Add('[B] {0} 的 -SelfTest 分支过于单薄（仅 {1} 行有效语句）—— 至少要有断言与汇总' -f $RelPath, $meaningful.Count)
    }

    # 【C】阳性 + 阴性两类对照。
    # 关键词是启发式：判不了语义，只能看有没有成对地写——这正是头部「已知边界」那两条。
    #
    # 词表按**仓内既有写法**归纳，宁宽勿窄：这条判据的价值是「缺失要红」，不是「措辞统一」。
    # 首版只收了「期望 0」「必须被检出」，结果 check-registry（4 条阴性对照，用的是
    # 「期望 1 份 .md」「未被排除」）被判缺阴性——**判据自身的误报**。误报会让整道门禁被
    # 加白名单绕过，比漏报更伤，故此处刻意放宽。
    #   阳性 = 合法输入必须**零报错 / 结果符合预期**（不只看「期望 0」，也收「期望 N 份」）
    #   阴性 = 非法输入必须**被检出 / 被排除**（收「未被排除」「静默」「漏」等否定式）
    $posHits = [regex]::Matches($branch, '阳性|零误报|不应报错|不违规|期望|合法|必须零|合规|应命中|应通过')
    $negHits = [regex]::Matches($branch, '阴性|必须被检出|应被检出|违规|FAIL|失败|漏|未被排除|静默')
    if ($posHits.Count -eq 0) {
        $out.Add('[C] {0} 缺**阳性**对照 —— 合法输入必须零报错这一向没写，判据可能恒返回错误' -f $RelPath)
    }
    if ($negHits.Count -eq 0) {
        $out.Add('[C] {0} 缺**阴性**对照 —— 非法输入必须被检出这一向没写，判据可能恒返回空' -f $RelPath)
    }
    return $out.ToArray()
}

# 扫描面：tools/check-*.ps1 与 tools/i18n/check-*.ps1。
# 含 check-pr（只在 PR 事件跑）——它同样是判据、同样会写错、同样需要证伪入口。
function Get-GateScripts([string]$root) {
    $hits = New-Object System.Collections.Generic.List[string]
    foreach ($dir in @('tools', 'tools/i18n')) {
        $full = Join-Path $root $dir
        if (-not (Test-Path $full)) { continue }
        foreach ($f in (Get-ChildItem -Path $full -Filter 'check-*.ps1' -File | Sort-Object Name)) {
            [void]$hits.Add(($dir + '/' + $f.Name))
        }
    }
    return $hits.ToArray()
}

if ($SelfTest) {
    Write-Host '=== check-selftest -SelfTest（阳性对照 + 阴性对照）==='
    $fail = 0
    function Assert-Case([string]$Name, [bool]$Ok, [string]$Detail) {
        if ($Ok) { Write-Host ('  ok   ' + $Name) }
        else { Write-Host ('  FAIL ' + $Name + '：' + $Detail); $script:fail++ }
    }

    # ---- 阳性对照：一份合法脚本必须零报错 ----
    # 这条是关键：只写阴性对照时，「判据恒返回错误」也能全绿。
    # 样例覆盖两类，故同时含阳性/阴性字样。
    $good = @'
param([switch]$SelfTest)
if ($SelfTest) {
    Write-Host '阳性对照：合法输入期望 0 条'
    Write-Host '阴性对照：非法输入必须被检出'
    $fail = 0
    if ($fail -gt 0) { exit 1 }
    exit 0
}
'@
    $goodV = @(Get-SelfTestViolations $good 'tools/check-good.ps1')
    Assert-Case '合法脚本零误报（阳性）' ($goodV.Count -eq 0) ('期望 0 条，实得 {0}：{1}' -f $goodV.Count, ($goodV -join ' | '))

    # ---- 阴性对照 1：没有 -SelfTest 开关 ----
    $noSwitch = @'
param([int]$PrNumber)
Write-Host 'no selftest here'
'@
    $noSwitchV = @(Get-SelfTestViolations $noSwitch 'tools/check-nosw.ps1')
    Assert-Case '缺 -SelfTest 开关被检出（阴性）' (($noSwitchV -join ' ').Contains('[A]')) ('实得：{0}' -f ($noSwitchV -join ' | '))

    # ---- 阴性对照 2：开关是空壳（声明了但没有分支）----
    $emptyShell = @'
param([switch]$SelfTest)
Write-Host 'nothing'
'@
    $emptyShellV = @(Get-SelfTestViolations $emptyShell 'tools/check-shell.ps1')
    Assert-Case '开关空壳被检出（阴性）' (($emptyShellV -join ' ').Contains('[B]')) ('实得：{0}' -f ($emptyShellV -join ' | '))

    # ---- 阴性对照 3：只有分支、没有两类对照 ----
    $bare = @'
param([switch]$SelfTest)
if ($SelfTest) {
    Write-Host 'a'
    Write-Host 'b'
    Write-Host 'c'
    exit 0
}
'@
    $bareV = @(Get-SelfTestViolations $bare 'tools/check-bare.ps1')
    $bareText = $bareV -join ' '
    Assert-Case '缺阳性/阴性对照被检出（阴性）' ($bareText.Contains('[C]')) ('实得：{0}' -f $bareText)

    # ---- 边界：注释里的 -SelfTest 不算已实现 ----
    # 本判据自己就踩过这个坑（头部注释大量提到 -SelfTest），故必须剥注释后再判。
    $commentOnly = @'
# 这个脚本以后要加 -SelfTest 开关
param([int]$X)
Write-Host 'x'
'@
    $commentOnlyV = @(Get-SelfTestViolations $commentOnly 'tools/check-cmt.ps1')
    Assert-Case '注释里的 -SelfTest 不算实现（边界）' (($commentOnlyV -join ' ').Contains('[A]')) ('实得：{0}' -f ($commentOnlyV -join ' | '))

    if ($fail -gt 0) { Write-Host ('::error::SelfTest 失败 {0} 例' -f $fail); exit 1 }
    Write-Host '    SelfTest 全绿（1 阳性 + 3 阴性 + 1 边界）'
    exit 0
}

Write-Host '=== check-selftest ==='

$scripts = @(Get-GateScripts $Root)
Write-Host ('    扫描门禁脚本 {0} 个' -f $scripts.Count)

$violations = New-Object System.Collections.Generic.List[string]
$okCount = 0
foreach ($rel in $scripts) {
    $full = Join-Path $Root ($rel -replace '/', '\')
    if (-not (Test-Path $full)) { continue }
    $text = Read-Utf8 $full
    $v = @(Get-SelfTestViolations $text $rel)
    if ($v.Count -eq 0) { $okCount++; continue }
    foreach ($x in $v) { [void]$violations.Add($x) }
}

Write-Host ('    已带完整对照 {0} 个；违规 {1} 条' -f $okCount, $violations.Count)
foreach ($v in $violations) { Write-Host ('✗ ' + $v) }

if ($violations.Count -gt 0) {
    Write-Host ''
    Write-Host '修法：给该门禁加 -SelfTest 分支，同时写两类对照'
    Write-Host '  阳性（必须先写）：合法输入必须零报错 —— 缺它，「判据恒返回错误」也全绿'
    Write-Host '  阴性：每类非法输入各一例，必须被检出'
    Write-Host '  参考实现：tools/check-registry.ps1 -SelfTest'
    Write-Host '  背景与踩坑史：#769'
    exit 1
}

Write-Host '通过：所有门禁脚本都带阳性 + 阴性对照'
