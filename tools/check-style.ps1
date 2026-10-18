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
#   [4] 彩色 emoji 图标位（只减不增，红线 10 / issue #252）：**字符串字面量**里的彩色 emoji 按文件计数，
#       超过 tools/emoji-baseline.json 即 ERROR（新文件出现即 ERROR）。注释里的 ✅/⚠ 不算（不在字面量内）；
#       \uXXXX / \UXXXXXXXX 转义等价计数。✕ ✎ ✏ ✓ ◆ 等文本字形刻意不算（不是彩色 emoji）。
#       重新生成基线：-UpdateBaseline
# 退出码：ERROR>0 → 1（WARN 不阻断，作为报告供人审）
# 用法：powershell -ExecutionPolicy Bypass -File tools/check-style.ps1
# =============================================================================
param([switch]$UpdateBaseline, [switch]$SelfTest)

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
Write-Host '[1/4] 主题键对称性（Dark ↔ Light）...'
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
Write-Host '[2/4] 代码引用键存在性 ...'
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
    if ($f.FullName -match '[\\/](bin|obj)[\\/]') { continue }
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
Write-Host '[3/4] C# 构造文本元素的前景色（WARN 级）...'
$rxCtor = [regex]'new\s+(?:Emoji\.Wpf\.|System\.Windows\.Controls\.)?TextBlock\s*[\{\r]'
$warnCount = 0
foreach ($f in (Get-ChildItem -Path $SrcDir -Recurse -Include '*.cs')) {
    if ($f.FullName -match '[\\/](bin|obj)[\\/]') { continue }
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
Write-Host '[4/4] 彩色 emoji 图标位（只减不增；红线 10 / issue #252）...'
# 判据：1F000–1FAFF 整块 + 少数 BMP 彩色字形（下方集合）。只看字符串字面量，注释天然不计。
$EmojiBaselinePath = Join-Path $Root 'tools\emoji-baseline.json'
$rxString = [regex]'"([^"\\]|\\.)*"'
$rxEsc = [regex]'\\(?:u([0-9A-Fa-f]{4})|U([0-9A-Fa-f]{8}))'
$emojiSingles = @(0x2601, 0x26A1, 0x2705, 0x2714, 0x23F1, 0x23F3, 0x2328, 0x2B50)
function Test-EmojiCp([int]$cp) {
    if ($cp -ge 0x1F000 -and $cp -le 0x1FAFF) { return $true }
    return ($emojiSingles -contains $cp)
}
function Get-EmojiCount([string]$text) {
    $n = 0
    foreach ($m in $rxString.Matches($text)) {
        $s = $m.Value
        for ($i = 0; $i -lt $s.Length; $i++) {
            $c = [int]$s[$i]
            if ($c -ge 0xD800 -and $c -le 0xDBFF -and ($i + 1) -lt $s.Length) {
                $lo = [int]$s[$i + 1]
                if ($lo -ge 0xDC00 -and $lo -le 0xDFFF) {
                    $cp = 0x10000 + (($c - 0xD800) * 0x400) + ($lo - 0xDC00)
                    if (Test-EmojiCp $cp) { $n++ }
                    $i++
                    continue
                }
            }
            if (Test-EmojiCp $c) { $n++ }
        }
        foreach ($e in $rxEsc.Matches($s)) {
            $hex = if ($e.Groups[1].Success) { $e.Groups[1].Value } else { $e.Groups[2].Value }
            if (Test-EmojiCp ([Convert]::ToInt32($hex, 16))) { $n++ }
        }
    }
    return $n
}
# 豁免：文件内容**本身就是 emoji 数据**（选择器调色板 / 表情表），不是"图标位"——理应随需要增长。
# 目前只有一处（emoji 输入框的调色板）。新增豁免必须在此写明理由，不豁免就进基线（只减不增）。
# 豁免判据（逐条写明理由，**不豁免就进基线**）：这些位置的 emoji 不是「应用图标」——
# ① 用户内容/数据（用户自己选或打的内容、或会落盘的字段值）② 日志行装饰 ③ 注入到网页里的内容。
# 真正的界面图标位仍受本规则约束（只减不增）。
$emojiExempt = @(
    'src/SideDesk/Controls/EmojiTextBox.xaml.cs',
    # 打卡卡：图标是**用户数据** —— 预设只是候选，用户可手工输入并持久化到 CheckInItem.Icon
    # （与应用图标不同：它不是我们选的图标，而是用户选/打的内容，同 EmojiTextBox 的调色板）
    'src/SideDesk/Controls/NativeModePanel.CheckIn.cs',
    # 网页分享 #57：渠道字形（💬/🏢/🐧/🪶/📌）进的是**注入到页面的 JS 载荷**，由浏览器渲染，
    # 不是 WPF 界面图标（WPF 这里画不出矢量）
    'src/SideDesk/Services/WebShareService.cs',
    # 剪贴板：内容是**用户数据**（历史条目），这张表只是把内容类型映射成条目前缀，
    # 与 EmojiTextBox 的调色板同性质
    'src/SideDesk/Services/ClipboardService.cs',
    # 数据轮询：emoji 出现在 RuntimeLog.Debug($"[DataPolling] ✓/✗/🧹 …") 的**日志行**里，不是界面图标
    # （#333 按职责拆 partial 后主文件与各分文件同此豁免）
    'src/SideDesk/Services/DataPollingService.cs',
    'src/SideDesk/Services/DataPollingService.Extension.cs',
    'src/SideDesk/Services/DataPollingService.Api.cs',
    'src/SideDesk/Services/DataPollingService.Browser.cs',
    'src/SideDesk/Services/DataPollingService.AppMode.cs',
    # 云空间：CloudSpace.Icon 是**持久化字段**（内置「微屏云盘」默认 ☁️，用户可改），含编辑 VM 的默认值
    'src/SideDesk/Models/CloudSpace.cs',
    # 云空间服务（#339 迁出）：GetBuiltinSpaces 内置预设 Icon = "☁️" 是落盘字段默认值，非界面图标
    'src/SideDesk/Services/CloudSpaceService.cs',
    'src/SideDesk/ViewModels/CloudSpaceEditorViewModels.cs',
    # 数字员工：DigitalEmployee.Emoji 是**种子数据字段**（呈现在员工卡上）
    'src/SideDesk/Models/DigitalEmployee.cs',
    # 扩展编辑器：TypeMeta 的 emoji 会作为**默认图标值写进 QuickItem.Icon 并持久化**（iconMeta.Emoji 兜底），
    # 预览图标显示的也是用户填的字形 —— 都是数据而非我们选的图标
    'src/SideDesk/Views/ExtensionEditorWindow.cs',
    # 添加云文件对话框：CloudSpaceIcon 是落盘的云空间图标字段
    'src/SideDesk/Views/AddCloudFileDialog.xaml.cs',
    # 扩展编辑器表单：预览图标控件显示的是**用户填写的字形**（其默认值 🌐 只是初值），属数据
    'src/SideDesk/Views/ExtensionEditorWindow.Forms.cs',
    # 百度网盘：Icon = "🅱️" 是云空间定义的落盘字段
    'src/SideDesk/Views/BaiduPanWindow.xaml.cs',
    # 云空间设置 VM：icon 取的是 CloudSpace.Icon（落盘字段），空时给默认值
    'src/SideDesk/ViewModels/CloudSpaceSettingsViewModel.cs'
)
$emojiCounts = [ordered]@{}
foreach ($f in (Get-ChildItem -Path $SrcDir -Recurse -Include '*.cs')) {
    if ($f.FullName -match '[\\/](bin|obj)[\\/]') { continue }
    if ($emojiExempt -contains (Rel $f.FullName)) { continue }
    $c = Get-EmojiCount (Read-Utf8 $f.FullName)
    if ($c -gt 0) { $emojiCounts[(Rel $f.FullName)] = $c }
}
# 词典（langs/*.json）：XAML 的 {l:T key} 会把整串译文（含 emoji 装饰）渲染到界面上 ——
# 与代码里的图标位是同一类可见现象，此前只扫 .cs 正好漏掉这一整类。同样只减不增。
foreach ($f in (Get-ChildItem -Path (Join-Path $SrcDir 'langs') -Filter '*.json' -File)) {
    $c = Get-EmojiCount (Read-Utf8 $f.FullName)
    if ($c -gt 0) { $emojiCounts[(Rel $f.FullName)] = $c }
}
$emojiTotal = 0
foreach ($v in $emojiCounts.Values) { $emojiTotal += $v }
Write-Host ("    含彩色 emoji 的文件 {0} 个，共 {1} 处" -f $emojiCounts.Count, $emojiTotal)

if ($UpdateBaseline) {
    $payload = [ordered]@{
        '_readme' = 'check-style.ps1 规则 [4] 生成的彩色 emoji 基线（只减不增，红线 10 / issue #252）。重新生成：-UpdateBaseline'
        'generatedAt' = (Get-Date -Format 'yyyy-MM-dd')
        'rule' = '字符串字面量内的彩色 emoji（1F000-1FAFF + 少数 BMP 彩色字形 + \\uXXXX/\\UXXXXXXXX 转义等价计数）'
        'files' = $emojiCounts
    }
    ($payload | ConvertTo-Json -Depth 5) | Set-Content -LiteralPath $EmojiBaselinePath -Encoding UTF8
    Write-Host ("    emoji 基线已更新：{0}（{1} 个文件 / {2} 处）" -f (Rel $EmojiBaselinePath), $emojiCounts.Count, $emojiTotal)
}
elseif (-not (Test-Path $EmojiBaselinePath)) {
    $errors.Add('emoji 基线缺失：先跑 check-style.ps1 -UpdateBaseline 并提交 tools/emoji-baseline.json')
}
else {
    $eb = (Read-Utf8 $EmojiBaselinePath) | ConvertFrom-Json
    $known = @($eb.files.PSObject.Properties.Name)
    foreach ($k in @($emojiCounts.Keys)) {
        $base = 0
        if ($known -contains $k) { $base = [int]$eb.files.$k }
        if ($emojiCounts[$k] -gt $base) {
            $errors.Add(("{0} 彩色 emoji 图标位 {1} 处 > 基线 {2}（红线 10：图标一律 SVG，新增请用 Controls/UiIcons，issue #252）" -f $k, $emojiCounts[$k], $base))
        }
    }
}

# ---------------------------------------------------------------------------
# 判据自检（纯函数，不扫仓库）：emoji 判定与主题键对称性的正负对照。
# 这两条是纯函数，可直接构造输入；扫描循环本身只读真实仓库，不在此测。
if ($SelfTest) {
    Write-Host '=== check-style -SelfTest（阳性对照 + 阴性对照）==='
    $fail = 0
    function Assert-Case([string]$Name, [bool]$Ok, [string]$Detail) {
        if ($Ok) { Write-Host ('  ok   ' + $Name) }
        else { Write-Host ('  FAIL ' + $Name + '：' + $Detail); $script:fail++ }
    }

    # ---- 阳性对照：非 emoji 的普通文本必须零命中（不误报）----
    Assert-Case '普通中文不是 emoji（阳性）' ((Get-EmojiCount '"保存成功"') -eq 0) ('期望 0，实得 {0}' -f (Get-EmojiCount '"保存成功"'))
    Assert-Case 'ASCII 字母不是 emoji（阳性）' ((Get-EmojiCount '"Save"') -eq 0) ('期望 0，实得 {0}' -f (Get-EmojiCount '"Save"'))
    Assert-Case 'BMP 普通符号不是 emoji（阳性）' ((Get-EmojiCount '"→ ← ✓"') -eq 0) ('期望 0，实得 {0}' -f (Get-EmojiCount '"→ ← ✓"'))

    # ---- 阴性对照：彩色 emoji 必须被检出 ----
    Assert-Case '番茄 emoji 被检出（阴性）' ((Get-EmojiCount '"🍅"') -eq 1) ('期望 1，实得 {0}' -f (Get-EmojiCount '"🍅"'))
    Assert-Case '云 emoji（BMP 单点）被检出（阴性）' ((Get-EmojiCount '"☁️"') -ge 1) ('期望 ≥1，实得 {0}' -f (Get-EmojiCount '"☁️"'))
    Assert-Case '注释里的 emoji 不计（阴性/边界）' ((Get-EmojiCount '# 🍅 只是注释') -eq 0) ('期望 0（只看字符串字面量），实得 {0}' -f (Get-EmojiCount '# 🍅 只是注释'))

    # ---- 边界：转义形式的 emoji 码点也要能判 ----
    Assert-Case '码点 0x1F345 判定为 emoji（边界）' ((Test-EmojiCp 0x1F345) -eq $true) '期望 true'
    Assert-Case '码点 0x4E2D（中）不是 emoji（边界）' ((Test-EmojiCp 0x4E2D) -eq $false) '期望 false'

    if ($fail -gt 0) { Write-Host ('::error::SelfTest 失败 {0} 例' -f $fail); exit 1 }
    Write-Host '    SelfTest 全绿（3 阳性 + 3 阴性 + 2 边界）'
    exit 0
}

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
