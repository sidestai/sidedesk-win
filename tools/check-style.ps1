# =============================================================================
# check-style.ps1 — UI 视觉门禁（颜色/主题合规，[UI-SPEC] 机制化）
# 检查：
#   [1] 主题键对称性：DarkTheme.xaml ↔ LightTheme.xaml 的 x:Key 集合必须一致
#       （只在一侧定义的键 = 换肤时该元素静默回退到继承值，正是"颜色不跟随主题"的成因）
#   [2] 代码引用键存在性：C# 里 SetResourceReference/FindResource/TryFindResource 用到的键
#       必须在仓库 XAML 资源字典中定义（键名笔误 → 静默 null → 颜色不跟随主题）
#   [3] 文本元素前景色（WARN 级报告）：C# 构造的 TextBlock 初始化块及其后 14 行内既无
#       Foreground 也无 SetResourceReference(ForegroundProperty) 时报出——这类元素只能靠继承，
#       宿主底色一变就破相（#83 语音面板热键行即此形态）
# 退出码：ERROR>0 → 1（WARN 不阻断，作为报告供人审）
# 用法：powershell -ExecutionPolicy Bypass -File tools/check-style.ps1
# =============================================================================
$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [System.Text.Encoding]::UTF8

$Root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$SrcDir = Join-Path $Root 'src\SideDesk'

function Read-Utf8([string]$path) { [System.IO.File]::ReadAllText($path, [System.Text.Encoding]::UTF8) }
function Rel([string]$full) { $full.Substring($Root.Length + 1).Replace('\', '/') }

$errors = New-Object System.Collections.Generic.List[string]
$warns  = New-Object System.Collections.Generic.List[string]

function Get-XamlKeys([string]$path) {
    if (-not (Test-Path $path)) { return @() }
    $t = Read-Utf8 $path
    return @([regex]::Matches($t, 'x:Key="([^"]+)"') | ForEach-Object { $_.Groups[1].Value })
}

# ---------------------------------------------------------------------------
Write-Host '[1/3] 主题键对称性（Dark ↔ Light）...'
$darkPath = Join-Path $SrcDir 'Themes\DarkTheme.xaml'
$lightPath = Join-Path $SrcDir 'Themes\LightTheme.xaml'
$dark = Get-XamlKeys $darkPath
$light = Get-XamlKeys $lightPath
$darkOnly = @($dark | Where-Object { $light -notcontains $_ })
$lightOnly = @($light | Where-Object { $dark -notcontains $_ })
Write-Host ("    Dark {0} 键 / Light {1} 键；仅 Dark {2}，仅 Light {3}" -f $dark.Count, $light.Count, $darkOnly.Count, $lightOnly.Count)
foreach ($k in $darkOnly) { $errors.Add("DarkTheme.xaml 有而 LightTheme.xaml 无的键：$k（换肤后该键引用处静默回退）") }
foreach ($k in $lightOnly) { $errors.Add("LightTheme.xaml 有而 DarkTheme.xaml 无的键：$k（换肤后该键引用处静默回退）") }

# ---------------------------------------------------------------------------
Write-Host '[2/3] 代码引用键存在性 ...'
$allXamlKeys = New-Object System.Collections.Generic.HashSet[string]
foreach ($f in (Get-ChildItem -Path $SrcDir -Recurse -Include '*.xaml')) {
    foreach ($k in (Get-XamlKeys $f.FullName)) { [void]$allXamlKeys.Add($k) }
}

# 资源取用调用的覆盖面：WPF 原生三件套（SetResourceReference/FindResource/TryFindResource）
# 之外，仓内还有自建助手 GetResource（ThemedMessageBox 等文件里按 owner 取资源的本地函数）——
# 只认原生三件套会漏掉这些调用点（首版检查即因此对 BrushTextSub 笔误视而不见）。
$rxCall = [regex]'\w*[Rr]esource\w*\s*\('
$rxPascalStr = [regex]'"([A-Z][A-Za-z0-9]*)"'   # 资源键一律 PascalCase 无空格，借此区别于普通文案
$refs = @{}
foreach ($f in (Get-ChildItem -Path $SrcDir -Recurse -Include '*.cs')) {
    if ($f.FullName -match '\\(bin|obj)\\') { continue }
    $text = Read-Utf8 $f.FullName
    foreach ($line in ($text -split "`n")) {
        if ($line.TrimStart().StartsWith('//')) { continue }   # 注释里的示例不算引用
        if (-not $rxCall.IsMatch($line)) { continue }
        foreach ($m in $rxPascalStr.Matches($line)) {
            $k = $m.Groups[1].Value
            if (-not $refs.ContainsKey($k)) { $refs[$k] = (Rel $f.FullName) }
        }
    }
}
$missing = @($refs.Keys | Where-Object { -not $allXamlKeys.Contains($_) } | Sort-Object)
Write-Host ("    代码引用键 {0} 个（仓库 XAML 定义 {1} 个）；未定义 {2} 个" -f $refs.Count, $allXamlKeys.Count, $missing.Count)
foreach ($k in $missing) {
    $errors.Add("代码引用了不存在的资源键 [$k]（$($refs[$k])）——解析为 null，颜色/样式不跟随主题")
}

# ---------------------------------------------------------------------------
Write-Host '[3/3] C# 构造文本元素的前景色（WARN 级）...'
$rxCtor = [regex]'new\s+(?:Emoji\.Wpf\.|System\.Windows\.Controls\.)?TextBlock\s*[\{\r]'
$warnCount = 0
foreach ($f in (Get-ChildItem -Path $SrcDir -Recurse -Include '*.cs')) {
    if ($f.FullName -match '\\(bin|obj)\\') { continue }
    $lines = (Read-Utf8 $f.FullName) -split "`n"
    for ($i = 0; $i -lt $lines.Count; $i++) {
        if (-not $rxCtor.IsMatch($lines[$i])) { continue }
        $end = [Math]::Min($i + 14, $lines.Count - 1)
        $blk = ($lines[$i..$end] -join "`n")
        if ($blk -match 'Foreground') { continue }
        $warnCount++
        $warns.Add(("{0}:{1} TextBlock 未显式设置前景色——只能靠继承，宿主底色一变即破相" -f (Rel $f.FullName), ($i + 1)))
    }
}
Write-Host ("    无显式前景色的构造点：{0} 处" -f $warnCount)

# ---------------------------------------------------------------------------
Write-Host ''
Write-Host '=== 问题摘要 ==='
Write-Host ("    ERROR: {0} | WARN: {1}" -f $errors.Count, $warns.Count)
foreach ($e in $errors) { Write-Host ("    - " + $e) -ForegroundColor Red }
# WARN 只报前 5 条样本：55 处里多数是"对话框内容靠宿主窗口前景"的合法继承，
# 全量打印会把真信号淹掉（报告级检查的价值在趋势数字，不在逐条清单）
foreach ($w in ($warns | Select-Object -First 5)) { Write-Host ("    - " + $w) -ForegroundColor Yellow }
if ($warns.Count -gt 5) { Write-Host ("    … 其余 {0} 处见上方计数（合法继承为主，只需在宿主底色变更时复查）" -f ($warns.Count - 5)) }

if ($errors.Count -gt 0) { exit 1 }
exit 0
