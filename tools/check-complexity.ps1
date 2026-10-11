# =============================================================================
# check-complexity.ps1 — 方法圈复杂度门禁（#567）
#
# 判据：每个 C# 方法的圈复杂度 = 1 + 决策点数量。
#   决策点记为：if / while / for / foreach / case / catch / && / || / ?? / 三元(? :)
#   （switch 语句里每个 case 计一次；default 不计 —— 它没有条件。）
#   复杂度 > 20 记一次违规。
#
# 为什么要有这道门禁：复杂度是"沉默"的质量债 —— 它编译照过、评审靠肉眼、测试
#   还常常覆盖不到那些又长又绕的分支。把它机械量化，才能让"越来越绕"这件事在
#   CI 上现形，而不是等到线上出事才回头。
#
# 为什么是"基线冻结 + 只减不增"而不是一刀切：存量超标是历史产物（见 TOP 榜），
#   一刀切必红，红了就会被绕过（与 check-silent-catch / check-ui-decoupling 同一取舍）。
#
# 扫描面：src/SideDesk/**/*.cs 与 plugins/**/*.cs（排除 bin/obj）。
#   含插件侧是刻意的：#359 立过"门禁不扫 plugins/"的案，不把同一个盲区形状再复刻。
#
# 基线：tools/complexity-baseline.json，由本脚本 -UpdateBaseline 生成（不手抄 —— 手抄必腐）。
#   键口径：`相对路径::方法名`（同一文件内同名重载按出现顺序加 `#1`/`#2` 去重）。
#   值口径：该方法的当前复杂度。棘轮只减不增 —— 复杂度涨了报错，降了提示固化。
#
# 判据边界（有意为之，不是漏）：
#   - 词法级解析：先剥离注释与字符串，再做结构扫描；不做类型/语义分析
#   - 能定位的"方法"：带参数表的普通方法/构造函数/局部函数（含表达式体）、
#     属性访问器 get/set/init（含表达式体）、块体 lambda（`=> { ... }`）
#   - 嵌套的局部函数 / 块体 lambda 各自单独计一份，并从外层方法里扣除，避免重复计数
#   - 表达式体 lambda（`=> expr`，无花括号）不单独定位，其决策点归入所在方法
#   - 表达式体**属性**（`Type Name => expr;`，无参数表）不单独定位（与"字段赋值 lambda"
#     词法难分，宁可漏判不误判）；索引器 `this[...]`、事件 add/remove 访问器同理不单独定位
#   - 空 catch 的 `when (...)` 条件、`#if/#else/#endif` 两个分支、插值字符串 `{...}` 洞内的
#     决策点均不计入（前者无效、中者会双算故略、后者随字符串一并剥掉）
#
# 退出码：违规数超过基线 → 1
# 用法：
#   powershell -ExecutionPolicy Bypass -File tools/check-complexity.ps1
#   powershell -ExecutionPolicy Bypass -File tools/check-complexity.ps1 -UpdateBaseline
#   powershell -ExecutionPolicy Bypass -File tools/check-complexity.ps1 -SelfTest
# =============================================================================
param([switch]$UpdateBaseline, [switch]$SelfTest)

$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [System.Text.Encoding]::UTF8

$Root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$SrcDir = Join-Path $Root 'src\SideDesk'
$PluginDir = Join-Path $Root 'plugins'
$BaselinePath = Join-Path $PSScriptRoot 'complexity-baseline.json'
$Threshold = 20

# 掩码正则：注释 / 字符串 / 字符字面量 / 预处理指令 一律替换为等长空格（保留换行）。
# 顺序即优先级：块注释 → 原始字符串 → 逐字字符串 → 普通字符串 → 字符字面量 → 行注释 → 预处理行。
# 预处理行（`#if DEBUG` 等）整行抹掉，否则 `#if` 会被当成决策点 `if` 误计。
$RxMask = @'
(?s)/\*.*?\*/|"{3,}[\s\S]*?"{3,}|@"(?:[^"]|"")*"|"(?:\\.|[^"\\])*"|'(?:\\.|[^'\\])*'|//[^\n]*|(?m:^[ \t]*#[^\n]*)
'@

# C# 关键字里那些会出现在 `名字(` 之前的一律排除（`if (`、`while (`、`nameof (`、`typeof (` 等），
# 它们不是方法声明。带词边界的判定在下面用完整 token 比较。
$KeySet = [System.Collections.Generic.HashSet[string]]::new([string[]]@(
    'if','while','for','foreach','switch','catch','lock','using','return','new','typeof','nameof',
    'sizeof','default','is','as','in','out','ref','checked','unchecked','stackalloc','delegate',
    'do','else','goto','throw','yield','await','base','this','when','where','case','from','select',
    'var','params','fixed','unsafe','operator','init','get','set','add','remove','value'
))

function Read-Utf8([string]$path) { [System.IO.File]::ReadAllText($path, [System.Text.Encoding]::UTF8) }
function Rel([string]$full) { $full.Substring($Root.Length + 1).Replace('\', '/') }

# 把注释 / 字符串 / 预处理行抹成等长空格（换行保留）—— 长度与偏移不变，故可安全地按同一偏移切片
function Get-Masked([string]$text) {
    $sb = New-Object System.Text.StringBuilder
    $last = 0
    foreach ($m in [regex]::Matches($text, $RxMask)) {
        [void]$sb.Append($text.Substring($last, $m.Index - $last))
        [void]$sb.Append(($m.Value -replace '[^\n]', ' '))
        $last = $m.Index + $m.Length
    }
    [void]$sb.Append($text.Substring($last))
    return $sb.ToString()
}

function Test-IdentChar($c) { [char]::IsLetterOrDigit($c) -or $c -eq '_' }

# 在掩码文本上定位全部"方法样"声明（返回带 Region/Outer 偏移的对象列表）
function Find-Declarations([string]$masked) {
    $decls = New-Object System.Collections.Generic.List[object]
    $n = $masked.Length

    # ---------- [1] 带参数表的：方法 / 构造函数 / 局部函数（含表达式体） ----------
    foreach ($pm in [regex]::Matches($masked, '\(')) {
        $i = $pm.Index
        # 反向：可选泛型参数表 `<...>` → 标识符
        $j = $i - 1
        while ($j -ge 0 -and [char]::IsWhiteSpace($masked[$j])) { $j-- }
        if ($j -ge 0 -and $masked[$j] -eq '>') {
            $d = 0; $k = $j
            while ($k -ge 0) {
                $c = $masked[$k]
                if ($c -eq '>') { $d++ }
                elseif ($c -eq '<') { $d--; if ($d -eq 0) { break } }
                $k--
            }
            if ($k -lt 0) { continue }
            $j = $k - 1
            while ($j -ge 0 -and [char]::IsWhiteSpace($masked[$j])) { $j-- }
        }
        $nameEnd = $j
        while ($j -ge 0 -and (Test-IdentChar $masked[$j])) { $j-- }
        $nameStart = $j + 1
        if ($nameEnd -lt $nameStart) { continue }
        $name = $masked.Substring($nameStart, $nameEnd - $nameStart + 1)
        if (-not ([char]::IsLetter($name[0]) -or $name[0] -eq '_')) { continue }
        if ($KeySet.Contains($name)) { continue }
        if ($j -ge 0 -and $masked[$j] -eq '.') { continue }   # 限定调用 obj.Foo( / a?.Foo(
        if ($j -ge 0 -and $masked[$j] -eq '?') { continue }

        # 配对右括号
        $d2 = 0; $k = $i; $close = -1
        while ($k -lt $n) {
            $c = $masked[$k]
            if ($c -eq '(') { $d2++ } elseif ($c -eq ')') { $d2--; if ($d2 -eq 0) { $close = $k; break } }
            $k++
        }
        if ($close -lt 0) { continue }

        # 正扫找方法体起点：`{`=块体 / `=>`=表达式体 / `;`=无体(抽象/接口) ；`)`/`]`/`}`=不是声明（是调用）
        $t = $close + 1; $pd = 0; $found = ''; $bodyStart = -1
        $limit = [Math]::Min($n, $close + 300)
        while ($t -lt $limit) {
            $c = $masked[$t]
            if ($c -eq '(') { $pd++ }
            elseif ($c -eq ')') { if ($pd -le 0) { break } else { $pd-- } }
            elseif ($pd -le 0) {
                if ($c -eq '{') { $found = 'block'; $bodyStart = $t; break }
                elseif ($c -eq ';' -or $c -eq '}' -or $c -eq ']') { break }
                elseif ($c -eq '=' -and ($t + 1) -lt $n -and $masked[$t + 1] -eq '>') { $found = 'expr'; $bodyStart = $t; break }
            }
            $t++
        }
        if ($found -eq '') { continue }
        $r = Get-BodyRegion $masked $found $bodyStart
        if ($r -eq $null) { continue }
        $line = ($masked.Substring(0, $nameStart) -split "`n").Count
        $decls.Add([pscustomobject]@{ Name = $name; Line = $line; RegionStart = $r.rs; RegionEnd = $r.re; OuterStart = $r.os; OuterEnd = $r.oe })
    }

    # ---------- [2] 属性访问器 get/set/init（块体或表达式体） ----------
    foreach ($am in [regex]::Matches($masked, '\b(get|set|init)\b')) {
        $p = $am.Index + $am.Length
        while ($p -lt $n -and [char]::IsWhiteSpace($masked[$p])) { $p++ }
        if ($p -ge $n) { continue }
        if ($masked[$p] -eq '{') { $found = 'block'; $bodyStart = $p }
        elseif ($masked[$p] -eq '=' -and ($p + 1) -lt $n -and $masked[$p + 1] -eq '>') { $found = 'expr'; $bodyStart = $p }
        else { continue }
        $r = Get-BodyRegion $masked $found $bodyStart
        if ($r -eq $null) { continue }
        $line = ($masked.Substring(0, $am.Index) -split "`n").Count
        $decls.Add([pscustomobject]@{ Name = $am.Value; Line = $line; RegionStart = $r.rs; RegionEnd = $r.re; OuterStart = $r.os; OuterEnd = $r.oe })
    }

    # ---------- [3] 块体 lambda：`=> { ... }` ----------
    foreach ($lm in [regex]::Matches($masked, '=>\s*\{')) {
        $brace = $lm.Index + $lm.Length - 1
        $r = Get-BodyRegion $masked 'block' $brace
        if ($r -eq $null) { continue }
        $line = ($masked.Substring(0, $brace) -split "`n").Count
        $decls.Add([pscustomobject]@{ Name = 'lambda'; Line = $line; RegionStart = $r.rs; RegionEnd = $r.re; OuterStart = $r.os; OuterEnd = $r.oe })
    }

    return $decls
}

# 由体起点求区间：块体花括号配对；表达式体到顶层分号
function Get-BodyRegion([string]$masked, [string]$kind, [int]$bodyStart) {
    $n = $masked.Length
    if ($kind -eq 'block') {
        $d = 0; $e = $bodyStart; $close = -1
        while ($e -lt $n) {
            $c = $masked[$e]
            if ($c -eq '{') { $d++ } elseif ($c -eq '}') { $d--; if ($d -eq 0) { $close = $e; break } }
            $e++
        }
        if ($close -lt 0) { return $null }
        return [pscustomobject]@{ rs = $bodyStart + 1; re = $close; os = $bodyStart; oe = $close }
    }
    # expr：`=>` 之后到括号/方括号/花括号都闭合处遇到的分号
    $d = 0; $e = $bodyStart + 1; $end = -1
    while ($e -lt $n) {
        $c = $masked[$e]
        if ($c -eq '(' -or $c -eq '[' -or $c -eq '{') { $d++ }
        elseif ($c -eq ')' -or $c -eq ']' -or $c -eq '}') { $d--; if ($d -lt -1) { return $null } }
        elseif ($c -eq ';' -and $d -le 0) { $end = $e; break }
        $e++
    }
    if ($end -lt 0) { return $null }
    return [pscustomobject]@{ rs = $bodyStart + 1; re = $end; os = $bodyStart; oe = $end }
}

# 三元 `? :`：非 `?.` / `??` / `?[` / `?=`，且右侧同层能找到 `:`（命名的 `:`、基础列表 `:` 因无 `?` 不会误入）
function Count-Ternary([string]$region) {
    $count = 0
    $len = $region.Length
    for ($i = 0; $i -lt $len; $i++) {
        if ($region[$i] -ne '?') { continue }
        if ($i -gt 0 -and $region[$i - 1] -eq '?') { continue }
        if ($i + 1 -ge $len) { continue }
        $nx = $region[$i + 1]
        if ($nx -eq '.' -or $nx -eq '[' -or $nx -eq '?' -or $nx -eq '=') { continue }
        $d = 0; $hit = $false
        for ($j = $i + 1; $j -lt $len; $j++) {
            $c = $region[$j]
            if ($c -eq '(' -or $c -eq '[' -or $c -eq '{') { $d++ }
            elseif ($c -eq ')' -or $c -eq ']' -or $c -eq '}') { $d--; if ($d -lt 0) { break } }
            elseif ($d -eq 0) {
                if ($c -eq ':') { $hit = $true; break }
                elseif ($c -eq ';' -or $c -eq ',') { break }
                elseif ($c -eq '=') { if (($j + 1) -lt $len -and $region[$j + 1] -eq '>') { continue } else { break } }
            }
        }
        if ($hit) { $count++ }
    }
    return $count
}

# 区间内决策点数量（不含基线的 +1）
function Count-Decisions([string]$masked, [int]$s, [int]$e) {
    $len = $e - $s
    if ($len -le 0) { return 0 }
    $region = $masked.Substring($s, $len)
    $n = 0
    $n += ([regex]::Matches($region, '\b(foreach|if|while|for|case|catch)\b')).Count
    $n += ([regex]::Matches($region, '\?\?')).Count
    $n += ([regex]::Matches($region, '&&')).Count
    $n += ([regex]::Matches($region, '\|\|')).Count
    $n += (Count-Ternary $region)
    return $n
}

# 单方法复杂度：1 + 本区间决策点 − 最大嵌套子方法（局部函数/块体 lambda）的决策点
function Get-Complexity([string]$masked, $d, $decls) {
    $base = Count-Decisions $masked $d.RegionStart $d.RegionEnd
    foreach ($e in $decls) {
        if ($e.OuterStart -le $d.OuterStart -or $e.OuterEnd -gt $d.OuterEnd) { continue }
        $contained = $false
        foreach ($f in $decls) {
            if ($f.OuterStart -le $d.OuterStart -or $f.OuterEnd -gt $d.OuterEnd) { continue }
            if ($f.OuterStart -le $e.OuterStart -and $f.OuterEnd -ge $e.OuterEnd -and ($f.RegionStart -ne $e.RegionStart -or $f.RegionEnd -ne $e.RegionEnd)) { $contained = $true; break }
        }
        if (-not $contained) { $base -= (Count-Decisions $masked $e.RegionStart $e.RegionEnd) }
    }
    return 1 + $base
}

function Analyze-File([string]$text) {
    $masked = Get-Masked $text
    $decls = Find-Declarations $masked
    $out = New-Object System.Collections.Generic.List[object]
    foreach ($d in $decls) {
        $out.Add([pscustomobject]@{ Name = $d.Name; Line = $d.Line; Complexity = (Get-Complexity $masked $d $decls) })
    }
    return $out
}

# ---------- 阳性对照（ADR-0021 §4：单变量夹具 + 合法样例防误报） ----------
if ($SelfTest) {
    $bad = 0
    Write-Host '=== 阳性对照 · 判据（每个夹具只验一条，标 [红] 的必须计入实数）===' -ForegroundColor Cyan
    $fx = @(
        @{ Name = '[基准] 空方法 = 1';                    Code = 'void F() { }';                                        Expect = 1 }
        @{ Name = 'if / && / || 各 +1';                   Code = 'void F(){ if(a && b || c){ } }';                      Expect = 4 }
        @{ Name = 'for / foreach / while / case / catch';  Code = 'void F(){ for(;;){} foreach(var x in y){} while(z){} switch(w){ case 1: break; } try{}catch{} }'; Expect = 6 }
        @{ Name = '三元计 1，可空类型 ? 不计';             Code = 'int F(int? x){ return a ? 1 : 2; }';                  Expect = 2 }
        @{ Name = '?? 计 1';                              Code = 'void F(){ var v = a ?? b; }';                         Expect = 2 }
        @{ Name = '注释里的 if 不计（防误报）';           Code = "void F(){ // if (x) return;`n /* while(y) */ }";       Expect = 1 }
        @{ Name = '字符串里的 || 不计（防误报）';         Code = 'void F(){ var s = "a || b"; }';                       Expect = 1 }
        @{ Name = '逐字字符串可跨行且不计';               Code = "void F(){ var s = @`" || `" + @`"`n ?? `"; }";         Expect = 1 }
        @{ Name = '#if 预处理行不计';                     Code = "#if DEBUG`nvoid F() { }`n#endif";                     Expect = 1 }
        @{ Name = '表达式体方法计入';                     Code = 'int F(int x) => x > 0 ? x : -x;';                     Expect = 2 }
        @{ Name = 'get 访问器单独计入';                   Code = 'int P { get { return a && b ? 1 : 2; } }';            Expect = 3; Target = 'get' }
        @{ Name = '局部函数单独计入';                     Code = 'void F(){ void G(){ if(x){} } G(); }';                Expect = 1 }
        @{ Name = '嵌套局部函数从外层扣除';               Code = 'void F(){ if(a){} void G(){ if(b){} if(c){} } G(); }'; Expect = 2 }
        @{ Name = '字段 lambda 不误判为方法（防误报）';   Code = 'void F(){ var f = x => x; }';                         Expect = 1 }
    )
    foreach ($c in $fx) {
        $infos = Analyze-File $c.Code
        $target = if ($c.ContainsKey('Target')) { $c.Target } else { 'F' }
        $got = ($infos | Where-Object { $_.Name -eq $target } | Select-Object -First 1).Complexity
        if ($null -eq $got) { $got = 0 }
        if ($got -ne $c.Expect) {
            Write-Host ("    {0}  期望 {1} 实得 {2}" -f $c.Name, $c.Expect, $got) -ForegroundColor Red
            $bad++
        } else {
            Write-Host ("    {0}  ({1})" -f $c.Name, $got)
        }
    }
    if ($bad -gt 0) { Write-Host "阳性对照失败：$bad 项" -ForegroundColor Red; exit 1 }
    Write-Host '阳性对照通过（决策点计数如期，注释/字符串/预处理/可空类型未误报）' -ForegroundColor Green
    exit 0
}

# ---------- 采集现状 ----------
$csFiles = @(
    Get-ChildItem -Path $SrcDir -Recurse -Include '*.cs' | Where-Object { $_.FullName -notmatch '\\(bin|obj)\\' }
    Get-ChildItem -Path $PluginDir -Recurse -Include '*.cs' | Where-Object { $_.FullName -notmatch '\\(bin|obj)\\' }
)

Write-Host '=== check-complexity ==='

$viol = [ordered]@{}          # key -> 复杂度
$top = New-Object System.Collections.Generic.List[object]
$totalMethods = 0
foreach ($f in $csFiles) {
    $rel = Rel $f.FullName
    $infos = Analyze-File (Read-Utf8 $f.FullName)
    $totalMethods += $infos.Count
    foreach ($g in ($infos | Group-Object Name)) {
        $idx = 0
        foreach ($it in ($g.Group | Sort-Object Line)) {
            $idx++
            $key = if ($g.Count -gt 1) { "$rel::$($it.Name)#$idx" } else { "$rel::$($it.Name)" }
            if ($it.Complexity -gt $Threshold) {
                $viol[$key] = $it.Complexity
                $top.Add([pscustomobject]@{ File = $rel; Line = $it.Line; Name = $it.Name; Complexity = $it.Complexity })
            }
        }
    }
}

Write-Host ("    扫描 {0} 个 .cs，解析 {1} 个方法/访问器/lambda；阈值 > {2}" -f $csFiles.Count, $totalMethods, $Threshold)
Write-Host ("    当前超标方法 {0} 个" -f $viol.Count)

if ($UpdateBaseline) {
    $obj = [ordered]@{
        _readme    = 'check-complexity.ps1 生成的基线；只减不增。键 = 相对路径::方法名（同名重载加 #n）。重新生成：-UpdateBaseline（会在 diff 里可见）'
        generatedAt = (Get-Date -Format 'yyyy-MM-dd')
        threshold  = $Threshold
        totals     = [ordered]@{ files = $csFiles.Count; methods = $totalMethods; violations = $viol.Count }
        perMethod  = $viol
    }
    [System.IO.File]::WriteAllText($BaselinePath, ($obj | ConvertTo-Json -Depth 6), (New-Object System.Text.UTF8Encoding $true))
    Write-Host ("基线已写出：" + $BaselinePath)
    Write-Host ("    收录 {0} 条超标方法" -f $viol.Count)
    exit 0
}

if (-not (Test-Path $BaselinePath)) {
    Write-Host "基线不存在：先跑一次 -UpdateBaseline 并提交 tools/complexity-baseline.json" -ForegroundColor Red
    exit 1
}
$baseline = (Read-Utf8 $BaselinePath) | ConvertFrom-Json

$errors = New-Object System.Collections.Generic.List[string]
$improved = New-Object System.Collections.Generic.List[string]

$was = @{}
foreach ($p in $baseline.perMethod.PSObject.Properties) { $was[$p.Name] = [int]$p.Value }

Write-Host '[1/2] 存量超标方法复杂度只减不增（逐条比对）...'
foreach ($k in ($viol.Keys | Sort-Object)) {
    $nowC = $viol[$k]
    if (-not $was.ContainsKey($k)) {
        $errors.Add("新增超标方法：$k 复杂度 $nowC（阈值 $Threshold）—— 请拆分该方法，或提取分支到私有方法")
    } elseif ($nowC -gt $was[$k]) {
        $errors.Add("复杂度增长：$k 由 $($was[$k]) 升到 $nowC —— 请拆分新增加的分支")
    } elseif ($nowC -lt $was[$k]) {
        $improved.Add("$k $($was[$k]) -> $nowC")
    }
}
foreach ($k in ($was.Keys | Sort-Object)) {
    if (-not $viol.Contains($k)) { $improved.Add("$k $($was[$k]) -> 已降至阈值内/移除") }
}

Write-Host '[2/2] 汇总'
Write-Host ''
Write-Host '=== 问题摘要 ==='
Write-Host ("    ERROR: {0}" -f $errors.Count)
foreach ($e in $errors) { Write-Host ("    - " + $e) -ForegroundColor Red }
if ($errors.Count -eq 0) {
    Write-Host ("    TOP {0} 最复杂方法（分批消化的候选）：" -f ([Math]::Min(5, $top.Count)))
    foreach ($t in ($top | Sort-Object Complexity -Descending | Select-Object -First 5)) {
        Write-Host ("      {0,4}  {1}:{2}  {3}" -f $t.Complexity, $t.File, $t.Line, $t.Name)
    }
    Write-Host '    消掉一处即可 -UpdateBaseline 让棘轮下压。'
}
if ($improved.Count -gt 0) {
    Write-Host ("    已完成下降（记得 -UpdateBaseline 固化）：{0} 项" -f $improved.Count)
    foreach ($i in ($improved | Select-Object -First 5)) { Write-Host ("      ↓ " + $i) }
}
if ($errors.Count -gt 0) { exit 1 }
exit 0
