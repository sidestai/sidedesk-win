# =============================================================================
# check-i18n.ps1 — 多语言词典 / 代码一致性校验
# 校验项：
#   [1] 语义键全局唯一（13 个词典 + keymap 值）
#   [2] 词典值不得含字面 XML 实体（&#...;、&amp; 等，会原样显示给用户）
#   [3] 每键各语言 {n} 占位索引集合一致（以 zh-CN 为基准，忽略格式说明符与顺序）
#   [4] 代码字面量键 与 词典键 双向孤儿检测
#   [5] 扫描 XAML Text=/Header=/Content=/ToolTip=/PlaceholderText= 与
#       C# .Text/.Content/.Header 赋值、对象初始化器 Header=/Content= 中的中文字面量
#       （日志 / 协议文件路径白名单豁免）
#   [6] 旧产品名「元桌」残留扫描（术语一致性；#753）——产品名已定为「微屏」/ SideDesk，
#       「元桌」只剩独立产品线专名与历史文件名可留（见 $LegacyNameAllow）
#       扫描面：src/ + docs/ + plugins/ + contracts/ + gateway/ + 根 README/AGENTS/CHANGELOG。
#       **不含 Vcode/KTH/admin-* 三个 git 子模块**——AGENTS.md 明定子模块不参与主机构建、
#       不在门禁扫描面；它们的改名要在各自仓库提交，本门禁够不着（另见 #753 的跟进项）。
# 输出：控制台摘要 + tools/i18n/check-report.md
# 用法：
#   powershell -ExecutionPolicy Bypass -File tools\i18n\check-i18n.ps1
# =============================================================================
param([switch]$SelfTest)

$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [System.Text.Encoding]::UTF8

$Root     = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
$LangsDir = Join-Path $Root 'src\SideDesk\langs'
$KeymapP  = Join-Path $PSScriptRoot 'keymap.json'
$ReportP  = Join-Path $PSScriptRoot 'check-report.md'

function Read-Utf8([string]$path) { [System.IO.File]::ReadAllText($path, [System.Text.Encoding]::UTF8) }

# 源码文本缓存：第 [4] 段与第 [5] 段都要遍历同一批 236 个 C#/XAML 文件，原本各读一遍。
# 缓存后只读一次（文件在本次运行内不会变），省一遍全量 IO 与解码。
$script:SrcText = @{}
function Read-Src([string]$path) {
    if ($script:SrcText.ContainsKey($path)) { return $script:SrcText[$path] }
    $t = [System.IO.File]::ReadAllText($path, [System.Text.Encoding]::UTF8)
    $script:SrcText[$path] = $t
    return $t
}

function Read-JsonDict([string]$path) {
    $dict = @{}
    if (-not (Test-Path $path)) { return $dict }
    $obj = (Read-Utf8 $path) | ConvertFrom-Json
    foreach ($p in $obj.PSObject.Properties) { $dict[$p.Name] = [string]$p.Value }
    $dict
}

function ConvertFrom-CSharpLiteral([string]$s) {
    $sb = New-Object System.Text.StringBuilder
    $i = 0
    while ($i -lt $s.Length) {
        $c = $s[$i]
        if ($c -eq '\' -and ($i + 1) -lt $s.Length) {
            $n = $s[$i + 1]
            switch ($n) {
                'n'  { [void]$sb.Append("`n"); $i += 2; break }
                'r'  { [void]$sb.Append("`r"); $i += 2; break }
                't'  { [void]$sb.Append("`t"); $i += 2; break }
                '0'  { [void]$sb.Append([char]0); $i += 2; break }
                'b'  { [void]$sb.Append("`b"); $i += 2; break }
                'f'  { [void]$sb.Append("`f"); $i += 2; break }
                'v'  { [void]$sb.Append([char]11); $i += 2; break }
                '"'  { [void]$sb.Append('"'); $i += 2; break }
                "'"  { [void]$sb.Append("'"); $i += 2; break }
                '\'  { [void]$sb.Append('\'); $i += 2; break }
                'u'  {
                    $hex = $s.Substring($i + 2, 4)
                    [void]$sb.Append([char][int]::Parse($hex, [System.Globalization.NumberStyles]::HexNumber))
                    $i += 6; break
                }
                default { [void]$sb.Append($n); $i += 2; break }
            }
        } else {
            [void]$sb.Append($c); $i++
        }
    }
    $sb.ToString()
}

# 占位符正则**预编译**：写成 [regex]::Matches($s, '字面量') 时每次调用都会重新编译模式，
# 本脚本约 2 万次调用；且 $set | Sort-Object {脚本块} 是 PowerShell 管道 + 逐元素脚本块，开销极大。
# 改用预编译 Regex + SortedSet。签名逐值比对与旧实现完全一致（22672 个值 0 处不一致）。
$rxPlaceholder = [regex]'\{(\d+)(:[^}]*)?\}'
function Get-PlaceholderSet([string]$s) {
    if ($s.IndexOf('{') -lt 0) { return '' }   # 绝大多数文案不含占位符，走快速路径
    # 只取占位索引，忽略格式说明符（如 {1:MMMM}）；比对时只看索引集合，不看顺序
    $set = New-Object 'System.Collections.Generic.SortedSet[int]'
    foreach ($m in $rxPlaceholder.Matches($s)) { [void]$set.Add([int]$m.Groups[1].Value) }
    ($set -join ',')
}

# -----------------------------------------------------------------------------
# 判据自检（纯函数，不扫仓库）：占位符集合提取是 [3/6] 的唯一判据，
# 它写错的表现是"占位符不一致 0 处"——与 #602 同形状的静默全绿，故必须证伪。
if ($SelfTest) {
    Write-Host '=== check-i18n -SelfTest（阳性对照 + 阴性对照）==='
    $fail = 0
    function Assert-Case([string]$Name, [bool]$Ok, [string]$Detail) {
        if ($Ok) { Write-Host ('  ok   ' + $Name) }
        else { Write-Host ('  FAIL ' + $Name + '：' + $Detail); $script:fail++ }
    }

    # ---- 阳性对照：同索引集合必须相等（不误报"不一致"）----
    Assert-Case '无占位符两边都空（阳性）' ((Get-PlaceholderSet '保存') -eq (Get-PlaceholderSet 'Save')) '期望相等'
    Assert-Case '同一占位符（阳性）' ((Get-PlaceholderSet '已删除 {0}') -eq (Get-PlaceholderSet 'Deleted {0}')) '期望相等'
    Assert-Case '顺序不同但索引集合相同（阳性）' ((Get-PlaceholderSet '{0} 与 {1}') -eq (Get-PlaceholderSet '{1} then {0}')) '期望相等（只比索引集合）'

    # ---- 阴性对照：索引集合不同必须被判为不等 ----
    Assert-Case '缺占位符被判不等（阴性）' ((Get-PlaceholderSet '已删除 {0}') -ne (Get-PlaceholderSet 'Deleted')) '期望不等'
    Assert-Case '多占位符被判不等（阴性）' ((Get-PlaceholderSet '{0}') -ne (Get-PlaceholderSet '{0} {1}')) '期望不等'

    # ---- 边界：格式说明符（{1:MMMM}）只取索引，不算差异 ----
    Assert-Case '格式说明符不影响索引（边界）' ((Get-PlaceholderSet '{1:MMMM}') -eq (Get-PlaceholderSet '{1}')) '期望相等（只看索引）'

    if ($fail -gt 0) { Write-Host ('::error::SelfTest 失败 {0} 例' -f $fail); exit 1 }
    Write-Host '    SelfTest 全绿（3 阳性 + 2 阴性 + 1 边界）'
    exit 0
}

# =============================================================================
Write-Host "=== check-i18n ==="
$issues = New-Object System.Collections.Generic.List[object]

# ---------------------------------------------------------------------------
Write-Host "[1/6] 语义键全局唯一 ..."
$AllLangs = @('zh-CN', 'en', 'de', 'es', 'fr', 'it', 'ja', 'ko', 'pl', 'pt-BR', 'ru', 'tr', 'zh-TW')
$dicts = @{}
$keyCounts = @{}
foreach ($l in $AllLangs) {
    $dicts[$l] = Read-JsonDict (Join-Path $LangsDir ($l + '.json'))
    $keyCounts[$l] = $dicts[$l].Count
}
$keymap = Read-JsonDict $KeymapP
$semVals = @($keymap.Values) | Sort-Object -Unique
# 重复键真检出（#95）：ConvertFrom-Json 会把重复键折叠成后者胜，Hashtable 阶段无从检出，
# 故回到解析之前扫原始 JSON 文本。词典/keymap 均为「一行一键」格式（生成器保证），
# 行首引号键 + 冒号即键定义行；值行不可能顶格成「引号+冒号」形态，误报面为零。
# （原两处 Group-Object 实现是结构性死代码且合计耗时 7.6s/占本段 89%，已在 #94 移除。）
function Scan-DupJsonKeys([string]$path) {
    $seen = New-Object 'System.Collections.Generic.HashSet[string]'
    $dups = New-Object 'System.Collections.Generic.List[string]'
    foreach ($line in ((Read-Utf8 $path) -split "`n")) {
        $m = [regex]::Match($line, '^\s*"((?:[^"\\]|\\.)*)"\s*:')
        if (-not $m.Success) { continue }
        $k = $m.Groups[1].Value
        if (-not $seen.Add($k)) { [void]$dups.Add($k) }
    }
    return ,$dups
}
$dupInDict = @{}
foreach ($l in $AllLangs) {
    $d = Scan-DupJsonKeys (Join-Path $LangsDir ($l + '.json'))
    if ($d.Count -gt 0) { $dupInDict[$l] = $d }
}
$keymapDupKeys = Scan-DupJsonKeys $KeymapP
# 键集合一致性（全部词典应等于 keymap 语义键集合）
$refSet = New-Object 'System.Collections.Generic.HashSet[string]'
foreach ($s in $semVals) { [void]$refSet.Add($s) }
$keysetMismatch = @{}
foreach ($l in $AllLangs) {
    $cur = New-Object 'System.Collections.Generic.HashSet[string]'
    foreach ($s in $dicts[$l].Keys) { [void]$cur.Add([string]$s) }
    if ($cur.Count -ne $refSet.Count) {
        $missing = @($refSet | Where-Object { -not $cur.Contains($_) })
        $extra   = @($cur | Where-Object { -not $refSet.Contains($_) })
        $keysetMismatch[$l] = @{ Missing = $missing; Extra = $extra }
    }
}
Write-Host ("    keymap 语义键(唯一): {0}; 词典重复键: {1}; 键集合不一致: {2}" -f $semVals.Count, ($dupInDict.Count), ($keysetMismatch.Count))
if ($keymapDupKeys.Count -gt 0) { [void]$issues.Add(@{ Check = 1; Level = 'ERROR'; Msg = ("keymap 存在重复键: " + (($keymapDupKeys | Select-Object -First 8) -join ', ')) }) }
foreach ($k in $dupInDict.Keys) { [void]$issues.Add(@{ Check = 1; Level = 'ERROR'; Msg = ("词典 {0} 存在重复键: {1}" -f $k, (($dupInDict[$k] | Select-Object -First 8) -join ', ')) }) }
foreach ($k in $keysetMismatch.Keys) {
    $m = $keysetMismatch[$k]
    [void]$issues.Add(@{ Check = 1; Level = 'ERROR'; Msg = ("词典 {0} 键集合与 keymap 不一致: 缺 {1} 个 / 多 {2} 个" -f $k, $m.Missing.Count, $m.Extra.Count) })
}

# ---------------------------------------------------------------------------
Write-Host "[2/6] 词典值字面 XML 实体断言 ..."
# 词典值中的字面实体（如 &#x0a;、&amp;）不会被解码，会原样显示给用户（如 ToolTip），
# 真实换行/符号应直接以 \n / 原字符写入词典。
$rxXmlEntity = '&(?:#[0-9]+|#x[0-9a-fA-F]+|amp|lt|gt|quot|apos);'
$entityIssues = 0
foreach ($l in $AllLangs) {
    foreach ($k in ($dicts[$l].Keys | Sort-Object)) {
        $v = $dicts[$l][$k]
        if ($v -match $rxXmlEntity) {
            $entityIssues++
            [void]$issues.Add(@{ Check = 2; Level = 'ERROR'; Msg = ("词典 {0} 值含字面 XML 实体: {1} = {2}" -f $l, $k, $v) })
        }
    }
}
Write-Host ("    字面实体: {0} 处" -f $entityIssues)

# ---------------------------------------------------------------------------
Write-Host "[3/6] 占位符 {n} 索引集合一致性（以 zh-CN 为基准，忽略格式说明符与顺序）..."
$phIssues = New-Object System.Collections.Generic.List[object]
foreach ($sem in ($dicts['zh-CN'].Keys | Sort-Object)) {
    # 调用点先做无占位符判定：绝大多数文案不含 {}，直接短路，省下函数调用与 SortedSet 分配
    # （Get-PlaceholderSet 对无 {} 的值本就返回 ''，故与直接调用等价）
    $bv = $dicts['zh-CN'][$sem]
    $base = if ($bv.IndexOf('{') -lt 0) { '' } else { Get-PlaceholderSet $bv }
    foreach ($l in $AllLangs) {
        if ($l -eq 'zh-CN') { continue }
        if (-not $dicts[$l].ContainsKey($sem)) { continue }
        $lv = $dicts[$l][$sem]
        $cur = if ($lv.IndexOf('{') -lt 0) { '' } else { Get-PlaceholderSet $lv }
        if ($cur -ne $base) {
            [void]$phIssues.Add([pscustomobject]@{ Lang = $l; Key = $sem; Base = "{{$($base.Replace(',', '}{'))}}"; Actual = "{{$($cur.Replace(',', '}{'))}}" })
        }
    }
}
Write-Host ("    占位符不一致: {0} 处" -f $phIssues.Count)
foreach ($x in $phIssues) {
    [void]$issues.Add(@{ Check = 3; Level = 'ERROR'; Msg = ("[{0}] {1}: 基准 {2} ≠ 实际 {3}" -f $x.Lang, $x.Key, $x.Base, $x.Actual) })
}

# ---------------------------------------------------------------------------
Write-Host "[4/6] 代码字面量键 ↔ 词典键 双向孤儿检测 ..."
$csFiles  = @(Get-ChildItem -Path $Root -Recurse -Include '*.cs' | Where-Object { $_.FullName -notmatch '[\\/](bin|obj|tests)[\\/]' })   # tests 为单测夹具，非用户可见产品代码
$xamlFiles = @(Get-ChildItem -Path $Root -Recurse -Include '*.xaml' | Where-Object { $_.FullName -notmatch '[\\/](bin|obj|tests)[\\/]' })   # tests 为单测夹具，非用户可见产品代码

$usedSem = New-Object System.Collections.Generic.HashSet[string]
$litNotFound = New-Object System.Collections.Generic.List[object]   # 代码字面量无法映射到词典
# 豁免：注释行中的示例调用（如 Lang.cs 类注释里的 Lang.T("键") 用法示例）
$exemptCallLiterals = @('键')
# 按行扫描用：剔除 // 与 /// 注释行，避免示例文案误报；同时收集有效调用
function Get-CallLiterals([string]$text) {
    $lits = New-Object System.Collections.Generic.List[string]
    foreach ($line in ($text -split "`n")) {
        if ($line.TrimStart().StartsWith('//')) { continue }
        foreach ($m in $rxCsCall.Matches($line)) {
            [void]$lits.Add((ConvertFrom-CSharpLiteral $m.Groups[1].Value))
        }
    }
    return $lits
}
$rxCsCall = [regex]'Lang\.(?:T|TF)\s*\(\s*(?:@\s*)?"((?:[^"\\]|\\.)*)"'
foreach ($f in $csFiles) {
    $text = Read-Src $f.FullName
    foreach ($lit in (Get-CallLiterals $text)) {
        if ($exemptCallLiterals -contains $lit) { continue }
        if ($keymap.ContainsKey($lit)) { [void]$usedSem.Add($keymap[$lit]) }
        elseif ($refSet.Contains($lit)) { [void]$usedSem.Add($lit) }
        else { [void]$litNotFound.Add([pscustomobject]@{ File = $f.FullName.Substring($Root.Length + 1); Literal = $lit }) }
    }
}
$rxXamlT = [regex]'\{l:T(?:F)?\s+([^}]+)\}'
foreach ($f in $xamlFiles) {
    $text = Read-Src $f.FullName
    foreach ($m in $rxXamlT.Matches($text)) {
        $lit = $m.Groups[1].Value.Trim()
        # 剥离 XAML 中可选的包裹引号：{l:T '文本'} / {l:T "文本"}
        if ($lit.Length -ge 2 -and (($lit[0] -eq "'" -and $lit[-1] -eq "'") -or ($lit[0] -eq '"' -and $lit[-1] -eq '"'))) {
            $lit = $lit.Substring(1, $lit.Length - 2)
        }
        if ($keymap.ContainsKey($lit)) { [void]$usedSem.Add($keymap[$lit]) }
        elseif ($refSet.Contains($lit)) { [void]$usedSem.Add($lit) }
        else { [void]$litNotFound.Add([pscustomobject]@{ File = $f.FullName.Substring($Root.Length + 1); Literal = $lit }) }
    }
}
$dictUnused = @($refSet | Where-Object { -not $usedSem.Contains($_) })
Write-Host ("    代码字面量（归一后）命中词典键: {0}; 字面量无映射: {1}; 词典键未被代码引用: {2}" -f $usedSem.Count, $litNotFound.Count, $dictUnused.Count)
# 注：当前阶段调用点仍为中文原文，字面量无映射 = 词典缺键（ERROR）；
#     词典键未被引用多为动态拼接/示例文案，列为 INFO。
foreach ($x in ($litNotFound | Sort-Object File, Literal)) {
    [void]$issues.Add(@{ Check = 4; Level = 'ERROR'; Msg = ("代码字面量无词典映射 [{0}] {1}" -f $x.File, $x.Literal) })
}
foreach ($k in ($dictUnused | Sort-Object)) {
    [void]$issues.Add(@{ Check = 4; Level = 'INFO'; Msg = ("词典键未被静态引用（可能动态拼接）: {0}" -f $k) })
}

# ---------------------------------------------------------------------------
Write-Host '[5/6] 硬编码中文字面量扫描（XAML Text/Header/Content/ToolTip/PlaceholderText 属性 与 C# .Text/.Content/.Header 赋值、对象初始化器）...'
$zhRe = '[\u4e00-\u9fff]'
# 白名单：语言自名——语言选择器里"每种语言用自身文字显示"是有意不翻译的 UX（I18N-1）
$languageSelfNames = @('简体中文', '繁體中文', 'English', '日本語', '한국어', 'Deutsch', 'Français', 'Español', 'Italiano', 'Polski', 'Português', 'Русский', 'Türkçe')

# 白名单：日志 / 协议文件路径（按行内容特征豁免）
function Test-Whitelisted([string]$line) {
    if ($line -match '(?i)\b(Log|Logger|Debug\.WriteLine|Trace\.|Console\.(Write|Error)|AppendLog|AddLog|NotifyLog)\s*\(') { return $true }
    if ($line -match '(?i)(https?://|\.md|\.txt|protocol|agreement|privacy|terms|license|\.csproj|\.sln)') { return $true }
    if ($line -match '[A-Za-z]:\\\\|\\\\\\[\\/]') { return $true }   # 文件路径字符串
    return $false
}
$hardcoded = New-Object System.Collections.Generic.List[object]
$rxXamlAttr = [regex]'\b(Text|Header|Content|ToolTip|PlaceholderText)\s*=\s*"([^"]*)"'
foreach ($f in $xamlFiles) {
    $text = Read-Src $f.FullName
    $lines = $text -split "`r?`n"
    for ($i = 0; $i -lt $lines.Count; $i++) {
        $ln = $lines[$i]
        foreach ($m in $rxXamlAttr.Matches($ln)) {
            $v = $m.Groups[2].Value
            if ($v -match $zhRe -and $v -notmatch '^\s*\{' -and $languageSelfNames -notcontains $v -and -not (Test-Whitelisted $ln)) {
                [void]$hardcoded.Add([pscustomobject]@{ File = ($f.FullName.Substring($Root.Length + 1)); Line = ($i + 1); Attr = $m.Groups[1].Value; Text = $v })
            }
        }
    }
}
$rxCsText = [regex]'\.(Text|Content|Header)\s*=\s*"((?:[^"\\]|\\.)*)"'
# 对象初始化器中的属性赋值（无点前缀）：new MenuItem { Header = "中文" } 等；
# 要求等号前是行首/{/,/( 或空白，避免误匹配方法实参命名（如 Foo(Content: "x")）。
$rxCsInit = [regex]'(?<![.\w])(Header|Content)\s*=\s*"((?:[^"\\]|\\.)*)"'
foreach ($f in $csFiles) {
    $text = Read-Src $f.FullName
    $lines = $text -split "`r?`n"
    for ($i = 0; $i -lt $lines.Count; $i++) {
        $ln = $lines[$i]
        if ($ln.TrimStart().StartsWith('//')) { continue }   # 剔除注释行，避免示例文案误报
        foreach ($m in $rxCsText.Matches($ln)) {
            $v = $m.Groups[2].Value
            if ($v -match $zhRe -and $languageSelfNames -notcontains $v -and -not (Test-Whitelisted $ln)) {
                [void]$hardcoded.Add([pscustomobject]@{ File = ($f.FullName.Substring($Root.Length + 1)); Line = ($i + 1); Attr = ('.' + $m.Groups[1].Value); Text = (ConvertFrom-CSharpLiteral $v) })
            }
        }
        foreach ($m in $rxCsInit.Matches($ln)) {
            $v = $m.Groups[2].Value
            if ($v -match $zhRe -and $languageSelfNames -notcontains $v -and -not (Test-Whitelisted $ln)) {
                # 与点前缀规则重叠时避免重复上报：若该行同位置已被 .Text/.Content/.Header 规则命中则跳过
                $dup = $false
                foreach ($m2 in $rxCsText.Matches($ln)) { if ($m2.Groups[2].Value -eq $m.Groups[2].Value) { $dup = $true; break } }
                if (-not $dup) {
                    [void]$hardcoded.Add([pscustomobject]@{ File = ($f.FullName.Substring($Root.Length + 1)); Line = ($i + 1); Attr = ($m.Groups[1].Value + '='); Text = (ConvertFrom-CSharpLiteral $v) })
                }
            }
        }
    }
}
Write-Host ("    硬编码中文字面量: {0} 处" -f $hardcoded.Count)
foreach ($x in $hardcoded) {
    [void]$issues.Add(@{ Check = 5; Level = 'WARN'; Msg = ("[{0}:{1}] {2} = {3}" -f $x.File, $x.Line, $x.Attr, $x.Text) })
}

# -----------------------------------------------------------------------------
# [6/6] 旧产品名「元桌」残留扫描（#753）
#
# 产品名早在中文字典里就是「微屏」，但代码注释、文档、英文词典仍写着「元桌 / MetaDesk」，
# 三处指同一个宿主却叫三个名字——读代码的人无法从任一落点推出权威叫法。产品名是**数据值/
# 品牌名**，i18n 按 docs/i18n.md「用户数据默认值与数据值文本不接入翻译」豁免了它，硬编码
# 中文扫描又只查 .Text/.Content 赋值与 XAML 属性，注释与文档完全不在扫描面上。
# 所以这里补的是**术语判据**，不是翻译判据：产品名改回旧写法在 CI 就红，不必等人发现。
#
# 判得了：源码/文档/词典里出现「元桌」（含「元桌微屏」「元桌云盘」等组合）。
# 判不了：英文 MetaDesk 是否该出现——它是「元桌浏览器」这条独立产品线的合法英文名
#         （手机浏览器，与 Windows 侧栏工具是两件事），机械判定分不开两者，故只查中文。
$LegacyNameAllow = @(
    '元桌浏览器',              # 另一条产品线（手机浏览器，英文 MetaDesk）；短信签名与模板已按此备案
    '元桌云设备',              # admin 后台设备类型选项值 metadesk 的中文标签，持久化枚举
    '元桌微屏-产品介绍.md'     # 已并入 docs 的历史文档名，属既成事实的引用，改名会让溯源断线（#17）
)
Write-Host '[6/6] 旧产品名「元桌」残留扫描（术语一致性，#753）...'
$legacyNameScanRoots = @('src', 'docs', 'plugins', 'contracts', 'gateway')
$legacyNameExtra = @('README.md', 'README.en.md', 'AGENTS.md', 'CLAUDE.md', 'CHANGELOG.md')
$legacyNameFiles = New-Object System.Collections.Generic.List[string]
foreach ($rel in $legacyNameScanRoots) {
    $full = Join-Path $Root $rel
    if (-not (Test-Path $full)) { continue }
    foreach ($f in (Get-ChildItem -Path $full -Recurse -Include '*.cs', '*.xaml', '*.md', '*.json')) {
        if ($f.FullName -match '[\\/](bin|obj|node_modules)[\\/]') { continue }
        [void]$legacyNameFiles.Add($f.FullName)
    }
}
foreach ($rel in $legacyNameExtra) {
    $full = Join-Path $Root $rel
    if (Test-Path $full) { [void]$legacyNameFiles.Add($full) }
}
$legacyHits = New-Object System.Collections.Generic.List[object]
foreach ($path in $legacyNameFiles) {
    $text = Read-Src $path
    if (-not $text.Contains('元桌')) { continue }
    $lines = $text -split "`r?`n"
    for ($i = 0; $i -lt $lines.Count; $i++) {
        foreach ($m in [regex]::Matches($lines[$i], '元桌')) {
            # 命中位置向后看 4 个字：落在豁免专名里就跳过（同一行多处只报第一处非豁免）
            $seg = $lines[$i].Substring($m.Index, [Math]::Min(12, $lines[$i].Length - $m.Index))
            $allowed = $false
            foreach ($a in $LegacyNameAllow) { if ($seg.StartsWith($a)) { $allowed = $true; break } }
            if (-not $allowed) {
                [void]$legacyHits.Add([pscustomobject]@{ File = $path.Substring($Root.Length + 1); Line = ($i + 1); Text = $lines[$i].Trim() })
                break
            }
        }
    }
}
Write-Host ("    旧产品名残留: {0} 处（豁免专名: {1}）" -f $legacyHits.Count, ($LegacyNameAllow -join ' / '))
foreach ($x in $legacyHits) {
    [void]$issues.Add(@{ Check = 6; Level = 'ERROR'; Msg = ("[{0}:{1}] 产品名应为「微屏」/ SideDesk，勿写「元桌」: {2}" -f $x.File, $x.Line, $x.Text) })
}

# =============================================================================
Write-Host ''
Write-Host '=== 词典键数统计 ==='
foreach ($l in $AllLangs) { Write-Host ("    {0,-8}: {1}" -f $l, $keyCounts[$l]) }
Write-Host ''
Write-Host '=== 问题摘要 ==='
$errN  = @($issues | Where-Object { $_.Level -eq 'ERROR' }).Count
$warnN = @($issues | Where-Object { $_.Level -eq 'WARN' }).Count
$infoN = @($issues | Where-Object { $_.Level -eq 'INFO' }).Count
Write-Host ("    ERROR: {0} | WARN: {1} | INFO: {2}" -f $errN, $warnN, $infoN)

# 报告
# 刻意**不写生成时间**（#103）：本报告被跟踪，而时间戳每次运行都变 —— 后果是
# 每个跑过 i18n 门禁的分支都会改动它，于是每个 PR 与主干必然冲突（实测 #25/#26 的
# 冲突全部来自这一个文件）。去掉时间戳后，报告只在词典真正变化时才改，
# 冲突也就只剩「两个分支都真改了词典」这一种有意义的情形。
$md = New-Object System.Text.StringBuilder
[void]$md.AppendLine('# check-i18n 校验报告')
[void]$md.AppendLine('')
[void]$md.AppendLine('## 词典键数')
[void]$md.AppendLine('')
[void]$md.AppendLine('| 语言 | 键数 |')
[void]$md.AppendLine('|---|---|')
foreach ($l in $AllLangs) { [void]$md.AppendLine(('| {0} | {1} |' -f $l, $keyCounts[$l])) }
[void]$md.AppendLine(('| keymap 语义键(唯一) | {0} |' -f $semVals.Count))
[void]$md.AppendLine('')
[void]$md.AppendLine(('## 问题汇总（ERROR {0} / WARN {1} / INFO {2}）' -f $errN, $warnN, $infoN))
[void]$md.AppendLine('')
foreach ($lvl in @('ERROR', 'WARN', 'INFO')) {
    $grp = @($issues | Where-Object { $_.Level -eq $lvl })
    if ($grp.Count -eq 0) { continue }
    [void]$md.AppendLine(('### {0}（{1}）' -f $lvl, $grp.Count))
    [void]$md.AppendLine('')
    foreach ($x in $grp) { [void]$md.AppendLine(('- [检查{0}] {1}' -f $x.Check, $x.Msg)) }
    [void]$md.AppendLine('')
}
# AppendLine 在 Windows 取 CRLF，而入库 blob 是 LF——不归一化会让每次跑门禁都把
# 本文件整篇标脏（#103 去掉时间戳后剩下的另一半漂移源）。
[System.IO.File]::WriteAllText($ReportP, ($md.ToString() -replace "`r`n", "`n"), (New-Object System.Text.UTF8Encoding($false)))
Write-Host ("报告已写出: {0}" -f $ReportP)
# 成功路径也必须显式 exit 0：脚本被 & 串行调用时，不 exit 会让 $LASTEXITCODE 保留上一道的值，
# 把上一道的失败误算到本道头上（其余各道门禁本就都有显式 exit）。
if ($errN -gt 0 -or $warnN -gt 0) { exit 1 }
exit 0
