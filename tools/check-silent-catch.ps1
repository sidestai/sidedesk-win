# =============================================================================
# check-silent-catch.ps1 — 无痕吞异常门禁（[OBS-9] / #379）
#
# 判据：catch 块**既无诊断痕迹、也无显式静默标记** ⇒ 记一次"无痕吞异常"。
#
# 为什么要有这道门禁：
#   docs/conventions.md 早写了「空 `catch { }` 禁止新增」，docs/observability.md 也承认
#   「存量空 catch 未补痕」—— 但这条规则**只存在于散文里，没有任何机器执行面**。
#   2026-10-07 审计实测 src/ 下 1,195 个 catch 里 692 个（58%）无任何诊断，其中 376 个
#   是完全空的 `catch { }`。规则没门禁 ⇒ 新代码可以继续写；且"触碰式修复"对没人碰的
#   冻结巨类（App.xaml.cs 47 处、NativeModePanel.xaml.cs 30 处）永不收敛。
#
# 为什么是"基线冻结 + 只减不增"而不是一刀切：存量巨大，一刀切必红，红了就会被绕过
#   （与 check-theme-coupling / check-ui-decoupling 同一取舍）。
#
# 两条放行路径：
#   [1] 带诊断：块内出现 RuntimeLog / Debug.WriteLine / Trace. / Console. / HttpLog /
#       任意 `Log(` 调用 / throw（含裸 `throw;` 重抛）
#   [2] 显式静默标记：`// 静默: <理由>`（也接受 `// 静默(理由): ...`、`// 静默（理由）：...`）
#       单行即可加，对"只减不增"的冻结巨类**净增 0 行** —— 与 check-ui-decoupling 的行数
#       棘轮不冲突。这是有意的：两条棘轮若互相打架，人就会绕过其中一条。
#
# 扫描面：src/SideDesk/**/*.cs 与 plugins/**/*.cs（排除 bin/obj）。
#   含插件侧是刻意的：#359 刚为「门禁不扫 plugins/」立过案（check-wiring 的 WebView2
#   释放登记漏扫插件），不把同一个盲区形状再复刻一遍 —— 插件写 `catch { }` 同样吃不到诊断。
#
# 基线：tools/catch-baseline.json，**由本脚本 -UpdateBaseline 生成**（不手抄——手抄必腐）。
# 形态：按 ADR-0021 §4，自带 -SelfTest 阳性对照。自检分两段：判据（分析器）与执法（棘轮比对）
#   —— 只验判据不验执法的话，把 `-gt` 写反也能全绿。
#
# 已知边界（有意为之，不是漏）：
#   - 静默标记必须落在 catch 自身区域内（`catch` 关键字所在行 → 块尾所在行，且截到嵌套
#     catch 之前）。在 `catch { }` **之后另起一行**写标记不算 —— 要么写成尾随注释，要么
#     写在块内
#   - 判据是词法级：只问"有没有痕迹"，不问"痕迹是否恰当"（后者无法机械判定）
#   - 判据只看 catch 自身块的代码，**不含嵌套 catch 的块**（否则内层有日志会替外层免责）
#
# 退出码：任一指标超过基线 → 1
# 用法：
#   powershell -ExecutionPolicy Bypass -File tools/check-silent-catch.ps1
#   powershell -ExecutionPolicy Bypass -File tools/check-silent-catch.ps1 -UpdateBaseline
#   powershell -ExecutionPolicy Bypass -File tools/check-silent-catch.ps1 -SelfTest
# =============================================================================
param([switch]$UpdateBaseline, [switch]$SelfTest)

$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [System.Text.Encoding]::UTF8

$Root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$SrcDir = Join-Path $Root 'src\SideDesk'
$PluginDir = Join-Path $Root 'plugins'
$BaselinePath = Join-Path $PSScriptRoot 'catch-baseline.json'

# 掩码正则：注释与字符串内容一律替换为等长空格（保留换行），使结构解析不受"字符串里的花括号"
# 与"注释里的 catch 字样"干扰。顺序即优先级（最左匹配）：块注释 → 原始字符串 → 逐字字符串 →
# 普通字符串 → 字符字面量 → 行注释。错序会把 `//` 当字符串开头（`var u = "http://x";` 这类）。
# 原始字符串用 `"{3,}` 而非写死三个引号：C# 允许 4 个以上引号作定界（内容含三引号时就必须加长），
# 写死三引号会在闭合定界的第 1~3 个引号处提前收束，把余下内容当代码参与块配平。
$RxMask = @'
(?s)/\*.*?\*/|"{3,}[\s\S]*?"{3,}|@"(?:[^"]|"")*"|"(?:\\.|[^"\\])*"|'(?:\\.|[^'\\])*'|//[^\n]*
'@

# 诊断痕迹（在**掩码后**的文本上判定：方法名留在代码里，字符串里的 "throw" 之类不会误命中）
$RxDiag = '\bRuntimeLog\b|\bDebug\.WriteLine\b|\bTrace\.|\bConsole\.|\bHttpLog\b|\bLog\s*\(|\bthrow\b'

# 显式静默标记（在**原始**文本上判定：它本身就是注释，掩码会把注释抹掉）
$RxMarker = '//\s*静默\s*[:：(（]'
$RxCatch = [regex]'\bcatch\b'   # 定位 catch 关键字；词边界避免误匹配 catchUp 这类标识符

function Read-Utf8([string]$path) { [System.IO.File]::ReadAllText($path, [System.Text.Encoding]::UTF8) }
function Rel([string]$full) { $full.Substring($Root.Length + 1).Replace('\', '/') }

# 把注释与字符串内容抹成等长空格（换行保留）—— 长度与偏移不变，故可安全地拿原始文本按同一偏移切片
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

# 在掩码文本上定位全部 catch 块（含块首 `{` 与块尾 `}` 的偏移）
function Find-CatchBlocks([string]$masked) {
    $blocks = New-Object System.Collections.Generic.List[object]
    foreach ($m in $RxCatch.Matches($masked)) {
        $j = $m.Index + $m.Length
        $depth = 0
        $braceStart = -1
        # 跳过 `(异常类型 变量)` 与 `when (条件)`：按括号深度扫描，故条件里再嵌括号也能过
        while ($j -lt $masked.Length) {
            $c = $masked[$j]
            if ($c -eq '(') { $depth++ }
            elseif ($c -eq ')') { $depth-- }
            elseif ($c -eq '{' -and $depth -le 0) { $braceStart = $j; break }
            elseif ($c -eq ';' -and $depth -le 0) { break }   # C# 的 catch 必带块；分号 ⇒ 误匹配
            $j++
        }
        if ($braceStart -lt 0) { continue }
        $d = 0
        $k = $braceStart
        while ($k -lt $masked.Length) {
            $c = $masked[$k]
            if ($c -eq '{') { $d++ }
            elseif ($c -eq '}') { $d--; if ($d -eq 0) { break } }
            $k++
        }
        if ($k -ge $masked.Length) { continue }   # 未闭合（文件被截断等）：跳过，不计
        $blocks.Add([pscustomobject]@{ Start = $m.Index; BraceStart = $braceStart; End = $k })
    }
    return $blocks
}

# 返回 @{ Total = 块总数; Silent = 无痕块的起始行号数组 }
function Get-SilentCatchInfo([string]$text) {
    $masked = Get-Masked $text
    $blocks = Find-CatchBlocks $masked
    $silent = New-Object System.Collections.Generic.List[int]
    foreach ($b in $blocks) {
        # 判定区：catch 关键字 → min(本行末, 第一个嵌套 catch 之前)
        # 取「本行末」是为了收下 `catch { } // 静默: ...` 这种尾随标记；
        # 截到嵌套 catch 之前，是为了不让内层块的日志替外层免责。
        $nl = $masked.IndexOf("`n", $b.End)
        $regionEnd = if ($nl -lt 0) { $masked.Length } else { $nl }
        # 必须用词边界：块内的标识符（`catchUp()`、`_catchupScanTicks`）含 "catch" 字样，
        # 用 IndexOf 会把它们当成嵌套 catch 而提前截断判定区 ⇒ 有日志的 catch 被误报无痕
        $nested = $RxCatch.Match($masked, $b.BraceStart + 1)
        if ($nested.Success -and $nested.Index -lt $regionEnd) { $regionEnd = $nested.Index }

        $len = $regionEnd - $b.Start
        $maskRegion = $masked.Substring($b.Start, $len)
        $origRegion = $text.Substring($b.Start, $len)

        $qualified = ($maskRegion -match $RxDiag) -or ($origRegion -match $RxMarker)
        if (-not $qualified) {
            $line = ($masked.Substring(0, $b.Start) -split "`n").Count
            $silent.Add($line)
        }
    }
    return [pscustomobject]@{ Total = $blocks.Count; Silent = $silent }
}

# 棘轮比对（抽成函数是为了能被 -SelfTest 用合成数据钉住 —— 判据被验证了，执法也要被验证）。
# 只减不增：大于基线记错误，小于基线记下降，新键（基线里没有）= 从 0 长起 ⇒ 记错误。
# 返回 @{ Errors = List[string]; Improved = List[string] }
function Compare-Ratchet([hashtable]$now, [hashtable]$was, [string]$hint) {
    $e = New-Object System.Collections.Generic.List[string]
    $im = New-Object System.Collections.Generic.List[string]
    foreach ($k in ($now.Keys | Sort-Object)) {
        $w = if ($was -and $was.ContainsKey($k)) { [int]$was[$k] } else { 0 }
        if ($now[$k] -gt $w) { $e.Add("$k 的无痕 catch 增长：$w -> $($now[$k])$hint") }
        elseif ($now[$k] -lt $w) { $im.Add("$k $w -> $($now[$k])") }
    }
    return [pscustomobject]@{ Errors = $e; Improved = $im }
}

# ---------- 阳性对照（ADR-0021 §4：单变量夹具 + 合法样例防误报） ----------
if ($SelfTest) {
    $bad = 0

    Write-Host '=== 阳性对照 · 判据（每个夹具只违反一条规则，标 [红] 的必须被计入）===' -ForegroundColor Cyan
    $fixtures = @(
        @{ Name = '[红]  完全空块';                       Code = 'void F(){ try { A(); } catch { } }';                                             Expect = 1 }
        @{ Name = '[红]  有语句但无痕';                   Code = 'void F(){ try { A(); } catch (Exception ex) { return; } }';                      Expect = 1 }
        @{ Name = '[红]  内层有日志不能替外层免责';       Code = 'void F(){ try{A();}catch{ try{B();}catch(Exception e){ RuntimeLog.Warn("c", e.Message); } } }'; Expect = 1 }
        @{ Name = '[红]  标记另起一行在块后不算';         Code = "void F(){ try { A(); } catch { }`n// 静默: 不在同区域";                          Expect = 1 }
        @{ Name = '[绿]  块内标识符含 catch 不得误截（防误报）';    Code = 'void F(){ try { A(); } catch { var n = catchUp(); RuntimeLog.Warn("c", n.ToString()); } }'; Expect = 0 }
        @{ Name = '[绿]  带 RuntimeLog';                  Code = 'void F(){ try { A(); } catch (Exception ex) { RuntimeLog.Warn("c", ex.Message); } }'; Expect = 0 }
        @{ Name = '[绿]  裸 throw 重抛';                  Code = 'void F(){ try { A(); } catch { throw; } }';                                      Expect = 0 }
        @{ Name = '[绿]  尾随静默标记';                   Code = 'void F(){ try { A(); } catch { } // 静默: 进程已退出，无需痕迹';                  Expect = 0 }
        @{ Name = '[绿]  块内静默标记（带理由括号）';     Code = "void F(){ try { A(); }`ncatch (Exception ex)`n{`n    // 静默(通知层): 失败不影响主流程`n} }"; Expect = 0 }
        @{ Name = '[绿]  when 子句';                      Code = 'void F(){ try { A(); } catch (Exception ex) when (ex is IOException) { RuntimeLog.Info("c", "m"); } }'; Expect = 0 }
        @{ Name = '[绿]  when 子句含嵌套括号';            Code = 'void F(){ try { A(); } catch (Exception ex) when (Should(ex)) { RuntimeLog.Info("c", "m"); } }'; Expect = 0 }
        @{ Name = '[绿]  注释里的 catch 不算（防误报）';  Code = "// 空 catch { } 禁止新增`nvoid F() { }";                                         Expect = 0 }
        @{ Name = '[绿]  字符串里的 catch 不算（防误报）'; Code = 'void F(){ var s = "catch { }"; A(s); }';                                        Expect = 0 }
        @{ Name = '[绿]  字符串里的花括号不算（防误报）';  Code = 'void F(){ var s = "{{ not a block }}"; A(s); }';                                Expect = 0 }
        @{ Name = '[绿]  四引号原始字符串（防误报）';      Code = 'void F(){ var s = """"catch { }""""; A(s); }';                                  Expect = 0 }
    )
    foreach ($fx in $fixtures) {
        $got = (Get-SilentCatchInfo $fx.Code).Silent.Count
        if ($got -ne $fx.Expect) {
            Write-Host ("    {0}  期望 {1} 实得 {2}" -f $fx.Name, $fx.Expect, $got) -ForegroundColor Red
            $bad++
        } else {
            Write-Host ("    {0}  ({1})" -f $fx.Name, $got)
        }
    }

    Write-Host '=== 阳性对照 · 棘轮比对（合成数据，执法段也要被钉住）===' -ForegroundColor Cyan
    $ratchetCases = @(
        @{ Name = '[红]  单文件增长'; Now = @{ 'a.cs' = 3 };   Was = @{ 'a.cs' = 2 }; ExpectErr = 1; ExpectImp = 0 }
        @{ Name = '[红]  新文件出现'; Now = @{ 'new.cs' = 1 }; Was = @{};             ExpectErr = 1; ExpectImp = 0 }
        @{ Name = '[绿]  持平';       Now = @{ 'a.cs' = 2 };   Was = @{ 'a.cs' = 2 }; ExpectErr = 0; ExpectImp = 0 }
        @{ Name = '[绿]  下降';       Now = @{ 'a.cs' = 1 };   Was = @{ 'a.cs' = 2 }; ExpectErr = 0; ExpectImp = 1 }
    )
    foreach ($rc in $ratchetCases) {
        $r = Compare-Ratchet $rc.Now $rc.Was ''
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
    Get-ChildItem -Path $SrcDir -Recurse -Include '*.cs' | Where-Object { $_.FullName -notmatch '[\\/](bin|obj)[\\/]' }
    Get-ChildItem -Path $PluginDir -Recurse -Include '*.cs' | Where-Object { $_.FullName -notmatch '[\\/](bin|obj)[\\/]' }
)

$perFile = @{}
$totalCatch = 0
$totalSilent = 0
foreach ($f in $csFiles) {
    $rel = Rel $f.FullName
    $info = Get-SilentCatchInfo (Read-Utf8 $f.FullName)
    $totalCatch += $info.Total
    if ($info.Silent.Count -gt 0) {
        $perFile[$rel] = $info.Silent.Count
        $totalSilent += $info.Silent.Count
    }
}

if ($UpdateBaseline) {
    $obj = [ordered]@{
        _readme = 'check-silent-catch.ps1 生成的基线；只减不增。重新生成：-UpdateBaseline（会在 diff 里可见）'
        generatedAt = (Get-Date -Format 'yyyy-MM-dd')
        totals = [ordered]@{ catch = $totalCatch; silent = $totalSilent; files = $csFiles.Count }
        perFile = $perFile
    }
    [System.IO.File]::WriteAllText($BaselinePath, ($obj | ConvertTo-Json -Depth 5), (New-Object System.Text.UTF8Encoding $true))
    Write-Host ("基线已写出：" + $BaselinePath)
    Write-Host ("    catch 块 {0} 个，无痕 {1} 个（{2} 个文件有份）" -f $totalCatch, $totalSilent, $perFile.Count)
    exit 0
}

if (-not (Test-Path $BaselinePath)) {
    Write-Host "基线不存在：先跑一次 -UpdateBaseline 并提交 tools/catch-baseline.json" -ForegroundColor Red
    exit 1
}
$baseline = (Read-Utf8 $BaselinePath) | ConvertFrom-Json

$errors = New-Object System.Collections.Generic.List[string]
$improved = New-Object System.Collections.Generic.List[string]

Write-Host ("[1/2] 总量只减不增（catch 块 {0} 个）..." -f $totalCatch)
$wasTotal = [int]$baseline.totals.silent
if ($totalSilent -gt $wasTotal) {
    $errors.Add("无痕 catch 增长：基线 $wasTotal -> 现在 $totalSilent（+$($totalSilent - $wasTotal)）—— 新代码请补 RuntimeLog，或加 `// 静默: <理由>` 标记")
    Write-Host ("    无痕 $wasTotal -> $totalSilent  [增长]") -ForegroundColor Red
} elseif ($totalSilent -lt $wasTotal) {
    Write-Host ("    无痕 $wasTotal -> $totalSilent  [下降]") -ForegroundColor Green
} else {
    Write-Host ("    无痕 $wasTotal -> $totalSilent")
}

Write-Host '[2/2] 单文件不新增无痕 catch ...'
$wasPerFile = @{}
foreach ($p in $baseline.perFile.PSObject.Properties) { $wasPerFile[$p.Name] = [int]$p.Value }
$cmp = Compare-Ratchet $perFile $wasPerFile '（新代码请补 RuntimeLog，或加 `// 静默: <理由>` 标记）'
foreach ($m in $cmp.Errors) { $errors.Add($m) }
foreach ($m in $cmp.Improved) { $improved.Add($m) }

Write-Host ''
Write-Host '=== 问题摘要 ==='
Write-Host ("    ERROR: {0}" -f $errors.Count)
foreach ($e in $errors) { Write-Host ("    - " + $e) -ForegroundColor Red }
if ($errors.Count -eq 0) {
    Write-Host '    存量最大的 8 个文件（分批消化的候选）：'
    foreach ($kv in ($perFile.GetEnumerator() | Sort-Object Value -Descending | Select-Object -First 8)) {
        Write-Host ("      {0,4}  {1}" -f $kv.Value, $kv.Key)
    }
    Write-Host '    消掉一处即可 -UpdateBaseline 让棘轮下压。'
}
if ($improved.Count -gt 0) {
    Write-Host ("    已完成下降（记得 -UpdateBaseline 固化）：{0} 项" -f $improved.Count)
    foreach ($i in ($improved | Select-Object -First 5)) { Write-Host ("      ↓ " + $i) }
}
if ($errors.Count -gt 0) { exit 1 }
exit 0
