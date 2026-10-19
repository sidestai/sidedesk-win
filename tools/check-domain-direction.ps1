# =============================================================================
# check-domain-direction.ps1 — 领域依赖方向门禁（#567）
#
# 判据来源：docs/architecture.md「分层」+ docs/domains.json（领域清单单源）。
#
# 为什么要有这道门禁：
#   check-ui-decoupling 的 [6/6] 只统计领域扇出的**数量**（一个类命中多少外部领域），
#   不看**方向**。一个 ViewModel 引用 Services 是顺着分层（正常），一个 Service 引用
#   ViewModels 是反向依赖（违背分层）——4 个方向的扇出数完全一样，现有的门禁分不出来。
#   本门禁补的是方向维度：同样的类型签名匹配口径，但只有「方向违规」才记数。
#
# 依赖方向规则（三层模型，由 architecture.md 的单向分层推导）：
#   - 顶层（UI / Composition / Shell / Misc）：允许依赖任意领域
#       UI 是界面层；Composition 是组合根（ADR-0025，装配职责本身依赖一切）；
#       Shell 是入口（App/Program，*_ 根 .cs）；Misc 是 domains.json 兜底桶，未分类不裁
#   - 服务层（Services/ 下的 13 个领域）：禁止依赖 UI（界面只能被引用，不能反向）
#   - 底层（Framework / Models）：禁止依赖 UI，也禁止依赖服务层领域
#       —— 它们是全库的公共底座，反向引用会把依赖图拧成环
#   fanoutExempt（组合根 AppBootstrap/AppContainer）豁免方向统计（装配职责本身）。
#
# 怎么判定「一个类依赖了某领域」：与 check-ui-decoupling [6/6] 同口径——把该类的全部
#   partial 文件文本拼起来，用「目标领域的类型签名正则」匹配（领域签名 = 领域内文件的
#   类名首段，≥5 字符生效，可含 docs/domains.json 的 extraSignatures）。自身领域不计。
#   **匹配前先掩码**：把注释与字符串字面量抹成等长空格，再做签名匹配——「依赖」是运行期
#   概念，注释/字符串里的类名不是依赖。取舍：这一步连带丢掉 `///` 里的 `<see cref="..."/>`，
#   已知并接受——cref 是文档引用（最多触发一个编译警告），不是运行期依赖，不该计入方向门禁。
#   为什么必须掩码：掩码前实测 35 处存量里 20 处（57%）仅出现在注释/字符串中（纯噪音），
#   噪音门禁必被绕过。掩码函数与 check-silent-catch.ps1 同款（等长替换，保换行与字符数）。
#
# 基线：tools/domain-direction-baseline.json，**由本脚本 -UpdateBaseline 生成**
#   （不手抄——手抄必腐）。键 = 类名，值 = 该类的违规方向数，只减不增。
#
# 已知边界（词法级判定的代价，有意为之）：
#   - 类型名撞车：某个服务类的局部变量/方法名恰好等于某 UI 类名 ⇒ 误报（词法匹配测不出语义）
#   - 间接依赖测不出：A → B → UI 而 A 文本里不含 UI 签名时不记（只看直连）
#   - 掩码只认"注释与字符串"，不区分 using / 实例化 / 仅声明——真实代码里出现某类名即记
#   - `<see cref>` 文档引用被掩码一并抹掉（有意：非运行期依赖）
#   - 同名类跨领域：按文件名首段归并，两个不同类同名会误并（当前不存在，真出现应改命名）
#
# 退出码：任一指标超过基线 → 1
# 用法：
#   powershell -ExecutionPolicy Bypass -File tools/check-domain-direction.ps1
#   powershell -ExecutionPolicy Bypass -File tools/check-domain-direction.ps1 -UpdateBaseline
#   powershell -ExecutionPolicy Bypass -File tools/check-domain-direction.ps1 -SelfTest
# =============================================================================
param([switch]$UpdateBaseline, [switch]$SelfTest)

$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [System.Text.Encoding]::UTF8

$Root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$SrcDir = Join-Path $Root 'src\SideDesk'
$BaselinePath = Join-Path $PSScriptRoot 'domain-direction-baseline.json'
$DomainsPath = Join-Path $Root 'docs\domains.json'
$SrcPrefix = 'src/SideDesk/'
$MinSignatureLength = 5

function Read-Utf8([string]$path) { [System.IO.File]::ReadAllText($path, [System.Text.Encoding]::UTF8) }
function Rel([string]$full) { $full.Substring($Root.Length + 1).Replace('\', '/') }

# 掩码正则：注释与字符串字面量一律抹为空（与 check-silent-catch.ps1 同款）。顺序即优先级
# （最左匹配）：块注释 → 原始字符串 → 逐字字符串 → 普通字符串 → 字符字面量 → 行注释。
# 原始字符串用 `"{3,}` 而非写死三引号：C# 允许 4 个以上引号作定界（内容含三引号时须加长），
# 写死三引号会在闭合定界的第 1~3 个引号处提前收束，把余下内容当代码参与匹配。
$RxMask = @'
(?s)/\*.*?\*/|"{3,}[\s\S]*?"{3,}|@"(?:[^"]|"")*"|"(?:\\.|[^"\\])*"|'(?:\\.|[^'\\])*'|//[^\n]*
'@

# 把注释与字符串内容抹成**等长空格**（换行保留）——长度与偏移不变，故可用于行号定位。
# 签名的"依赖"判定必须走掩码文本：注释/字符串里的类名不是运行期依赖（噪音源）。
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


# ---------- 方向矩阵（三层） ----------
# 顶层：可依赖任意领域。含 Misc（兜底桶，未分类不裁；把它当"可任意"是有意的保守选择——
# 在兜底桶上开规则会制造无意义噪音，且兜底本身说明清单没覆盖它）
$TopDomains = @('UI', 'Composition', 'Shell', 'Misc')
# 服务层：禁止依赖 UI
$ServiceDomains = @('Plugins', 'AgentGateway', 'Modules', 'Voice', 'AiTools', 'Market',
    'CloudSync', 'Data', 'Collaboration', 'Browser', 'Notification', 'Notes', 'Update')
# 底层：禁止依赖 UI 与服务层
$BottomDomains = @('Framework', 'Models')

# 返回源领域 S 禁止依赖的目标领域集合（空集 = 无限制）
function Get-ForbiddenTargets([string]$sourceDomain) {
    if ($TopDomains -contains $sourceDomain) { return @() }
    if ($ServiceDomains -contains $sourceDomain) { return @('UI') }
    if ($BottomDomains -contains $sourceDomain) { return (@('UI') + $ServiceDomains) }
    return @()   # 未知领域（清单新增而未登记层）不裁，交由清单演进
}

# 通配模式 → regex（与 check-ui-decoupling 同口径：** 跨目录 → .*；* 单段 → [^/]*）
function Convert-GlobToRegex([string]$p) {
    $phDStar = [string][char]0xE000; $phStar = [string][char]0xE001
    $r = $p.Replace('**', $phDStar).Replace('*', $phStar)
    $r = [regex]::Escape($r).Replace($phDStar, '.*').Replace($phStar, '[^/]*')
    return ('^' + $r + '$')
}

# 棘轮比对：只减不增（键=类名，值=违规方向数）。返回 @{ Errors; Improved }
function Compare-Ratchet([hashtable]$now, [hashtable]$was) {
    $e = New-Object System.Collections.Generic.List[string]
    $im = New-Object System.Collections.Generic.List[string]
    foreach ($k in ($now.Keys | Sort-Object)) {
        $w = if ($was -and $was.ContainsKey($k)) { [int]$was[$k] } else { 0 }
        if ($now[$k] -gt $w) { $e.Add("$k 的反向依赖增长：$w -> $($now[$k]) 个方向") }
        elseif ($now[$k] -lt $w) { $im.Add("$k $w -> $($now[$k])") }
    }
    return [pscustomobject]@{ Errors = $e; Improved = $im }
}

# ---------- 阳性对照（ADR-0021 §4：单变量夹具 + 合法样例防误报） ----------
if ($SelfTest) {
    $bad = 0
    Write-Host '=== 阳性对照 · 方向矩阵 ===' -ForegroundColor Cyan
    $matrixCases = @(
        @{ S = 'UI';          T = 'Plugins';    Forbid = $false; Name = '[绿] 顶层 UI 依赖服务层' }
        @{ S = 'UI';          T = 'Models';     Forbid = $false; Name = '[绿] 顶层 UI 依赖底层' }
        @{ S = 'Composition'; T = 'UI';         Forbid = $false; Name = '[绿] 组合根依赖 UI（装配职责）' }
        @{ S = 'Shell';       T = 'UI';         Forbid = $false; Name = '[绿] 入口依赖 UI' }
        @{ S = 'Misc';        T = 'UI';         Forbid = $false; Name = '[绿] 兜底桶不裁' }
        @{ S = 'Notes';       T = 'UI';         Forbid = $true;  Name = '[红] 服务层依赖 UI' }
        @{ S = 'Notes';       T = 'Data';       Forbid = $false; Name = '[绿] 服务层依赖服务层' }
        @{ S = 'Framework';   T = 'UI';         Forbid = $true;  Name = '[红] 底层依赖 UI' }
        @{ S = 'Framework';   T = 'CloudSync';  Forbid = $true;  Name = '[红] 底层依赖服务层' }
        @{ S = 'Models';      T = 'Plugins';    Forbid = $true;  Name = '[红] 模型依赖服务层' }
        @{ S = 'Models';      T = 'Framework';  Forbid = $false; Name = '[绿] 底层依赖底层' }
    )
    foreach ($c in $matrixCases) {
        $got = (Get-ForbiddenTargets $c.S) -contains $c.T
        if ($got -ne $c.Forbid) {
            Write-Host ("    {0}  期望 forbid={1} 实得 {2}" -f $c.Name, $c.Forbid, $got) -ForegroundColor Red
            $bad++
        } else { Write-Host ("    {0}" -f $c.Name) }
    }

    Write-Host '=== 阳性对照 · 棘轮比对（执法段也要被钉住）===' -ForegroundColor Cyan
    $ratchetCases = @(
        @{ Name = '[红] 增长'; Now = @{ 'X' = 2 }; Was = @{ 'X' = 1 }; Err = 1; Imp = 0 }
        @{ Name = '[红] 新类'; Now = @{ 'Y' = 1 }; Was = @{};        Err = 1; Imp = 0 }
        @{ Name = '[绿] 持平'; Now = @{ 'X' = 1 }; Was = @{ 'X' = 1 }; Err = 0; Imp = 0 }
        @{ Name = '[绿] 下降'; Now = @{ 'X' = 0 }; Was = @{ 'X' = 1 }; Err = 0; Imp = 1 }
    )
    foreach ($rc in $ratchetCases) {
        $r = Compare-Ratchet $rc.Now $rc.Was
        if ($r.Errors.Count -ne $rc.Err -or $r.Improved.Count -ne $rc.Imp) {
            Write-Host ("    {0}  期望 err={1} imp={2} 实得 err={3} imp={4}" -f $rc.Name, $rc.Err, $rc.Imp, $r.Errors.Count, $r.Improved.Count) -ForegroundColor Red
            $bad++
        } else { Write-Host ("    {0}  (err={1} imp={2})" -f $rc.Name, $r.Errors.Count, $r.Improved.Count) }
    }

    Write-Host '=== 阳性对照 · 掩码（注释/字符串里的类名不得命中）===' -ForegroundColor Cyan
    $rxProbe = [regex]'\bMainWindow\b'
    $maskCases = @(
        @{ Name = '[绿] 行注释不命中';      Txt = '// 见 MainWindow 的用法';                 Hit = $false }
        @{ Name = '[绿] 行尾注释不命中';    Txt = 'var x = 1; // MainWindow';                 Hit = $false }
        @{ Name = '[绿] 块注释跨行不命中';  Txt = "/* MainWindow`n  仍是注释 */ var x = 1;";  Hit = $false }
        @{ Name = '[绿] 普通字符串不命中';  Txt = 'var s = "MainWindow";';                    Hit = $false }
        @{ Name = '[绿] 逐字字符串不命中';  Txt = 'var s = @"MainWindow";';                   Hit = $false }
        @{ Name = '[绿] 字符字面量不命中';  Txt = "char c = 'M';";                            Hit = $false }
        @{ Name = '[绿] 转义引号不误伤';    Txt = 'var s = "a\"MainWindow"; // 之后非注释';   Hit = $false }
        @{ Name = '[红] 真实代码命中';      Txt = 'var w = new MainWindow();';                Hit = $true }
        @{ Name = '[红] 注释后紧跟的代码';  Txt = "// MainWindow`nvar w = new MainWindow();"; Hit = $true }
    )
    foreach ($c in $maskCases) {
        $got = $rxProbe.IsMatch((Get-Masked $c.Txt))
        if ($got -ne $c.Hit) {
            Write-Host ("    {0}  期望 hit={1} 实得 {2}" -f $c.Name, $c.Hit, $got) -ForegroundColor Red
            $bad++
        } else { Write-Host ("    {0}" -f $c.Name) }
    }

    if ($bad -gt 0) { Write-Host "阳性对照失败：$bad 项" -ForegroundColor Red; exit 1 }
    Write-Host '阳性对照通过（方向矩阵与棘轮三态如期）' -ForegroundColor Green
    exit 0
}

# ---------- 加载领域清单（单源 docs/domains.json） ----------
if (-not (Test-Path $DomainsPath)) {
    Write-Host "领域清单不存在：docs/domains.json（领域方向门禁的单源，缺失则无法计算）" -ForegroundColor Red
    exit 1
}
$domainsDoc = (Read-Utf8 $DomainsPath) | ConvertFrom-Json

$csFiles = @(Get-ChildItem -Path $SrcDir -Recurse -Include '*.cs' | Where-Object { $_.FullName -notmatch '\\(bin|obj)\\' })
$relFiles = @{}   # 相对路径 → 文本（已掩码：注释/字符串抹空，供签名匹配）
foreach ($f in $csFiles) { $relFiles[(Rel $f.FullName)] = (Get-Masked (Read-Utf8 $f.FullName)) }

# 文件 → 领域（首个命中模式；未匹配 → Misc 兜底）
$domainPatterns = New-Object System.Collections.Generic.List[object]
foreach ($prop in $domainsDoc.domains.PSObject.Properties) {
    foreach ($p in @($prop.Value.pathPatterns)) {
        $domainPatterns.Add(@{ domain = $prop.Name; re = [regex](Convert-GlobToRegex $p) })
    }
}
$fileDomain = @{}
foreach ($k in $relFiles.Keys) {
    $rel = if ($k.StartsWith($SrcPrefix)) { $k.Substring($SrcPrefix.Length) } else { $k }
    $dom = 'Misc'
    foreach ($dp in $domainPatterns) { if ($dp.re.IsMatch($rel)) { $dom = $dp.domain; break } }
    $fileDomain[$k] = $dom
}

# 领域 → 类型签名集（类名 = 文件名首段，≥5 字符；例外走 extraSignatures）
$domainList = @($domainsDoc.domains.PSObject.Properties.Name) + @('Misc')
$domainSignatures = @{}
foreach ($d in $domainList) { $domainSignatures[$d] = New-Object 'System.Collections.Generic.HashSet[string]' }
foreach ($k in $relFiles.Keys) {
    $cls = [System.IO.Path]::GetFileName($k).Split('.')[0]
    if ($cls.Length -ge $MinSignatureLength) { [void]$domainSignatures[$fileDomain[$k]].Add($cls) }
}
foreach ($prop in $domainsDoc.domains.PSObject.Properties) {
    foreach ($s in @($prop.Value.extraSignatures)) { if ($s) { [void]$domainSignatures[$prop.Name].Add($s) } }
}
$domainHitRegex = @{}
foreach ($d in $domainList) {
    if ($domainSignatures[$d].Count -gt 0) {
        $sigs = @($domainSignatures[$d]) | Sort-Object
        $domainHitRegex[$d] = [regex]('\b(' + ($sigs -join '|') + ')\b')
    }
}

# 类 → 文件清单（排序后确定性归并，避免哈希序抖动）
$classListFiles = @{}
foreach ($k in ($relFiles.Keys | Sort-Object)) {
    $base = [System.IO.Path]::GetFileName($k).Split('.')[0]
    if (-not $classListFiles.ContainsKey($base)) { $classListFiles[$base] = New-Object System.Collections.Generic.List[string] }
    $classListFiles[$base].Add($k)
}

$fanoutExempt = @($domainsDoc.fanoutExempt) | Where-Object { $_ }

# ---------- 采集方向违规 ----------
$perClass = @{}          # 类名 → 违规方向数
$violationDetail = @{}   # 类名 → 违规明细数组（用于打印）
$scannedClasses = 0
$totalViolations = 0
$perDirection = @{}      # "源域 → 目标域" → 处数
foreach ($cls in ($classListFiles.Keys | Sort-Object)) {
    if ($fanoutExempt -contains $cls) { continue }
    $files = $classListFiles[$cls]
    $own = $fileDomain[$files[0]]
    $forbid = Get-ForbiddenTargets $own
    if ($forbid.Count -eq 0) { continue }   # 顶层/未分类：无限制，跳过
    $scannedClasses++
    $text = ''
    foreach ($fp in $files) { $text += $relFiles[$fp] + "`n" }
    $details = New-Object System.Collections.Generic.List[string]
    foreach ($t in $forbid) {
        if ($domainHitRegex.ContainsKey($t) -and $domainHitRegex[$t].IsMatch($text)) {
            $dir = "$own → $t"
            $details.Add($dir)
            if ($perDirection.ContainsKey($dir)) { $perDirection[$dir]++ } else { $perDirection[$dir] = 1 }
        }
    }
    if ($details.Count -gt 0) {
        $perClass[$cls] = $details.Count
        $violationDetail[$cls] = $details
        $totalViolations += $details.Count
    }
}

if ($UpdateBaseline) {
    $obj = [ordered]@{
        _readme = 'check-domain-direction.ps1 生成的基线；只减不增。重新生成：-UpdateBaseline（会在 diff 里可见）'
        generatedAt = (Get-Date -Format 'yyyy-MM-dd')
        totals = [ordered]@{ scannedClasses = $scannedClasses; violatingClasses = $perClass.Count; directions = $totalViolations }
        perClass = $perClass
    }
    [System.IO.File]::WriteAllText($BaselinePath, ($obj | ConvertTo-Json -Depth 5), (New-Object System.Text.UTF8Encoding $true))
    Write-Host ("基线已写出：" + $BaselinePath)
    Write-Host ("    扫描 {0} 个受约束类，违规 {1} 类 / {2} 个方向" -f $scannedClasses, $perClass.Count, $totalViolations)
    exit 0
}

# ---------- 打印扫描规模 ----------
Write-Host '=== check-domain-direction ==='
Write-Host ("    扫描 {0} 个 .cs；其中受方向约束的类 {1} 个（顶层 UI/Composition/Shell/Misc 不裁）" -f $csFiles.Count, $scannedClasses)
if ($perDirection.Count -gt 0) {
    Write-Host ("    存量反向依赖 {0} 处，按方向分组：" -f $totalViolations)
    foreach ($kv in ($perDirection.GetEnumerator() | Sort-Object Name)) {
        Write-Host ("      {0,4}  {1}" -f $kv.Value, $kv.Key)
    }
}

if (-not (Test-Path $BaselinePath)) {
    Write-Host "基线不存在：先跑一次 -UpdateBaseline 并提交 tools/domain-direction-baseline.json" -ForegroundColor Red
    exit 1
}
$baseline = (Read-Utf8 $BaselinePath) | ConvertFrom-Json
$wasPerClass = @{}
foreach ($p in $baseline.perClass.PSObject.Properties) { $wasPerClass[$p.Name] = [int]$p.Value }

$errors = New-Object System.Collections.Generic.List[string]
$improved = New-Object System.Collections.Generic.List[string]

Write-Host '[1/2] 方向违规只减不增（按类）...'
$cmp = Compare-Ratchet $perClass $wasPerClass
foreach ($m in $cmp.Errors) { $errors.Add("$m ——把该领域的活还给该领域，或先拆职责再加") }
foreach ($m in $cmp.Improved) { $improved.Add($m) }
Write-Host ("    基线 {0} 个违规类 → 现在 {1} 个；增长 {2}；下降 {3}" -f $wasPerClass.Count, $perClass.Count, $cmp.Errors.Count, $cmp.Improved.Count)

Write-Host '[2/2] 新增违规类...'
foreach ($cls in ($perClass.Keys | Sort-Object)) {
    if (-not $wasPerClass.ContainsKey($cls)) {
        $dirs = ($violationDetail[$cls] | Sort-Object) -join '、'
        $errors.Add("新增反向依赖：$cls（$dirs）——新代码不得引入反向依赖")
    }
}

Write-Host ''
Write-Host '=== 问题摘要 ==='
Write-Host ("    ERROR: {0}" -f $errors.Count)
foreach ($e in ($errors | Select-Object -First 10)) { Write-Host ("    - " + $e) -ForegroundColor Red }
if ($errors.Count -gt 10) { Write-Host ("    … 其余 {0} 项同类" -f ($errors.Count - 10)) }
if ($errors.Count -eq 0) {
    Write-Host '    领域依赖方向未恶化'
    Write-Host ("    基线收录 {0} 个违规类（{1} 个方向），按类只减不增" -f $wasPerClass.Count, $totalViolations)
    if ($improved.Count -gt 0) {
        Write-Host ("    已完成下降（记得 -UpdateBaseline 固化）：{0} 项" -f $improved.Count)
        foreach ($i in ($improved | Select-Object -First 5)) { Write-Host ("      ↓ " + $i) }
    }
}
if ($errors.Count -gt 0) { exit 1 }
exit 0
