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

# chromeButton（#694 族）：零边框 Button 未挂自绘模板——主题部件退化（Wine 兜底矩形/高对比）时
# 会画出设计之外的边框。判「块内或紧随是否有 Style/Template」需要按花括号配平取初始化块，
# **正则表达不了，故不进上面的 $Metrics 表**，走独立纯函数（同样计数进基线，只减不增）。
# 形态上与 Measure-CouplingMetrics 同族：吃一段源码、返回命中数，-SelfTest 可直接喂对照。
function Count-ChromeButton([string]$text) {
    $n = 0
    foreach ($m in [regex]::Matches($text, 'new\s+[\w.]*\bButton\s*\{')) {
        $i = $m.Index + $m.Length - 1
        $depth = 0
        $j = $i
        for (; $j -lt [Math]::Min($i + 1500, $text.Length); $j++) {
            $c = $text[$j]
            if ($c -eq '{') { $depth++ }
            elseif ($c -eq '}') { $depth--; if ($depth -eq 0) { break } }
        }
        $blk = $text.Substring($i, $j - $i + 1)
        if ($blk -notmatch 'BorderThickness\s*=\s*new\s+[\w.]*Thickness\(\s*0\s*\)') { continue }
        $tailLen = [Math]::Min(260, $text.Length - $j - 1)
        $tail = if ($tailLen -gt 0) { $text.Substring($j + 1, $tailLen) } else { '' }
        if ($blk -match 'IconButton|StyleProperty|Style\s*=|Template') { continue }
        if ($tail -match 'IconButton|SetResourceReference') { continue }
        $n++
    }
    return $n
}

# chromeButton 的 XAML 面：<Button ... BorderThickness="0" ...> 且该标签无 Style=
function Count-ChromeButtonXaml([string]$text) {
    $n = 0
    foreach ($m in [regex]::Matches($text, '<Button\b[^>]*>')) {
        $tag = $m.Value
        if ($tag -notmatch 'BorderThickness\s*=\s*"0"') { continue }
        if ($tag -match 'Style\s*=') { continue }
        $n++
    }
    return $n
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

    # ---- chromeButton（非正则一族，同吃纯函数对照）----
    $cbBare = 'var b = new Button { BorderThickness = new Thickness(0), Content = "x" };'
    Assert-Case '零边框裸 Button 被检出（阴性）' ((Count-ChromeButton $cbBare) -eq 1) ('期望 1，实得 {0}' -f (Count-ChromeButton $cbBare))

    $cbTpl = 'var b = new Button { BorderThickness = new Thickness(0), Template = t };'
    Assert-Case '块内挂 Template 不算违规（阳性）' ((Count-ChromeButton $cbTpl) -eq 0) ('期望 0，实得 {0}' -f (Count-ChromeButton $cbTpl))

    $cbTail = 'var b = new Button { BorderThickness = new Thickness(0) }; b.SetResourceReference(StyleProperty, "IconButton");'
    Assert-Case '紧随 SetResourceReference 不算违规（阳性）' ((Count-ChromeButton $cbTail) -eq 0) ('期望 0，实得 {0}' -f (Count-ChromeButton $cbTail))

    $cbBorder = 'var b = new Button { BorderThickness = new Thickness(1), Content = "x" };'
    Assert-Case '非零边框不算 chromeButton（边界）' ((Count-ChromeButton $cbBorder) -eq 0) ('期望 0，实得 {0}' -f (Count-ChromeButton $cbBorder))

    $cbXamlBare = '<Button BorderThickness="0" Content="x" />'
    Assert-Case 'XAML 零边框裸 Button 被检出（阴性）' ((Count-ChromeButtonXaml $cbXamlBare) -eq 1) ('期望 1，实得 {0}' -f (Count-ChromeButtonXaml $cbXamlBare))

    $cbXamlStyled = '<Button Style="{StaticResource IconButton}" BorderThickness="0" />'
    Assert-Case 'XAML 带 Style 不算违规（阳性）' ((Count-ChromeButtonXaml $cbXamlStyled) -eq 0) ('期望 0，实得 {0}' -f (Count-ChromeButtonXaml $cbXamlStyled))

    if ($fail -gt 0) { Write-Host ('::error::SelfTest 失败 {0} 例' -f $fail); exit 1 }
    Write-Host '    SelfTest 全绿（4 阳性 + 6 阴性 + 2 边界）'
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
    $cb = Count-ChromeButton $text
    if ($cb -gt 0) { $counts["$rel|chromeButton"] = $cb }
}

# chromeButton 的 XAML 面（<Button> 标签）
$xamlFiles = @(Get-ChildItem -Path $SrcDir -Recurse -Include '*.xaml' | Where-Object { $_.FullName -notmatch '[\\/](bin|obj)[\\/]' })
foreach ($f in $xamlFiles) {
    $rel = Rel $f.FullName
    if ($Exempt -contains $rel) { continue }
    $cb = Count-ChromeButtonXaml (Read-Utf8 $f.FullName)
    if ($cb -gt 0) { $counts["$rel|chromeButton"] = $cb }
}

$totals = [ordered]@{}
foreach ($k in $Metrics.Keys) { $totals[$k] = 0 }
$totals['chromeButton'] = 0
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
# 遍历 $totals.Keys 而不是 $Metrics.Keys：$Metrics 只装得了正则指标，chromeButton 一类
# （花括号配平，正则表达不了）走独立纯函数、只进 $totals。按 $Metrics 遍历会**静默跳过**它们——
# 计数采集了、基线里也有数，但「只减不增」根本不检，判据成了纸老虎（#734 自查发现）。
foreach ($k in $totals.Keys) {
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
