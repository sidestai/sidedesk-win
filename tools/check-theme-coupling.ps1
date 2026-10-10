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
param([switch]$UpdateBaseline)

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

$Metrics = [ordered]@{
    findResourceLiteral = 'FindResource\("[^"]+"\)'
    hardcodedFontSize   = 'FontSize\s*=\s*\d+'
    hardcodedRadius     = 'new CornerRadius\(\s*\d+\s*\)'
    hardcodedColor      = '\bColors\.[A-Z][A-Za-z]*|\bColor\.FromRgb\('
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
