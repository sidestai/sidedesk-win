# =============================================================================
# check-theme-coupling.ps1 - 皮肤耦合门禁（[UI-12] 批 B）
#
# 判据：骨架由程序控制，样式由皮肤控制。
# 代码直接 FindResource("字面量") 取外观 = 骨架与皮肤之间用魔法字符串耦合：
#   - 拼错只在运行时炸，编译期无感知
#   - FindResource 是**快照**语义：换肤/切主题后不跟随（要跟随必须用 SetResourceReference，
#     那是本门禁**鼓励**的写法，故不计入）
#
# 为什么是"基线冻结 + 只减不增"而不是一刀切：存量巨大（首版 1000+ 处），
# 一刀切必红，红了就会被绕过。先把现状冻结成基线，之后**只允许下降**。
#
# 检查项（.cs，排除 bin/obj 与接缝自身）：
#   [1] 裸 FindResource("字面量")   - 魔法字符串取皮肤资源
#   [2] FontSize = <数字>           - 硬编码字号（应走 Typography 令牌）
#   [3] new CornerRadius(<数字>)    - 硬编码圆角（应走 ThemeTokens.Radius）
#   [4] Colors.<Name> / Color.FromRgb - 硬编码颜色（应走画刷资源键）
#
# 基线：tools/theme-baseline.json，**由本脚本 -UpdateBaseline 生成**（不手抄——手抄必腐）。
#
# 退出码：任一指标超过基线 -> 1
# 用法：
#   powershell -ExecutionPolicy Bypass -File tools/check-theme-coupling.ps1
#   powershell -ExecutionPolicy Bypass -File tools/check-theme-coupling.ps1 -UpdateBaseline
# =============================================================================
param([switch]$UpdateBaseline, [switch]$SelfTest)

$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [System.Text.Encoding]::UTF8

$Root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$SrcDir = Join-Path $Root 'src\SideDesk'
$BaselinePath = Join-Path $PSScriptRoot 'theme-baseline.json'

# 接缝与皮肤层自身的实现文件：它们**本来**就要按 key 取资源，不计入耦合
$Exempt = @(
    'src/SideDesk/Services/ThemeManager.cs',
    'src/SideDesk/Framework/ThemeSkin.cs'
)

function Read-Utf8([string]$path) { [System.IO.File]::ReadAllText($path, [System.Text.Encoding]::UTF8) }
function Rel([string]$full) { $full.Substring($Root.Length + 1).Replace('\', '/') }

# 判据（纯函数，-SelfTest 直接驱动）：对一段源码统计各指标命中数。
# 抽成函数是为了让对照能构造输入——原来的内联循环只能读真实仓库，没法证伪。
$Metrics = [ordered]@{
    findResourceLiteral = 'FindResource\("[^"]+"\)'
    hardcodedFontSize   = 'FontSize\s*=\s*\d+'
    hardcodedRadius     = 'new CornerRadius\(\s*\d+\s*\)'
    hardcodedColor      = '\bColors\.[A-Z][A-Za-z]*|\bColor\.FromRgb\('
}

function Measure-CouplingMetrics {
    param([string]$Text, [object]$MetricTable)
    $hits = @{}
    foreach ($k in $MetricTable.Keys) {
        $n = ([regex]::Matches($Text, $MetricTable[$k])).Count
        if ($n -gt 0) { $hits[$k] = $n }
    }
    return $hits
}

if ($SelfTest) {
    Write-Host '=== check-theme-coupling -SelfTest（阳性对照 + 阴性对照）==='
    $fail = 0
    function Assert-Case([string]$Name, [bool]$Ok, [string]$Detail) {
        if ($Ok) { Write-Host ('  ok   ' + $Name) }
        else { Write-Host ('  FAIL ' + $Name + '：' + $Detail); $script:fail++ }
    }

    # ---- 阳性对照：合规写法必须零命中（不误报）----
    $clean = 'var b = (Brush)FindResource(TokenKey); var s = FontSizeToken;'
    $cleanHits = Measure-CouplingMetrics $clean $Metrics
    Assert-Case '资源键走常量、字号走令牌 —— 零命中（阳性）' ($cleanHits.Count -eq 0) ('期望 0 项命中，实得 {0}' -f ($cleanHits.Keys -join ','))

    # ---- 阴性对照：每类违规各一例，必须被检出 ----
    $lit = 'var b = (Brush)FindResource("BrushBg");'
    $litHits = Measure-CouplingMetrics $lit $Metrics
    Assert-Case 'FindResource 字面量键被检出（阴性）' ($litHits.ContainsKey('findResourceLiteral')) ('期望命中 findResourceLiteral，实得 [{0}]' -f ($litHits.Keys -join ','))

    $fs = 'tb.FontSize = 14;'
    Assert-Case '硬编码字号被检出（阴性）' ((Measure-CouplingMetrics $fs $Metrics).ContainsKey('hardcodedFontSize')) '期望命中 hardcodedFontSize'

    $cr = 'var r = new CornerRadius(8);'
    Assert-Case '硬编码圆角被检出（阴性）' ((Measure-CouplingMetrics $cr $Metrics).ContainsKey('hardcodedRadius')) '期望命中 hardcodedRadius'

    $col = 'var c = Colors.Red;'
    Assert-Case '硬编码颜色被检出（阴性）' ((Measure-CouplingMetrics $col $Metrics).ContainsKey('hardcodedColor')) '期望命中 hardcodedColor'

    # ---- 边界：令牌化的字号（非数字）不算违规 ----
    $tok = 'tb.FontSize = FontSizeSmall;'
    Assert-Case '字号走令牌不算违规（边界）' (-not (Measure-CouplingMetrics $tok $Metrics).ContainsKey('hardcodedFontSize')) '期望不命中 hardcodedFontSize'

    if ($fail -gt 0) { Write-Host ('::error::SelfTest 失败 {0} 例' -f $fail); exit 1 }
    Write-Host '    SelfTest 全绿（1 阳性 + 4 阴性 + 1 边界）'
    exit 0
}


# 排除用 [\\/] 字符类而非硬编码反斜杠：Linux 下路径分隔符是 /，写 '\bin\' 会恒不匹配，
# bin/obj 下的生成物被当产品代码扫描（refs #561）。
$csFiles = @(Get-ChildItem -Path $SrcDir -Recurse -Include '*.cs' | Where-Object { $_.FullName -notmatch '[\\/](bin|obj)[\\/]' })


$counts = @{}
foreach ($f in $csFiles) {
    $rel = Rel $f.FullName
    if ($Exempt -contains $rel) { continue }
    $text = Read-Utf8 $f.FullName
    foreach ($k in $Metrics.Keys) {
        $n = ([regex]::Matches($text, $Metrics[$k])).Count
        if ($n -gt 0) { $counts["$rel|$k"] = $n }
    }
}

$totals = [ordered]@{}
foreach ($k in $Metrics.Keys) { $totals[$k] = 0 }
foreach ($p in $counts.Keys) {
    $k = $p.Split('|')[1]
    $totals[$k] += $counts[$p]
}

if ($UpdateBaseline) {
    $obj = [ordered]@{
        _readme = 'check-theme-coupling.ps1 生成的基线；只减不增。重新生成：-UpdateBaseline（会在 diff 里可见）'
        generatedAt = (Get-Date -Format 'yyyy-MM-dd')
        totals = $totals
        perFile = $counts
    }
    [System.IO.File]::WriteAllText($BaselinePath, ($obj | ConvertTo-Json -Depth 5), (New-Object System.Text.UTF8Encoding $true))
    Write-Host ("基线已写出：" + $BaselinePath)
    Write-Host ("    总计 " + (($totals.Keys | ForEach-Object { "$_=$($totals[$_])" }) -join ' '))
    exit 0
}

if (-not (Test-Path $BaselinePath)) {
    Write-Host "基线不存在：先跑一次 -UpdateBaseline 并提交 tools/theme-baseline.json" -ForegroundColor Red
    exit 1
}
$baseline = (Read-Utf8 $BaselinePath) | ConvertFrom-Json

Write-Host "[1/2] 总量只减不增 ..."
$errors = New-Object System.Collections.Generic.List[string]
$improved = @()
foreach ($k in $Metrics.Keys) {
    $was = [int]$baseline.totals.$k
    $now = [int]$totals[$k]
    if ($now -gt $was) {
        $errors.Add("$k 增长：基线 $was -> 现在 $now（+$($now - $was)）——新代码不要再往骨架里写外观")
        Write-Host ("    $k : $was -> $now  [增长]") -ForegroundColor Red
    } elseif ($now -lt $was) {
        $improved += $k
        Write-Host ("    $k : $was -> $now  [下降]") -ForegroundColor Green
    } else {
        Write-Host ("    $k : $was -> $now")
    }
}

Write-Host "[2/2] 单文件不新增耦合 ..."
foreach ($p in $counts.Keys) {
    $rel, $k = $p.Split('|')
    $was = 0
    if ($baseline.perFile.PSObject.Properties.Name -contains $p) { $was = [int]$baseline.perFile.$p }
    if ($counts[$p] -gt $was) {
        $errors.Add("$rel 的 $k 增长：$was -> $($counts[$p])")
    }
}

Write-Host ''
Write-Host '=== 问题摘要 ==='
Write-Host ("    ERROR: {0}{1}" -f $errors.Count, $(if ($improved.Count -gt 0) { " | 下降项: $($improved -join ', ')" } else { '' }))
foreach ($e in $errors) { Write-Host ("    - " + $e) }
if ($errors.Count -gt 0) { exit 1 }
exit 0
