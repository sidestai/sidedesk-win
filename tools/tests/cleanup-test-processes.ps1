# 测试进程兜底回收（#54）
# 用途：测试/构建后清扫残留进程——本仓库 bin 路径下的 SideDesk.exe / testhost 实例 + MSBuild 节点复用进程。
# 安全边界：只杀可执行文件位于本仓库目录内的实例，安装在生产路径的用户实例不受影响。
# 用法：powershell -ExecutionPolicy Bypass -File tools/tests/cleanup-test-processes.ps1
#
# 说明：ProcessHost 拉起的进程已由 ProcessReaper 的 kill-on-close 作业在内核层兜底回收，
#       本脚本是双保险——覆盖作业生效前的历史残留、以及手工启动后遗忘的构建产物实例。

$ErrorActionPreference = 'SilentlyContinue'

# 仓库根：脚本位于 <root>/tools/tests/
$root = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path

$killed = 0

# 1) 本仓库构建产物实例（SideDesk.exe / testhost.exe / testhost.x86.exe 等）
foreach ($name in @('SideDesk', 'testhost', 'testhost.x86')) {
    foreach ($p in (Get-Process -Name $name -ErrorAction SilentlyContinue)) {
        $path = $p.Path
        if ($path -and $path.StartsWith($root, [System.StringComparison]::OrdinalIgnoreCase)) {
            Write-Host "[reap] $name PID=$($p.Id) <$path>"
            Stop-Process -Id $p.Id -Force
            $killed++
        }
    }
}

# 2) MSBuild / 编译器节点复用进程（dotnet test 后常驻的 dotnet.exe 即此类）
#    build-server shutdown 是官方回收入口，不按路径强杀 dotnet（避免误伤用户自己的 .NET 应用）
dotnet build-server shutdown | Out-Null

if ($killed -eq 0) {
    Write-Host '[reap] 无本仓库残留进程；MSBuild 节点已请求关闭'
} else {
    Write-Host "[reap] 已回收 $killed 个残留进程；MSBuild 节点已请求关闭"
}

# 清扫工具永远返回 0：它不是门禁，失败也不应阻塞调用方
exit 0
