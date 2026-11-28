# =============================================================================
# check-module-manifest.ps1 — 模块清单门禁（G5 的静态半，ADR-0019 §5）
#
# 为什么需要它：插件清单里的字段此前**没有任何门禁看**。三个已核实的事实：
#   ① PluginConfig.Permissions 已存在，注释自述"预留字段，当前版本不做强制网关"，
#      且**全库零读取**（grep '\.Permissions' 在 src/ 与 plugins/ 下无命中）
#   ② 现有 4 个 manifest（desk-clock / hello-world / hello-world-html / system-cleaner）
#      全无 capabilities / provides —— 即"能声明"但"没人查"
#   ③ 多模块之后撞名是**必然**发生的（ADR-0019 §4），而撞名的后果是 API Bus 按名路由串台
#
# ⚠️ **本脚本覆盖什么、不覆盖什么（诚实声明，不要跳过这段）**：
#   覆盖：仓库内清单的 moduleId 唯一性与形态、i18n 域形态与保留域、能力提供方唯一、
#         方法/事件命名空间前缀、**capabilities/provides ⊆ 宿主能力注册表**
#         （capabilities.v1.json——G5 的静态半，2026-09-30 激活）
#   **未覆盖（始终如此）**：
#     - **第三方模块的清单不进仓库，本脚本够不着它**。装进来的那份必须由宿主在安装/握手时
#       用**同一份判据**再查一遍（ADR-0019 §5）：Services/Modules/CapabilityRegistry.cs。
#       **跑绿这条门禁 ≠ 覆盖了全部。** 注册表形状变更时，本文件与宿主校验必须同步改。
#
# 阳性对照：powershell -ExecutionPolicy Bypass -File tools/check-module-manifest.ps1 -SelfTest
# 退出码：ERROR>0 → 1
# =============================================================================
param([switch]$SelfTest)

$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [System.Text.Encoding]::UTF8

$Root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
function Read-Utf8([string]$path) { [System.IO.File]::ReadAllText($path, [System.Text.Encoding]::UTF8) }
function Rel([string]$full) { $full.Substring($Root.Length + 1).Replace('\', '/') }

# ---------- 判据（集中在此，便于评审） ----------
# moduleId：沿用仓库既有约定（现有 4 个全为 kebab），不强制反向域名 ——
# 强制会让既有插件当场变红，而"更名"对已装机用户是破坏性的。约定写在 ADR-0019 §4。
$RxModuleId = '^[a-z][a-z0-9-]*$'

# i18n 域：**必须无连字符**，且落在保留域 plugin. 下。
# 依据是实测的：全部 1756 个语义键**无一含连字符**，且两条道的 '@key' 形态正则
# （check-ui-yaml.ps1 的 RxKeyRef、UiDocumentValidator 的 RxKeyRef）都是 ^@[A-Za-z0-9_.]+$ ——
# **不含连字符**。所以 kebab 的 moduleId（如 system-cleaner）**不能**直接当 i18n 域用；
# 这正是"写 G5 时才发现"的一处冲突，解法是把两者拆成两个字段（见 ADR-0019 §4）。
$RxI18nDomain = '^plugin\.[A-Za-z0-9_]+(\.[A-Za-z0-9_]+)*$'

# 宿主能力注册表（ADR-0019 §1 唯一判据源）——与运行时 CapabilityRegistry 同判据两实现
$CapRegPath = Join-Path $Root 'src\SideDesk\resources\capabilities.v1.json'
if (-not (Test-Path $CapRegPath)) { $CapRegPath = Join-Path $Root 'src\SideDesk\resources\capabilities.v1.json' }
if (-not (Test-Path $CapRegPath)) { Write-Host "capabilities.v1.json 不存在：$CapRegPath" -ForegroundColor Red; exit 1 }
$CapTable = @{}
foreach ($p in ((Read-Utf8 $CapRegPath) | ConvertFrom-Json).capabilities.PSObject.Properties) {
    $CapTable[$p.Name] = $p.Value
}

# 挂载形态白名单（#708）——与宿主侧 Models/ModuleMounts.cs 同源两实现（改枚举必须同步两侧）。
# card=左侧卡片 / background=无界面后台（启动即拉）/ tool=工具页面板 / overlay=悬浮窗。
$MountWhitelist = @('card', 'background', 'tool', 'overlay')

# 运行时形态白名单（#767）——与宿主侧 Models/ModuleKind.cs 同源两实现（改枚举必须同步两侧）。
# exe=独立进程 sidecar（缺省）/ dll=宿主进程内 .NET DLL / html=WebView2 沙箱。
$KindWhitelist = @('dll', 'exe', 'html')

# ---------- 核心校验（真实清单与夹具共用同一实现） ----------
function Test-Manifests {
    param($Manifests, [System.Collections.Generic.List[string]]$Errs)

    # [1] moduleId 唯一 + 形态
    $byId = @{}
    foreach ($m in $Manifests) {
        $id = [string]$m.Id
        if ([string]::IsNullOrWhiteSpace($id)) {
            [void]$Errs.Add("$($m.Rel): 缺少 moduleId（清单的 id 字段）")
            continue
        }
        if ($id -notmatch $RxModuleId) {
            [void]$Errs.Add("$($m.Rel): moduleId '$id' 形态非法（须匹配 $RxModuleId）")
        }
        if ($byId.ContainsKey($id)) {
            [void]$Errs.Add("moduleId 撞车：'$id' 同时被 $($byId[$id]) 与 $($m.Rel) 使用（全局唯一，ADR-0019 §4）")
        } else {
            $byId[$id] = $m.Rel
        }
    }

    # [2] i18n 域：形态 + 保留域 + 跨模块唯一
    $byDomain = @{}
    foreach ($m in $Manifests) {
        $d = [string]$m.I18nDomain
        if ([string]::IsNullOrWhiteSpace($d)) { continue }   # 未声明即未使用，不报
        if ($d -notmatch $RxI18nDomain) {
            [void]$Errs.Add("$($m.Rel): i18nDomain '$d' 非法（必须落在保留域 plugin. 下且无连字符，见 ADR-0019 §4）")
        }
        if ($byDomain.ContainsKey($d)) {
            [void]$Errs.Add("i18n 域撞车：'$d' 同时被 $($byDomain[$d]) 与 $($m.Rel) 声明")
        } else {
            $byDomain[$d] = $m.Rel
        }
    }

    # [3] 能力提供方唯一（一个能力只能有一个提供方；接管须显式 supersede 且用户确认）
    $byCap = @{}
    foreach ($m in $Manifests) {
        foreach ($c in @($m.Provides)) {
            if ([string]::IsNullOrWhiteSpace($c)) { continue }
            if ($byCap.ContainsKey($c)) {
                [void]$Errs.Add("能力 '$c' 有两个提供方：$($byCap[$c]) 与 $($m.Rel)（一个能力一个提供方，ADR-0019 §3）")
            } else {
                $byCap[$c] = $m.Rel
            }
        }
    }

    # [5] capabilities / provides ⊆ 宿主能力注册表（ADR-0019 §1/§2；G5 的激活半——注册表已创建）
    #     wildcard 条目（timer.*）是能力族：覆盖同前缀任何具体能力；provides 还要求注册表条目
    #     的 provider == 本模块 id（host 拥有的只能消费；他人的不能抢）。与运行时
    #     CapabilityRegistry.IsCovered 同判据——改形状必须两侧同步（ADR-0019 §5）。
    function Test-CapCovered([string]$cap) {
        if ($CapTable.ContainsKey($cap)) { return $true }
        foreach ($k in $CapTable.Keys) {
            if ($k.EndsWith('.*') -and $cap.StartsWith($k.Substring(0, $k.Length - 1))) { return $true }
        }
        return $false
    }
    foreach ($m in $Manifests) {
        foreach ($c in @($m.Capabilities)) {
            if ([string]::IsNullOrWhiteSpace($c)) { continue }
            if (-not (Test-CapCovered $c)) {
                [void]$Errs.Add("$($m.Rel): capability '$c' 不在宿主能力注册表内（模块不得自行发明能力，ADR-0019 §1）")
            }
        }
        $id = [string]$m.Id
        foreach ($c in @($m.Provides)) {
            if ([string]::IsNullOrWhiteSpace($c)) { continue }
            if (-not (Test-CapCovered $c)) {
                [void]$Errs.Add("$($m.Rel): provides '$c' 不在宿主能力注册表内")
                continue
            }
            $hit = $c
            if (-not $CapTable.ContainsKey($c)) {
                foreach ($k in $CapTable.Keys) {
                    if ($k.EndsWith('.*') -and $c.StartsWith($k.Substring(0, $k.Length - 1))) { $hit = $k; break }
                }
            }
            $provider = [string]$CapTable[$hit].provider
            if ($provider -ne $id) {
                if ($provider -eq 'host') {
                    [void]$Errs.Add("$($m.Rel): provides '$c' 是宿主能力（只能消费，不能提供）")
                } else {
                    [void]$Errs.Add("$($m.Rel): provides '$c' 的提供方是 '$provider'，不是 '$id'（一个能力一个提供方）")
                }
            }
        }
    }

    # [4] 方法名 / 事件 topic 必须带该模块的命名空间前缀（API Bus 按名路由，撞名即串台）
    foreach ($m in $Manifests) {
        $id = [string]$m.Id
        if ([string]::IsNullOrWhiteSpace($id)) { continue }
        foreach ($n in @($m.Methods) + @($m.Events)) {
            if ([string]::IsNullOrWhiteSpace($n)) { continue }
            if (-not $n.StartsWith("$id.", [System.StringComparison]::Ordinal)) {
                [void]$Errs.Add("$($m.Rel): '$n' 未带模块命名空间前缀（应为 '$id.' 开头）")
            }
        }
    }

    # [6] mounts 挂载形态（#708）：白名单内 + 无重复。
    #   与宿主侧 Models/ModuleMounts.cs 同源两实现；声明文件存在性交叉校验在
    #   Test-CardDeclaration（需真实文件系统，不适合内存夹具）。
    foreach ($m in $Manifests) {
        $seen = @{}
        foreach ($mount in @($m.Mounts)) {
            if ([string]::IsNullOrWhiteSpace($mount)) { continue }
            if ($MountWhitelist -notcontains $mount) {
                [void]$Errs.Add("$($m.Rel): 挂载形态 '$mount' 不在白名单内（$($MountWhitelist -join ' / ')，#708）")
                continue
            }
            if ($seen.ContainsKey($mount)) {
                [void]$Errs.Add("$($m.Rel): 挂载形态 '$mount' 重复声明（mounts 是集合不是清单叠加）")
            } else {
                $seen[$mount] = $true
            }
        }
    }

    # [7] kind 运行时形态（#767）：白名单内 + 按 kind 校验字段完整性。
    #   与宿主侧 Models/ModuleKind.cs 同源两实现；kind 缺失时宿主回落 exe，但门禁要求显式声明
    #   （静态查仓库里的应比运行时更严——省得作者忘了写靠回落兜底）。
    foreach ($m in $Manifests) {
        $k = [string]$m.Kind
        if ([string]::IsNullOrWhiteSpace($k)) {
            [void]$Errs.Add("$($m.Rel): 缺少 kind 字段（#767：dll / exe / html 三值之一）")
            continue
        }
        if ($KindWhitelist -notcontains $k) {
            [void]$Errs.Add("$($m.Rel): kind '$k' 不在白名单内（$($KindWhitelist -join ' / ')，#767）")
            continue
        }
        $entry = [string]$m.Entry
        switch ($k) {
            'dll' {
                if ([string]::IsNullOrWhiteSpace($entry)) {
                    [void]$Errs.Add("$($m.Rel): kind=dll 但缺 entry（应为 .dll 程序集文件名）")
                } elseif (-not $entry.EndsWith('.dll')) {
                    [void]$Errs.Add("$($m.Rel): kind=dll 但 entry '$entry' 不是 .dll 后缀")
                }
            }
            'exe' {
                if ([string]::IsNullOrWhiteSpace($entry)) {
                    [void]$Errs.Add("$($m.Rel): kind=exe 但缺 entry（应为可执行文件名）")
                }
            }
            'html' {
                $mh = [string]$m.ModuleHtml
                $sh = [string]$m.SettingsHtml
                if ([string]::IsNullOrWhiteSpace($mh) -and [string]::IsNullOrWhiteSpace($sh)) {
                    [void]$Errs.Add("$($m.Rel): kind=html 但 moduleHtml / settingsHtml 都缺（至少给一个）")
                }
            }
        }
    }
}

# ---------- card 声明文件交叉校验（#708 [6b]；独立于 Test-Manifests，便于临时文件自检） ----------
# 声明了 card 形态却没有 card.sideui.json：要么清单撒流（引导用户加卡却永远等不到声明），
# 要么声明文件改名了。不造兑底声明把坏安装扮成好的（与 Vcode 口径一致）。
function Test-CardDeclaration {
    param($Manifest, [System.Collections.Generic.List[string]]$Errs)
    if (@($Manifest.Mounts) -notcontains 'card') { return }
    if ([string]::IsNullOrWhiteSpace([string]$Manifest.Dir)) { return }   # 无目录信息（夹具降级）
    $sideui = Join-Path $Manifest.Dir 'card.sideui.json'
    if (-not (Test-Path $sideui)) {
        [void]$Errs.Add("$($Manifest.Rel): mounts 含 card 但缺 card.sideui.json（声明了卡片形态却没有声明文件，$sideui）")
    }
}

# ---------- 阳性对照 ----------
if ($SelfTest) {
    Write-Host '=== 阳性对照（每条规则各必须变红）==='

    function New-M { param($rel, $id, $domain, $provides, $methods, $events, $capabilities, $mounts = @(), $dir = $null,
                           $kind = 'exe', $entry = 'x.exe', $moduleHtml = $null, $settingsHtml = $null)
        [pscustomobject]@{ Rel = $rel; Id = $id; I18nDomain = $domain
                           Provides = @($provides | Where-Object { -not [string]::IsNullOrWhiteSpace($_) })
                           Methods  = @($methods  | Where-Object { -not [string]::IsNullOrWhiteSpace($_) })
                           Events   = @($events   | Where-Object { -not [string]::IsNullOrWhiteSpace($_) })
                           Capabilities = @($capabilities | Where-Object { -not [string]::IsNullOrWhiteSpace($_) })
                           Mounts = @($mounts | Where-Object { -not [string]::IsNullOrWhiteSpace($_) })
                           Dir = $dir
                           Kind = $kind
                           Entry = $entry
                           ModuleHtml = $moduleHtml
                           SettingsHtml = $settingsHtml }
    }

    # 合法样例：两个互不相干的模块（a 消费宿主能力 log.write —— 消费合法；b 提供 pomodoro.state —— owner=pomodoro）
    $ok = @(
        (New-M 'plugins/a/plugin.json' 'desk-clock' 'plugin.deskClock' @() @('desk-clock.toggle') @('desk-clock.changed') @('log.write')),
        (New-M 'plugins/p/plugin.json' 'pomodoro' $null @('pomodoro.state') @() @() @('timer.*','config.*'))
    )

    $fixtures = @(
        @{ name = 'moduleId 撞车';     m = @( (New-M 'plugins/a/plugin.json' 'x' $null @() @() @() @()),
                                             (New-M 'plugins/b/plugin.json' 'x' $null @() @() @() @()) ) },
        @{ name = 'moduleId 形态非法'; m = @( (New-M 'plugins/a/plugin.json' 'Desk_Clock' $null @() @() @() @()) ) },
        @{ name = 'i18n 域未落保留域'; m = @( (New-M 'plugins/a/plugin.json' 'a' 'deskClock.x' @() @() @() @()) ) },
        @{ name = 'i18n 域含连字符';   m = @( (New-M 'plugins/a/plugin.json' 'desk-clock' 'plugin.desk-clock' @() @() @() @()) ) },
        @{ name = 'i18n 域撞车';       m = @( (New-M 'plugins/a/plugin.json' 'a' 'plugin.shared' @() @() @() @()),
                                             (New-M 'plugins/b/plugin.json' 'b' 'plugin.shared' @() @() @() @()) ) },
        @{ name = '能力两个提供方';    m = @( (New-M 'plugins/a/plugin.json' 'a' $null @('log.write') @() @() @()),
                                             (New-M 'plugins/b/plugin.json' 'b' $null @('log.write') @() @() @()) ) },
        @{ name = '方法缺模块前缀';    m = @( (New-M 'plugins/a/plugin.json' 'desk-clock' $null @() @('toggle') @() @()) ) },
        @{ name = '事件缺模块前缀';    m = @( (New-M 'plugins/a/plugin.json' 'desk-clock' $null @() @() @('changed') @()) ) },
        @{ name = 'capability 不在注册表'; m = @( (New-M 'plugins/a/plugin.json' 'a' $null @() @() @() @('made.up')) ) },
        @{ name = '提供宿主能力';      m = @( (New-M 'plugins/a/plugin.json' 'a' $null @('timer.start') @() @() @('timer.*')) ) },
        @{ name = '提供他人能力';      m = @( (New-M 'plugins/a/plugin.json' 'a' $null @('pomodoro.state') @() @() @('pomodoro.state')) ) },
        @{ name = '挂载形态白名单外'; m = @( (New-M 'Vcode/module.json' 'vcode' $null @() @() @() @() @('wiget')) ) },
        @{ name = '挂载形态重复';     m = @( (New-M 'Vcode/module.json' 'vcode' $null @() @() @() @() @('card','card')) ) },
        @{ name = 'kind 白名单外';    m = @( (New-M 'plugins/a/plugin.json' 'a' $null @() @() @() @() @() $null 'widget') ) },
        @{ name = 'kind 缺失';        m = @( (New-M 'plugins/a/plugin.json' 'a' $null @() @() @() @() @() $null '') ) },
        @{ name = 'kind=dll 缺 entry'; m = @( (New-M 'plugins/a/plugin.json' 'a' $null @() @() @() @() @() $null 'dll' '') ) },
        @{ name = 'kind=dll entry 后缀错'; m = @( (New-M 'plugins/a/plugin.json' 'a' $null @() @() @() @() @() $null 'dll' 'a.exe') ) },
        @{ name = 'kind=exe 缺 entry'; m = @( (New-M 'plugins/a/plugin.json' 'a' $null @() @() @() @() @() $null 'exe' '') ) },
        @{ name = 'kind=html 缺两个 html'; m = @( (New-M 'plugins/a/plugin.json' 'a' $null @() @() @() @() @() $null 'html' '') ) }
    )

    $bad = 0
    foreach ($f in $fixtures) {
        $e = New-Object System.Collections.Generic.List[string]
        Test-Manifests $f.m $e
        if ($e.Count -gt 0) { Write-Host ("  [红] {0} -> {1}" -f $f.name, $e[0]) -ForegroundColor Green }
        else { Write-Host ("  [漏] {0} —— 夹具没被抓到！" -f $f.name) -ForegroundColor Red; $bad++ }
    }

    # 反向对照：合法样例必须全绿（防"一律报红"的假门禁）
    $e = New-Object System.Collections.Generic.List[string]
    Test-Manifests $ok $e
    if ($e.Count -eq 0) { Write-Host '  [绿] 合法样例无误报' -ForegroundColor Green }
    else { Write-Host ("  [误报] 合法样例被判红：{0}" -f $e[0]) -ForegroundColor Red; $bad++ }

    # [6b] card 声明文件交叉校验：临时目录里验证「含 card 缺声明文件 → 红；有声明文件 → 绿」
    $tmpDir = Join-Path ([System.IO.Path]::GetTempPath()) ("sd-mount-gate-" + [System.IO.Path]::GetRandomFileName())
    New-Item -ItemType Directory -Path $tmpDir -Force | Out-Null
    try {
        $missing = New-M 'Vcode/module.json' 'vcode' $null @() @() @() @() @('card') $tmpDir
        $e2 = New-Object System.Collections.Generic.List[string]
        Test-CardDeclaration $missing $e2
        if ($e2.Count -gt 0) { Write-Host "  [红] card 缺声明文件 -> $($e2[0])" -ForegroundColor Green }
        else { Write-Host '  [漏] card 缺声明文件 —— 夹具没被抓到！' -ForegroundColor Red; $bad++ }

        Set-Content -Path (Join-Path $tmpDir 'card.sideui.json') -Value '{ "schema": "sideui/v1" }' -Encoding UTF8
        $e3 = New-Object System.Collections.Generic.List[string]
        Test-CardDeclaration $missing $e3
        if ($e3.Count -eq 0) { Write-Host '  [绿] card 声明文件存在，无误报' -ForegroundColor Green }
        else { Write-Host ("  [误报] 声明文件存在仍判红：{0}" -f $e3[0]) -ForegroundColor Red; $bad++ }
    } finally {
        Remove-Item -Recurse -Force $tmpDir -ErrorAction SilentlyContinue
    }

    if ($bad -gt 0) { Write-Host "阳性对照失败：$bad 项" -ForegroundColor Red; exit 1 }
    Write-Host '阳性对照通过（所有夹具如期变红，合法样例无误报）' -ForegroundColor Green
    exit 0
}

# ---------- 主流程 ----------
$errors = New-Object System.Collections.Generic.List[string]

$manifests = @()
foreach ($f in (Get-ChildItem -Path (Join-Path $Root 'plugins') -Recurse -Filter 'plugin.json' -File |
                Where-Object { $_.FullName -notmatch '[\\/](bin|obj)[\\/]' })) {
    $j = (Read-Utf8 $f.FullName) | ConvertFrom-Json
    $manifests += [pscustomobject]@{
        Rel        = Rel $f.FullName
        Id         = [string]$j.id
        I18nDomain = [string]$j.i18nDomain
        # 注意：`@($j.provides)` 在属性缺失时得到 @($null)，长度是 1 不是 0（PowerShell 陷阱）——
        # 会让下面的"提供了能力的清单 N 份"报出假数字。故一律先滤掉空值。
        Provides   = @($j.provides | Where-Object { -not [string]::IsNullOrWhiteSpace($_) })
        Methods    = @($j.methods  | Where-Object { -not [string]::IsNullOrWhiteSpace($_) })
        Events     = @($j.events   | Where-Object { -not [string]::IsNullOrWhiteSpace($_) })
        Capabilities = @($j.capabilities | Where-Object { -not [string]::IsNullOrWhiteSpace($_) })
        Mounts     = @($j.mounts   | Where-Object { -not [string]::IsNullOrWhiteSpace($_) })
        Dir        = $f.DirectoryName
        # kind 缺失时按 mode/entry 后缀推断（与宿主侧 ModuleKinds.Infer 同源两实现，#767）
        Kind       = if ([string]::IsNullOrWhiteSpace([string]$j.kind)) {
                        if ([string]$j.mode -eq 'html') { 'html' }
                        elseif (([string]$j.entry).EndsWith('.dll')) { 'dll' }
                        else { 'exe' }
                     } else { [string]$j.kind }
        Entry      = [string]$j.entry
        ModuleHtml = [string]$j.moduleHtml
        SettingsHtml = [string]$j.settingsHtml
    }
}

# 第三方模块清单（#708）：仓库根一级子目录的 module.json（如 Vcode/）——进仓的模块
# 清单同样受静态门禁约束（未进仓的第三方清单由宿主在安装/握手时复检，ADR-0019 §5）。
foreach ($f in (Get-ChildItem -Path $Root -Directory |
                ForEach-Object { Join-Path $_.FullName 'module.json' } |
                Where-Object { Test-Path $_ })) {
    $j = (Read-Utf8 $f) | ConvertFrom-Json
    $manifests += [pscustomobject]@{
        Rel        = Rel $f
        Id         = [string]$j.id
        I18nDomain = [string]$j.i18nDomain
        Provides   = @($j.provides | Where-Object { -not [string]::IsNullOrWhiteSpace($_) })
        Methods    = @($j.methods  | Where-Object { -not [string]::IsNullOrWhiteSpace($_) })
        Events     = @($j.events   | Where-Object { -not [string]::IsNullOrWhiteSpace($_) })
        Capabilities = @($j.capabilities | Where-Object { -not [string]::IsNullOrWhiteSpace($_) })
        Mounts     = @($j.mounts   | Where-Object { -not [string]::IsNullOrWhiteSpace($_) })
        Dir        = [System.IO.Path]::GetDirectoryName($f)
        Kind       = if ([string]::IsNullOrWhiteSpace([string]$j.kind)) {
                        if ([string]$j.mode -eq 'html') { 'html' }
                        elseif (([string]$j.entry).EndsWith('.dll')) { 'dll' }
                        else { 'exe' }
                     } else { [string]$j.kind }
        Entry      = [string]$j.entry
        ModuleHtml = [string]$j.moduleHtml
        SettingsHtml = [string]$j.settingsHtml
    }
}

Write-Host ("[1/1] 模块清单（{0} 份）..." -f $manifests.Count)
Test-Manifests $manifests $errors

# [6b] card 声明文件交叉校验（真实清单；夹具版在 -SelfTest）
foreach ($m in $manifests) { Test-CardDeclaration $m $errors }

# [5] 已激活：capabilities / provides ⊆ 注册表（Test-Manifests 内），打印覆盖面供审计
$withCaps = @($manifests | Where-Object { @($_.Capabilities).Count -gt 0 -or @($_.Provides).Count -gt 0 }).Count
Write-Host ("    已激活：capabilities/provides ⊆ 能力注册表（{0} 条）；涉及清单 {1} 份" -f $CapTable.Count, $withCaps)
Write-Host '    提醒：第三方模块的清单不进仓库，本脚本够不着 —— 由宿主在安装/握手时复检（ADR-0019 §5）'

Write-Host ''
Write-Host '=== 问题摘要 ==='
Write-Host ("    ERROR: {0}" -f $errors.Count)
foreach ($e in $errors) { Write-Host ("    - " + $e) -ForegroundColor Red }

if ($errors.Count -gt 0) { exit 1 }
exit 0
