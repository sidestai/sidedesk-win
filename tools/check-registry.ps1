# =============================================================================
# check-registry.ps1 — 代码对象注册表一致性校验（[FLY-3]）
# 范式同 check-i18n 的双向孤儿检测，推广到通用代码对象：
#   [1] settings：Settings.cs 公有自动属性 ↔ registry.settings（双向）
#   [2] services：Services/ 下公有类 ↔ registry.services（双向）
#   [3] logCategories：代码实际使用的 RuntimeLog 分类 ↔ registry.logCategories（双向）
#   [4] docRef：注册表条目引用的文档必须存在（指向已删/改名文档 = ERROR）
#   [6] ADR 编号：docs/decisions/ 下编号唯一 + 首行标题声明的编号与文件名前缀一致（#760）
#       以及 docs/en/decisions/ 对中文的**子集关系**（英文可按需补齐、不得翻译不存在的文档，
#       同编号两侧须同名——#392 定案，见 docs/conventions.md「英文版文档的覆盖策略」）
#   [10] 孤儿服务：registry.services 类全库零外部引用 = ERROR（新增服务必须接线；
#       存量豁免在 tools/wiring-baseline.json 棘轮，只减不增——#459）
# 原则：注册表只登记身份与指针（id/文件/文档锚点），不登记状态（体量等必腐数据）。
# 输出：控制台摘要；任一 ERROR 则 exit 1（CI 第五道门禁）。
# 用法：powershell -ExecutionPolicy Bypass -File tools\check-registry.ps1
# 判据自检：powershell -ExecutionPolicy Bypass -File tools\check-registry.ps1 -SelfTest
# =============================================================================
param([switch]$SelfTest)

$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [System.Text.Encoding]::UTF8

$Root      = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$SrcDir    = Join-Path $Root 'src\SideDesk'
$RegistryP = Join-Path $Root 'docs\registry.json'

function Read-Utf8([string]$path) { [System.IO.File]::ReadAllText($path, [System.Text.Encoding]::UTF8) }

# 排除判据一律按**相对仓库根、且带前导分隔符**的路径算（#664）：
#   · 用绝对路径匹配 → 检出本身落在含这些段的目录下时（最常见的是 `.claude/worktrees/<name>`）
#     整段会被**静默排空**，本地报「校验 0 条 / ERROR: 0」，只有 CI 才报错；
#   · 补前导 `/` 是因为排除正则形如 `[\\/]bin[\\/]`——相对路径的首段（`.claude/…`）前面没有分隔符，
#     不补就会漏掉仓库内真正该排除的 `.claude/` 快照（阴性对照见 -SelfTest）。
function Rel([string]$full, [string]$root) {
    '/' + $full.Substring($root.Length).TrimStart('\', '/')
}

# git 子模块名单（.gitmodules 单一事实源）：子模块是独立仓库（#686），其文档里的路径引用
# 相对**子模块自身根**书写，主仓根解析必假红（#720 实测：子模块 README 的 tools/*.py 三连红，
# 本地因子模块未检出而假绿）。子模块内容独立演进，主仓判据无从校验——与排除 .claude 同款语义。
function Select-SubmoduleDirs([string]$scanRoot) {
    $gm = Join-Path $scanRoot '.gitmodules'
    if (-not (Test-Path $gm)) { return @() }
    $dirs = @()
    foreach ($line in Get-Content -LiteralPath $gm) {
        if ($line -match '^\s*path\s*=\s*(.+?)\s*$') { $dirs += $Matches[1].Replace('\', '/') }
    }
    # 逐项输出（勿写 `return ,$dirs`）：管道摊平 + 调用方 @() 是正确的一对；
    # 逗号防摊平会让调用方拿到「数组的数组」——单元素时字符串化侥幸通过（SelfTest 曾因此假绿），
    # 多子模块时 foreach 拿到整个数组、永不匹配（#720 修复第一版实测踩中）。
    return $dirs
}

# docPaths 的扫描范围（抽成函数是为了能被 -SelfTest 直接驱动；回归点在这里，不在调用处）
function Select-DocFiles([string]$scanRoot) {
    $subDirs = @(Select-SubmoduleDirs $scanRoot)
    @(Get-ChildItem -Path $scanRoot -Recurse -Include '*.md' -File |
        Where-Object {
            $rel = Rel $_.FullName $scanRoot
            $relNorm = $rel.Replace('\', '/')
            $inSub = $false
            foreach ($sd in $subDirs) {
                # Rel 带前导斜杠（/sample-module/README.md），子模块名也补前导对齐
                $sdNorm = '/' + $sd.Trim('/')
                if ($relNorm -eq $sdNorm -or $relNorm.StartsWith("$sdNorm/")) { $inSub = $true; break }
            }
            -not $inSub -and
            $rel -notmatch '[\\/](bin|obj|\.git|node_modules|_PACK|\.claude)[\\/]' -and $_.Name -ne 'MY-NOTES.md'
        })
}

# ADR 编号判据（#760）：编号唯一性 + 内文标题与文件名前缀一致。
# 为什么前面那两段双向校验不够：#727 的连环撞号实测——两份 0035 并存时，文件名、registry 条目、
# 内文标题**各自都自洽**，存在性校验全过，七道门禁全绿，最后是人眼发现的。#758 把 0033 改到
# 0035（0035 已被 #740 占用）时同样没被拦住——"修一个重号撞出另一个重号"是这类判据缺失的常态。
# 判得了：文件名前缀 NNNN 唯一、首行标题声明的 NNNN 必须与文件名一致。
# 判不了：编号是否"语义上该给这份 ADR"——那是评审的事，机械只能管形式。
# 只读**首行**：ADR 编号写在标题里，扫全文会把正文里任意 `ADR-1234` 引用误判成声明。
function Get-AdrRows([string]$dir) {
    $rows = New-Object System.Collections.Generic.List[object]
    # 逐项输出（勿写 `return ,$rows`）：管道摊平 + 调用方 @() 才是正确的一对；逗号防摊平会让
    # 调用方拿到「单个 List 对象」，Count 恒为 1、Group-Object 永远不分组——判据形同虚设。
    # #720 在 Select-SubmoduleDirs 上踩过同一个坑（脚本内注释已记），此处复发了。
    if (-not (Test-Path $dir)) { return $rows.ToArray() }
    foreach ($f in (Get-ChildItem -Path $dir -Filter '*.md' -File | Sort-Object Name)) {
        $fileNum = $null
        if ($f.Name -match '^(\d{3,4})-') { $fileNum = $Matches[1] }
        $headingNum = $null
        $first = ''
        try { $first = ((Get-Content -LiteralPath $f.FullName -TotalCount 1 -Encoding UTF8) -join '').Trim() } catch { }
        if ($first -match '^#\s+(?:ADR-)?(\d{3,4})\b') { $headingNum = $Matches[1] }
        [void]$rows.Add([pscustomobject]@{ Name = $f.Name; FileNum = $fileNum; HeadingNum = $headingNum; FirstLine = $first })
    }
    return $rows.ToArray()
}

function Test-AdrNumbering([object[]]$rows) {
    $out = New-Object System.Collections.Generic.List[string]
    foreach ($r in $rows) {
        if (-not $r.FileNum) {
            $out.Add("[ADR] 文件名未带编号前缀: docs/decisions/$($r.Name)——形如 0001-简短名.md")
            continue
        }
        if (-not $r.HeadingNum) {
            $out.Add("[ADR] 首行标题未声明编号: $($r.Name)——应为「# ADR-$($r.FileNum)：标题」")
            continue
        }
        if ($r.HeadingNum -ne $r.FileNum) {
            $out.Add("[ADR] 标题编号与文件名不一致: $($r.Name) 文件名 $($r.FileNum) / 标题 $($r.HeadingNum)——改号要同时改两处")
        }
    }
    foreach ($g in @($rows | Where-Object { $_.FileNum } | Group-Object FileNum | Where-Object { $_.Count -gt 1 })) {
        $names = ($g.Group | ForEach-Object { $_.Name }) -join ' + '
        $out.Add("[ADR] 编号重复: $($g.Name) 被 $($g.Count) 份文件占用（$names）——ADR 引用将指不唯一")
    }
    return $out.ToArray()
}

# 英文目录的**子集关系**检查（#392 定案 / #762）：docs/en/ 是按需补齐、不是全量镜像。
# 判据边界（这条是**刻意不做全量对账**的）：
#   判得了：英文版翻译的对象在中文里必须存在（防"翻译了已删除/改名前的文件"），
#           以及同编号在两侧必须指向同一文件名（防"英文 0035 / 中文 0036"的改号错位）。
#   判不了：中文有而英文没有——那是**正常状态**（尚未翻译），不是缺陷。
#   为什么不是缺陷：#392 方案第 4 条明定"不追求逐篇同步"。把缺篇做成红灯等于逼每篇内容改动
#   都同步翻译，而翻译质量不随自动化提升——结果是机翻凑数，比缺着更糟。
function Test-AdrEnSubset([object[]]$zhRows, [object[]]$enRows) {
    $out = New-Object System.Collections.Generic.List[string]
    $zhNames = New-Object 'System.Collections.Generic.HashSet[string]'
    $zhByNum = @{}
    foreach ($r in $zhRows) {
        if (-not $r.Name) { continue }
        [void]$zhNames.Add($r.Name)
        if ($r.FileNum) { $zhByNum[$r.FileNum] = $r.Name }
    }
    foreach ($r in $enRows) {
        if (-not $r.Name) { continue }
        # 两条判据**互不从属**，不要写成 if/continue：一份英文件可以同时"没有中文源"且"编号错位"，
        # 早退会让后一条永远看不到样本（SelfTest 第一次跑就撞上，只报出前者）。
        $hasZh = $zhNames.Contains($r.Name)
        if (-not $hasZh) {
            $out.Add("[ADR] 英文版无对应中文源: docs/en/decisions/$($r.Name)——英文只能翻译中文里存在的文档（#392）")
        }
        if ($r.FileNum -and $zhByNum.ContainsKey($r.FileNum) -and $zhByNum[$r.FileNum] -ne $r.Name) {
            $out.Add("[ADR] 同编号两侧文件名不一致: en/$($r.Name) vs zh/$($zhByNum[$r.FileNum])——改号要两侧同时改")
        }
    }
    return $out.ToArray()
}

# ---------- 判据自检（不联网、不碰仓库；建临时树拿正负对照） ----------
if ($SelfTest) {
    $tmp = Join-Path ([System.IO.Path]::GetTempPath()) ('reg-selftest-' + [guid]::NewGuid().ToString('N'))
    try {
        # 阳性对照：检出根本身落在 `.claude/worktrees/<name>` 下（Claude Code 工作树的常态）时，
        # 仓库内的 .md **必须**仍被看见——修 #664 之前的判据在这里会静默返回 0 条。
        $wt = Join-Path $tmp '.claude/worktrees/wt'
        New-Item -ItemType Directory -Path (Join-Path $wt 'docs') -Force | Out-Null
        Set-Content -LiteralPath (Join-Path $wt 'docs/a.md') -Value 'x' -Encoding UTF8
        $hit = @(Select-DocFiles $wt)
        if ($hit.Count -ne 1) {
            Write-Host ("  SelfTest 失败：检出位于 .claude/ 下时扫描范围被静默排空（期望 1 份 .md，实得 {0}）" -f $hit.Count)
            exit 1
        }

        # 阴性对照：仓库**内部**的 .claude/ 快照仍须被排除（这条是原有意图，不能被 #664 的修法破坏）
        $snap = Join-Path $wt '.claude/old'
        New-Item -ItemType Directory -Path $snap -Force | Out-Null
        Set-Content -LiteralPath (Join-Path $snap 'b.md') -Value 'x' -Encoding UTF8
        $hit2 = @(Select-DocFiles $wt)
        if ($hit2.Count -ne 1) {
            Write-Host ("  SelfTest 失败：仓库内 .claude/ 快照未被排除（期望 1 份 .md，实得 {0}）" -f $hit2.Count)
            exit 1
        }

        # 阴性对照：git 子模块目录内的 .md 不扫（#720：子模块文档的路径引用相对子模块自身根，
        # 主仓根解析必假红；子模块独立演进、主仓无从校验）。**必须两个子模块**——单子模块时
        # Select-SubmoduleDirs 的返回形状问题会靠字符串化侥幸通过（#720 修复第一版实测踩中）。
        Set-Content -LiteralPath (Join-Path $wt '.gitmodules') -Value "[submodule `"sample-module-a`"]`n`tpath = sample-module-a`n`n[submodule `"sample-module-b`"]`n`tpath = sample-module-b"
        New-Item -ItemType Directory -Path (Join-Path $wt 'sample-module-a') -Force | Out-Null
        New-Item -ItemType Directory -Path (Join-Path $wt 'sample-module-b') -Force | Out-Null
        Set-Content -LiteralPath (Join-Path $wt 'sample-module-a/README.md') -Value 'x' -Encoding UTF8
        Set-Content -LiteralPath (Join-Path $wt 'sample-module-b/README.md') -Value 'x' -Encoding UTF8
        $hit3 = @(Select-DocFiles $wt)
        if ($hit3.Count -ne 1) {
            Write-Host ("  SelfTest 失败：子模块目录内 .md 未被排除（期望仍 1 份 .md，实得 {0}）" -f $hit3.Count)
            exit 1
        }

        # ---------- ADR 编号判据（#760）：四个阴性对照 + 一个阳性对照 ----------
        # 每一条都对应一个**真实发生过的**形态，不是假想的假数据：
        #   · 重复编号 = #727（两份 0035 并存）
        #   · 标题与文件名不一致 = 我改号时只改了文件名、靠人工补的标题
        #   · 标题缺编号 / 文件名缺前缀 = 新写 ADR 时忘了既有格式
        # 阳性对照（合法文件必须零报错）是必须的：只写阴性对照时，「判据恒返回错误」也能全绿。
        $adrDir = Join-Path $tmp 'docs/decisions'
        New-Item -ItemType Directory -Path $adrDir -Force | Out-Null
        Set-Content -LiteralPath (Join-Path $adrDir '0001-alpha.md') -Value '# ADR-0001：甲' -Encoding UTF8
        Set-Content -LiteralPath (Join-Path $adrDir '0002-beta.md') -Value '# ADR-0002: 乙' -Encoding UTF8
        $adrOk = @(Test-AdrNumbering @(Get-AdrRows $adrDir))
        if ($adrOk.Count -ne 0) {
            Write-Host ("  SelfTest 失败：合法 ADR 被误报（期望 0 条，实得 {0}：{1}）" -f $adrOk.Count, ($adrOk -join ' | '))
            exit 1
        }

        Set-Content -LiteralPath (Join-Path $adrDir '0002-dupe.md') -Value '# ADR-0002：丙' -Encoding UTF8
        $adrDupe = @(Test-AdrNumbering @(Get-AdrRows $adrDir))
        if (-not ($adrDupe -join ' ').Contains('编号重复: 0002')) {
            Write-Host ("  SelfTest 失败：重复编号未被检出（#727 形态；实得 {0}）" -f ($adrDupe -join ' | '))
            exit 1
        }
        Remove-Item -LiteralPath (Join-Path $adrDir '0002-dupe.md') -Force

        Set-Content -LiteralPath (Join-Path $adrDir '0003-gamma.md') -Value '# ADR-0009：标题没跟着改' -Encoding UTF8
        $adrMismatch = @(Test-AdrNumbering @(Get-AdrRows $adrDir))
        if (-not ($adrMismatch -join ' ').Contains('标题编号与文件名不一致')) {
            Write-Host ("  SelfTest 失败：标题与文件名编号不一致未被检出（改号只改文件名形态；实得 {0}）" -f ($adrMismatch -join ' | '))
            exit 1
        }
        Remove-Item -LiteralPath (Join-Path $adrDir '0003-gamma.md') -Force

        Set-Content -LiteralPath (Join-Path $adrDir '0004-delta.md') -Value '这行不是标题，编号在后面正文里提到 ADR-0004。' -Encoding UTF8
        $adrNoHead = @(Test-AdrNumbering @(Get-AdrRows $adrDir))
        if (-not ($adrNoHead -join ' ').Contains('首行标题未声明编号')) {
            Write-Host ("  SelfTest 失败：首行不是标题时未被检出（实得 {0}）" -f ($adrNoHead -join ' | '))
            exit 1
        }
        Remove-Item -LiteralPath (Join-Path $adrDir '0004-delta.md') -Force

        Set-Content -LiteralPath (Join-Path $adrDir 'no-number.md') -Value '# ADR-0005：文件名缺前缀' -Encoding UTF8
        $adrNoPrefix = @(Test-AdrNumbering @(Get-AdrRows $adrDir))
        if (-not ($adrNoPrefix -join ' ').Contains('文件名未带编号前缀')) {
            Write-Host ("  SelfTest 失败：文件名缺编号前缀时未被检出（实得 {0}）" -f ($adrNoPrefix -join ' | '))
            exit 1
        }

        # ---------- 英文目录子集关系（#392 / #762）----------
        # 阳性对照排在最前：中文有而英文没有**必须零报错**——这条是本判据的核心取舍，
        # 反过来判（要求全量镜像）就会逼着每次内容改动都去机翻凑数。
        $enDir = Join-Path $tmp 'docs/en/decisions'
        New-Item -ItemType Directory -Path $enDir -Force | Out-Null
        Set-Content -LiteralPath (Join-Path $enDir '0001-alpha.md') -Value '# ADR-0001: Alpha' -Encoding UTF8
        $zhOnly = @(
            [pscustomobject]@{ Name = '0001-alpha.md'; FileNum = '0001'; HeadingNum = '0001'; FirstLine = '' },
            [pscustomobject]@{ Name = '0002-beta.md';  FileNum = '0002'; HeadingNum = '0002'; FirstLine = '' }
        )
        $subsetOk = @(Test-AdrEnSubset $zhOnly @(Get-AdrRows $enDir))
        if ($subsetOk.Count -ne 0) {
            Write-Host ("  SelfTest 失败：中文有而英文没有时被误报（期望 0 条，实得 {0}：{1}）" -f $subsetOk.Count, ($subsetOk -join ' | '))
            exit 1
        }

        # 阴性：英文翻译了中文里不存在的文件（翻译了已删/改名前的文件）
        Set-Content -LiteralPath (Join-Path $enDir '0099-ghost.md') -Value '# ADR-0099: Ghost' -Encoding UTF8
        $subsetGhost = @(Test-AdrEnSubset $zhOnly @(Get-AdrRows $enDir))
        if (-not ($subsetGhost -join ' ').Contains('英文版无对应中文源')) {
            Write-Host ("  SelfTest 失败：英文翻译了不存在的中文源时未被检出（实得 {0}）" -f ($subsetGhost -join ' | '))
            exit 1
        }
        Remove-Item -LiteralPath (Join-Path $enDir '0099-ghost.md') -Force

        # 阴性：同编号两侧文件名不一致（英文改号没跟着改）
        Set-Content -LiteralPath (Join-Path $enDir '0002-renamed.md') -Value '# ADR-0002: Beta' -Encoding UTF8
        $subsetNum = @(Test-AdrEnSubset $zhOnly @(Get-AdrRows $enDir))
        $hitNum = @($subsetNum | Where-Object { $_.Contains('同编号两侧文件名不一致') })
        $hitGhost = @($subsetNum | Where-Object { $_.Contains('英文版无对应中文源') })
        if ($hitNum.Count -lt 1 -or $hitGhost.Count -lt 1) {
            Write-Host ("  SelfTest 失败：同编号两侧文件名不一致时未被检出（实得 {0}）" -f ($subsetNum -join ' | '))
            exit 1
        }

        Write-Host '  SelfTest 通过：检出位置无关（.claude/worktrees 下仍扫得到）+ 内层 .claude/ 与子模块目录均排除'
        Write-Host '  SelfTest 通过：ADR 编号判据——合法零误报 + 重号/标题错位/无标题/无前缀四种形态各被检出'
        Write-Host '  SelfTest 通过：英文子集——中文有英文无零误报 + 无中文源/同编号异名各被检出'
    }
    finally { Remove-Item -LiteralPath $tmp -Recurse -Force -ErrorAction SilentlyContinue }
    exit 0
}

$errors = New-Object System.Collections.Generic.List[string]
$infos  = New-Object System.Collections.Generic.List[string]

if (-not (Test-Path $RegistryP)) { Write-Error "registry.json 不存在"; exit 1 }
$reg = (Read-Utf8 $RegistryP) | ConvertFrom-Json

# ---------------------------------------------------------------------------
Write-Host "[1/10] settings：Settings.cs 公有属性 ↔ 注册表 ..."
$settingsCode = New-Object 'System.Collections.Generic.HashSet[string]'
foreach ($m in [regex]::Matches((Read-Utf8 (Join-Path $SrcDir 'Settings.cs')),
        '(?m)^\s*public\s+[\w<>?\[\],\. ]+?\s+(\w+)\s*\{\s*get;')) {
    [void]$settingsCode.Add($m.Groups[1].Value)
}
$settingsReg = New-Object 'System.Collections.Generic.HashSet[string]'
foreach ($s in $reg.settings) { [void]$settingsReg.Add($s.name) }
foreach ($n in $settingsCode) { if (-not $settingsReg.Contains($n)) { $errors.Add("[settings] 代码有而注册表无: $n（新增设置必须登记 registry.json）") } }
foreach ($n in $settingsReg) { if (-not $settingsCode.Contains($n)) { $errors.Add("[settings] 注册表有而代码无: $n（对象已删/改名，表未清理）") } }
Write-Host ("    代码 {0} 个 / 注册表 {1} 个" -f $settingsCode.Count, $settingsReg.Count)

# ---------------------------------------------------------------------------
Write-Host "[2/10] services：Services/ 公有类 ↔ 注册表 ..."
$svcCode = New-Object 'System.Collections.Generic.HashSet[string]'
$svcFiles = @(Get-ChildItem -Path (Join-Path $SrcDir 'Services') -Recurse -Include '*.cs' |
    Where-Object { (Rel $_.FullName $Root) -notmatch '[\\/](bin|obj)[\\/]' })
foreach ($f in $svcFiles) {
    foreach ($m in [regex]::Matches((Read-Utf8 $f.FullName),
            'public\s+(?:static\s+|sealed\s+|abstract\s+){0,2}(?:partial\s+)?class\s+(\w+)')) {
        [void]$svcCode.Add($m.Groups[1].Value)
    }
}
$svcReg = New-Object 'System.Collections.Generic.HashSet[string]'
foreach ($s in $reg.services) { [void]$svcReg.Add($s.name) }
foreach ($n in $svcCode) { if (-not $svcReg.Contains($n)) { $errors.Add("[services] 代码有而注册表无: $n（新增服务类必须登记 registry.json）") } }
foreach ($n in $svcReg) { if (-not $svcCode.Contains($n)) { $errors.Add("[services] 注册表有而代码无: $n（对象已删/改名，表未清理）") } }
Write-Host ("    代码 {0} 个 / 注册表 {1} 个" -f $svcCode.Count, $svcReg.Count)

# ---------------------------------------------------------------------------
Write-Host "[3/10] logCategories：RuntimeLog 分类使用 ↔ 注册表 ..."
$catsCode = New-Object 'System.Collections.Generic.HashSet[string]'
$allCs = @(Get-ChildItem -Path $SrcDir -Recurse -Include '*.cs' | Where-Object { (Rel $_.FullName $Root) -notmatch '[\\/](bin|obj|tests)[\\/]' })
$allCs += @(Get-ChildItem -Path (Join-Path $Root 'plugins') -Recurse -Include '*.cs' | Where-Object { (Rel $_.FullName $Root) -notmatch '[\\/](bin|obj)[\\/]' })
# 分类名的字符类**必须含点**：既有 44 个分类恰好都不带点，于是 `[A-Za-z0-9_]+` 这个隐含约束
# 一直没暴露；一旦出现 `ui.yaml` 这类带命名空间的分类名，检测器就看不见它，
# 反过来把注册表里那条判成"注册表有而代码未用（死分类清理）" —— 一个**假判决**。
# 修的是检测器，不是判定：双向 ERROR 的规则一个字没动。
$rxBracket = [regex]'RuntimeLog\.(?:Debug|Info|Warn|Error)\("\[([A-Za-z0-9_.]+)\]'
$rxTwoArg  = [regex]'RuntimeLog\.(?:Debug|Info|Warn|Error)\("([A-Za-z0-9_.]+)",'
foreach ($f in $allCs) {
    $t = Read-Utf8 $f.FullName
    foreach ($m in $rxBracket.Matches($t)) { [void]$catsCode.Add($m.Groups[1].Value) }
    foreach ($m in $rxTwoArg.Matches($t))  { [void]$catsCode.Add($m.Groups[1].Value) }
}
$catsReg = New-Object 'System.Collections.Generic.HashSet[string]'
foreach ($c in $reg.logCategories) { [void]$catsReg.Add($c) }
foreach ($n in $catsCode) { if (-not $catsReg.Contains($n)) { $errors.Add("[logCategories] 代码用而注册表无: $n") } }
foreach ($n in $catsReg) { if (-not $catsCode.Contains($n)) { $errors.Add("[logCategories] 注册表有而代码未用: $n（死分类清理）") } }
Write-Host ("    代码 {0} 个 / 注册表 {1} 个" -f $catsCode.Count, $catsReg.Count)

# ---------------------------------------------------------------------------
Write-Host "[4/10] uiTypes：UI/ 公有类型 ↔ 注册表 ..."
# 口径与 services 段不同是**有意的**（见 docs/registry.md「各节的口径差异」）：
# services 收 class；UI 层是 ADR-0017 引入的声明式 UI 层，其契约面大量由 record 承载
# （NodeSpec/PresetSpec/PropSpec/UiNode/CardEntry），只收 class 会让 AI 感知入口在整层缺角。
# 两节都不收 enum/interface —— 它们不是可定位对象。
$uiCode = New-Object 'System.Collections.Generic.HashSet[string]'
$uiFiles = @(Get-ChildItem -Path (Join-Path $SrcDir 'UI') -Recurse -Include '*.cs' |
    Where-Object { (Rel $_.FullName $Root) -notmatch '[\\/](bin|obj)[\\/]' })
foreach ($f in $uiFiles) {
    foreach ($m in [regex]::Matches((Read-Utf8 $f.FullName),
            'public\s+(?:(?:static|sealed|abstract|readonly|partial)\s+)*(?:record\s+struct|class|record|struct)\s+(\w+)')) {
        [void]$uiCode.Add($m.Groups[1].Value)
    }
}
$uiReg = New-Object 'System.Collections.Generic.HashSet[string]'
foreach ($s in $reg.uiTypes) { [void]$uiReg.Add($s.name) }
foreach ($n in $uiCode) { if (-not $uiReg.Contains($n)) { $errors.Add("[uiTypes] 代码有而注册表无: $n（新增 UI 公有类型必须登记 registry.json）") } }
foreach ($n in $uiReg) { if (-not $uiCode.Contains($n)) { $errors.Add("[uiTypes] 注册表有而代码无: $n（对象已删/改名，表未清理）") } }
Write-Host ("    代码 {0} 个 / 注册表 {1} 个" -f $uiCode.Count, $uiReg.Count)

# ---------------------------------------------------------------------------
Write-Host "[5/10] docRef：注册表引用的文档存在性 ..."
$docRefCount = 0
foreach ($s in @($reg.settings) + @($reg.services)) {
    if ($s.PSObject.Properties['docRef'] -and $s.docRef) {
        $docRefCount++
        $p = Join-Path $Root ($s.docRef -replace '/', '\')
        if (-not (Test-Path $p)) { $errors.Add("[docRef] 失效引用: $($s.name) -> $($s.docRef)") }
    }
}
foreach ($d in $reg.resources.domains) {
    if ($d.PSObject.Properties['source'] -and $d.source) {
        $p = Join-Path $Root ($d.source -replace '/', '\')
        if (-not (Test-Path $p)) { $errors.Add("[resources] 失效 source: $($d.name) -> $($d.source)") }
    }
}
# decisions 段（ADR 索引）与 resources 新增资源面同走 file/source 存在性校验：
# 指向已删/改名文档的指针 = ERROR，防「AI 感知入口指向空气」。
foreach ($d in $reg.decisions) {
    if ($d.PSObject.Properties['file'] -and $d.file) {
        $p = Join-Path $Root ($d.file -replace '/', '\')
        if (-not (Test-Path $p)) { $errors.Add("[decisions] 失效指针: $($d.name) -> $($d.file)") }
    }
}
# 反向（#290）：docs/decisions/*.md 里每个 ADR 必须在 decisions 段内 ——
# 此前只有"表里有而文件没有"这一向，于是"文件在而表里没有"（或误登记进 domains）静默漏过，
# decisions 作为 AI 感知入口会给出不完整的 ADR 清单。
$decReg = New-Object 'System.Collections.Generic.HashSet[string]'
foreach ($d in $reg.decisions) { if ($d.file) { [void]$decReg.Add(($d.file -replace '\\', '/')) } }
$decDir = Join-Path $Root 'docs\decisions'
if (Test-Path $decDir) {
    foreach ($f in (Get-ChildItem -Path $decDir -Filter '*.md' -File)) {
        $relDec = 'docs/decisions/' + $f.Name
        if (-not $decReg.Contains($relDec)) {
            $errors.Add("[decisions] 有 ADR 文件而注册表无: $relDec（新增 ADR 必须登记 registry.json 的 decisions 段）")
        }
    }
}
Write-Host "[6/10] ADR 编号：唯一性 + 标题与文件名前缀一致（#760）..."
$adrZhRows = @(Get-AdrRows (Join-Path $Root 'docs\decisions'))
$adrEnRows = @(Get-AdrRows (Join-Path $Root 'docs\en\decisions'))
foreach ($e in (Test-AdrNumbering $adrZhRows)) { $errors.Add($e) }
foreach ($e in (Test-AdrNumbering $adrEnRows)) { $errors.Add($e) }
foreach ($e in (Test-AdrEnSubset $adrZhRows $adrEnRows)) { $errors.Add($e) }
Write-Host ("    ADR 中文 {0} 份 / 英文 {1} 份（英文按需补齐，仅查子集关系）" -f $adrZhRows.Count, $adrEnRows.Count)

# resources.domains 的形状（#290）：条目必须带 purpose + source。无 source 的条目会被下面的
# 存在性校验整条跳过 —— 那正是"ADR 条目误登记成域名"能一路绿灯的原因，故形状本身就是判据。
foreach ($d in $reg.resources.domains) {
    if (-not ($d.PSObject.Properties['purpose'] -and $d.PSObject.Properties['source'])) {
        $errors.Add("[resources.domains] 条目形状非法（必须带 purpose 与 source）: $($d.name) —— 域名段不是 ADR 索引")
    }
}
foreach ($a in @($reg.resources.assets) + @($reg.resources.contracts)) {
    if ($a -and $a.PSObject.Properties['source'] -and $a.source) {
        $p = Join-Path $Root ($a.source -replace '/', '\')
        if (-not (Test-Path $p)) { $errors.Add("[resources] 失效 source: $($a.name) -> $($a.source)") }
    }
}

Write-Host ("    校验 docRef/source {0} 条" -f $docRefCount)

# ---------------------------------------------------------------------------
Write-Host "[7/10] docPaths：文档中的 src/ 路径引用存在性 ..."
# 扫描全部 .md 文件中的 src/ tools/ tests/ plugins/ 路径引用，验证文件存在
# 防文档引用了已移动/删除的文件（映射表纪律的自动化兜底）
# \.claude 排除：仓库内的 worktree 副本（gitignored）是旧提交快照，其路径引用对本仓库无意义，误扫必红。
# 注意这条**只该排除仓库内部**的 .claude/——检出本身位于 `.claude/worktrees/<name>` 时不能连自己也排掉（#664）。
$mdFiles = Select-DocFiles $Root
$rxSrcPath = [regex]'(?:src|tools|tests|plugins)/[\w\-./]+\.(?:csproj|xaml|ps1|py|json|cs)'
$docPathCount = 0
foreach ($f in $mdFiles) {
    $text = Read-Utf8 $f.FullName
    $relFile = $f.FullName.Substring($Root.Length + 1)
    foreach ($m in $rxSrcPath.Matches($text)) {
        # 跳过构建产物路径（bin/obj 常出现在构建命令示例里）
        if ($m.Value -match '/(?:bin|obj)/') { continue }
        $docPathCount++
        $full = Join-Path $Root ($m.Value -replace '/', '\')
        if (-not (Test-Path $full)) {
            $errors.Add("[docPaths] $relFile 引用不存在文件: $($m.Value)")
        }
    }
}
Write-Host ("    校验路径引用 {0} 条" -f $docPathCount)

# ---------------------------------------------------------------------------
Write-Host "[8/10] 插件引用红线：ProjectReference 必须 Private=false + ExcludeAssets=runtime ..."
$pluginCsprojs = @(Get-ChildItem -Path (Join-Path $Root 'plugins') -Recurse -Filter '*.csproj' |
    Where-Object { (Rel $_.FullName $Root) -notmatch '[\\/](bin|obj)[\\/]' })
$pluginRefCount = 0
foreach ($f in $pluginCsprojs) {
    $txt = Read-Utf8 $f.FullName
    foreach ($m in [regex]::Matches($txt, '<ProjectReference Include="([^"]+)"[^>]*>(.*?)</ProjectReference>', [System.Text.RegularExpressions.RegexOptions]::Singleline)) {
        $pluginRefCount++
        $refBody = $m.Groups[2].Value
        if ($refBody -notmatch '<Private>false</Private>') {
            $errors.Add("[插件红线] $($f.Name) 引用 $($m.Groups[1].Value) 缺少 <Private>false</Private>")
        }
        if ($refBody -notmatch '<ExcludeAssets>runtime</ExcludeAssets>') {
            $errors.Add("[插件红线] $($f.Name) 引用 $($m.Groups[1].Value) 缺少 <ExcludeAssets>runtime</ExcludeAssets>")
        }
    }
}
Write-Host ("    检查 {0} 个插件工程 {1} 处引用" -f $pluginCsprojs.Count, $pluginRefCount)

# ---------------------------------------------------------------------------
Write-Host "[9/10] 裸 Debug.WriteLine 红线：Release 下被剔除的日志禁止作为唯一日志 ..."
$bareDbgCount = 0
$scanFiles = @($allCs)
foreach ($f in $scanFiles) {
    # RuntimeLog.cs 自身双写 Debug.WriteLine 是设计行为，跳过
    if ($f.Name -eq 'RuntimeLog.cs') { continue }
    $txt = Read-Utf8 $f.FullName
    # 排除注释行（// 开头）
    foreach ($line in ($txt -split "`n")) {
        $t = $line.TrimStart()
        if ($t.StartsWith('//')) { continue }
        if ($t -match 'Debug\.WriteLine\(') {
            $bareDbgCount++
            $relPath = $f.FullName.Substring($Root.Length + 1)
            $errors.Add("[裸日志] $relPath 有 Debug.WriteLine——必须改用 Framework.RuntimeLog")
        }
    }
}
if ($bareDbgCount -eq 0) { Write-Host "    全库零裸 Debug.WriteLine" }
else { Write-Host "    发现 $bareDbgCount 处裸 Debug.WriteLine" }

# ---------------------------------------------------------------------------
Write-Host "[10/10] 孤儿服务：services 零外部引用检测（wiring-baseline 棘轮，#459）..."
# 接线闭环第一层（#459）：登记了身份但没有消费方的服务 = 接线缺口。
# 判定口径：src + plugins 全库 .cs（排除 bin/obj、排除自身声明文件）零类名引用 → 孤儿。
# 局限（有意）：只抓零引用真孤儿；「有服务间引用但无用户可达入口」的半接线（#431/#432 形态）
# 机械不可判，归 docs/workflow.md「功能接线闭环」规范层。
$wiringBaselineP = Join-Path $PSScriptRoot 'wiring-baseline.json'
$orphanBase = @{}
if (Test-Path $wiringBaselineP) {
    $wb = (Read-Utf8 $wiringBaselineP) | ConvertFrom-Json
    if ($wb.orphans) {
        foreach ($p in $wb.orphans.PSObject.Properties) { $orphanBase[$p.Name] = $true }
    }
}
$wireFiles = @()
foreach ($b in @('src', 'plugins')) {
    $wireFiles += @(Get-ChildItem -Path (Join-Path $Root $b) -Recurse -Include '*.cs' -File |
        Where-Object { (Rel $_.FullName $Root) -notmatch '[\\/](bin|obj)[\\/]' })
}
$svcNameList = @($svcReg)
$alt = '(?:\b(?:' + (($svcNameList | ForEach-Object { [regex]::Escape($_) }) -join '|') + ')\b)'
$rxSvc = [regex]$alt
$hitFiles = @{}
foreach ($f in $wireFiles) {
    # #602：归一到正斜杠再比较——$f.FullName 是 OS 原生分隔符（Linux 为 /），若此处不归一而
    # $ownRel 强转 \，Linux 下两边永不匹配，服务自身声明文件被误判为「外部引用」→ 恒零孤儿（静默全绿）。
    $rel = ($f.FullName.Substring($Root.Length + 1).ToLower() -replace '\\', '/')
    foreach ($m in $rxSvc.Matches((Read-Utf8 $f.FullName))) {
        if (-not $hitFiles.ContainsKey($m.Value)) { $hitFiles[$m.Value] = New-Object 'System.Collections.Generic.HashSet[string]' }
        [void]$hitFiles[$m.Value].Add($rel)
    }
}
$newOrphanCount = 0; $baseOrphanCount = 0; $ratchetCount = 0
foreach ($s in $reg.services) {
    $n = $s.name
    $ownRel = if ($s.file) { ($s.file -replace '\\', '/').ToLower() } else { '' }
    $hits = $hitFiles[$n]
    $hasExternal = $false
    if ($hits) {
        foreach ($h in $hits) { if ($h -ne $ownRel -or $ownRel -eq '') { $hasExternal = $true; break } }
    }
    if (-not $hasExternal) {
        if ($orphanBase.ContainsKey($n)) { $baseOrphanCount++ }
        else {
            $errors.Add("[孤儿服务] $n 登记后全库零外部引用——新增服务必须接线（UI 入口/MCP 工具/宿主生命周期消费），确属后台类则登记 tools/wiring-baseline.json 豁免")
            $newOrphanCount++
        }
    } elseif ($orphanBase.ContainsKey($n)) {
        Write-Host "    棘轮下降：$n 已有外部引用，可从 wiring-baseline.json 移除"
        $ratchetCount++
    }
}
Write-Host ("    服务 {0} 个 / 基线豁免仍在孤儿态 {1} / 新孤儿 {2} / 可下降 {3}" -f $svcNameList.Count, $baseOrphanCount, $newOrphanCount, $ratchetCount)

# ---------------------------------------------------------------------------
Write-Host ''
Write-Host '=== 问题摘要 ==='
Write-Host ("    ERROR: {0}" -f $errors.Count)
foreach ($e in $errors) { Write-Host "    - $e" }
if ($errors.Count -gt 0) { exit 1 }
exit 0
