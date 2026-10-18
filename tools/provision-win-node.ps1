# win-ci 节点（阶梯③ docker Windows，#635）供给脚本——在 guest 内以管理员运行（#631）。
#
# 为什么需要：windows-ci-vm 的机器级 PATH 里没有 git，actions/checkout 便降级走
# 「REST 下载归档」路径，该路径用 Expand-Archive 解压，遇到归档里的 .claude 目录项时
# 对已不存在的路径调 Remove-Item，整步 exit 1——checkout 全线失败（#631 实测）。
# 装上 git（MinGit，免安装 zip，不依赖交互安装器）后 checkout 回到 git 路径，降级路径
# 根本不会被触发。顺带清掉 PATH 首项的前导反斜杠畸形条目（#631 实测）。
#
# 幂等：重复运行只做缺的那件事。用法（从宿主机经 SSH 进 guest 后执行）：
#   ssh -p 2222 ci@<host> 'powershell -ExecutionPolicy Bypass -File <脚本路径>'
# 脚本自取（仓库检出后跑），或经 scp 传入后跑。
$ErrorActionPreference = 'Stop'

# ── 1. MinGit：下载 + 解压到 C:\MinGit（已装则跳过）──────────────────
$gitDir = 'C:\MinGit'
if (-not (Get-Command git -ErrorAction SilentlyContinue)) {
    $zip = Join-Path $env:TEMP 'mingit.zip'
    # 钉固定 tag（不用 latest/download：新版本发布后旧资产名会从 latest 通道消失导致 404）
    Invoke-WebRequest -Uri 'https://github.com/git-for-windows/git/releases/download/v2.56.0.windows.2/MinGit-2.56.0.2-64-bit.zip' `
        -OutFile $zip -UseBasicParsing
    Expand-Archive -Path $zip -DestinationPath $gitDir -Force
    Write-Host "已解压 MinGit 到 $gitDir"
}

# ── 2. 机器级 PATH：加入 MinGit\cmd + 清前导反斜杠畸形条目（#631）────
$machinePath = [Environment]::GetEnvironmentVariable('Path', 'Machine')
$entries = @($machinePath -split ';' | Where-Object { $_ })
# 畸形条目：以反斜杠开头的路径条目（如 `\C:\OpenSSH\...`）不被解析，直接剔除
$entries = @($entries | Where-Object { $_ -notmatch '^[\\]' })
if ($entries -notcontains "$gitDir\cmd") {
    $entries = @("$gitDir\cmd") + $entries
    Write-Host "已把 $gitDir\cmd 加入机器级 PATH"
}
[Environment]::SetEnvironmentVariable('Path', ($entries -join ';'), 'Machine')

# ── 3. 重启 runner 服务：新 PATH 生效（服务进程继承的是启动时的环境）──
$svc = Get-Service | Where-Object { $_.Name -like 'actions.runner.*' }
if ($svc) {
    Restart-Service $svc.Name
    Write-Host "已重启 runner 服务：$($svc.Name)"
} else {
    Write-Host '::warning::未找到 actions.runner.* 服务——PATH 已修，服务重启需手工'
}

# ── 4. 自检：git 可用 + PATH 无畸形首项（#631 验收判据）──────────────
$ver = git --version 2>&1
if ($LASTEXITCODE -ne 0) { Write-Host '::error::git 仍不在 PATH'; exit 1 }
Write-Host "自检通过：$ver"
$head = ([Environment]::GetEnvironmentVariable('Path', 'Machine') -split ';')[0]
if ($head -match '^[\\]') { Write-Host "::error::PATH 首项仍畸形：$head"; exit 1 }
Write-Host "PATH 首项：$head"
