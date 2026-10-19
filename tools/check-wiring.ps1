# =============================================================================
# check-wiring.ps1 — 接线门禁（[WIRE-1] 新功能别重踩的三条缝）
#
# 这三条都是"漏了也能编译通过、但运行时静默失效"的类型，靠人记得必然复发
# （2026-09-22 便签 Markdown 一轮里三条各踩过一次）：
#
#   [1] 随包资源必须进包：src/SideDesk/resources/** 下的文件，必须在 SideDesk.csproj
#       里被 <Content Include> 或 <Resource Include> 匹配到——否则它不进 bin、不进安装包，
#       运行时才发现"文件不存在"（本轮：main.ico 加进 resources 却忘了声明）
#   [2] 二进制资产要禁行尾转换：resources/** 下的字体/图标/二进制所在目录应有 .gitattributes
#       声明 `-text`（本轮：mdview 加了，sqlite-vec/vec0.dll 长期没有）——WARN 级
#   [3] WebView2 宿主必须登记释放：实例化 WebView2 / WebView2CompositionControl 的文件
#       必须自己 Dispose，且该类型必须出现在 App.DisposeWebView2InVisualTree 的识别名单里
#       （本轮：Composition 控件是新类型，漏登记 = 退出时进程被吊住退不掉）
#       （2026-10-07 #359：扫描面从宿主扩至 plugins/——插件自建 WebView2 同样会吊住进程，
#        当时虽无插件实例化，但插件体系在扩张，盲区先行堵上）
#   [4] 音频格式不许再写字面量：src/SideDesk/Services/Voice/** 下的 WaveFormat /
#       SpeechAudioFormatInfo 构造，采样率实参必须是 VoiceFormat.* 而不是裸数字；
#       裸采样率数字除豁免清单外一律 ERROR（ADR-0016）
#       （本轮：规范格式此前只写在注释里，散落成十余处裸字面量——注释挡不住复制粘贴）
#   [5] 纯静态 HTML 插件的分发覆盖：plugins/*/plugin.json 引用的文件必须存在，且无 csproj
#       的插件必须在 plugins/market/manifest.json 登记（双向校验，issue #196）——
#       插件不在任何 csproj 视野里，漏文件/漏登记时 CI 否则全绿
#
# 退出码：ERROR>0 → 1（WARN 只报告）
# 用法：powershell -ExecutionPolicy Bypass -File tools/check-wiring.ps1
# =============================================================================
param([switch]$SelfTest)

$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [System.Text.Encoding]::UTF8

$Root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$SrcDir = Join-Path $Root 'src\SideDesk'
$Csproj = Join-Path $SrcDir 'SideDesk.csproj'
$AppCs = Join-Path $SrcDir 'App.xaml.cs'

function Read-Utf8([string]$path) { [System.IO.File]::ReadAllText($path, [System.Text.Encoding]::UTF8) }
function Rel([string]$full) { $full.Substring($Root.Length + 1).Replace('\', '/') }

$errors = New-Object System.Collections.Generic.List[string]
$warns = New-Object System.Collections.Generic.List[string]

# ---------------------------------------------------------------------------
Write-Host '[1/4] 随包资源是否都在 csproj 里声明 ...'
$csprojText = Read-Utf8 $Csproj
# 收集 Content/Resource 的 Include 模式（丢弃 Link/条件等其余属性）
$patterns = @()
foreach ($m in [regex]::Matches($csprojText, '<(?:Content|Resource)\s+Include="([^"]+)"')) {
    $patterns += $m.Groups[1].Value
}
Write-Host ("    csproj 声明 {0} 条 Include 模式" -f $patterns.Count)

function ConvertTo-Regex([string]$glob) {
    # 逐字符转：先归一成正斜杠，再把 ** → .*、* → [^/]*、? → [^/]，其余转义
    $g = $glob -replace '\\', '/'
    $sb = New-Object System.Text.StringBuilder
    [void]$sb.Append('^')
    $i = 0
    while ($i -lt $g.Length) {
        $c = $g[$i]
        if ($c -eq '*' -and ($i + 1) -lt $g.Length -and $g[$i + 1] -eq '*') {
            # `**/` 在 MSBuild 里匹配"零层或多层目录"——必须等价成可选前缀，
            # 否则 resources\mdview\**\* 会漏掉 mdview 根下的 index.html/app.js（本轮实测漏了 5 个）
            if (($i + 2) -lt $g.Length -and $g[$i + 2] -eq '/') { [void]$sb.Append('(?:.*/)?'); $i += 3; continue }
            [void]$sb.Append('.*'); $i += 2; continue
        }
        if ($c -eq '*') { [void]$sb.Append('[^/]*'); $i++; continue }
        if ($c -eq '?') { [void]$sb.Append('[^/]'); $i++; continue }
        [void]$sb.Append([regex]::Escape([string]$c)); $i++
    }
    [void]$sb.Append('$')
    return $sb.ToString()
}

# 判据自检（纯函数，不扫仓库）：glob → 正则的转换是本门禁最容易写错的一环
# （**/ 的可选前缀语义、* 与 ? 的边界），故专测它。自检块放在所有扫描之前，
# 依赖的函数就近定义，不依赖后续初始化的变量。
if ($SelfTest) {
    Write-Host '=== check-wiring -SelfTest（阳性对照 + 阴性对照）==='
    $fail = 0
    function Assert-Case([string]$Name, [bool]$Ok, [string]$Detail) {
        if ($Ok) { Write-Host ('  ok   ' + $Name) }
        else { Write-Host ('  FAIL ' + $Name + '：' + $Detail); $script:fail++ }
    }
    function Test-PatternMatches([string]$pattern, [string[]]$files) {
        $rx = ConvertTo-Regex $pattern
        foreach ($f in $files) { if ($f -match $rx) { return $true } }
        return $false
    }

    # ---- 阳性对照：该匹配的必须匹配（不误报"死模式"）----
    Assert-Case '精确路径匹配（阳性）' (Test-PatternMatches 'resources/ui/index.html' @('resources/ui/index.html')) '期望 true'
    Assert-Case '单星匹配同层文件（阳性）' (Test-PatternMatches 'resources/*.json' @('resources/a.json')) '期望 true'
    Assert-Case '双星匹配多层（阳性）' (Test-PatternMatches 'resources/**/*.js' @('resources/a/b/c.js')) '期望 true'
    Assert-Case '双星匹配零层（阳性，#740 实测漏过）' (Test-PatternMatches 'resources/mdview/**/*' @('resources/mdview/index.html')) '期望 true（**/ 必须能匹配零层目录）'

    # ---- 阴性对照：不该匹配的必须不匹配（否则"死模式"永远说没事）----
    Assert-Case '不同目录不匹配（阴性）' (-not (Test-PatternMatches 'resources/*.json' @('other/a.json'))) '期望 false'
    Assert-Case '单星不跨层（阴性）' (-not (Test-PatternMatches 'resources/*.js' @('resources/a/b.js'))) '期望 false'

    # ---- 边界：? 恰好匹配一个字符 ----
    Assert-Case '? 匹配单字符（边界）' (Test-PatternMatches 'a?.txt' @('ab.txt')) '期望 true'
    Assert-Case '? 不匹配两字符（边界）' (-not (Test-PatternMatches 'a?.txt' @('abc.txt'))) '期望 false'

    if ($fail -gt 0) { Write-Host ('::error::SelfTest 失败 {0} 例' -f $fail); exit 1 }
    Write-Host '    SelfTest 全绿（4 阳性 + 2 阴性 + 2 边界）'
    exit 0
}
$patternRx = $patterns | ForEach-Object { ConvertTo-Regex ($_ -replace '\\', '/') }

$resDir = Join-Path $SrcDir 'resources'
$uncovered = @()
if (Test-Path $resDir) {
    foreach ($f in (Get-ChildItem -Path $resDir -Recurse -File)) {
        if ($f.Name.StartsWith('.')) { continue }   # .gitattributes 之类是仓库元数据，不进包也正常
        $relToProj = Rel $f.FullName
        $relToProj = $relToProj.Substring('src/SideDesk/'.Length)   # csproj 里的路径以项目目录为根
        $hit = $false
        foreach ($rx in $patternRx) { if ($relToProj -match $rx) { $hit = $true; break } }
        if (-not $hit) { $uncovered += $relToProj }
    }
}
Write-Host ("    resources 下文件 {0} 个；未被声明 {1} 个" -f (@(Get-ChildItem -Path $resDir -Recurse -File -ErrorAction SilentlyContinue).Count), $uncovered.Count)
foreach ($u in $uncovered) {
    $errors.Add("随包资源未在 SideDesk.csproj 声明（不会进 bin/安装包）：$u")
}

# ---------------------------------------------------------------------------
Write-Host '[1b/3] csproj Include 模式必须真匹配到文件（防"模式在、文件没了"的静默失效）...'
# 曾经的盲区：`..\..\gateway\src\**\*.ts` 这类指向仓库内路径的模式被收集却永不校验，
# 删掉目录或写错路径时 CI 依旧全绿，直到运行时才发现"边车/资源不见了"。
# 两套候选集：csproj 里的模式以**项目目录**为基准；`..\..\` 开头的以**仓库根**为基准
$projPrefix = 'src/SideDesk/'
$projFiles = @(Get-ChildItem -Path $SrcDir -Recurse -File |
    Where-Object { $_.FullName -notmatch '[\\/](\.git|node_modules|bin|obj)[\\/]' } |
    ForEach-Object { (Rel $_.FullName).Substring($projPrefix.Length) })
$rootFiles = @(Get-ChildItem -Path $Root -Recurse -File |
    Where-Object { $_.FullName -notmatch '[\\/](\.git|node_modules|bin|obj)[\\/]' } |
    ForEach-Object { Rel $_.FullName })
function Test-PatternMatches([string]$pattern, [string[]]$files) {
    $rx = ConvertTo-Regex $pattern
    foreach ($f in $files) { if ($f -match $rx) { return $true } }
    return $false
}
$deadPatterns = 0
foreach ($p in $patterns) {
    if ($p -match '\$\(') { continue }                       # 含 MSBuild 属性，跳过
    $norm = $p -replace '\\', '/'
    if ($norm.StartsWith('../')) {
        # ../.. 出仓外再到仓库根：剥掉前导的 ../ 段
        $norm = ($norm -replace '^(\.\./)+', '')
        if (Test-PatternMatches $norm $rootFiles) { continue }
    } elseif (Test-PatternMatches $norm $projFiles) { continue }
    $deadPatterns++
    $errors.Add("csproj Include 模式匹配不到任何文件（路径写错或目录已被删）：$p")
}
Write-Host ("    死模式 {0} 个（共 {1} 条）" -f $deadPatterns, $patterns.Count)

# ---------------------------------------------------------------------------
Write-Host '[2/4] 二进制资产的行尾保护（WARN）...'
$binaryExt = @('.woff2', '.woff', '.ttf', '.otf', '.ttc', '.png', '.jpg', '.ico', '.dll', '.onnx', '.bin')
$needAttr = @()
if (Test-Path $resDir) {
    foreach ($f in (Get-ChildItem -Path $resDir -Recurse -File)) {
        if ($binaryExt -notcontains $f.Extension.ToLowerInvariant()) { continue }
        # 向上找到 resources 根，看沿途目录有没有声明 -text 的 .gitattributes
        $covered = $false
        $dir = $f.Directory
        while ($dir -and $dir.FullName.Length -ge $resDir.Length) {
            $attr = Join-Path $dir.FullName '.gitattributes'
            if (Test-Path $attr) {
                $t = Read-Utf8 $attr
                if ($t -match '(?m)^\s*[^\r\n#]*\s-text') { $covered = $true; break }
            }
            if ($dir.FullName -eq $resDir) { break }
            $dir = $dir.Parent
        }
        if (-not $covered) { $needAttr += (Rel $f.FullName) }
    }
}
Write-Host ("    二进制资产缺 -text 保护：{0} 个" -f $needAttr.Count)
foreach ($n in $needAttr) {
    $warns.Add("二进制资产所在目录建议加 .gitattributes（* -text -diff）：$n")
}

# ---------------------------------------------------------------------------
Write-Host '[3/4] WebView2 宿主的释放登记（宿主 src/SideDesk + plugins/，规则一致）...'
$wvTypes = @('WebView2', 'WebView2CompositionControl')
# #359：插件与宿主同一规则——插件自建 WebView2 而无 Dispose 路径，退出时同样吊住进程
$PluginsDir = Join-Path $Root 'plugins'
$csFiles = @()
if (Test-Path $PluginsDir) {
    $csFiles += @(Get-ChildItem -Path $PluginsDir -Recurse -Include '*.cs' -ErrorAction SilentlyContinue |
        Where-Object { $_.FullName -notmatch '[\\/](bin|obj|node_modules)[\\/]' })
}
$csFiles += @(Get-ChildItem -Path $SrcDir -Recurse -Include '*.cs' | Where-Object { $_.FullName -notmatch '[\\/](bin|obj)[\\/]' })
# App 是 partial 组（红线 8：巨类拆分）——释放名单可能落在任一分片，全组都要认
$appText = (@(Get-ChildItem -Path $SrcDir -Filter 'App*.cs' | Where-Object { $_.FullName -notmatch '[\\/](bin|obj)[\\/]' }) |
    ForEach-Object { Read-Utf8 $_.FullName }) -join "`n"
$instantiated = @{}   # 类型 → 文件列表
foreach ($f in $csFiles) {
    $t = Read-Utf8 $f.FullName
    foreach ($type in $wvTypes) {
        if ($t -notmatch ("new\s+($type)\s*[\(\{]")) { continue }
        if (-not $instantiated.ContainsKey($type)) { $instantiated[$type] = @() }
        $instantiated[$type] += (Rel $f.FullName)
        # 实例化文件必须自己有释放路径
        if ($t -notmatch '\.Dispose\(\)') {
            $errors.Add("实例化了 $type 但没有 Dispose 调用（退出时 WebView2 事件循环会吊住进程）：" + (Rel $f.FullName))
        }
    }
}
foreach ($type in $instantiated.Keys) {
    if ($appText -notmatch [regex]::Escape($type)) {
        $errors.Add("$type 未出现在 App.DisposeWebView2InVisualTree 的识别名单里——退出兜底够不着它（实例化于：$($instantiated[$type] -join ', ')）")
    }
}
Write-Host ("    实例化的 WebView2 家族类型：{0}" -f (($instantiated.Keys | Sort-Object) -join ', '))

# ---------------------------------------------------------------------------
Write-Host '[4/4] 音频格式字面量（ADR-0016）...'
$voiceDir = Join-Path $SrcDir 'Services\Voice'

function LineOf([string]$text, [int]$index) {
    $n = 1
    for ($i = 0; $i -lt $index -and $i -lt $text.Length; $i++) { if ($text[$i] -eq "`n") { $n++ } }
    return $n
}

# 豁免清单：每条必须写明理由，且必须**真的命中**——未命中的豁免报 WARN 要求删除，
# 这样清单不会随代码漂移而烂成一堆死条目。
# 三个守卫文件是 Phase 1 的「零行变更」冻结对象（ADR-0016 验收 3）：改它们会毁掉
# 「行为逐字节不变」的机器证明，所以那几处字面量是**已记账的债**，列在这里而不是偷偷留着。
$formatAllow = @(
    @{ File = 'src/SideDesk/Services/Voice/AudioFormatInfo.cs';   Line = 'SampleRate = 16000';   Reason = '规范格式的定义点本身' },
    @{ File = 'src/SideDesk/Services/Voice/VoiceSegmenter.cs';    Line = '16000 \* 2';          Reason = '冻结守卫文件（ADR-0016 验收 3，债）' },
    @{ File = 'src/SideDesk/Services/Voice/SpectralBands.cs';     Line = '16000\.0 / FftSize';  Reason = '冻结守卫文件（ADR-0016 验收 3，债）' },
    @{ File = 'src/SideDesk/Services/Voice/MicGainNormalizer.cs'; Line = 'SampleRate = 16000';  Reason = '冻结守卫文件（ADR-0016 验收 3，债）' }
)

$voiceCs = @(Get-ChildItem -Path $voiceDir -Recurse -Include '*.cs' -ErrorAction SilentlyContinue |
    Where-Object { $_.FullName -notmatch '[\\/](bin|obj)[\\/]' })

# 规则 A：采样率实参必须是 VoiceFormat.*（或变量），不许是裸数字
$rateCtors = 'new\s+WaveFormat\s*\(|new\s+SpeechAudioFormatInfo\s*\(|CreateIeeeFloatWaveFormat\s*\('
$ctorHits = 0

# 规则 B：裸采样率数字，豁免清单之外一律 ERROR
$rateLiteral = '\b(16000|22050|44100|48000)\b'
$litHits = 0
$allowUsed = New-Object 'System.Collections.Generic.HashSet[int]'

foreach ($f in $voiceCs) {
    $rel = Rel $f.FullName
    $text = Read-Utf8 $f.FullName
    # 注释里写采样率是在解释格式契约（AudioFormatInfo 的摘要就举了 new WaveFormat(16000,…) 当反例），
    # 不是硬编码。把注释**等长**替换成空格再扫：索引不变，LineOf 仍然准。
    $code = [regex]::Replace($text, '//[^\r\n]*', { param($m) ' ' * $m.Value.Length })

    foreach ($m in [regex]::Matches($code, $rateCtors)) {
        $ctorHits++
        $rest = $code.Substring($m.Index + $m.Length)
        $arg = ($rest -split '[,\)]')[0].Trim()
        if ($arg -match '^\d') {
            $errors.Add("音频构造用裸采样率（应用 VoiceFormat.*）：${rel}:$((LineOf $code $m.Index)) -> $arg")
        }
    }

    $lines = $code -split "`r?`n"
    for ($i = 0; $i -lt $lines.Count; $i++) {
        if ($lines[$i] -notmatch $rateLiteral) { continue }
        $litHits++
        $ok = $false
        for ($a = 0; $a -lt $formatAllow.Count; $a++) {
            if ($rel -ne $formatAllow[$a].File) { continue }
            if ($lines[$i] -notmatch $formatAllow[$a].Line) { continue }
            $ok = $true
            [void]$allowUsed.Add($a)
        }
        if (-not $ok) {
            $errors.Add("音频采样率裸字面量（应用 VoiceFormat.*）：${rel}:$($i + 1) -> $($lines[$i].Trim())")
        }
    }
}

Write-Host ("    扫 {0} 个文件：构造 {1} 处、采样率数字 {2} 处；豁免 {3}/{4} 条生效" -f `
    $voiceCs.Count, $ctorHits, $litHits, $allowUsed.Count, $formatAllow.Count)
for ($a = 0; $a -lt $formatAllow.Count; $a++) {
    if (-not $allowUsed.Contains($a)) {
        $warns.Add("音频格式豁免已失效，请删除该条：$($formatAllow[$a].File) / $($formatAllow[$a].Line)")
    }
}

# ---------------------------------------------------------------------------
Write-Host '[5/5] 纯静态 HTML 插件的分发覆盖（issue #196）...'
# 盲区：plugins/* 不在任何 csproj 与打包脚本的视野里——插件少一个 assets 文件、
# 或新加了纯静态插件却没进分发清单，CI 依旧全绿，直到用户那边「装不上」才暴露。
# 两条规则：plugin.json 引用的文件必须真的存在；无 csproj 的插件必须在分发清单里登记（双向）。
$marketManifest = Join-Path $pluginsDir 'market\manifest.json'
$declaredDirs = @()
if (Test-Path $marketManifest) {
    try {
        $mf = (Read-Utf8 $marketManifest) | ConvertFrom-Json
        foreach ($e in $mf.staticPlugins) { $declaredDirs += [string]$e.directory }
    } catch {
        $errors.Add("plugins/market/manifest.json 解析失败：$($_.Exception.Message)")
    }
} else {
    $errors.Add('缺 plugins/market/manifest.json——纯静态 HTML 插件没有分发清单，用户拿不到（issue #196）')
}

$staticPluginDirs = 0
$declaredMissing = 0
$pluginsPrefixLen = 'plugins/'.Length
if (Test-Path $pluginsDir) {
    $pluginJsons = @(Get-ChildItem -Path $pluginsDir -Recurse -Filter 'plugin.json' -File |
        Where-Object { $_.FullName -notmatch '[\\/](bin|obj)[\\/]' })
    foreach ($pj in $pluginJsons) {
        $pdir = $pj.Directory
        $relDir = (Rel $pdir.FullName).Substring($pluginsPrefixLen)
        $hasCsproj = @(Get-ChildItem -Path $pdir.FullName -Filter '*.csproj' -File).Count -gt 0
        try { $cfg = (Read-Utf8 $pj.FullName) | ConvertFrom-Json }
        catch {
            $errors.Add("plugin.json 解析失败：$(Rel $pj.FullName)：$($_.Exception.Message)")
            continue
        }
        # 引用的文件必须存在。两条豁免（都写明白，免得后来者以为规则漏了）：
        #   - entry 是**构建产物**（.dll）：源码目录里没有，构建后才出现在输出目录
        #   - icon 可能是 emoji（存量，红线 #10 允许存量不新增）：只有看起来像文件路径时才校验
        $refs = @()
        if ($cfg.moduleHtml) { $refs += [string]$cfg.moduleHtml }
        if ($cfg.settingsHtml) { $refs += [string]$cfg.settingsHtml }
        if ($cfg.xaml) { $refs += [string]$cfg.xaml }
        if ($cfg.entry -and ([string]$cfg.entry) -notmatch '\.dll$') { $refs += [string]$cfg.entry }
        if ($cfg.icon -and ([string]$cfg.icon) -match '\.\w{2,4}$') { $refs += [string]$cfg.icon }
        foreach ($rel in $refs) {
            if (-not (Test-Path (Join-Path $pdir.FullName $rel))) {
                $errors.Add("plugin.json 引用的文件不存在：$(Rel $pj.FullName) -> $rel")
            }
        }
        if (-not $hasCsproj) {
            $staticPluginDirs++
            if ($declaredDirs -notcontains $relDir) {
                $errors.Add("纯静态插件未进分发清单（plugins/market/manifest.json）：$relDir——用户装不上它")
            }
        }
    }
}
foreach ($d in $declaredDirs) {
    if (-not (Test-Path (Join-Path $pluginsDir $d))) {
        $declaredMissing++
        $errors.Add("分发清单登记的插件目录不存在：$d")
    }
}
Write-Host ("    纯静态插件 {0} 个；清单登记 {1} 个；登记但目录缺失 {2}" -f $staticPluginDirs, $declaredDirs.Count, $declaredMissing)

# ---------------------------------------------------------------------------
Write-Host ''
Write-Host '=== 问题摘要 ==='
Write-Host ("    ERROR: {0} | WARN: {1}" -f $errors.Count, $warns.Count)
foreach ($e in $errors) { Write-Host ("    - " + $e) -ForegroundColor Red }
foreach ($w in ($warns | Select-Object -First 5)) { Write-Host ("    - " + $w) -ForegroundColor Yellow }
if ($warns.Count -gt 5) { Write-Host ("    … 其余 {0} 处同类" -f ($warns.Count - 5)) }

if ($errors.Count -gt 0) { exit 1 }
exit 0
