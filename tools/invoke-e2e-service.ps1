# =============================================================================
# invoke-e2e-service.ps1 — 从宿主触发 docker Windows 节点上的 E2E 测试服务（#739）。
# 封装「开 SSH 隧道 → POST /run → 打印结果 → 关隧道」。
#
# 为什么需要：服务的监听面是 guest 的 127.0.0.1:19295（刻意只绑回环，不暴露网络，
# 见 tools/e2e-service/README.md）；宿主想触发就得有一条 SSH 本地端口转发。
# 本脚本把这套 tunneling + REST 调用固定下来，避免每次手敲。
#
# **这是仓库唯一被允许的 E2E 执行入口**（AGENTS.md 红线 12 / #744）：禁止在开发机桌面直跑 E2E。
#
# 前置：宿主 SSH 能免密登上 guest（本仓维护的机器上别名是 windows-ci）。
# 服务本身的供给（装 SDK / 发布 / 注册计划任务）见 tools/provision-e2e-service.ps1。
#
# 用法（仓库根执行）：
#   pwsh tools/invoke-e2e-service.ps1 -Suite RequiresWindows
#   pwsh tools/invoke-e2e-service.ps1 -Suite Service
#   pwsh tools/invoke-e2e-service.ps1 -Target e2e-named          # SideDesk.Tests 的 *E2ETests 真进程用例
#   pwsh tools/invoke-e2e-service.ps1 -Suite All -Filter 'FullyQualifiedName~E2ETests'
#   pwsh tools/invoke-e2e-service.ps1 -Health                 # 只查服务就绪
#   pwsh tools/invoke-e2e-service.ps1 -Jobs                   # 列出历史作业
#   pwsh tools/invoke-e2e-service.ps1 -Cancel <jobId>
#   pwsh tools/invoke-e2e-service.ps1 -Suite All -SshHost windows-ci
#
# 退出码：作业 succeeded → 0；failed → 1；服务/隧道不可达 → 2。
# =============================================================================
[CmdletBinding()]
param(
    [ValidateSet('All', 'Service', 'Desktop', 'RequiresWindows')]
    [string]$Suite = 'RequiresWindows',

    # 跑哪个程序集：integration（默认，集成档）| e2e-named（SideDesk.Tests 的 *E2ETests 真进程用例）
    [ValidateSet('integration', 'e2e-named')]
    [string]$Target = 'integration',
    [string]$Filter = '',
    [string]$Configuration = 'Debug',
    [switch]$NoBuild,
    # 允许强制跑依赖前台激活的用例（默认由服务设 CI=true 显式跳过，见 e2e-service/README）
    [switch]$Attended,
    [string]$SshHost = 'windows-ci',
    [int]$RemotePort = 19295,
    [int]$LocalPort = 0,           # 0 = 与服务端口相同（多会话并发时可各用不同本地端口）
    [switch]$Health,
    [switch]$Jobs,
    [string]$Cancel = ''
)

$ErrorActionPreference = 'Stop'
if ($LocalPort -eq 0) { $LocalPort = $RemotePort }
$base = "http://127.0.0.1:$LocalPort"

# --- 1. 开隧道（后台 ssh；退出时回收）---------------------------------------
Write-Host "[invoke] 打开 SSH 隧道 127.0.0.1:$LocalPort -> $SshHost 的 127.0.0.1:$RemotePort"
$forward = ('{0}:127.0.0.1:{1}' -f $LocalPort, $RemotePort)
# AddressFamily=inet：本机无 IPv6 回环时 ssh 默认双栈绑定会报 bind [::1] 失败（仅噪音，转发走 v4 仍通）
$tunnelArgs = @('-N', '-o', 'ExitOnForwardFailure=yes', '-o', 'ServerAliveInterval=30', '-o', 'AddressFamily=inet',
                '-L', $forward, $SshHost)
$tunnel = Start-Process -FilePath 'ssh' -ArgumentList $tunnelArgs -PassThru -NoNewWindow

function Stop-Tunnel {
    if ($tunnel -and -not $tunnel.HasExited) {
        try { $tunnel.Kill() } catch { }
    }
}
try {
    # 等服务经隧道可达（最多 15s）
    $deadline = (Get-Date).AddSeconds(15)
    $up = $false
    while ((Get-Date) -lt $deadline) {
        if ($tunnel.HasExited) { throw "SSH 隧道进程已退出（exit $($tunnel.ExitCode)）——检查 -SshHost 与免密登录" }
        try { Invoke-RestMethod -Uri "$base/health" -TimeoutSec 3 | Out-Null; $up = $true; break }
        catch { Start-Sleep -Milliseconds 500 }
    }
    if (-not $up) { throw '15s 内服务经隧道不可达——guest 上服务是否在跑？provision 脚本 -Status 可查' }

    # --- 2. 只读模式 ------------------------------------------------------
    if ($Health) {
        Invoke-RestMethod -Uri "$base/health" -TimeoutSec 10 | ConvertTo-Json -Depth 5
        exit 0
    }
    if ($Jobs) {
        Invoke-RestMethod -Uri "$base/jobs" -TimeoutSec 10 | ConvertTo-Json -Depth 5
        exit 0
    }
    if ($Cancel) {
        Invoke-RestMethod -Method Post -Uri "$base/jobs/$Cancel/cancel" -TimeoutSec 10 | ConvertTo-Json -Depth 5
        exit 0
    }

    # --- 3. 触发一次运行 --------------------------------------------------
    $body = @{ suite = $Suite; configuration = $Configuration; ci = (-not $Attended); target = $Target }
    if ($Filter)  { $body.filter = $Filter }
    if ($NoBuild) { $body.noBuild = $true }
    $json = $body | ConvertTo-Json -Compress
    Write-Host "[invoke] POST /run  $json"
    Write-Host '[invoke] 同步等待到终态（构建 + 测试，可能数分钟）...'

    # 不设客户端超时上限（服务端一直到终态才响应）；-TimeoutSec 0 = 无限
    $result = Invoke-RestMethod -Method Post -Uri "$base/run" -ContentType 'application/json' -Body $json -TimeoutSec 0
    $result | ConvertTo-Json -Depth 6

    Write-Host ("[invoke] 结论：{0}  通过 {1} / 失败 {2} / 跳过 {3}（总计 {4}），耗时 {5}ms" -f $result.status, $result.passed, $result.failed, $result.skipped, $result.total, $result.durationMs)
    if ($result.trxPath) { Write-Host "[invoke] TRX: $($result.trxPath)" }
    if ($result.failedTests) {
        foreach ($ft in $result.failedTests) { Write-Host ("  X {0}" -f $ft.name); Write-Host ("    " + $ft.message) }
    }
    exit ($(if ($result.status -eq 'succeeded') { 0 } else { 1 }))
}
catch {
    Write-Host "[invoke] 错误：$($_.Exception.Message)" -ForegroundColor Red
    exit 2
}
finally {
    Stop-Tunnel
}
