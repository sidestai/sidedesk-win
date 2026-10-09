# =============================================================================
# check-ui-yaml.ps1 — YAML 声明界面的门禁（快道）
#
# 为什么需要它（ADR-0017 / 0021）：**仓库此前没有任何门禁读 YAML** ——
# check-i18n 只遍历 *.cs / *.xaml，check-registry 是 *.cs + *.md，
# 解耦/接线/主题只扫 *.cs，check-style 扫 *.cs + *.xaml。
# 所以界面一旦搬进 YAML，就会**静默绕过 13 语言词典与主题约束，且没有红灯**。
# 这条门禁就是那个洞的补丁，必须**先于任何生产 YAML 落地**。
#
# 三条规则：
#   G1 i18n   —— YAML 内不得出现 CJK（含注释，不留后门）；文本槽位必须是
#                '@domain.key' 或 '{path}'。icon 槽位豁免（它不翻译）。
#   G2 主题   —— 不得出现 hex / rgb() 字面量；token 槽位的值必须存在于 tokens.v1.json。
#                （顺带补上 check-theme-coupling 的 hardcodedColor 正则不匹配 hex 的缺口）
#   G3 节点   —— type 必须在 nodes.v1.json；不在注册表里出现过的属性名报 WARN（防拼错静默生效）
#
# ⚠️ **快道的能力边界（诚实声明）**：这里是**词法扫描，不是 YAML 解析**。
#    - 能做到：后缀扫描、CJK/hex 正则、按属性名的 token 解析、type 白名单。
#    - **做不到**：「某属性是否属于该节点」「根对象是否有未知键」—— 那需要真实解析。
#      计划明确「不要用 PowerShell 写 YAML 解析器」，所以那部分归**权威道**
#      （单元测试，用 YamlDotNet + 真实渲染器类型）。
#      本脚本**不谎称**自己覆盖了那些。
#
# 阳性对照：powershell -File tools/check-ui-yaml.ps1 -SelfTest
#   （用内嵌夹具跑三条规则，每条都必须变红 —— 见本文件末尾）
#
# 退出码：ERROR>0 → 1（WARN 只报告）
# =============================================================================
param([switch]$SelfTest)

$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [System.Text.Encoding]::UTF8

$Root     = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$UiRes    = Join-Path $Root 'src\SideDesk\resources\ui'
$Tokens   = Join-Path $UiRes 'tokens.v1.json'
$Nodes    = Join-Path $UiRes 'nodes.v1.json'
$Presets  = Join-Path $UiRes 'presets.v1.json'

function Read-Utf8([string]$path) { [System.IO.File]::ReadAllText($path, [System.Text.Encoding]::UTF8) }
function Rel([string]$full) { $full.Substring($Root.Length + 1).Replace('\', '/') }

# 正则（与原脚本一贯做法一致：集中在此，便于评审）
$RxCjk    = '[一-鿿　-〿＀-￯]'
$RxHex    = '#[0-9a-fA-F]{3,8}\b'
$RxRgb    = '\brgba?\s*\('
$RxKeyRef = '^@[A-Za-z0-9_.]+$'      # 走 Lang.T 的键
$RxBinding= '^\{[^}]+\}$'            # 数据绑定路径
$RxYamlMap= '^\s*([A-Za-z_][A-Za-z0-9_.-]*)\s*:\s*(.*)$'

# ---------- 载入注册表 ----------
if (-not (Test-Path $Tokens)) { Write-Host "tokens.v1.json 不存在：$Tokens" -ForegroundColor Red; exit 1 }
if (-not (Test-Path $Nodes))  { Write-Host "nodes.v1.json 不存在：$Nodes"  -ForegroundColor Red; exit 1 }

$tokenReg = (Read-Utf8 $Tokens) | ConvertFrom-Json
$nodeReg  = (Read-Utf8 $Nodes)  | ConvertFrom-Json

$brushTokens  = @($tokenReg.brush.PSObject.Properties.Name)
$colorTokens  = @($tokenReg.color.PSObject.Properties.Name)
$fontTokens   = @($tokenReg.font.PSObject.Properties.Name)
$radiusTokens = @($tokenReg.radius.PSObject.Properties.Name)
# 随包常量（tokens.v1.json 的 constant 段）：颜色类的**主题无关**常量（如活跃度色阶）。
# 只对 brush 槽位生效 —— 与渲染器 UiRegistries.ResourceKey 的回落规则必须一致，
# 否则会出现"一条道放过、另一条道拒"或"校验过了但渲染时查不到键"。
$constTokens  = @($tokenReg.constant.PSObject.Properties.Name)

# 节点名 → 声明（props / bindable / events）
$nodeTable = @{}
foreach ($p in $nodeReg.nodes.PSObject.Properties) { $nodeTable[$p.Name] = $p.Value }

# 样式聚合注册表（ADR-0022）：默认值表（G7）与 style 词表 —— 与渲染器（UiRegistries）读同一份，
# 同判据两道（ADR-0021 §2 的对齐规矩）。presets 段（布局预设）的骨架在此扫描：
# 节点类型/属性/token/占位符 —— C# 侧 UiRegistries.Load 在载入期做**同判据**校验（违约即抛）。
$presetReg = (Read-Utf8 $Presets) | ConvertFrom-Json
$defaultsReg = @{}
foreach ($p in $presetReg.defaults.PSObject.Properties) { $defaultsReg[$p.Name] = [string]$p.Value }
$styleTable = @{}
foreach ($p in $presetReg.styles.PSObject.Properties) { $styleTable[$p.Name] = $true }
$presetTable = @{}
foreach ($p in $presetReg.presets.PSObject.Properties) { $presetTable[$p.Name] = $p.Value }
# （预设参数名并入 knownKeys 的循环在 knownKeys 构建之后 —— 别上移，#145 踩过顺序坑）

# 两类「属性名 → 期望的类型」，跨所有节点取并集：
#   文本槽位（值必须是 @key 或 {path}）
#   主题槽位（值必须是对应 tokens 表里的语义名）
$textProps  = @{}
$themeProps = @{}   # 属性名 → 'brush' | 'color' | 'font' | 'radius'
foreach ($node in $nodeTable.Values) {
    foreach ($pp in $node.props.PSObject.Properties) {
        $val = $pp.Value
        $kind = if ($val -is [string]) { $val } else { $val.kind }
        switch ($kind) {
            'textToken'   { $textProps[$pp.Name]  = $true }
            'colorToken'  { $themeProps[$pp.Name] = 'brush' }
            'sizeToken'   { $themeProps[$pp.Name] = 'font' }
            'radiusToken' { $themeProps[$pp.Name] = 'radius' }
        }
    }
}
# 图标槽位的豁免**由 kind 表达，不由属性名表达**：`glyph` 不是 textToken，所以它压根不会被加进
# $textProps，无需在这里按名字特判。
# 历史：这里原有一行 `$textProps.Remove('icon')`，但注册表里的图标槽位叫 `glyph`
# （Button.icon 在 P1 从注册表移除了），那行于是变成**删不掉任何东西的死代码** ——
# 名称型特例会随改名静默失效。这也是把它换成 kind 判定的原因。

# 所有在注册表里出现过的属性名（用于"拼错检测"）
$knownProps = New-Object 'System.Collections.Generic.HashSet[string]'
foreach ($node in $nodeTable.Values) {
    foreach ($pp in $node.props.PSObject.Properties)  { [void]$knownProps.Add($pp.Name) }
    foreach ($bp in $node.bindable.PSObject.Properties) { [void]$knownProps.Add($bp.Name) }
}
# 节点的**结构性键**与**事件名**也必须在白名单里，否则它们会被"拼错检测"误报成 WARN。
# 结构性键是 YAML 的骨架（不是任何节点的 props）；事件名从注册表的 events 数组**推导**，
# 而不是再手抄一份 —— 手抄的那份会随注册表改动静默过期。
$knownKeys = New-Object 'System.Collections.Generic.HashSet[string]'
foreach ($k in $knownProps) { [void]$knownKeys.Add($k) }
foreach ($k in @('schema','id','title','icon','category','card','backend','capabilities',
                 'data','queries','body','actions','method','params','subscribe','kind',
                 'module','name','version','summary',
                 'type','props','bind','events','children','if','repeat')) { [void]$knownKeys.Add($k) }
foreach ($node in $nodeTable.Values) {
    foreach ($e in @($node.events)) { if ($e) { [void]$knownKeys.Add([string]$e) } }
}
# requires 的**子键**（如 Repeat 的 repeat.source / repeat.as）也要在白名单里 ——
# 从注册表推导，而不是再手抄一份（手抄的会随注册表改动静默过期）。
# 第一版漏了这一步，三条新卡片一落盘就报 6 条假 WARN（'source'/'as' 拼错？）。
foreach ($node in $nodeTable.Values) {
    $rq = $node.PSObject.Properties['requires']
    if (-not $rq) { continue }
    # requires 形如 { repeat: ["source", "as"] } —— 先取它的**属性**，再取属性值的数组
    foreach ($g in $rq.Value.PSObject.Properties) {
        foreach ($sub in @($g.Value)) { if ($sub) { [void]$knownKeys.Add([string]$sub) } }
    }
}
# 预设的参数名也是声明词表的一部分 —— 不并入会被"拼错检测"误报 WARN
# （必须放 knownKeys 构建之后；放前面就是对 null 调 Add —— #145 的 gates 红过一次）
foreach ($p in $presetReg.presets.PSObject.Properties) {
    if ($p.Value.params) { foreach ($q in $p.Value.params.PSObject.Properties) { [void]$knownKeys.Add($q.Name) } }
}
foreach ($n in @('type','id','if','repeat','props','bind','events','children')) { [void]$knownProps.Add($n) }

# ---------- 扫描面 ----------
$patterns = @(
    (Join-Path $Root 'src\SideDesk\resources\ui'),
    (Join-Path $Root 'plugins')
)
$yamlFiles = @()
foreach ($p in $patterns) {
    if (Test-Path $p) {
        $yamlFiles += @(Get-ChildItem -Path $p -Recurse -Include '*.yaml', '*.yml' -File |
            Where-Object { $_.FullName -notmatch '[\\/](bin|obj|node_modules)[\\/]' })
    }
}

$errors = New-Object System.Collections.Generic.List[string]
$warns  = New-Object System.Collections.Generic.List[string]

function Test-YamlText([string]$rel, [string]$text, [System.Collections.Generic.List[string]]$errs,
                       [System.Collections.Generic.List[string]]$wrns) {
    $lines = $text -split "`r?`n"
    $inComment = $false
    $curType = $null   # 词法道就近跟踪当前 type —— G7 的默认值表按 "类型.属性" 键查
    for ($i = 0; $i -lt $lines.Count; $i++) {
        $line = $lines[$i]
        $no = $i + 1

        # ---- G1: CJK 一律 ERROR（含注释：注释里的中文说明会随文件被翻译/被忽略，不留后门）----
        if ($line -match $RxCjk) {
            $errs.Add("$rel`:$no YAML 里出现中日韩字符（文案必须走 '@key'） -> $($line.Trim())")
        }
        # ---- G2: 颜色字面量 ----
        if ($line -match $RxHex) { $errs.Add("$rel`:$no 出现 hex 颜色字面量（改用 tokens.v1.json 的语义名） -> $($line.Trim())") }
        if ($line -match $RxRgb) { $errs.Add("$rel`:$no 出现 rgb()/rgba() 字面量（改用 tokens.v1.json 的语义名） -> $($line.Trim())") }

        # ---- G3 + 槽位校验（按属性名词法判定）----
        $m = [regex]::Match($line, $RxYamlMap)
        if (-not $m.Success) { continue }
        $key = $m.Groups[1].Value
        $val = $m.Groups[2].Value.Trim()
        if ($val -eq '' -or $val -eq '|' -or $val -eq '>') { continue }
        $val = $val.Trim("'").Trim('"')

        if ($key -eq 'type') {
            $curType = $val   # G7 需要就近的节点类型上下文（词法道近似：遇到下一个 type 前有效）
            if (-not $nodeTable.ContainsKey($val)) {
                $errs.Add("$rel`:$no 未知节点类型 '$val'（不在 nodes.v1.json；注意 planned 里的尚未实现）")
            }
            continue
        }
        if ($key -eq 'preset') {
            $curType = $null
            if (-not $presetTable.ContainsKey($val)) {
                $errs.Add("$rel`:$no 未知预设 '$val'（不在 presets.v1.json 的 presets 段）")
            }
            continue
        }
        if ($key -eq 'schema') { continue }

        if ($textProps.ContainsKey($key)) {
            if ($val -notmatch $RxKeyRef -and $val -notmatch $RxBinding) {
                $errs.Add("$rel`:$no 文本槽位 '$key' 必须是 '@key' 或 '{path}' -> $val")
            }
        }
        elseif ($themeProps.ContainsKey($key)) {
            $which = $themeProps[$key]
            $table = switch ($which) {
                'brush'  { $brushTokens }
                'color'  { $colorTokens }
                'font'   { $fontTokens }
                'radius' { $radiusTokens }
            }
            if ($val -notmatch $RxBinding -and ($table -notcontains $val) -and -not ($which -eq 'brush' -and $constTokens -contains $val)) {
                $errs.Add("$rel`:$no '$key' 的值 '$val' 不是 $which 语义名（见 tokens.v1.json）")
            }
        }
        elseif (-not $knownKeys.Contains($key)) {
            $wrns.Add("$rel`:$no 属性名 '$key' 从未在任何节点声明里出现（拼错？）")
        }

        # ---- G7（ADR-0022 §4）：复述默认 = WARN。默认值表在 presets.v1.json，与渲染器同源 ----
        if ($null -ne $curType) {
            $dk = "$curType.$key"
            if ($defaultsReg.ContainsKey($dk) -and $defaultsReg[$dk] -eq $val) {
                $wrns.Add("${rel}:${no} '${key}: ${val}' 与注册表默认相同（复述默认，G7/ADR-0022）")
            }
        }
        # ---- style 词表（ADR-0022 §2）：值必须在 presets.v1.json 的 styles 段。
        #      与 color/size 同给 = 冲突，**归权威道**（C# 校验器）—— 词法道跨行看不见兄弟属性，
        #      按 ADR-0021 §2 的规矩在两侧注释里互相注明扫描面。 ----
        if ($key -eq 'style' -and -not $styleTable.ContainsKey($val)) {
            $errs.Add("$rel`:$no style '$val' 不在词表内（presets.v1.json styles 段，ADR-0022 §2）")
        }
    }
}

# ---------- SelfTest：内嵌夹具，三条规则各须变红 ----------
if ($SelfTest) {
    Write-Host '=== 阳性对照（三条规则各必须变红）===' -ForegroundColor Cyan

    # 夹具用**单引号 here-string**：不插值、不转义，可以原样放 YAML 片段。
    # （双引号字符串里 '@key' 的 @ 会被 PS 当成 splat 运算符 —— 踩过。）
    $fCjk = @'
body:
  type: Text
  props:
    text: 打卡
'@
    $fNotKey = @'
body:
  type: Text
  props:
    text: "plain-ascii"
'@
    $fHex = @'
body:
  type: Meter
  props:
    color: "#FF0000"
'@
    $fSize = @'
body:
  type: Text
  props:
    size: 14
'@
    $fType = @'
body:
  type: Wizard
'@
    # G7（ADR-0022 §4）：复述默认 → WARN（不是 ERROR）
    $fEcho = @'
body:
  type: Text
  props:
    text: "@nativePanel.cpu"
    color: text.main
    size: body
'@
    # style 词表（ADR-0022 §2）：不在 styles 段的名字 → ERROR
    $fStyleBad = @'
body:
  type: Text
  props:
    text: "@nativePanel.cpu"
    style: title
'@
    $fOk = @'
schema: sideui/v1
title: "@common.checkIn"
body:
  type: Stack
  props:
    spacing: 6
  children:
    - type: Text
      props:
        text: "@nativePanel.cpu"
        color: text.muted
        size: small
    - type: Meter
      bind:
        value: "{stats.cpu}"
      props:
        color: accent
'@

    $fixtures = @(
        @{ name = 'G1 CJK 文案';        body = $fCjk },
        @{ name = 'G1 文本槽位非 key';  body = $fNotKey },
        @{ name = 'G2 hex 颜色';        body = $fHex },
        @{ name = 'G2 非 token 字号';   body = $fSize },
        @{ name = 'G3 未知节点';        body = $fType },
        @{ name = 'G2/ADR-0022 style 词表外'; body = $fStyleBad }
    )
    $bad = 0
    foreach ($f in $fixtures) {
        $e = New-Object System.Collections.Generic.List[string]
        $w = New-Object System.Collections.Generic.List[string]
        Test-YamlText 'fixture.yaml' $f.body $e $w
        if ($e.Count -gt 0) {
            Write-Host ("  [红] {0} -> {1}" -f $f.name, $e[0]) -ForegroundColor Green
        } else {
            Write-Host ("  [漏] {0} —— 夹具没被抓到！" -f $f.name) -ForegroundColor Red
            $bad++
        }
    }
    # WARN 期望夹具：G7 复述默认必须出 WARN（不进 ERROR 口径）
    $e = New-Object System.Collections.Generic.List[string]
    $w = New-Object System.Collections.Generic.List[string]
    Test-YamlText 'fixture-echo.yaml' $fEcho $e $w
    if ($e.Count -eq 0 -and $w.Count -gt 0) {
        Write-Host ("  [黄] G7 复述默认 -> {0}" -f $w[0]) -ForegroundColor Green
    } else {
        Write-Host "  [漏] G7 复述默认 —— 没有出 WARN 或误报 ERROR！" -ForegroundColor Red
        $bad++
    }
    # 反向对照：一份合法 YAML 必须全绿（防"一律报红"的假门禁）
    $e = New-Object System.Collections.Generic.List[string]
    $w = New-Object System.Collections.Generic.List[string]
    Test-YamlText 'fixture-ok.yaml' $fOk $e $w
    if ($e.Count -eq 0) { Write-Host '  [绿] 合法样例无误报' -ForegroundColor Green }
    else { Write-Host ("  [误报] 合法样例被判红：{0}" -f $e[0]) -ForegroundColor Red; $bad++ }

    if ($bad -gt 0) { Write-Host "阳性对照失败：$bad 项" -ForegroundColor Red; exit 1 }
    Write-Host '阳性对照通过（所有夹具如期变红，合法样例无误报）' -ForegroundColor Green
    exit 0
}

# ---------- 预设骨架扫描（ADR-0022 §3） ----------
# 与 C# 侧 UiRegistries.Load 的载入期校验同判据：节点类型 ∈ nodes 注册表、属性 ∈ 节点声明、
# 整值占位符必须引用已声明参数、token 槽位非占位符值必须是合法语义名。
function Test-PresetSkeletons {
    foreach ($pp in $presetReg.presets.PSObject.Properties) {
        $name = $pp.Name
        $def = $pp.Value
        $params = @{}
        if ($def.params) {
            foreach ($q in $def.params.PSObject.Properties) { $params[$q.Name] = $true }
        }
        Walk-PresetSkel $name $def.expand $params
    }
}

function Walk-PresetSkel([string]$name, $node, $params) {
    $t = [string]$node.type
    if (-not $nodeTable.ContainsKey($t)) {
        $errors.Add("presets.v1.json 预设 '$name' 骨架节点类型 '$t' 不在 nodes.v1.json")
        return
    }
    $spec = $nodeTable[$t]
    if ($node.props) {
        foreach ($q in $node.props.PSObject.Properties) {
            $v = [string]$q.Value
            if (-not $spec.props.PSObject.Properties[$q.Name]) {
                $errors.Add("presets.v1.json 预设 '$name' 骨架 $t 不支持属性 '$($q.Name)'")
                continue
            }
            if ($v -match '^\{([A-Za-z0-9_.]+)\}$') {
                if (-not $params.ContainsKey($Matches[1])) {
                    $errors.Add("presets.v1.json 预设 '$name' 骨架占位符 '{{$($Matches[1])}}' 引用未声明参数")
                }
                continue
            }
            $pv = $spec.props.PSObject.Properties[$q.Name].Value
            $kind = if ($pv -is [string]) { $pv } else { $pv.kind }
            if ($kind -eq 'textToken' -and $v -notmatch $RxKeyRef -and $v -notmatch $RxBinding) {
                $errors.Add("presets.v1.json 预设 '$name' 骨架 $t.$($q.Name) 文本槽位必须是 '@key' 或 '{path}' -> $v")
            }
            if ($kind -eq 'colorToken' -and $v -notmatch $RxBinding -and ($brushTokens -notcontains $v) -and ($constTokens -notcontains $v)) {
                $errors.Add("presets.v1.json 预设 '$name' 骨架 $t.$($q.Name) 的 '$v' 不是颜色语义名")
            }
            if ($kind -eq 'sizeToken' -and $v -notmatch $RxBinding -and ($fontTokens -notcontains $v)) {
                $errors.Add("presets.v1.json 预设 '$name' 骨架 $t.$($q.Name) 的 '$v' 不是字号语义名")
            }
        }
    }
    if ($node.children) { foreach ($c in $node.children) { Walk-PresetSkel $name $c $params } }
}

# ---------- 主流程 ----------
Write-Host ("[1/1] 扫描 YAML 声明（{0} 个文件）..." -f $yamlFiles.Count)
foreach ($f in $yamlFiles) { Test-YamlText (Rel $f.FullName) (Read-Utf8 $f.FullName) $errors $warns }
Test-PresetSkeletons

Write-Host ''
Write-Host '=== 问题摘要 ==='
Write-Host ("    ERROR: {0} | WARN: {1}" -f $errors.Count, $warns.Count)
foreach ($e in $errors) { Write-Host ("    - " + $e) -ForegroundColor Red }
foreach ($w in ($warns | Select-Object -First 10)) { Write-Host ("    - " + $w) -ForegroundColor Yellow }
if ($warns.Count -gt 10) { Write-Host ("    … 其余 {0} 处同类" -f ($warns.Count - 10)) }

if ($errors.Count -gt 0) { exit 1 }
exit 0
