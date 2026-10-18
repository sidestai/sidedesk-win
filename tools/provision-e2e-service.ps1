# =============================================================================
# provision-e2e-service.ps1 — 在 Windows 阶梯③节点（docker Windows / windows-ci VM）
# 上供给并部署 E2E 测试服务（#739）。**在 guest 内以管理员运行**。
#
# 供给链（幂等：重复运行只补缺项）：
#   1. .NET SDK —— 钉 global.json 的版本（dotnet-install.ps1），装到 -DotNetDir 并写机器级 PATH；
#      这是阶梯③接单的机器级前置（Wine 档不需要，故此前 guest 没有）。
#   1b. Node —— 钉 -NodeVersion（默认 24，与 CI setup-node 同值），装到 Program Files\nodejs 并写机器级 PATH；
#      E2E 里 DeskPet 皮肤表用例用 node 真执行插件包内脚本，缺 node 会让 e2e-named 档假红。
#   2. 仓库检出 —— git clone（不通则 REST tarball 兜底）到 -RepoRoot。
#   3. 发布服务 —— dotnet publish tools/e2e-service 到 -ServiceDir。
#   4. 注册计划任务 —— **绑定交互式登录**（LogonType Interactive）而非 session 0 服务：
#      RequiresWindows 的桌面档用例（AppBar 注册 / Z 序 / 全局钩子 / 全屏让位）需要真实窗口站，
#      session 0 里没有桌面会直接失败（setup-runner.ps1 头注释已立此坑）。
#   5. 启动并自检 —— 等 /health 返回 ready。
#
# 用法（从宿主经 SSH 进 guest 后执行，或 CI 的 win-ci 作业直接跑）：
#   powershell -ExecutionPolicy Bypass -File C:\provision-e2e-service.ps1
#   powershell -ExecutionPolicy Bypass -File ... -Ref feat/739-e2e-test-service
#   powershell -ExecutionPolicy Bypass -File ... -Status      # 只看状态
#   powershell -ExecutionPolicy Bypass -File ... -Uninstall   # 停服务 + 注销计划任务
#
# 网络现实（2026-10-16 实测于本机 windows-ci）：guest 到 github.com:443 **间歇性**不可达，
# 而 api.github.com 稳定——故 git 失败会自动转 REST tarball 兜底（同 #631 的降级判定）。
# 完全离线时用 -Archive 传本地归档。
#
# 为什么服务用计划任务而不是 Windows 服务：见第 4 条。为什么不用 sshd 直接起：
# SSH 会话落在 session 0（sshd 是服务），起出来的服务与测试进程都没有交互桌面。
# =============================================================================
[CmdletBinding()]
param(
    [string]$RepoUrl  = 'https://github.com/gozhhu/sidedesk-win',
    # 私有仓 clone/fetch 凭据（CI 传 secrets.GITHUB_TOKEN；留空则假定公开或已有凭据）
    [string]$Token    = '',
    [string]$RepoRoot = 'C:\sidedesk-e2e',
    [string]$Ref      = 'dev',
    # 本地源码归档（tar.gz/zip）；给了就跳过网络抓取（离线/网络不稳时由宿主传入）
    [string]$Archive  = '',
    [string]$DotNetDir = 'C:\dotnet',
    [string]$ServiceDir = 'C:\e2e-service',
    [string]$WorkDir  = 'C:\e2e-artifacts',
    [int]$Port        = 19295,
    [string]$TaskName = 'SideDeskE2eService',
    # Node 版本：与 CI setup-node 一致（verify.yml node-version: '24'）——E2E 里 DeskPet 皮肤表用例
    # 用 node 真执行插件包内脚本（.nvmrc 不存在，CI 是唯一版本事实源）。
    [string]$NodeVersion = '24',
    [switch]$SkipSdk,
    [switch]$SkipNode,
    [switch]$SkipRepo,
    [switch]$Status,
    [switch]$Uninstall
)

$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [System.Text.Encoding]::UTF8
$DotNet = Join-Path $DotNetDir 'dotnet.exe'
$HealthUrl = "http://127.0.0.1:$Port/health"

function Write-Step([string]$msg) { Write-Host "[e2e-provision] $msg" }
function Test-Admin {
    ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
}

# --- 源码落地辅助 -------------------------------------------------------------
# PS 5.1：原生命令非零退出**不会**被 ErrorActionPreference 打断，故逐处显式查 $LASTEXITCODE。

# 解压源码归档到目标目录。tar.gz / zip 都认（Windows 自带 bsdtar / Expand-Archive）。
function Expand-SourceArchive([string]$archivePath, [string]$dest) {
    if (Test-Path $dest) { Remove-Item $dest -Recurse -Force }
    New-Item -ItemType Directory -Force -Path $dest | Out-Null
    if ($archivePath.ToLower().EndsWith('.zip')) {
        Expand-Archive -Path $archivePath -DestinationPath $dest -Force
    } else {
        & tar -xzf $archivePath -C $dest
        if ($LASTEXITCODE -ne 0) { throw "tar 解压失败（exit $LASTEXITCODE）：$archivePath" }
    }
    # 归档通常带一层 <repo>-<sha>/ 顶级目录，摊平到 dest
    $entries = @(Get-ChildItem $dest)
    if ($entries.Count -eq 1 -and $entries[0].PSIsContainer -and -not (Test-Path (Join-Path $dest 'SideDesk.slnx'))) {
        $inner = $entries[0].FullName
        Get-ChildItem $inner -Force | ForEach-Object { Move-Item $_.FullName $dest -Force }
        Remove-Item $inner -Recurse -Force
    }
    if (-not (Test-Path (Join-Path $dest 'SideDesk.slnx'))) { throw "解压后仍找不到 SideDesk.slnx：$dest" }
}

# 经 api.github.com 下 tarball（该 host 稳定），再解压。github.com 间歇不可达时的兜底。
# owner/repo 从 -RepoUrl 推导（不写死第二份）——改仓库地址时只动一个地方。
function Get-SourceViaRest([string]$ref, [string]$dest) {
    $slug = ($RepoUrl -replace '^https://[^/]+/', '') -replace '\.git$', ''
    $slug = $slug.TrimEnd('/')
    $apiUrl = 'https://api.github.com/repos/' + $slug + '/tarball/' + $ref
    $tar = Join-Path $env:TEMP ('sidedesk-src-' + [Guid]::NewGuid().ToString('N') + '.tar.gz')
    Write-Step "  下载 tarball：$apiUrl"
    $headers = @{ 'User-Agent' = 'sidedesk-e2e-provision' }
    if ($Token) { $headers['Authorization'] = "Bearer $Token" }
    Invoke-WebRequest -Uri $apiUrl -OutFile $tar -Headers $headers -UseBasicParsing -TimeoutSec 300
    if (-not (Test-Path $tar) -or (Get-Item $tar).Length -lt 1000) { throw "tarball 下载失败或过小：$tar" }
    Write-Step ("  已下载 {0:N0} 字节，解压中..." -f (Get-Item $tar).Length)
    Expand-SourceArchive $tar $dest
    Remove-Item $tar -Force -ErrorAction SilentlyContinue
}

function Show-Status {
    Write-Host "== E2E 测试服务状态 =="
    $task = Get-ScheduledTask -TaskName $TaskName -ErrorAction SilentlyContinue
    if ($task) {
        $info = Get-ScheduledTaskInfo -TaskName $TaskName
        Write-Host ("  计划任务: {0}  State={1}  LastRun={2}  LastResult={3}" -f $TaskName, $task.State, $info.LastRunTime, $info.LastTaskResult)
    } else {
        Write-Host "  计划任务: 未注册"
    }
    try {
        $h = Invoke-RestMethod -Uri $HealthUrl -TimeoutSec 5
        Write-Host ("  /health : {0}  dotnet={1}  repo={2}" -f $h.status, $h.dotnetVersion, $h.repoRoot)
    } catch {
        Write-Host ("  /health : 不可达（{0}）" -f $_.Exception.Message)
    }
}

function Invoke-Uninstall {
    Write-Host "== 卸载 =="
    $task = Get-ScheduledTask -TaskName $TaskName -ErrorAction SilentlyContinue
    if ($task) {
        Stop-ScheduledTask -TaskName $TaskName -ErrorAction SilentlyContinue
        Start-Sleep -Seconds 2
        Unregister-ScheduledTask -TaskName $TaskName -Confirm:$false
        Write-Host "  已注销计划任务 $TaskName"
    } else {
        Write-Host "  计划任务本就不存在"
    }
    Get-Process -Name E2eTestService -ErrorAction SilentlyContinue | ForEach-Object { try { $_.Kill() } catch { } }
    Write-Host "  卸载完成（仓库与产物保留，删 -RepoRoot/-ServiceDir 自行清理）"
}

if ($Status)    { Show-Status; exit 0 }
if ($Uninstall) { Invoke-Uninstall; exit 0 }

if (-not (Test-Admin)) { throw '需以管理员身份运行（注册计划任务 / 写机器级 PATH 需要）' }

# ---------------------------------------------------------------------------
# 1. .NET SDK（钉 global.json 版本；已装则跳过）
Write-Step '第 1/5 步：确保 .NET SDK'
if ($SkipSdk) {
    Write-Step '  已按 -SkipSdk 跳过'
} else {
    # 版本判据以仓库 global.json 为准——服务与测试都吃它，别在脚本里写死第二份
    $globalJson = Join-Path $RepoRoot 'global.json'
    $want = $null
    if (Test-Path $globalJson) {
        $want = ((Get-Content $globalJson -Raw | ConvertFrom-Json).sdk.version)
        Write-Step ("  global.json 要求 {0}" -f $want)
    } else {
        Write-Step '  仓库尚未检出，按 global.json 缺省 10.0.100-rc.2 处理'
    }
    $sdks = if (Test-Path $DotNet) { @(& $DotNet --list-sdks 2>$null) } else { @() }
    $haveSdk = $false
    if ($want) {
        # rollForward=latestFeature 允许 10.0.1xx 的更高 feature band；按主次版本前缀放开
        $prefix = ($want -split '[.]')[0..1] -join '.'
        $haveSdk = @($sdks | Where-Object { $_ -match [regex]::Escape($prefix) }).Count -gt 0
    } else {
        $haveSdk = $sdks.Count -gt 0
    }
    if ($haveSdk) {
        Write-Step ("  已有 SDK：{0}" -f ($sdks -join "; "))
    } else {
        Write-Step '  下载 dotnet-install.ps1 并安装...'
        $installer = Join-Path $env:TEMP 'dotnet-install.ps1'
        Invoke-WebRequest -Uri 'https://dot.net/v1/dotnet-install.ps1' -OutFile $installer -UseBasicParsing
        if ($want) {
            & $installer -Version $want -InstallDir $DotNetDir -NoPath
        } else {
            & $installer -Channel '10.0' -Quality 'ga' -InstallDir $DotNetDir -NoPath
        }
        if (-not (Test-Path $DotNet)) { throw "安装后仍找不到 $DotNet" }
        Write-Step ("  已安装：{0}" -f ((& $DotNet --list-sdks) -join "; "))
    }
}

# 机器级 PATH 补 C:\dotnet（不论是否本次安装都要确保）：MSBuild 会 spawn 子进程找 dotnet，
# 服务进程也复用这份——装好了但 PATH 缺失等于没装。
if (Test-Path $DotNetDir) {
    $machinePath = [Environment]::GetEnvironmentVariable('Path', 'Machine')
    if (($machinePath -split ';') -notcontains $DotNetDir) {
        [Environment]::SetEnvironmentVariable('Path', ($DotNetDir + ';' + $machinePath), 'Machine')
        Write-Step "  已把 $DotNetDir 加入机器级 PATH"
    }
}

# ---------------------------------------------------------------------------
# 1b. Node（E2E 里 DeskPet 皮肤表用例需要 node 真执行包内脚本）
# 为什么在节点上装：CI 用 actions/setup-node 提供 node（verify.yml node-version: '24'），
# 而这些用例属于「E2E 一律经服务」的覆盖面——节点缺 node 会让 e2e-named 档 9 条用例假红
# （实测：报「未找到 node」而非产品问题）。与 SDK 同属阶梯③接单的机器级前置。
Write-Step '第 1b 步：确保 Node'
if ($SkipNode) {
    Write-Step '  已按 -SkipNode 跳过'
} else {
    $nodeExe = 'C:\Program Files\nodejs\node.exe'
    $haveNode = (Get-Command node -ErrorAction SilentlyContinue) -or (Test-Path $nodeExe)
    if ($haveNode) {
        $ver = & $nodeExe --version 2>$null
        if (-not $ver) { $ver = (node --version 2>$null) }
        Write-Step "  已有 Node：$ver"
    } else {
        Write-Step "  下载 Node $NodeVersion（zip，免安装）..."
        $arch = if ([Environment]::Is64BitOperatingSystem) { 'x64' } else { 'x86' }
        # 版本号从 dist/index.json 取（**JSON**，可直接筛字段）；不要用 /dist/latest-vN.x/ 目录页——
        # 它返回 HTML，Invoke-RestMethod 只会得到一个字符串，按 .name 筛必然为空（实测踩过）。
        $index = Invoke-RestMethod -Uri 'https://nodejs.org/dist/index.json' -UseBasicParsing -TimeoutSec 120
        $pick = @($index | Where-Object { $_.version -like "v$NodeVersion.*" -and $_.files -contains "win-$arch-zip" } | Select-Object -First 1)
        if ($pick.Count -eq 0) { throw "index.json 里找不到 v$NodeVersion.* 的 win-$arch-zip" }
        $ver = $pick[0].version
        $file = "node-$ver-win-$arch.zip"
        $nodeZip = Join-Path $env:TEMP $file
        Write-Step "  选中 $ver（$file）"
        Invoke-WebRequest -Uri "https://nodejs.org/dist/$ver/$file" -OutFile $nodeZip -UseBasicParsing -TimeoutSec 600
        $extract = Join-Path $env:TEMP ('node-extract-' + [Guid]::NewGuid().ToString('N'))
        Expand-Archive -Path $nodeZip -DestinationPath $extract -Force
        $inner = (Get-ChildItem $extract -Directory | Select-Object -First 1).FullName
        # 落到 Program Files\nodejs（DeskPet 夹具的探测路径之一：ProgramFiles\nodejs\node.exe）
        $dest = 'C:\Program Files\nodejs'
        if (Test-Path $dest) { Remove-Item $dest -Recurse -Force }
        Move-Item $inner $dest -Force
        Remove-Item $nodeZip -Force -ErrorAction SilentlyContinue
        Remove-Item $extract -Recurse -Force -ErrorAction SilentlyContinue
    }
    # 机器级 PATH 补 nodejs（夹具先查 PATH；查不到再退到 Program Files 硬路径）
    if (Test-Path 'C:\Program Files\nodejs') {
        $machinePath = [Environment]::GetEnvironmentVariable('Path', 'Machine')
        if (($machinePath -split ';') -notcontains 'C:\Program Files\nodejs') {
            [Environment]::SetEnvironmentVariable('Path', ('C:\Program Files\nodejs;' + $machinePath), 'Machine')
            Write-Step '  已把 C:\Program Files\nodejs 加入机器级 PATH'
        }
        $nodeVer = & 'C:\Program Files\nodejs\node.exe' --version 2>$null
        Write-Step "  自检：node $nodeVer"
    } else {
        throw 'Node 安装后仍找不到 C:\Program Files\nodejs'
    }
}

# ---------------------------------------------------------------------------
# 2. 仓库检出（本地归档 > git > REST tarball）
Write-Step '第 2/5 步：确保仓库检出'
if ($SkipRepo) {
    Write-Step '  已按 -SkipRepo 跳过'
} else {
    if ($Archive) {
        if (-not (Test-Path $Archive)) { throw "-Archive 不存在：$Archive" }
        Write-Step "  从本地归档解压：$Archive"
        Expand-SourceArchive $Archive $RepoRoot
    } else {
        $cloned = $false
        if (Get-Command git -ErrorAction SilentlyContinue) {
            # 私有仓：token 嵌进一次性 URL（不落 git config）；留空则假定公开/已有凭据
            $authUrl = $RepoUrl
            if ($Token) { $authUrl = $RepoUrl -replace '^https://', ("https://x-access-token:{0}@" -f $Token) }
            Write-Step "  尝试 git（ref=$Ref）..."
            if (Test-Path (Join-Path $RepoRoot '.git')) {
                git -C $RepoRoot fetch --depth 1 $authUrl $Ref
                if ($LASTEXITCODE -eq 0) { git -C $RepoRoot checkout -q FETCH_HEAD; $cloned = ($LASTEXITCODE -eq 0) }
            } else {
                if (Test-Path $RepoRoot) { Remove-Item $RepoRoot -Recurse -Force }
                git clone --depth 1 --branch $Ref $authUrl $RepoRoot
                $cloned = ($LASTEXITCODE -eq 0)
            }
            if (-not $cloned) { Write-Step '  git 不通（github.com 间歇不可达），转 REST tarball 兜底' }
        } else {
            Write-Step '  guest 无 git，直接走 REST tarball'
        }
        if (-not $cloned) { Get-SourceViaRest $Ref $RepoRoot }
    }
    $head = if (Test-Path (Join-Path $RepoRoot '.git')) { (git -C $RepoRoot log --oneline -1) } else { '(归档解压，无 git 元数据)' }
    Write-Step "  当前源码：$head"
}

# ---------------------------------------------------------------------------
# 3. 发布服务
Write-Step '第 3/5 步：发布 E2E 测试服务'
# 先停掉在跑的服务：它从 $ServiceDir 加载 dll，**持锁**——不停就 Remove-Item/publish 必失败
# （2026-10-16 实测：dll 时间戳不更新，静态串判据仍显示旧版）。这一步必须在 publish 之前。
Stop-ScheduledTask -TaskName $TaskName -ErrorAction SilentlyContinue
Get-Process -Name E2eTestService -ErrorAction SilentlyContinue | ForEach-Object { try { $_.Kill() } catch { } }
Start-Sleep -Seconds 2
$proj = Join-Path $RepoRoot 'tools\e2e-service\E2eTestService.csproj'
if (-not (Test-Path $proj)) { throw "找不到服务工程：$proj" }
if (Test-Path $ServiceDir) { Remove-Item $ServiceDir -Recurse -Force }
& $DotNet publish $proj -c Release -o $ServiceDir --nologo
if ($LASTEXITCODE -ne 0) { throw "dotnet publish 失败，退出码 $LASTEXITCODE" }
$dll = Join-Path $ServiceDir 'E2eTestService.dll'
if (-not (Test-Path $dll)) { throw "发布产物缺 $dll" }
Write-Step "  已发布到 $ServiceDir"

# ---------------------------------------------------------------------------
# 4. 注册计划任务（绑定交互式登录）
Write-Step '第 4/5 步：注册计划任务（交互式会话，桌面档必需）'
New-Item -ItemType Directory -Force -Path $WorkDir | Out-Null

$svcArgs = '"{0}" --port {1} --repo "{2}" --dotnet "{3}" --work-dir "{4}" --configuration Debug' -f $dll, $Port, $RepoRoot, $DotNet, $WorkDir
$action = New-ScheduledTaskAction -Execute $DotNet -Argument $svcArgs -WorkingDirectory $ServiceDir
# Interactive：只在当前用户登录时运行，进程落在**交互式会话**里（有真实桌面）；
# 这正是 RequiresWindows 桌面档用例能跑的前提。
$principal = New-ScheduledTaskPrincipal -UserId $env:USERNAME -LogonType Interactive -RunLevel Highest
$settings = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -ExecutionTimeLimit ([TimeSpan]::Zero) -RestartCount 3 -RestartInterval (New-TimeSpan -Minutes 1) -MultipleInstances IgnoreNew
$trigger  = New-ScheduledTaskTrigger -AtLogOn

$existing = Get-ScheduledTask -TaskName $TaskName -ErrorAction SilentlyContinue
if ($existing) {
    # 服务已在第 3 步停掉；这里只需注销旧任务定义（否则 Register 会报已存在）
    Unregister-ScheduledTask -TaskName $TaskName -Confirm:$false
}
Register-ScheduledTask -TaskName $TaskName -Action $action -Principal $principal -Settings $settings -Trigger $trigger | Out-Null
Write-Step "  已注册 $TaskName（Interactive / RunLevel Highest / AtLogOn）"

# ---------------------------------------------------------------------------
# 5. 启动并自检
Write-Step '第 5/5 步：启动并自检 /health'
Start-ScheduledTask -TaskName $TaskName
$deadline = (Get-Date).AddSeconds(90)
$ready = $false
while ((Get-Date) -lt $deadline) {
    try {
        $h = Invoke-RestMethod -Uri $HealthUrl -TimeoutSec 5
        if ($h.status -eq 'ready') { $ready = $true; break }
    } catch { Start-Sleep -Seconds 2 }
}
if (-not $ready) {
    Show-Status
    throw "服务未在 90s 内就绪——看计划任务 LastResult 与 $ServiceDir 下的输出；常见因：dll 被占 / 端口占用 / dotnet 不可用"
}
$h = Invoke-RestMethod -Uri $HealthUrl -TimeoutSec 5
Write-Step ("  就绪：{0}  dotnet={1}  repo={2}" -f $h.status, $h.dotnetVersion, $h.repoRoot)
Write-Step '供给完成。触发一次运行：'
Write-Step "  Invoke-RestMethod -Method Post -Uri http://127.0.0.1:$Port/run -ContentType application/json -Body '{\"suite\":\"RequiresWindows\"}'"
