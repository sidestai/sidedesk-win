#!/usr/bin/env pwsh
<#
.SYNOPSIS
  E2E 取证产物汇集器：把散落在临时目录里的失败取证/日志收进一个稳定目录，
  并把关键证据**打进作业日志**——红了第一眼就能看到，不必先想「证据在哪」。

.DESCRIPTION
  缺口：取证本身已有（TestKit.FailureCapture 落 app.log 尾部 + crash.log + 窗口 Z 序快照；
  #706 的 InputProbe 落输入链路三层留痕），但它们只写在 runner 的临时目录里，
  **CI 从不回传**——人看着红灯却拿不到任何证据，等于取证白做。

  采集面（跨 Wine 前缀 / 跨用户名解析）：
    <temp>/sidedesk-testkit/artifacts-*/      FailureCapture 的取证包（批 1）
    <temp>/SideDesk-test*/Logs/               test-mode 应用日志（app.log / crash.log）
    <temp>/sidedesk-testkit/run-trace.log     用例时间线（若已引入）

  输出两层：
    1. 作业日志里的**摘要**（每份 app.log 尾 N 行 + 窗口快照条目数 + 取证包清单）
    2. `-OutDir` 下的**完整包**（供 upload-artifact 回传）

  纯本地文件操作，不联网；`-SelfTest` 用临时目录伪造布局自检，不读真实测试残留。

.EXAMPLE
  pwsh -File tools/tests/collect-e2e-artifacts.ps1 -OutDir artifacts/e2e-forensics
  pwsh -File tools/tests/collect-e2e-artifacts.ps1 -SelfTest
#>
[CmdletBinding()]
param(
    # 汇集目标目录（相对当前目录或绝对路径）
    [string]$OutDir = 'artifacts/e2e-forensics',
    # Wine 前缀根；缺省取 CI_WINEPREFIX，再退 ~/.wine-ci
    [string]$WinePrefix = $(if ($env:CI_WINEPREFIX) { $env:CI_WINEPREFIX } else { Join-Path $HOME '.wine-ci' }),
    # 额外的临时根（测试注入用；通常不必传）
    [string[]]$ExtraRoot = @(),
    # 摘要里每份 app.log 回显多少行
    [int]$SummaryTailLines = 40,
    # 自检：伪造布局，不碰真实残留
    [switch]$SelfTest
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

function Get-TempRoots {
    <#
      解析「可能放取证的临时根」清单。
      关键事实：Wine 下 C# 的 Path.GetTempPath() 解析到
      <prefix>/drive_c/users/<user>/AppData/Local/Temp（本机实测 %TEMP% 如此），
      而采集脚本跑在 **Linux 侧**，必须按前缀 + 用户名去猜，不能直接用 $env:TEMP。
    #>
    param(
        [Parameter(Mandatory)][string]$Prefix,
        [string[]]$Extra = @()
    )

    $roots = [System.Collections.Generic.List[string]]::new()
    foreach ($e in $Extra) { if ($e -and (Test-Path -LiteralPath $e)) { $roots.Add($e) } }

    # 原生 Windows 路径（真 Windows runner 上直接可用）
    if ($env:TEMP -and (Test-Path -LiteralPath $env:TEMP)) { $roots.Add($env:TEMP) }

    if ($Prefix -and (Test-Path -LiteralPath $Prefix)) {
        # Wine 前缀下的用户 Temp（每个用户一格）
        $usersDir = Join-Path $Prefix 'drive_c/users'
        if (Test-Path -LiteralPath $usersDir) {
            foreach ($u in Get-ChildItem -LiteralPath $usersDir -Directory -ErrorAction SilentlyContinue) {
                $t = Join-Path $u.FullName 'AppData/Local/Temp'
                if (Test-Path -LiteralPath $t) { $roots.Add($t) }
                $t2 = Join-Path $u.FullName 'Temp'
                if (Test-Path -LiteralPath $t2) { $roots.Add($t2) }
            }
        }
        $winTemp = Join-Path $Prefix 'drive_c/windows/Temp'
        if (Test-Path -LiteralPath $winTemp) { $roots.Add($winTemp) }
    }

    # 去重（大小写不敏感，避免同一格被扫两遍）
    $seen = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::OrdinalIgnoreCase)
    return @($roots | Where-Object { $seen.Add($_) })
}

function Invoke-Collection {
    <#
      把根下的取证收进 OutDir。返回汇总对象（供摘要与 MANIFEST 用）。
      单个来源出错不影响其余来源——取证失败绝不比没有取证更糟。
    #>
    param(
        [Parameter(Mandatory)][string[]]$Roots,
        [Parameter(Mandatory)][string]$Out
    )

    New-Item -ItemType Directory -Force -Path $Out | Out-Null
    $manifest = [System.Collections.Generic.List[string]]::new()
    $logTails = [System.Collections.Generic.List[object]]::new()
    $packages = [System.Collections.Generic.List[string]]::new()

    foreach ($root in $Roots) {
        # 1) FailureCapture 的取证包
        #    ⚠️ 落点是 TempEnv.RootDir（<temp>/sidedesk-testkit/）**下面**，不是 <temp>/ 一层——
        #    只扫 <temp> 会一份都收不到（自检先于接线暴露了这一点）。
        #    两处都扫：<temp>/sidedesk-testkit/artifacts-* 与 <temp>/artifacts-*（容错其它布局）。
        $pkgParents = @((Join-Path $root 'sidedesk-testkit'), $root)
        foreach ($parent in $pkgParents) {
            if (-not (Test-Path -LiteralPath $parent)) { continue }
            foreach ($d in Get-ChildItem -LiteralPath $parent -Directory -Filter 'artifacts-*' -ErrorAction SilentlyContinue) {
                $dst = Join-Path $Out ('pkg-' + $d.Name)
                if (Test-Path -LiteralPath $dst) { continue }   # 两个父目录扫到同一格时只收一次
                try {
                    Copy-Item -LiteralPath $d.FullName -Destination $dst -Recurse -Force
                    $packages.Add($dst)
                    $manifest.Add("取证包 $($d.Name) <- $($d.FullName)")
                } catch { $manifest.Add("取证包 $($d.Name) 复制失败：$($_.Exception.Message)") }
            }
        }

        # 2) test-mode 应用日志（含 #717 之后的 per-session 目录形态，故用 SideDesk-test* 通配）
        foreach ($d in Get-ChildItem -LiteralPath $root -Directory -Filter 'SideDesk-test*' -ErrorAction SilentlyContinue) {
            $logsDir = Join-Path $d.FullName 'Logs'
            if (-not (Test-Path -LiteralPath $logsDir)) { continue }
            $dst = Join-Path $Out ('logs-' + $d.Name)
            try {
                New-Item -ItemType Directory -Force -Path $dst | Out-Null
                foreach ($f in Get-ChildItem -LiteralPath $logsDir -File -ErrorAction SilentlyContinue) {
                    Copy-Item -LiteralPath $f.FullName -Destination (Join-Path $dst $f.Name) -Force
                }
                $manifest.Add("日志目录 $($d.Name) <- $logsDir")
                foreach ($f in Get-ChildItem -LiteralPath $dst -File -Filter '*.log' -ErrorAction SilentlyContinue) {
                    $logTails.Add(@{ Path = $f.FullName; Name = "$($d.Name)/$($f.Name)" })
                }
            } catch { $manifest.Add("日志目录 $($d.Name) 复制失败：$($_.Exception.Message)") }
        }

        # 3) 用例时间线（若已引入）
        $trace = Join-Path $root 'sidedesk-testkit/run-trace.log'
        if (Test-Path -LiteralPath $trace) {
            try {
                Copy-Item -LiteralPath $trace -Destination (Join-Path $Out 'run-trace.log') -Force
                $manifest.Add("用例时间线 <- $trace")
            } catch { $manifest.Add("用例时间线复制失败：$($_.Exception.Message)") }
        }
    }

    return @{
        Manifest  = $manifest
        LogTails  = $logTails
        Packages  = $packages
        OutDir    = $Out
    }
}

function Write-CollectionSummary {
    <# 摘要打进作业日志：红了第一眼能看到证据，而不只是「失败了」 #>
    param(
        [Parameter(Mandatory)]$Result,
        [Parameter(Mandatory)][int]$TailLines
    )

    Write-Output '════ E2E 取证摘要 ════'
    if ($Result.Packages.Count -eq 0 -and $Result.LogTails.Count -eq 0) {
        Write-Output '（未发现任何取证产物——用例可能没跑到产生取证的阶段，或已被清理）'
        Write-Output '════ 摘要结束 ════'
        return
    }

    Write-Output ("取证包 {0} 份 / 日志 {1} 份" -f $Result.Packages.Count, $Result.LogTails.Count)
    foreach ($p in $Result.Packages) {
        $reason = Join-Path $p 'reason.txt'
        if (Test-Path -LiteralPath $reason) {
            Write-Output ("· {0}  原因: {1}" -f (Split-Path $p -Leaf), (Get-Content -LiteralPath $reason -Raw).Trim())
        } else {
            Write-Output ("· {0}" -f (Split-Path $p -Leaf))
        }
    }

    foreach ($lt in $Result.LogTails) {
        Write-Output ""
        Write-Output ("──── {0}（尾 {1} 行）────" -f $lt.Name, $TailLines)
        $lines = Get-Content -LiteralPath $lt.Path -ErrorAction SilentlyContinue
        if ($lines) {
            $start = [Math]::Max(0, $lines.Count - $TailLines)
            for ($i = $start; $i -lt $lines.Count; $i++) { Write-Output $lines[$i] }
        } else {
            Write-Output '（空文件）'
        }
    }
    Write-Output '════ 摘要结束 ════'
}

function Invoke-SelfTest {
    $tmp = Join-Path ([System.IO.Path]::GetTempPath()) ('e2e-collect-selftest-' + [Guid]::NewGuid().ToString('N'))
    $out = Join-Path $tmp 'out'
    try {
        # 伪造两个临时根（含两份取证包 + 两个日志目录 + 时间线），验证归集正确
        $r1 = Join-Path $tmp 'root1'
        $r2 = Join-Path $tmp 'root2'
        foreach ($r in @($r1, $r2)) {
            New-Item -ItemType Directory -Force -Path $r | Out-Null
        }
        $pkg = Join-Path $r1 'sidedesk-testkit/artifacts-用例甲-101010-001'
        New-Item -ItemType Directory -Force -Path $pkg | Out-Null
        Set-Content -LiteralPath (Join-Path $pkg 'reason.txt') -Value '断言失败: X'
        Set-Content -LiteralPath (Join-Path $pkg 'app.tail.log') -Value 'boot done in 10ms'
        Set-Content -LiteralPath (Join-Path $r1 'sidedesk-testkit/run-trace.log') -Value 'BEGIN a'

        $logs = Join-Path $r2 'SideDesk-test/Logs'
        New-Item -ItemType Directory -Force -Path $logs | Out-Null
        Set-Content -LiteralPath (Join-Path $logs 'app.log') -Value ("line1`nline2`nline3")
        Set-Content -LiteralPath (Join-Path $logs 'crash.log') -Value 'boom'

        $roots = @(Get-TempRoots -Prefix (Join-Path $tmp 'no-such-prefix') -Extra @($r1, $r2))
        if (@($roots).Count -ne 2) { throw "Get-TempRoots 应只返回传入的 2 个 ExtraRoot，实得 $(@($roots).Count)" }

        $res = Invoke-Collection -Roots $roots -Out $out
        foreach ($need in @(
                'pkg-artifacts-用例甲-101010-001/reason.txt',
                'pkg-artifacts-用例甲-101010-001/app.tail.log',
                'logs-SideDesk-test/app.log',
                'logs-SideDesk-test/crash.log',
                'run-trace.log')) {
            if (-not (Test-Path -LiteralPath (Join-Path $out $need))) { throw "缺收集产物：$need" }
        }
        # app.log 与 crash.log 都该进摘要尾巴（crash.log 正是崩溃取证的核心），故期望 2 份
        if ($res.LogTails.Count -ne 2) { throw "日志尾巴应识别 app.log + crash.log 共 2 份，实得 $($res.LogTails.Count)" }
        if (-not ($res.LogTails | Where-Object { $_.Name -like '*app.log' })) { throw '摘要尾巴里缺 app.log' }

        Write-Host '自检通过：采集面（取证包/日志/时间线）与解析（ExtraRoot 去重）均正确'
        exit 0
    } finally {
        try { Remove-Item -LiteralPath $tmp -Recurse -Force -ErrorAction SilentlyContinue } catch { }
    }
}

if ($SelfTest) { Invoke-SelfTest }

# ⚠️ PowerShell 的 return 会解包单元素数组，故调用点一律 @() 包住，
# 否则只剩一个根时 $roots 是标量、StrictMode 下 .Count 取不到（实测踩过）
$roots = @(Get-TempRoots -Prefix $WinePrefix -Extra $ExtraRoot)
if (@($roots).Count -eq 0) {
    Write-Output '::warning::未解析到任何临时根，无取证可汇集'
    exit 0
}
Write-Output ("临时根 {0} 个：{1}" -f @($roots).Count, ($roots -join ' / '))

$result = Invoke-Collection -Roots $roots -Out $OutDir
$manifestPath = Join-Path $OutDir 'MANIFEST.txt'
$manifestPath | Out-Null
@("汇集时间: $(Get-Date -Format 'yyyy-MM-dd HH:mm:ss')", "临时根:", ($roots | ForEach-Object { "  $_" }), "来源:", ($result.Manifest | ForEach-Object { "  $_" })) |
    Set-Content -LiteralPath $manifestPath

Write-CollectionSummary -Result $result -TailLines $SummaryTailLines
Write-Output ("完整包在 {0}" -f $OutDir)
exit 0
