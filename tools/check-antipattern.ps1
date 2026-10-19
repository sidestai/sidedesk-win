# =============================================================================
# check-antipattern.ps1 — 反模式文本门禁（#567）
#
# 判据：只做「文本形状无歧义」的三类模式，任何需要猜语义的一律不做：
#   [A] materialize-in-loop —— 循环体内出现 .ToList() / .ToArray() / .ToDictionary(
#   [B] deep-nesting       —— for/foreach/while 嵌套深度 >= 3
#   [C] string-concat-in-loop —— 循环体内对字符串用 += 拼接（右侧以字符串字面量为首）
#
# 为什么要有这道门禁：这三类都是**沉默的性能/可读性病灶**——编译照过、评审易漏，
# 等发现时 N 次分配已经在热路径上了。且它们**有稳定文本形状**，可机械判定。
#
# 与「门禁全线红被无视」事故的取舍（本仓库近期教训）：
#   - 误报风险最高的正是"反模式扫描"，故**宁可少报不可误报**。凡"命中本身是真的、
#     但是不是问题要靠语义判断"的模式（典型：static 非 readonly 集合缓存）一律不做。
#   - 每条模式都先全库跑过看命中质量再留；误报多的直接砍（见文件末「未采用的模式」）。
#   - 存量全部进基线 tools/antipattern-baseline.json（棘轮只减不增），上线第一天即绿。
#
# 实现口径：
#   - 先掩码（注释与字符串字面量替换为等长空格，偏移不变）再匹配 —— 注释里的示例代码、
#     字符串里的 "foreach { } .ToList()" 都不会误命中。
#   - 循环体范围靠**花括号配对**真实推导，不靠缩进；单语句体（无花括号）扫到本级 `;`。
#   - `do { } while(...)` 的尾部 while 单独识别，不作为新循环体，避免吞掉后续代码。
#   - 循环头部里的 .ToList()（`foreach (var x in list.ToList())` 快照惯用法）不算 —— 体从 `{` 起算；
#     该豁免泛化到任意循环头部（嵌套内层头部同样豁免，#728：头部豁免是防误报口径，不分层级）。
#
# 基线：tools/antipattern-baseline.json，**由本脚本 -UpdateBaseline 生成**（不手抄——手抄必腐）。
#   键 = `模式:相对路径` → 该文件该模式的命中计数（per-file 计数，**不按行号**）。
#   为什么不用行号做键：行号键在"上方插一行"这类**无关编辑**下会整体位移，把门禁伪红——
#   正是本仓库刚经历过的"门禁无因变红 → 被无视"失败模式；per-file 计数与 check-silent-catch 同构、对位移免疫。
#   代价：同一文件同一模式"修一处、又添一处"计数不变 ⇒ 漏报，可接受（换取零伪红）。
# 形态：按 ADR-0021 §4，自带 -SelfTest 阳性对照（判据夹具 + 棘轮三态），验判据也验执法。
#
# 退出码：任一指标超过基线 → 1
# 用法：
#   powershell -ExecutionPolicy Bypass -File tools/check-antipattern.ps1
#   powershell -ExecutionPolicy Bypass -File tools/check-antipattern.ps1 -UpdateBaseline
#   powershell -ExecutionPolicy Bypass -File tools/check-antipattern.ps1 -SelfTest
#   powershell -ExecutionPolicy Bypass -File tools/check-antipattern.ps1 -Dump   # 打印全部命中样本
# =============================================================================
param([switch]$UpdateBaseline, [switch]$SelfTest, [switch]$Dump)

$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [System.Text.Encoding]::UTF8

$Root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$SrcDir = Join-Path $Root 'src\SideDesk'
$PluginDir = Join-Path $Root 'plugins'
$BaselinePath = Join-Path $PSScriptRoot 'antipattern-baseline.json'

# 掩码正则（与 check-silent-catch 同口径）：块注释 → 原始字符串 → 逐字字符串 → 普通字符串
# → 字符字面量 → 行注释。顺序即优先级；错序会把 `//` 当字符串开头（`var u = "http://x";`）。
$RxMask = @'
(?s)/\*.*?\*/|"{3,}[\s\S]*?"{3,}|@"(?:[^"]|"")*"|"(?:\\.|[^"\\])*"|'(?:\\.|[^'\\])*'|//[^\n]*
'@

$RxLoopKw = [regex]'\b(foreach|for|while|do)\b'
$RxMaterialize = [regex]'\.\s*(ToList|ToArray|ToDictionary)\s*\('
$RxPlusEq = [regex]'\+='

function Read-Utf8([string]$path) { [System.IO.File]::ReadAllText($path, [System.Text.Encoding]::UTF8) }
function Rel([string]$full) { $full.Substring($Root.Length + 1).Replace('\', '/') }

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

# 从 $open（指向 '['/'( /{'）找配对闭合符；返回闭合符下标，未闭合返回 -1
function Match-Pair([string]$s, [int]$open, [char]$oc, [char]$cc) {
    $d = 0
    $i = $open
    while ($i -lt $s.Length) {
        $c = $s[$i]
        if ($c -eq $oc) { $d++ }
        elseif ($c -eq $cc) { $d--; if ($d -eq 0) { return $i } }
        $i++
    }
    return -1
}

# 收集全部循环（含 do），返回对象数组：
#   Kind(foreach/for/while/do) / Kw(关键字偏移) / BodyStart / BodyEnd（体首/体尾偏移）
function Find-Loops([string]$masked) {
    $loops = New-Object System.Collections.Generic.List[object]
    $doWhileTail = New-Object 'System.Collections.Generic.HashSet[int]'
    foreach ($m in $RxLoopKw.Matches($masked)) {
        $word = $m.Value
        $i = $m.Index
        if ($word -eq 'do') {
            # 只认花括号体（`do { ... } while(...)`）；无花括号 do 极罕见，宁可跳过也不误吞后续块
            $b = $i + 2
            while ($b -lt $masked.Length -and [char]::IsWhiteSpace($masked[$b])) { $b++ }
            if ($b -ge $masked.Length -or $masked[$b] -ne '{') { continue }
            $e = Match-Pair $masked $b '{' '}'
            if ($e -lt 0) { continue }
            $loops.Add([pscustomobject]@{ Kind = 'do'; Kw = $i; BodyStart = $b; BodyEnd = $e })
            # 尾部 while 不是新循环体：标记它的偏移，后面跳过
            $wm = $RxLoopKw.Match($masked, $e + 1)
            if ($wm.Success -and $wm.Value -eq 'while') {
                # 只认紧跟在 do 体之后的第一个 while；中间若隔着别的循环关键字则不算（保守）
                [void]$doWhileTail.Add($wm.Index)
            }
            continue
        }
        if ($word -eq 'while' -and $doWhileTail.Contains($i)) { continue }
        # 头部括号：关键字之后到首个 '('，中间不得越过 ';' 或 '{'（防跨语句误吞）
        $j = $i + $word.Length
        while ($j -lt $masked.Length -and $masked[$j] -ne '(' -and $masked[$j] -ne ';' -and $masked[$j] -ne '{') { $j++ }
        if ($j -ge $masked.Length -or $masked[$j] -ne '(') { continue }
        $hdrEnd = Match-Pair $masked $j '(' ')'
        if ($hdrEnd -lt 0) { continue }
        # 体：跳过空白；'{' → 花括号配对；否则单语句扫到本级 ';'
        $k = $hdrEnd + 1
        while ($k -lt $masked.Length -and [char]::IsWhiteSpace($masked[$k])) { $k++ }
        if ($k -lt $masked.Length -and $masked[$k] -eq '{') {
            $be = Match-Pair $masked $k '{' '}'
            if ($be -lt 0) { continue }
            $loops.Add([pscustomobject]@{ Kind = $word; Kw = $i; BodyStart = $k; BodyEnd = $be })
        } else {
            $p = 0; $br = 0; $s = $k
            while ($s -lt $masked.Length) {
                $c = $masked[$s]
                if ($c -eq '(') { $p++ }
                elseif ($c -eq ')') { $p-- }
                elseif ($c -eq '{') { $br++ }
                elseif ($c -eq '}') { if ($br -le 0) { break }; $br-- }
                elseif ($c -eq ';' -and $p -le 0 -and $br -le 0) { break }
                $s++
            }
            $loops.Add([pscustomobject]@{ Kind = $word; Kw = $i; BodyStart = $k; BodyEnd = $s })
        }
    }
    return $loops
}

function Line-Of([string]$masked, [int]$off) {
    return ($masked.Substring(0, $off) -split "`n").Count
}

# 分析单个源文件，返回命中数组：@{ Pattern(码); Line; Message }
function Get-AntipatternHits([string]$text) {
    $hits = New-Object System.Collections.Generic.List[object]
    $masked = Get-Masked $text
    $loops = Find-Loops $masked
    if ($loops.Count -eq 0) { return $hits }

    # [A] 循环体内物化集合：按偏移去重（内层循环的命中外层也含，避免重复计数）
    $seenMat = New-Object 'System.Collections.Generic.HashSet[int]'
    foreach ($lp in $loops) {
        foreach ($mm in $RxMaterialize.Matches($masked, $lp.BodyStart)) {
            if ($mm.Index -ge $lp.BodyEnd) { continue }
            # 循环头部豁免（#728）：物化落在任意循环（含嵌套内层）的头部域 [Kw, BodyStart)
            # 即「迭代的是快照本身」的惯用法——[绿] 夹具口径泛化到嵌套头部，防误报。
            $inHeader = $false
            foreach ($lp2 in $loops) {
                if ($mm.Index -ge $lp2.Kw -and $mm.Index -lt $lp2.BodyStart) { $inHeader = $true; break }
            }
            if ($inHeader) { continue }
            if (-not $seenMat.Add($mm.Index)) { continue }
            # 提前退出语句（`if (n<=0) return ms.ToArray();`）：物化只在退出时执行一次，非每迭代 ⇒ 不算。
            # 判据纯文本：本语句起点（体首到命中点间最近的 ; { } 之后）到命中点之间出现 return/break/throw。
            # `yield return` 每次迭代都产出 ⇒ 不算退出，排除（lookbehind）。
            $ss = $lp.BodyStart
            for ($q = $mm.Index - 1; $q -ge $lp.BodyStart; $q--) {
                $c = $masked[$q]
                if ($c -eq ';' -or $c -eq '{' -or $c -eq '}') { $ss = $q + 1; break }
            }
            if ($masked.Substring($ss, $mm.Index - $ss) -match '\b(break|throw)\b|(?<!yield\s)\breturn\b') { continue }
            $ln = Line-Of $masked $mm.Index
            $hits.Add([pscustomobject]@{ Pattern = 'materialize-in-loop'; Line = $ln; Message = "循环体内 .$($mm.Groups[1].Value)() 每次迭代都分配新集合（循环始于第 $(Line-Of $masked $lp.Kw) 行）" })
        }
    }

    # [B] 嵌套深度 >= 3：数**祖先**循环（同层兄弟循环互不计入）
    $seenNest = New-Object 'System.Collections.Generic.HashSet[int]'
    foreach ($lp in $loops) {
        $depth = 1
        foreach ($other in $loops) {
            # 体首用 <= 而非 <：无花括号单语句体时，父循环体首恰等于子循环关键字处
            if ($other.BodyStart -le $lp.Kw -and $lp.Kw -lt $other.BodyEnd) { $depth++ }
        }
        if ($depth -ge 3 -and $seenNest.Add($lp.Kw)) {
            $ln = Line-Of $masked $lp.Kw
            $hits.Add([pscustomobject]@{ Pattern = 'deep-nesting'; Line = $ln; Message = "循环嵌套深度 $depth（$($lp.Kind) 始于此处）—— 提取内层或改用查表" })
        }
    }

    # [C] 循环体内字符串 += 拼接：右侧（原始文本）以字符串字面量为首才判（避开数值累加）
    $seenConcat = New-Object 'System.Collections.Generic.HashSet[int]'
    foreach ($lp in $loops) {
        foreach ($pm in $RxPlusEq.Matches($masked, $lp.BodyStart)) {
            if ($pm.Index -ge $lp.BodyEnd) { continue }
            if (-not $seenConcat.Add($pm.Index)) { continue }
            # 取原始文本中 "+=" 之后的第一个非空白字符
            $r = $pm.Index + 2
            while ($r -lt $text.Length -and [char]::IsWhiteSpace($text[$r])) { $r++ }
            $rest = if ($r -lt $text.Length) { $text.Substring($r, [Math]::Min(3, $text.Length - $r)) } else { '' }
            # 字符串字面量开头： "  @"  $"  $@"
            $isLiteral = $rest.StartsWith('"') -or $rest.StartsWith('@"') -or $rest.StartsWith('$"') -or $rest.StartsWith('$@"')
            if (-not $isLiteral) { continue }
            $ln = Line-Of $masked $pm.Index
            $hits.Add([pscustomobject]@{ Pattern = 'string-concat-in-loop'; Line = $ln; Message = "循环体内对字符串 += （循环始于第 $(Line-Of $masked $lp.Kw) 行）—— 改用 StringBuilder" })
        }
    }

    return $hits
}

function HitKey([string]$rel, $hit) { return ("{0}:{1}" -f $hit.Pattern, $rel) }

# 棘轮比对（抽成函数以便 -SelfTest 用合成数据钉住）：只减不增
function Compare-Ratchet([hashtable]$now, [hashtable]$was) {
    $e = New-Object System.Collections.Generic.List[string]
    $im = New-Object System.Collections.Generic.List[string]
    foreach ($k in ($now.Keys | Sort-Object)) {
        $w = if ($was -and $was.ContainsKey($k)) { [int]$was[$k] } else { 0 }
        if ($now[$k] -gt $w) { $e.Add("$k 增长：$w -> $($now[$k])") }
        elseif ($now[$k] -lt $w) { $im.Add("$k $w -> $($now[$k])") }
    }
    return [pscustomobject]@{ Errors = $e; Improved = $im }
}

# ---------- 阳性对照（ADR-0021 §4：单变量夹具 + 合法样例防误报） ----------
if ($SelfTest) {
    $bad = 0
    Write-Host '=== 阳性对照 · 判据（每个夹具只违反一条规则，标 [红] 的必须被计入）===' -ForegroundColor Cyan
    $fixtures = @(
        @{ Name = '[红]  foreach 体内 ToList';            Code = 'void F(){ foreach(var x in a){ var y = x.Items.ToList(); G(y); } }'; Expect = @{ 'materialize-in-loop' = 1 } }
        @{ Name = '[红]  for 体内 ToArray';               Code = 'void F(){ for(int i=0;i<n;i++){ var y = a.ToArray(); G(y); } }';        Expect = @{ 'materialize-in-loop' = 1 } }
        @{ Name = '[红]  while 体内 ToDictionary';        Code = 'void F(){ while(c){ var d = q.ToDictionary(z=>z.K); G(d); } }';        Expect = @{ 'materialize-in-loop' = 1 } }
        @{ Name = '[绿]  头部 ToList 不算（防误报）';     Code = 'void F(){ foreach(var x in list.ToList()){ G(x); } }';                  Expect = @{} }
        @{ Name = '[绿]  嵌套内层头部 ToList 不算（快照惯用法，防误报）'; Code = 'void F(){ foreach(var x in a){ foreach(var y in b.ToList()){ G(y); } } }'; Expect = @{} }
        @{ Name = '[绿]  while 条件里 ToList 不算（防误报）'; Code = 'void F(){ while(q.ToList().Count>0){ A(); } }';                     Expect = @{} }
        @{ Name = '[红]  do 体内 ToList';                 Code = 'void F(){ do { x = a.ToList(); } while(cond); }';                      Expect = @{ 'materialize-in-loop' = 1 } }
        @{ Name = '[红]  双层嵌套里外都算（去重）';       Code = 'void F(){ foreach(var x in a){ foreach(var y in b){ var z = y.Items.ToList(); } } }'; Expect = @{ 'materialize-in-loop' = 1 } }   # 唯一偏移，只计 1
        @{ Name = '[绿]  提前 return 物化不算（防误报）'; Code = 'void F(){ while(true){ if(n<=0) return ms.ToArray(); A(); } }';      Expect = @{} }
        @{ Name = '[红]  yield return 每迭代物化';        Code = 'System.Collections.Generic.IEnumerable<L> F(){ foreach(var x in a){ yield return x.Items.ToList(); } }'; Expect = @{ 'materialize-in-loop' = 1 } }
        @{ Name = '[红]  break 与物化不同语句仍算';       Code = 'void F(){ foreach(var x in a){ if(x) break; var y = x.Items.ToList(); A(y); } }'; Expect = @{ 'materialize-in-loop' = 1 } }
        @{ Name = '[红]  三层嵌套';                       Code = 'void F(){ foreach(var x in a){ foreach(var y in b){ foreach(var z in y){ A(z); } } } }'; Expect = @{ 'deep-nesting' = 1 } }
        @{ Name = '[绿]  两层嵌套不算';                   Code = 'void F(){ foreach(var x in a){ foreach(var y in b){ A(y); } } }';        Expect = @{} }
        @{ Name = '[红]  三层嵌套 2 处';                  Code = 'void F(){ foreach(var x in a){ for(int i=0;i<3;i++){ while(c){ foreach(var z in y){ A(z); } } } } }'; Expect = @{ 'deep-nesting' = 2 } }   # 深度>=3 的两个外层循环各报一次
        @{ Name = '[红]  无花括号 4 层（回归：体首=子关键字）'; Code = 'void F(B b){ switch(b){ case T t: foreach(var g in t.R) foreach(var r in g.Rows) foreach(var c in r.Cells) foreach(var x in c.B) A(x); break; } }'; Expect = @{ 'deep-nesting' = 2 } }
        @{ Name = '[红]  循环体字符串 += 拼接';           Code = 'void F(){ var s=""; foreach(var x in a){ s += "item"; } }';              Expect = @{ 'string-concat-in-loop' = 1 } }
        @{ Name = '[绿]  数值累加不算（防误报）';         Code = 'void F(){ int n=0; foreach(var x in a){ n += x.Value; } }';             Expect = @{} }
        @{ Name = '[绿]  数值字面量累加不算（防误报）';   Code = 'void F(){ int n=0; foreach(var x in a){ n += 1; } }';                   Expect = @{} }
        @{ Name = '[绿]  非字面量字符串 += 不算（保守）'; Code = 'void F(){ var s=""; foreach(var x in a){ s += x.Name; } }';            Expect = @{} }
        @{ Name = '[绿]  注释里的模式不算（防误报）';     Code = "// foreach(var x in a){ x.ToList(); s += `"y`"; }`nvoid F(){ }";  Expect = @{} }
        @{ Name = '[绿]  字符串里的模式不算（防误报）';   Code = 'void F(){ var s = "foreach(a){ x.ToList(); }"; G(s); }';                 Expect = @{} }
        @{ Name = '[绿]  do-while 尾部 while 不吞后续';   Code = 'void F(){ do { A(); } while(cond); x = list.ToList(); }';               Expect = @{} }   # ToList 在 do 体之外
    )
    foreach ($fx in $fixtures) {
        $hits = Get-AntipatternHits $fx.Code
        $got = @{}
        foreach ($h in $hits) { $got[$h.Pattern] = 1 + [int]($got[$h.Pattern]) }
        $ok = $true
        foreach ($k in $fx.Expect.Keys) { if ([int]($got[$k]) -ne [int]$fx.Expect[$k]) { $ok = $false } }
        foreach ($k in $got.Keys) { if (-not $fx.Expect.ContainsKey($k)) { $ok = $false } }
        if (-not $ok) {
            $gs = ($got.GetEnumerator() | ForEach-Object { "$($_.Key)=$($_.Value)" }) -join ','
            $es = ($fx.Expect.GetEnumerator() | ForEach-Object { "$($_.Key)=$($_.Value)" }) -join ','
            Write-Host ("    {0}  期望 [{1}] 实得 [{2}]" -f $fx.Name, $es, $gs) -ForegroundColor Red
            $bad++
        } else {
            Write-Host ("    {0}  OK" -f $fx.Name)
        }
    }

    Write-Host '=== 阳性对照 · 棘轮比对（合成数据，执法段也要被钉住）===' -ForegroundColor Cyan
    $ratchetCases = @(
        @{ Name = '[红]  单键增长'; Now = @{ 'a.cs' = 3 };   Was = @{ 'a.cs' = 2 }; ExpectErr = 1; ExpectImp = 0 }
        @{ Name = '[红]  新键出现'; Now = @{ 'new.cs' = 1 }; Was = @{};             ExpectErr = 1; ExpectImp = 0 }
        @{ Name = '[绿]  持平';     Now = @{ 'a.cs' = 2 };   Was = @{ 'a.cs' = 2 }; ExpectErr = 0; ExpectImp = 0 }
        @{ Name = '[绿]  下降';     Now = @{ 'a.cs' = 1 };   Was = @{ 'a.cs' = 2 }; ExpectErr = 0; ExpectImp = 1 }
    )
    foreach ($rc in $ratchetCases) {
        $r = Compare-Ratchet $rc.Now $rc.Was
        if ($r.Errors.Count -ne $rc.ExpectErr -or $r.Improved.Count -ne $rc.ExpectImp) {
            Write-Host ("    {0}  期望 err={1} imp={2} 实得 err={3} imp={4}" -f $rc.Name, $rc.ExpectErr, $rc.ExpectImp, $r.Errors.Count, $r.Improved.Count) -ForegroundColor Red
            $bad++
        } else {
            Write-Host ("    {0}  (err={1} imp={2})" -f $rc.Name, $r.Errors.Count, $r.Improved.Count)
        }
    }

    if ($bad -gt 0) { Write-Host "阳性对照失败：$bad 项" -ForegroundColor Red; exit 1 }
    Write-Host '阳性对照通过（判据夹具如期计数，棘轮三态如期，合法样例无误报）' -ForegroundColor Green
    exit 0
}

# ---------- 采集现状 ----------
$csFiles = @(
    Get-ChildItem -Path $SrcDir -Recurse -Include '*.cs' | Where-Object { $_.FullName -notmatch '\\(bin|obj)\\' }
    Get-ChildItem -Path $PluginDir -Recurse -Include '*.cs' | Where-Object { $_.FullName -notmatch '\\(bin|obj)\\' }
)

$perKey = @{}
$byPattern = @{ 'materialize-in-loop' = 0; 'deep-nesting' = 0; 'string-concat-in-loop' = 0 }
$dumpLines = New-Object System.Collections.Generic.List[string]
foreach ($f in $csFiles) {
    $rel = Rel $f.FullName
    $hits = Get-AntipatternHits (Read-Utf8 $f.FullName)
    foreach ($h in $hits) {
        $key = HitKey $rel $h
        $perKey[$key] = 1 + [int]($perKey[$key])
        $byPattern[$h.Pattern] = 1 + [int]($byPattern[$h.Pattern])
        if ($Dump) { [void]$dumpLines.Add(("[{0}] {1}:{2}  {3}" -f $h.Pattern, $rel, $h.Line, $h.Message)) }
    }
}

if ($Dump) {
    foreach ($d in ($dumpLines | Sort-Object)) { Write-Host $d }
    Write-Host ("---- 共 {0} 条 ----" -f $dumpLines.Count)
    exit 0
}

$totalNow = 0
foreach ($v in $perKey.Values) { $totalNow += $v }

if ($UpdateBaseline) {
    $obj = [ordered]@{
        _readme = 'check-antipattern.ps1 生成的基线；只减不增。键 = 模式:相对路径（per-file 计数，不按行号）。重新生成：-UpdateBaseline（会在 diff 里可见）'
        generatedAt = (Get-Date -Format 'yyyy-MM-dd')
        totals = [ordered]@{ all = $totalNow; materialize = $byPattern['materialize-in-loop']; nesting = $byPattern['deep-nesting']; concat = $byPattern['string-concat-in-loop']; files = $csFiles.Count }
        keys = $perKey
    }
    [System.IO.File]::WriteAllText($BaselinePath, ($obj | ConvertTo-Json -Depth 5), (New-Object System.Text.UTF8Encoding $true))
    Write-Host ("基线已写出：" + $BaselinePath)
    Write-Host ("    命中 {0} 处（物化 {1} / 深嵌套 {2} / 字符串拼接 {3}）" -f $totalNow, $byPattern['materialize-in-loop'], $byPattern['deep-nesting'], $byPattern['string-concat-in-loop'])
    exit 0
}

if (-not (Test-Path $BaselinePath)) {
    Write-Host "基线不存在：先跑一次 -UpdateBaseline 并提交 tools/antipattern-baseline.json" -ForegroundColor Red
    exit 1
}
$baseline = (Read-Utf8 $BaselinePath) | ConvertFrom-Json

$errors = New-Object System.Collections.Generic.List[string]
$improved = New-Object System.Collections.Generic.List[string]

Write-Host '=== check-antipattern ==='
Write-Host ("[1/1] 命中只减不增（.cs {0} 个，现命中 {1} 处）..." -f $csFiles.Count, $totalNow)
$wasKeys = @{}
foreach ($p in $baseline.keys.PSObject.Properties) { $wasKeys[$p.Name] = [int]$p.Value }
$cmp = Compare-Ratchet $perKey $wasKeys
foreach ($m in $cmp.Errors) { $errors.Add("$m（新增处请消解反模式，勿直接压低基线值覆盖）") }
foreach ($m in $cmp.Improved) { $improved.Add($m) }

Write-Host ''
Write-Host '=== 问题摘要 ==='
Write-Host ("    ERROR: {0}" -f $errors.Count)
foreach ($e in $errors) { Write-Host ("    - " + $e) -ForegroundColor Red }
if ($errors.Count -eq 0) {
    Write-Host '    分模式存量（分批消化的候选）：'
    Write-Host ("      {0,4}  物化集合 (materialize-in-loop)" -f $byPattern['materialize-in-loop'])
    Write-Host ("      {0,4}  深层嵌套 (deep-nesting)" -f $byPattern['deep-nesting'])
    Write-Host ("      {0,4}  字符串拼接 (string-concat-in-loop)" -f $byPattern['string-concat-in-loop'])
    Write-Host '    消掉一处即可 -UpdateBaseline 让棘轮下压。'
}
if ($improved.Count -gt 0) {
    Write-Host ("    已完成下降（记得 -UpdateBaseline 固化）：{0} 项" -f $improved.Count)
    foreach ($i in ($improved | Select-Object -First 5)) { Write-Host ("      ↓ " + $i) }
}
if ($errors.Count -gt 0) { exit 1 }
exit 0

# =============================================================================
# 未采用的模式（有意不做，记录取舍理由，防止后来者"补上"反而引入误报）
#
# [D] 无界静态集合缓存（static 且非 readonly 的 Dictionary/List/HashSet 字段）—— 砍掉：
#   1) 形状歧义大：朴素按「static + 集合类型」匹配，全库 176 条里 170 条是**静态方法/属性**
#      （返回或形参含集合），真正的静态集合字段仅约 4~6 处。要把方法/属性排掉需识别
#      「语句以 ; 收尾且不含 ( ) { }」等启发式，而带初始化器的字段 `= new List<...>()` 又含 '('，
#      规则自相矛盾，复杂度高且脆。
#   2) 残留的是语义判断：「这是缓存还是刻意的注册表？会不会无界增长？」—— 命中本身是真形状，
#      但**是不是问题要靠语义**，正是本门禁明令不做的类型。存量（RuntimeConfig._cache 等）均为
#      有意设计，报出来只能进基线、零可执行信号，纯噪音。
#   若要机械化，应先有「缓存必须有界/可回收」的成文规范与判据，再谈门禁。
# =============================================================================
