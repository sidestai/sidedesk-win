# =============================================================================
# run-e2e.ps1 — E2E 调度面状态查询（#707 的统一调度入口，#744 起**执行面已废止**）
#
# ⚠️ **本脚本不再执行 E2E**（AGENTS.md 红线 12 / docs/workflow.md「E2E 测试执行」节）：
#   所有 E2E 一律经 E2E 服务跑，禁止在开发机桌面直跑。执行入口改为：
#     · 宿主侧触发：tools/invoke-e2e-service.ps1（开 SSH 隧道 + POST /run）
#     · guest 侧供给：tools/provision-e2e-service.ps1
#   传 -Suite/-Filter/-Wine/-NoBuild 会**直接拒绝**，并打印服务入口（机制上拦住本机直跑，
#   而不是只在文档里写一句"请不要"）。
#
# 保留的用途只有 -Status：查 E2eScheduler 的锁持有者与会话目录。E2eScheduler 本身仍在
# TestKit 里（测试进程内领锁），只是不再由本脚本本地拉起测试。
#
# 为什么废止执行面（历史：#707 当年的理由）：
#   E2E 会拉起真实 SideDesk.exe（AppBar 窗口 / 全局钩子 / Z 序），在活桌面直跑会污染桌面；
#   多会话并发还会互杀进程、互清数据、互抢端口、被 wineserver -k 连坐。#707 用
#   「调度锁 + 会话专属目录 + 动态端口 + 进程归属标记」在 TestKit 层治理了互踩，本脚本当时
#   是统一入口；#744 把入口整体搬到 E2E 服务后，本机执行这一档就没有存在理由了。
#
# 用法（仓库根执行）：
#   pwsh tools/run-e2e.ps1 -Status                  # ✅ 查调度面状态（锁持有者 / 会话目录）
#   pwsh tools/run-e2e.ps1 -Suite Service           # ❌ 拒绝——请用 tools/invoke-e2e-service.ps1
#
# 退出码：-Status 恒 0；尝试执行恒 2（并打印正确入口）
# =============================================================================
[CmdletBinding()]
param(
    # 跑哪一档：Service=零窗口服务档；Desktop=桌面独占档；All=全部集成档
    [ValidateSet('Service', 'Desktop', 'All')]
    [string]$Suite = 'All',

    # 追加的 --filter 表达式（与 Suite 档位过滤以 & 连接）
    [string]$Filter = '',

    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Debug',

    # Linux 上经 run-wine.sh 跑（WPF 需要 WindowsDesktop 运行时）；Windows 直接 dotnet test
    [switch]$Wine,

    # 不构建直接跑（假定 bin 已就绪）
    [switch]$NoBuild,

    # 只看调度面状态（锁文件持有者、活跃会话目录），不跑测试
    [switch]$Status
)

$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path -Parent $PSScriptRoot
Set-Location $repoRoot

# ── 调度锁目录对齐（#707 核心）─────────────────────────────────────────
# TestKit 的 E2eScheduler 默认取 %TEMP%\sidedesk-e2e（Wine 里是**前缀内** TEMP——
# 只在同前缀内互斥）。多会话常横跨多个 Wine 前缀（~/.wine-ci 与 ~/wine-nontsync 并存），
# 故本入口统一把锁指到 **Wine 的 Z: 盘（= Linux 根）** 下的固定路径：
# Z:\tmp\sidedesk-e2e ↔ /tmp/sidedesk-e2e，CREATE_NEW/O_EXCL 在 Linux VFS 层互斥，
# 跨 wineserver 也锁得住。Windows 原生跑不需要（同机同 %TEMP% 已互斥），保持 TestKit 默认。
if ($Wine -and -not $env:SIDESK_E2E_LOCK_DIR) {
    $env:SIDESK_E2E_LOCK_DIR = 'Z:\tmp\sidedesk-e2e'
}
$lockDir = if ($env:SIDESK_E2E_LOCK_DIR) {
    # Status 查询在 Windows 语义下看待锁目录：Z:\tmp\x ↔ /tmp/x（Z: 盘 = Linux 根）
    ($env:SIDESK_E2E_LOCK_DIR -replace '^Z:\\', '/' -replace '\\', '/')
} else {
    Join-Path ([System.IO.Path]::GetTempPath()) 'sidedesk-e2e'
}
$desktopLock = Join-Path $lockDir 'desktop.lock'

function Show-E2eStatus {
    Write-Host "调度锁目录：$lockDir"
    if (Test-Path $desktopLock) {
        $info = Get-Content $desktopLock -Raw -ErrorAction SilentlyContinue
        Write-Host "Desktop 档：被持有 → $info"
    } else {
        Write-Host 'Desktop 档：空闲（无排队会话）'
    }
    $sessions = Join-Path $lockDir 'sessions'
    if (Test-Path $sessions) {
        $dirs = Get-ChildItem $sessions -Directory -ErrorAction SilentlyContinue
        Write-Host "会话目录（$($dirs.Count) 个）："
        foreach ($d in $dirs) {
            $metaPath = Join-Path $d.FullName 'session.json'
            $meta = if (Test-Path $metaPath) { (Get-Content $metaPath -Raw | ConvertFrom-Json) } else { $null }
            $ownerAlive = if ($meta -and $meta.OwnerPid) {
                try { [bool](Get-Process -Id $meta.OwnerPid -ErrorAction Stop) } catch { $false }
            } else { $false }
            $state = if ($ownerAlive) { '活跃' } else { '陈旧（owner 已死，启动清扫时回收）' }
            Write-Host ("  {0}  owner={1} app={2}  {3}" -f $d.Name, $meta.OwnerPid, $meta.AppPid, $state)
        }
    } else {
        Write-Host '会话目录：无'
    }
}

if ($Status) {
    Show-E2eStatus
    exit 0
}

# ── 执行面已废止（#744）：拒绝本机跑 E2E，指向 E2E 服务 ────────────────
# 红线 12 要求「所有 E2E 经 E2E 服务，禁止本机直跑」。这里**机制上拦住**，
# 而不是只在文档里写一句"请不要"——一句文档拦不住顺手敲下的 dotnet test。
Write-Host ''
Write-Host '⛔ 本脚本不再执行 E2E（AGENTS.md 红线 12 / docs/workflow.md「E2E 测试执行」节）' -ForegroundColor Red
Write-Host '   E2E 一律经 E2E 服务跑，禁止在开发机桌面直跑——会拉起真实 SideDesk.exe' -ForegroundColor Red
Write-Host '   （AppBar 窗口 / 全局键钩子 / Z 序），污染活桌面且取证散落本机。' -ForegroundColor Red
Write-Host ''
Write-Host '   正确入口（宿主侧，仓库根执行）：'
Write-Host '     pwsh tools/invoke-e2e-service.ps1 -Suite All' -ForegroundColor Green
Write-Host '     pwsh tools/invoke-e2e-service.ps1 -Suite RequiresWindows' -ForegroundColor Green
Write-Host ''
Write-Host '   首次需先在 guest 供给：tools/provision-e2e-service.ps1（见 docs/workflow.md）'
Write-Host '   本脚本保留的唯一用途：pwsh tools/run-e2e.ps1 -Status（查调度锁与会话目录）'
Write-Host ''
Write-Host ("   收到参数：Suite={0} Configuration={1} Wine={2} NoBuild={3} Filter='{4}'" -f $Suite, $Configuration, $Wine, $NoBuild, $Filter)
exit 2
