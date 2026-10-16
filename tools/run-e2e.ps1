# =============================================================================
# run-e2e.ps1 — E2E 集成档的多会话统一调度入口（#707）
#
# 为什么需要它：多个 AI 会话（交互/定时任务）并发跑 E2E 本地验证时互相踩踏——
#   ① 互杀：ProcessHost 无差别杀 SideDesk 进程，A 会话刚拉起的被测进程被 B 会话杀掉；
#   ② 互清：固定 %TEMP%\SideDesk-test 目录被后启动的会话清空；
#   ③ 互抢：固定端口 19195/19191 互占，就绪探测还会探到别的会话的实例（假就绪）；
#   ④ 互断：run-wine.sh 每次调用前的 `wineserver -k` 把别的会话正在跑的测试整链打死。
# 机制层已在 TestKit 治理（E2eScheduler 调度锁 + 会话专属目录 + 动态端口 + 进程归属标记），
# 本脚本是「统一入口」半边：把环境对齐（共享锁目录、跳过 wineserver 清杀）后跑 dotnet test，
# 让多会话经同一个入口进入调度面。
#
# 串/并分流（按测试类型，用户决策）：
#   · Service 档（Resource=Service，零窗口 HTTP/WS/插件/日志）：端口与目录已隔离 → 多会话**并行**；
#   · Desktop 档（Resource=Desktop，withBars AppBar / Z 序 / 全局钩子 / 全屏让位）：
#     桌面资源独占 → E2eScheduler 跨进程排队**串行**（后到者阻塞等待，测试进程内自动领锁）。
#
# 用法（仓库根执行）：
#   pwsh tools/run-e2e.ps1                          # 全部集成档（Desktop 排队、Service 并行）
#   pwsh tools/run-e2e.ps1 -Suite Service           # 只跑零窗口服务档（多会话可同时跑）
#   pwsh tools/run-e2e.ps1 -Suite Desktop           # 只跑桌面独占档（跨会话排队）
#   pwsh tools/run-e2e.ps1 -Filter 'FullyQualifiedName~E2ETests'   # 追加过滤器
#   pwsh tools/run-e2e.ps1 -Wine                    # Linux 上经 .github/scripts/run-wine.sh 跑（Windows 档运行时）
#   pwsh tools/run-e2e.ps1 -Status                  # 查看调度面状态（锁持有者 / 会话目录）
#
# 退出码：dotnet test 的退出码原样透传（run-wine.sh 侧的退出码走落盘判据，见其细节 7）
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

# ── 组装过滤器：Category=Integration + 档位 + 用户过滤 ───────────────────
$filterParts = @('Category=Integration')
if ($Suite -eq 'Service')  { $filterParts += 'Resource=Service' }
if ($Suite -eq 'Desktop')  { $filterParts += 'Resource=Desktop' }
if ($Wine)                 { $filterParts += 'Category!=RequiresWindows' }  # 与 CI 集成档同口径（Wine 缺口逐条见 run-wine.sh 头注释）
if ($Filter)               { $filterParts += $Filter }
$testFilter = $filterParts -join '&'

Write-Host "E2E 调度入口：Suite=$Suite Configuration=$Configuration Wine=$Wine"
Write-Host "filter = $testFilter"
Write-Host "锁目录 = $lockDir"
if ($Suite -eq 'Desktop' -or $Suite -eq 'All') {
    Write-Host '（Desktop 档在测试进程内经 E2eScheduler 排队；另一会话持锁时本会话会阻塞等待）'
}

# ── 跑测试 ─────────────────────────────────────────────────────────────
$proj = 'tests/SideDesk.IntegrationTests/SideDesk.IntegrationTests.csproj'
$testArgs = @('test', $proj, '-c', $Configuration, '--filter', $testFilter)
if ($NoBuild) { $testArgs += '--no-build' }

if ($Wine) {
    # 多会话场景禁 wineserver -k：它会把别的会话正在跑的测试连同 wineserver 一起打死（#707）
    $env:CI_WINE_SKIP_KILL = '1'
    # dotnet 输出日志唯一化：run-wine.sh 默认写共享的 /tmp/wine-ci-dotnet.log，
    # 多会话并发时互相覆写（实测另一会话的输出混进本次回显，#707 同类互踩）
    $env:CI_DOTNET_LOG = "/tmp/wine-e2e-dotnet-$PID-$(Get-Date -Format HHmmss).log"
    & "$repoRoot/.github/scripts/run-wine.sh" @testArgs
    exit $LASTEXITCODE
}

dotnet @testArgs
exit $LASTEXITCODE
