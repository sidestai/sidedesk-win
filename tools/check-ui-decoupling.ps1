# =============================================================================
# check-ui-decoupling.ps1 — UI 解耦门禁（[UI-5] ADR-0011 Stage 3）
#
# 为什么是"基线冻结 + 只减不增"而不是一刀切上限：存量巨大（NativeModePanel 11.5k 行、
# UI 层 293 处静态单例），一刀切必红，红了就会被绕过。所以首版把现状冻结成基线，
# 之后**只允许下降**：新代码要么不加重，要么先把老的减下来。
#
# 检查项：
#   [1] 巨类冻结：基线里登记的大文件（≥500 行）行数不得增加
#   [2] 新文件上限：不在基线里的 .cs 不得超过 800 行（防止再造一个巨类）
#   [3] UI 层计数只减不增：Views/ + Controls/ 下的
#       `.Instance` 静态单例调用 / 裸 `MessageBox.Show(`（前不能是字母，否则 ThemedMessageBox 被误计）/ 裸 `new *Dialog(`
#   [4] 裸 Window 子类只减不增：全库 `class X : Window`（ADR-0011 要求走 ThemedWindow）
#   [5] 卡片分片不得直取宿主私有状态（批 3：只准经 PanelCardContext）
#   [6] `(App)Application.Current` / `(App)System.Windows.Application.Current` 计数只减不增
#       （#334：Service/ViewModel 禁止静态服务定位 App 壳，改构造注入或窄接口回调）
#   [7] 类**聚合**行数只减不增（#382）：partial 分片按文件名归并后 ≥ 1000 行的类进基线。
#       补 [1] 的洞 —— 只看单文件时，"把巨类切成若干 ≤800 行的 partial" 能无限增长而全绿，
#       门禁反而奖励了表面切分；而 conventions.md 的「巨型文件策略」本意是拆职责，不是切片
#   [8] 领域扇出只减不增（#385）：行数是**体量**代理，扇出是**耦合**代理——一个 600 行但
#       横跨 10 个领域的类，体量门禁全绿而耦合已经烂了。领域清单单源：docs/domains.json
#       （领域 → 路径模式；类型签名从领域内文件名自动推导，不手抄）。类的扇出 = 其聚合文本
#       命中的**外部**领域数（自身领域不计）。棘轮与 [7] 互补：[7] 兜体量下限，[8] 抓跨域耦合
#
# 基线：tools/ui-baseline.json，**由本脚本 -UpdateBaseline 生成**（不手抄——手抄必腐）。
# 更新基线是有意识的动作，会出现在 diff 里供 review，这正是想要的那点摩擦。
#
# 退出码：任一指标超过基线 → 1
# 用法：
#   powershell -ExecutionPolicy Bypass -File tools/check-ui-decoupling.ps1
#   powershell -ExecutionPolicy Bypass -File tools/check-ui-decoupling.ps1 -UpdateBaseline
# =============================================================================
param([switch]$UpdateBaseline, [switch]$SelfTest)

$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [System.Text.Encoding]::UTF8

$Root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$SrcDir = Join-Path $Root 'src\SideDesk'
$BaselinePath = Join-Path $PSScriptRoot 'ui-baseline.json'

$FreezeThreshold = 500   # 基线登记门槛：≥ 该行数的文件进"冻结名单"
$NewFileCeiling = 800    # 不在基线里的新文件上限
$ClassFreezeThreshold = 1000  # 类聚合冻结节（#382）：按 partial 归并后的行数门槛
$FanoutFreezeThreshold = 6    # 领域扇出冻结节（#385）：命中 ≥ 该数外部领域的类进基线

function Read-Utf8([string]$path) { [System.IO.File]::ReadAllText($path, [System.Text.Encoding]::UTF8) }
function Rel([string]$full) { $full.Substring($Root.Length + 1).Replace('\', '/') }
function Count-Matches([string]$text, [string]$pattern) { ([regex]::Matches($text, $pattern)).Count }

# ---------- 采集现状 ----------
$csFiles = @(Get-ChildItem -Path $SrcDir -Recurse -Include '*.cs' | Where-Object { $_.FullName -notmatch '[\\/](bin|obj)[\\/]' })
$lineCounts = @{}
foreach ($f in $csFiles) {
    # 注意括号：`Read-Utf8 $f.FullName -split "\`n"` 会把 -split 当成函数参数传进去（静默失效，
    # 行数全变成 1，冻结名单为空——首版就是这么翻车的）
    $lineCounts[(Rel $f.FullName)] = @((Read-Utf8 $f.FullName) -split "`n").Count
}

# 类聚合行数（#382）：partial 分片按"文件名首个 `.` 之前"的部分归并（`Foo.Bar.cs` → `Foo`）。
# 为什么按文件名而不是解析 C#：partial 的命名约定（`<类>.<功能域>.cs`，见 conventions.md
# 「巨型文件策略」）已是既成事实，按名字归并零解析成本且与直觉一致。代价：两个不同类恰好
# 同名前缀会误并 —— 当前不存在，真出现时该改的是命名。
$classLines = @{}
foreach ($k in $lineCounts.Keys) {
    $base = [System.IO.Path]::GetFileName($k).Split('.')[0]
    if ($classLines.ContainsKey($base)) { $classLines[$base] += $lineCounts[$k] }
    else { $classLines[$base] = $lineCounts[$k] }
}

# ---------- 领域扇出（#385） ----------
# 领域清单单源：docs/domains.json。文件按**首个命中**模式归类（顺序敏感），
# 未匹配 → Misc 兜底。类型签名 = 领域内文件的类名（文件名首段，≥5 字符生效——
# 太短如 App/Models 泛词误报率高，例外走 extraSignatures 显式登记）。
$DomainsPath = Join-Path $Root 'docs\domains.json'
if (-not (Test-Path $DomainsPath)) {
    Write-Host "领域清单不存在：docs/domains.json（#385 单源，缺失则扇出无法计算）" -ForegroundColor Red
    exit 1
}
$domainsDoc = (Read-Utf8 $DomainsPath) | ConvertFrom-Json

# 通配模式 → regex：** 跨目录 → .*；* 单段 → [^/]*。先换成占位字符再 Escape，
# 避免 ** 被 * 规则吃掉一半、或 Escape 产出的反斜杠干扰占位符（占位符用私有区字符，路径正文不会撞上）
function Convert-GlobToRegex([string]$p) {
    $phDStar = [string][char]0xE000; $phStar = [string][char]0xE001
    $r = $p.Replace('**', $phDStar).Replace('*', $phStar)
    $r = [regex]::Escape($r).Replace($phDStar, '.*').Replace($phStar, '[^/]*')
    return ('^' + $r + '$')
}

# ---------- 判据自检（纯函数，不扫仓库）----------
# 领域归属靠 glob 匹配，类聚合靠「文件名首个点之前」——这两条都容易写错且错了不会红
# （领域扇出恒为 0 = 永远不超限，与 #602 的静默全绿同形状）。故专测它们。
if ($SelfTest) {
    Write-Host '=== check-ui-decoupling -SelfTest（阳性对照 + 阴性对照）==='
    $fail = 0
    function Assert-Case([string]$Name, [bool]$Ok, [string]$Detail) {
        if ($Ok) { Write-Host ('  ok   ' + $Name) }
        else { Write-Host ('  FAIL ' + $Name + '：' + $Detail); $script:fail++ }
    }
    function Test-Glob([string]$pat, [string]$path) { return ($path -match (Convert-GlobToRegex $pat)) }
    function Get-ClassOf([string]$fileName) { return $fileName.Split('.')[0] }

    # ---- 阳性对照：该匹配的必须匹配 ----
    Assert-Case '精确文件匹配（阳性）' (Test-Glob 'src/SideDesk/App.xaml.cs' 'src/SideDesk/App.xaml.cs') '期望 true'
    Assert-Case '单星匹配同层（阳性）' (Test-Glob 'src/SideDesk/*.cs' 'src/SideDesk/App.cs') '期望 true'
    Assert-Case '双星跨层（阳性）' (Test-Glob 'src/SideDesk/**/*.cs' 'src/SideDesk/Services/A/B.cs') '期望 true'
    Assert-Case 'partial 归并到类名（阳性）' ((Get-ClassOf 'NativeModePanel.CheckIn.cs') -eq 'NativeModePanel') '期望 NativeModePanel'

    # ---- 阴性对照：不该匹配的必须不匹配 ----
    Assert-Case '不同前缀不匹配（阴性）' (-not (Test-Glob 'src/SideDesk/*.cs' 'src/Other/App.cs')) '期望 false'
    Assert-Case '单星不跨层（阴性）' (-not (Test-Glob 'src/SideDesk/*.cs' 'src/SideDesk/Services/A.cs')) '期望 false'

    # ---- 边界：文件名无点时整名即类名 ----
    Assert-Case '无点文件名（边界）' ((Get-ClassOf 'Foo') -eq 'Foo') '期望 Foo'

    if ($fail -gt 0) { Write-Host ('::error::SelfTest 失败 {0} 例' -f $fail); exit 1 }
    Write-Host '    SelfTest 全绿（4 阳性 + 2 阴性 + 1 边界）'
    exit 0
}

# 文件 → 领域（首个命中模式；未匹配 → Misc 兜底）
$domainPatterns = New-Object System.Collections.Generic.List[object]
foreach ($prop in $domainsDoc.domains.PSObject.Properties) {
    foreach ($p in @($prop.Value.pathPatterns)) {
        $domainPatterns.Add(@{ domain = $prop.Name; re = [regex](Convert-GlobToRegex $p) })
    }
}
$SrcPrefix = 'src/SideDesk/'
$fileDomain = @{}
foreach ($k in $lineCounts.Keys) {
    $rel = $k.Substring($SrcPrefix.Length)
    $dom = 'Misc'
    foreach ($dp in $domainPatterns) { if ($dp.re.IsMatch($rel)) { $dom = $dp.domain; break } }
    $fileDomain[$k] = $dom
}

# 领域 → 类型签名集（类名 = 文件名首段，≥5 字符——太短的泛词误报率高，
# 例外如 App 走 domains.json 的 extraSignatures 显式登记）
$MinSignatureLength = 5
$domainList = @($domainsDoc.domains.PSObject.Properties.Name) + @('Misc')
$domainSignatures = @{}
foreach ($d in $domainList) { $domainSignatures[$d] = New-Object 'System.Collections.Generic.HashSet[string]' }
foreach ($k in $lineCounts.Keys) {
    $cls = [System.IO.Path]::GetFileName($k).Split('.')[0]
    if ($cls.Length -ge $MinSignatureLength) { [void]$domainSignatures[$fileDomain[$k]].Add($cls) }
}
foreach ($prop in $domainsDoc.domains.PSObject.Properties) {
    foreach ($s in @($prop.Value.extraSignatures)) { if ($s) { [void]$domainSignatures[$prop.Name].Add($s) } }
}

# 类 → 扇出：聚合文本命中多少个**外部**领域（自身领域不计）。类归属领域取
# 排序后首文件——必须确定性，哈希序的任意性会让基线在两次运行间抖动
$classListFiles = @{}
foreach ($k in ($lineCounts.Keys | Sort-Object)) {
    $base = [System.IO.Path]::GetFileName($k).Split('.')[0]
    if (-not $classListFiles.ContainsKey($base)) { $classListFiles[$base] = New-Object System.Collections.Generic.List[string] }
    $classListFiles[$base].Add($k)
}
$domainHitRegex = @{}
foreach ($d in $domainList) {
    if ($domainSignatures[$d].Count -gt 0) {
        $sigs = @($domainSignatures[$d]) | Sort-Object
        $domainHitRegex[$d] = [regex]('\b(' + ($sigs -join '|') + ')\b')
    }
}
# 豁免名单（组合根：引用一切领域是装配职责本身，ADR-0025——见 domains.json fanoutExempt）
$fanoutExempt = @($domainsDoc.fanoutExempt) | Where-Object { $_ }
$classFanout = @{}
foreach ($cls in $classListFiles.Keys) {
    if ($fanoutExempt -contains $cls) { continue }   # 组合根不进扇出统计（豁免理由须在清单里）
    $files = $classListFiles[$cls]
    $own = $fileDomain[$files[0]]
    $text = ''
    foreach ($fp in $files) { $text += (Read-Utf8 (Join-Path $Root ($fp -replace '/', '\'))) + "`n" }
    $hits = 0
    foreach ($d in $domainList) {
        if ($d -eq $own) { continue }
        if ($domainHitRegex.ContainsKey($d) -and $domainHitRegex[$d].IsMatch($text)) { $hits++ }
    }
    $classFanout[$cls] = $hits
}

$uiFiles = @($csFiles | Where-Object { $_.FullName -match '[\\/](Views|Controls)[\\/]' })
$uiInstance = 0; $uiMessageBox = 0; $uiBareDialog = 0
foreach ($f in $uiFiles) {
    $t = Read-Utf8 $f.FullName
    $uiInstance += Count-Matches $t '\.Instance\b'
    $uiMessageBox += Count-Matches $t '(?<![A-Za-z])MessageBox\.Show\s*\('
    $uiBareDialog += Count-Matches $t 'new\s+[A-Za-z_][A-Za-z0-9_]*Dialog\s*\('
}
$bareWindowSubclass = 0
foreach ($f in $csFiles) {
    $bareWindowSubclass += Count-Matches (Read-Utf8 $f.FullName) 'class\s+[A-Za-z_][A-Za-z0-9_]*\s*:\s*(?:System\.Windows\.)?Window\b'
}
# [6] (App)Application.Current 静态服务定位（#334）：含 (App)System.Windows.Application.Current 变体
$appShellAccess = 0
foreach ($f in $csFiles) {
    $appShellAccess += Count-Matches (Read-Utf8 $f.FullName) '\(App\)(?:System\.Windows\.)?Application\.Current'
}
# [7] Dispatcher 直写（#340）：Views/Controls 层 Invoke/BeginInvoke 直调，无统一模式；
# 后续收口到 UiDispatch helper 或服务层回调，此计数只减不增
$dispatcherInvoke = 0
foreach ($f in $uiFiles) {
    $dispatcherInvoke += Count-Matches (Read-Utf8 $f.FullName) 'Dispatcher\.(?:Invoke|BeginInvoke)\s*\('
}

$current = [ordered]@{
    '_readme' = 'check-ui-decoupling.ps1 生成的基线；只减不增。重新生成：-UpdateBaseline（会在 diff 里可见）'
    'generatedAt' = (Get-Date -Format 'yyyy-MM-dd')
    'freezeThreshold' = $FreezeThreshold
    'newFileCeiling' = $NewFileCeiling
    'classFreezeThreshold' = $ClassFreezeThreshold
    'fanoutFreezeThreshold' = $FanoutFreezeThreshold
    'fileLines' = ([ordered]@{})
    'classLines' = ([ordered]@{})
    'classDomainFanout' = ([ordered]@{})
    'uiCounters' = [ordered]@{
        uiInstance = $uiInstance
        uiMessageBox = $uiMessageBox
        uiBareDialog = $uiBareDialog
        bareWindowSubclass = $bareWindowSubclass
        appShellAccess = $appShellAccess
        dispatcherInvoke = $dispatcherInvoke
    }
}
# 冻结名单只登记 ≥ 门槛的文件（小文件自由生长，只要不越新文件上限）
foreach ($k in ($lineCounts.Keys | Sort-Object)) {
    if ($lineCounts[$k] -ge $FreezeThreshold) { $current['fileLines'][$k] = $lineCounts[$k] }
}
# 类冻结名单同理：只登记 ≥ 类冻结节的对象
foreach ($k in ($classLines.Keys | Sort-Object)) {
    if ($classLines[$k] -ge $ClassFreezeThreshold) { $current['classLines'][$k] = $classLines[$k] }
}
# 扇出冻结名单：只登记 ≥ 扇出冻结核的类（领域少的小类自由生长）
foreach ($k in ($classFanout.Keys | Sort-Object)) {
    if ($classFanout[$k] -ge $FanoutFreezeThreshold) { $current['classDomainFanout'][$k] = $classFanout[$k] }
}

if ($UpdateBaseline) {
    ($current | ConvertTo-Json -Depth 5) | Set-Content -LiteralPath $BaselinePath -Encoding UTF8
    Write-Host ("基线已更新：{0}（冻结 {1} 个文件 / {2} 个类 / {3} 个高扇出类；计数器 {4}）" -f (Rel $BaselinePath), $current['fileLines'].Count, $current['classLines'].Count, $current['classDomainFanout'].Count, ($current['uiCounters'] | ConvertTo-Json -Compress))
    exit 0
}

if (-not (Test-Path $BaselinePath)) {
    Write-Host "基线不存在：先跑一次 -UpdateBaseline 并提交 tools/ui-baseline.json" -ForegroundColor Red
    exit 1
}
$baseline = (Read-Utf8 $BaselinePath) | ConvertFrom-Json

# ---------- 比对 ----------
$errors = New-Object System.Collections.Generic.List[string]
$improved = New-Object System.Collections.Generic.List[string]

Write-Host '[1/6] 巨类冻结（只减不增）...'
$grown = 0
foreach ($p in $baseline.fileLines.PSObject.Properties) {
    $path = $p.Name; $base = [int]$p.Value
    if (-not $lineCounts.ContainsKey($path)) { continue }   # 文件没了 = 拆掉了，允许
    $now = $lineCounts[$path]
    if ($now -gt $base) {
        $grown++
        $errors.Add("巨类又长了：$path $base → $now（+$($now - $base) 行）——ADR-0011 要求只减不增。先拆再加")
    } elseif ($now -lt $base) {
        $improved.Add("$path $base → $now")
    }
}
Write-Host ("    冻结 {0} 个文件；增长 {1}；下降 {2}" -f @($baseline.fileLines.PSObject.Properties).Count, $grown, $improved.Count)

Write-Host '[2/6] 新文件上限...'
$tooBig = 0
foreach ($k in ($lineCounts.Keys | Sort-Object)) {
    if ($baseline.fileLines.PSObject.Properties.Name -contains $k) { continue }
    if ($lineCounts[$k] -gt $NewFileCeiling) {
        $tooBig++
        $errors.Add("新文件超过 $NewFileCeiling 行上限：$k（$($lineCounts[$k]) 行）——不要再造巨类")
    }
}
Write-Host ("    非基线文件 {0} 个；超限 {1}" -f ($lineCounts.Count - @($baseline.fileLines.PSObject.Properties).Count), $tooBig)

Write-Host '[3/6] UI 层计数（只减不增）...'
foreach ($name in @('uiInstance', 'uiMessageBox', 'uiBareDialog', 'bareWindowSubclass', 'appShellAccess', 'dispatcherInvoke')) {
    $base = [int]$baseline.uiCounters.$name
    $now = [int]$current['uiCounters'][$name]
    $mark = if ($now -gt $base) { '🔴' } elseif ($now -lt $base) { '🟢' } else { '  ' }
    Write-Host ("    {0} {1,-20} 基线 {2} → 现在 {3}" -f $mark, $name, $base, $now)
    if ($now -gt $base) {
        $errors.Add("UI 层计数增长：$name $base → $now（ADR-0011 要求只减不增）")
    }
}

Write-Host '[4/6] 类聚合行数（只减不增，#382）...'
# 比 [1] 更贴近意图：冻结的对象是"类"，不是"文件"。切 partial 能让 [1] 好看，
# 但类本身没变小 —— 这里把它显形。
$hasClassBaseline = $null -ne $baseline.classLines
$classGrown = 0
$classNew = 0
$classFrozen = 0
if (-not $hasClassBaseline) {
    # 旧基线（本口径上线前生成的）没有 classLines 键。此时**不能**把存量巨类当新增：
    # 那会让「冻结名单缺失」表现为「9 个类突然超标」，错误信息与实际完全相反 ——
    # 读到的人会去查那 9 个类做了什么改动，而它们什么都没做。
    # 自愈：跑一次 -UpdateBaseline 生出 classLines 后本段自动生效。
    Write-Host "    跳过：基线无 classLines 键（该口径上线前的旧基线）—— 跑一次 -UpdateBaseline 后本段生效" -ForegroundColor Yellow
} else {
    foreach ($k in ($classLines.Keys | Sort-Object)) {
        $now = $classLines[$k]
        if ($baseline.classLines.PSObject.Properties.Name -contains $k) {
            $was = [int]$baseline.classLines.$k
            if ($now -gt $was) {
                $classGrown++
                $errors.Add("类又长了：$k $was → $now（+$($now - $was) 行）——拆成 partial 不算拆，先拆职责再加")
            } elseif ($now -lt $was) {
                $improved.Add("类 $k $was → $now")
            }
        } elseif ($now -gt $ClassFreezeThreshold) {
            $classNew++
            $errors.Add("新类超过 $ClassFreezeThreshold 行聚合上限：$k（$now 行）——不要用 partial 造新巨类")
        }
    }
    $classFrozen = @($baseline.classLines.PSObject.Properties).Count
}
Write-Host ("    冻结 {0} 个类；增长 {1}；新超限 {2}" -f $classFrozen, $classGrown, $classNew)

Write-Host '[5/6] 卡片分片不得直取宿主私有状态...'
# 批 3（ADR-0011 Stage 4e 前置）：四张卡片分片只准经 PanelCardContext 取共享状态，
# 直取宿主私有字段 = 伪拆分复发（分片寄生宿主状态，永远变不成自治单元）
$cardPartials = @(
    'NativeModePanel.CheckIn.cs', 'NativeModePanel.Countdown.cs',
    'NativeModePanel.Pomodoro.cs', 'NativeModePanel.ScreenTime.cs',
    'NativeModePanel.StickyCard.cs', 'NativeModePanel.TodoCard.cs',
    'NativeModePanel.WebBaiduCard.cs', 'NativeModePanel.ClipboardCard.cs',
    'NativeModePanel.ClipboardHistoryCard.cs', 'NativeModePanel.EmployeeCard.cs',
    'NativeModePanel.PluginCard.cs', 'NativeModePanel.FriendCard.cs',
    'NativeModePanel.TimerCard.cs', 'NativeModePanel.CountdownCard.cs',
    'NativeModePanel.FileAreaCard.cs'
)
$hostStateNames = '_configManager', '_currentWindowConfig', '_mainWindow', '_isEditMode'
$leaks = 0
foreach ($name in $cardPartials) {
    $fp = Join-Path $SrcDir ("Controls\" + $name)
    if (-not (Test-Path $fp)) { continue }
    $t = Read-Utf8 $fp
    foreach ($s in $hostStateNames) {
        if ($t -match [regex]::Escape($s)) {
            $leaks++
            $errors.Add("卡片分片直取宿主私有状态：$name 引用了 $s——应改走 CardCtx（PanelCardContext）")
        }
    }
}
Write-Host ("    分片 {0} 个；直取泄漏 {1}" -f $cardPartials.Count, $leaks)

Write-Host '[6/6] 领域扇出（只减不增，#385）...'
# 行数是体量代理，扇出是耦合代理：600 行但横跨 10 个领域的类，体量门禁全绿而耦合已烂。
# 扇出 = 类聚合文本命中的外部领域数（清单单源 docs/domains.json，签名自动推导）。
$hasFanoutBaseline = $null -ne $baseline.classDomainFanout
$fanoutGrown = 0
$fanoutNew = 0
foreach ($k in ($classFanout.Keys | Sort-Object)) {
    $now = $classFanout[$k]
    if ($hasFanoutBaseline -and ($baseline.classDomainFanout.PSObject.Properties.Name -contains $k)) {
        $was = [int]$baseline.classDomainFanout.$k
        if ($now -gt $was) {
            $fanoutGrown++
            $errors.Add("类扇出又长了：$k $was → $now（跨领域更深了）——把该领域的活还给该领域，或先拆职责再加")
        } elseif ($now -lt $was) {
            $improved.Add("类 $k 扇出 $was → $now")
        }
    } elseif ($now -gt $FanoutFreezeThreshold) {
        $fanoutNew++
        $errors.Add("新类扇出超过 $FanoutFreezeThreshold 个领域：$k（$now 个）——单一职责，别让一个类横跨这么多领域")
    }
}
$fanoutFrozen = 0
if ($hasFanoutBaseline) { $fanoutFrozen = @($baseline.classDomainFanout.PSObject.Properties).Count }
Write-Host ("    冻结 {0} 个高扇出类；增长 {1}；新超限 {2}" -f $fanoutFrozen, $fanoutGrown, $fanoutNew)

Write-Host '[汇总]...'
if ($improved.Count -gt 0) {
    Write-Host ("    已完成下降（记得 -UpdateBaseline 固化）：{0} 项" -f $improved.Count)
    foreach ($i in ($improved | Select-Object -First 5)) { Write-Host ("      ↓ " + $i) }
}

Write-Host ''
Write-Host '=== 问题摘要 ==='
Write-Host ("    ERROR: {0}" -f $errors.Count)
foreach ($e in ($errors | Select-Object -First 10)) { Write-Host ("    - " + $e) -ForegroundColor Red }
if ($errors.Count -gt 10) { Write-Host ("    … 其余 {0} 项同类" -f ($errors.Count - 10)) }

if ($errors.Count -gt 0) { exit 1 }
exit 0
