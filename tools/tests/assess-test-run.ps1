#!/usr/bin/env pwsh
<#
.SYNOPSIS
  测试运行结果判定器：把「vstest 汇总行 + 进程退出码」机械映射成结论，解决 #660。

.DESCRIPTION
  问题（#660）：Wine 下单测档用例**全过**（汇总行明写 `已通过! - 失败: 0，通过: 900`），
  但测试主机随后在 socket IO 完成回调里抛异常、整个运行中止 → 退出码 1 → PR 无辜转红，
  且只有原生栈、没有「崩在哪条用例」的取证。

  判据只写一份（本文件）。`run-wine.sh` 在最终退出前调用它取结论，据此决定退出码语义。
  纯函数：除写 stdout 外无副作用；`-SelfTest` 不联网、自带样例断言。

  七种结论：
    clean-pass                    汇总行全过 + 退出码 0 —— 正常绿
    test-failed                   汇总行有失败（失败数 > 0）—— 真测试红，无论退出码
    all-passed-then-host-crash    汇总行全过（失败 0、通过 > 0、账目齐、**无中止标记**）+ 退出码非 0
                                  —— 崩在整轮跑完之后（收尾阶段），不判测试失败
    run-aborted                   **有中止标记**（测试主机崩溃 / vstest 主动中止）
                                  —— 汇总行只反映跑完的那部分，不放行（详见下方坑）
    incomplete-run                汇总行账目不齐（失败+通过+已跳过 ≠ 总计）—— 有条目没跑完，不放行
    empty-run                     汇总行总计为 0 —— 一条用例都没跑，异常，不放行
    no-summary                    找不到汇总行 —— 没跑到测试收尾（构建调用、真挂死、被 timeout 杀）

  ⚠️ 为什么必须先看中止标记（实测 run 38816542227 / PR #712）：
  汇总行的「总计」是**已完成数、不是发现总数**。单测全量约 1875 条，那次只跑 1123 条就崩，
  汇总行却写 `失败: 0，通过: 1123，总计: 1123` —— 自洽到**账目核对恒真、拦不住**。
  若不看中止标记就会判 all-passed-then-host-crash 归 0，把 750 条没跑的用例静默吞成假绿
  （当时是 verify.yml 的 min_total=1500 护栏兜住的，不是判据本身）。

  取「最后一条」汇总行：同一份日志里若因重试出现多条，以最终轮为准。

.EXAMPLE
  pwsh -File tools/tests/assess-test-run.ps1 -LogFile /tmp/wine-ci-dotnet.log -ExitCode 1
  pwsh -File tools/tests/assess-test-run.ps1 -SelfTest
#>
[CmdletBinding()]
param(
    # vstest 输出日志路径（run-wine.sh 的 CI_DOTNET_LOG 落盘文件）
    [string]$LogFile,
    # dotnet.exe 的真实退出码（run-wine.sh 细节 7 的落盘码，不是 script 链路码）
    [int]$ExitCode = 0,
    # 自检：不联网、不读外部文件，只跑内置样例断言
    [switch]$SelfTest
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

function Get-TestRunVerdict {
    <#
      纯函数：给定日志文本与退出码，返回 @{ Verdict; Failed; Passed; Skipped; Total; Summary }
      只认汇总行，不做任何 IO。
    #>
    param(
        [Parameter(Mandatory)][AllowEmptyString()][string]$LogText,
        [Parameter(Mandatory)][int]$ProcExitCode
    )

    # 汇总行样例（数字被空格填充，分隔符中英文/全半角都见过）：
    #   已通过! - 失败:     0，通过:   900，总计:   900
    #   失败!  - 失败:     1，通过:     5，已跳过:     0，总计:     6，持续时间: 1 s - X.dll (net10.0)
    #   Passed!  - Failed:     0, Passed:   900, Skipped:     0, Total:   900, Duration: 1 s - X.dll
    $summaryLine = $null
    foreach ($line in ($LogText -split "`n")) {
        if ($line -match '^\s*(已通过|失败|Passed|Failed)\s*[!！]') { $summaryLine = $line.TrimEnd("`r") }
    }

    if (-not $summaryLine) {
        return @{ Verdict = 'no-summary'; Failed = $null; Passed = $null; Skipped = $null; Total = $null; Summary = $null }
    }

    $grab = {
        param([string]$label, [string]$text)
        $m = [regex]::Match($text, "(?:$label)\s*[:：]\s*(\d+)")
        if ($m.Success) { return [int]$m.Groups[1].Value }
        return $null
    }
    $failed  = & $grab '(?:失败|Failed)'  $summaryLine
    $passed  = & $grab '(?:通过|Passed)'  $summaryLine
    $skipped = & $grab '(?:已跳过|Skipped)' $summaryLine
    $total   = & $grab '(?:总计|Total)'   $summaryLine

    # 汇总行必须能解出失败/通过/总计三项，否则当作没有汇总（判据宁可保守）
    if ($null -eq $failed -or $null -eq $passed -or $null -eq $total) {
        return @{ Verdict = 'no-summary'; Failed = $null; Passed = $null; Skipped = $null; Total = $null; Summary = $summaryLine }
    }

    $skippedVal = if ($null -eq $skipped) { 0 } else { $skipped }
    $accounted = $failed + $passed + $skippedVal

    # 运行是否被中止（测试主机崩溃 / vstest 主动中止）。
    # ⚠️ 汇总行的「总计」是**已完成数、不是发现总数**——实测 run 38816542227（PR #712）：
    # 全量约 1875 条，只跑 1123 条就崩，汇总行照样写 `通过: 1123，总计: 1123`，
    # 自洽到账目核对恒真、拦不住。所以只要出现中止标记，汇总行只反映「跑完的那部分」，
    # 绝不能拿它当「全过」放行——那 750 条没跑的用例就是被静默吞掉的覆盖。
    $aborted = $LogText -match '测试运行已中止|测试主机进程崩溃|The active test run was aborted|test host process crashed'

    # 账目核对：汇总行自称的总数必须被「失败+通过+已跳过」凑齐。
    # 它挡「汇总行自身残缺」；挡不住上面那种「整轮被截断但汇总自洽」——那是中止标记的职责。
    $verdict =
        if ($failed -gt 0) { 'test-failed' }
        elseif ($total -eq 0) { 'empty-run' }
        elseif ($accounted -ne $total) { 'incomplete-run' }
        elseif ($aborted) { 'run-aborted' }
        elseif ($ProcExitCode -ne 0) { 'all-passed-then-host-crash' }
        else { 'clean-pass' }

    return @{
        Verdict = $verdict; Failed = $failed; Passed = $passed
        Skipped = $skipped; Total = $total; Summary = $summaryLine
    }
}

function Test-Invariants {
    <#
      判据自证：内置样例断言。产出结论前先跑它——自检不过就**不给结论**（fail closed），
      让 run-wine.sh 走「保持原退出码」的保守分支，绝不让腐烂的判据静默放出假绿。
    #>
    $cases = @(
        @{
            Name = '中文汇总·全过·退出码0'; ExitCode = 0
            Log  = "其它输出`n已通过! - 失败:     0，通过:   900，总计:   900`n"
            Want = 'clean-pass'
        }
        @{
            # 真实日志签名（run 38816542227 / PR #712）：有中止标记 → 汇总行只反映跑完的那部分。
            # 全量约 1875 条却只报 1123，拿它当「全过」放行就是吞掉 750 条覆盖的假绿。
            Name = '有中止标记的全过汇总（#712 实测签名）判 run-aborted 不放行'; ExitCode = 1
            Log  = "wine: Unhandled exception 0xe0434352 in thread 794`n活动的测试运行已中止。原因: 测试主机进程崩溃`n已通过! - 失败: 0，通过:  1123，已跳过:     0，总计:  1123`n测试运行已中止。`n"
            Want = 'run-aborted'
        }
        @{
            # 真跑完（无中止标记）后收尾才崩：这种情况才允许归 0
            Name = '整轮跑完无中止标记·退出码1判 all-passed-then-host-crash'; ExitCode = 1
            Log  = "已通过! - 失败: 0，通过: 900，总计: 900`nwine: Unhandled exception 0xe0434352`n"
            Want = 'all-passed-then-host-crash'
        }
        @{
            Name = '中文汇总·带已跳过·全过·退出码0'; ExitCode = 0
            Log  = "已通过! - 失败:     0，通过:     5，已跳过:     1，总计:     6，持续时间: 1 s - X.dll`n"
            Want = 'clean-pass'
        }
        @{
            Name = '中文汇总·有失败'; ExitCode = 1
            Log  = "失败!  - 失败:     1，通过:     5，已跳过:     0，总计:     6，持续时间: 1 s - X.dll`n"
            Want = 'test-failed'
        }
        @{
            Name = '有失败时即便退出码0也判测试红'; ExitCode = 0
            Log  = "失败! - 失败: 2，通过: 3，总计: 5`n"
            Want = 'test-failed'
        }
        @{
            Name = '英文汇总·全过·无中止标记·退出码1'; ExitCode = 1
            Log  = "Passed!  - Failed:     0, Passed:   900, Skipped:     0, Total:   900, Duration: 12 s`n"
            Want = 'all-passed-then-host-crash'
        }
        @{
            Name = '英文中止标记同样判 run-aborted'; ExitCode = 1
            Log  = "The active test run was aborted. Reason: Test host process crashed`nPassed!  - Failed:     0, Passed:   900, Skipped:     0, Total:   900`n"
            Want = 'run-aborted'
        }
        @{
            Name = '有失败时中止标记不改变结论（test-failed 优先）'; ExitCode = 1
            Log  = "测试主机进程崩溃`n失败! - 失败: 2，通过: 3，总计: 5`n"
            Want = 'test-failed'
        }
        @{
            Name = '英文汇总·有失败'; ExitCode = 1
            Log  = "Failed!  - Failed:     3, Passed:     9, Skipped:     0, Total:    12`n"
            Want = 'test-failed'
        }
        @{
            Name = '总计为0判 empty-run 不放行'; ExitCode = 1
            Log  = "已通过! - 失败: 0，通过: 0，总计: 0`n"
            Want = 'empty-run'
        }
        @{
            Name = '账目不齐判 incomplete-run 不放行（半截跑完就崩）'; ExitCode = 1
            Log  = "已通过! - 失败: 0，通过: 900，总计: 1875`n"
            Want = 'incomplete-run'
        }
        @{
            Name = '账目齐但只有已跳过也判 incomplete-run'; ExitCode = 1
            Log  = "已通过! - 失败: 0，通过: 0，已跳过: 3，总计: 5`n"
            Want = 'incomplete-run'
        }
        @{
            Name = '已跳过计入账目后全过·退出码0'; ExitCode = 0
            Log  = "已通过! - 失败: 0，通过: 4，已跳过: 2，总计: 6`n"
            Want = 'clean-pass'
        }
        @{
            Name = '无汇总行'; ExitCode = 1
            Log  = "MSBuild 输出…`n正在启动测试执行，请稍候...`n"
            Want = 'no-summary'
        }
        @{
            Name = '空日志'; ExitCode = 0
            Log  = ''
            Want = 'no-summary'
        }
        @{
            Name = '多条汇总行取最后一条'; ExitCode = 1
            Log  = "失败! - 失败: 5，通过: 0，总计: 5`n已通过! - 失败: 0，通过: 5，总计: 5`n"
            Want = 'all-passed-then-host-crash'
        }
        @{
            Name = '汇总行被时间戳前缀时也能识别'; ExitCode = 1
            Log  = "build-test`t单测`t2026-10-15T10:00:00Z 已通过! - 失败: 0，通过: 12，总计: 12`n"
            # 行首不是汇总起手，按现行判据不认——保守走 no-summary
            Want = 'no-summary'
        }
    )

    $failed = 0
    foreach ($c in $cases) {
        $got = Get-TestRunVerdict -LogText $c.Log -ProcExitCode $c.ExitCode
        if ($got.Verdict -ne $c.Want) {
            $failed++
            Write-Host "  FAIL $($c.Name): 期望 $($c.Want)，实得 $($got.Verdict)"
        }
    }
    return @{ Failed = $failed; Total = $cases.Count }
}

function Invoke-SelfTest {
    $r = Test-Invariants
    if ($r.Failed -gt 0) {
        Write-Host "自检失败：$($r.Failed)/$($r.Total) 项不符"
        exit 1
    }
    Write-Host "自检通过：$($r.Total) 项"
    exit 0
}

if ($SelfTest) { Invoke-SelfTest }

if (-not $LogFile) {
    Write-Error '必须提供 -LogFile（或改用 -SelfTest）'
    exit 2
}

# 产出结论前先自证判据（fail closed）
$inv = Test-Invariants
if ($inv.Failed -gt 0) {
    Write-Output "VERDICT: "
    Write-Output ("自检失败：$($inv.Failed)/$($inv.Total) 项不符 —— 判据已腐烂，不给结论（fail closed）")
    exit 0
}
if (-not (Test-Path -LiteralPath $LogFile)) {
    # 日志文件缺失 = pty 链路异常退出（run-wine.sh 细节 2 已单独告警），按「没跑到汇总」处理
    Write-Output 'VERDICT: no-summary'
    exit 0
}

$text = [System.IO.File]::ReadAllText($LogFile)
$r = Get-TestRunVerdict -LogText $text -ProcExitCode $ExitCode

Write-Output ("VERDICT: {0}" -f $r.Verdict)
if ($r.Summary) {
    Write-Output ("SUMMARY: {0}" -f $r.Summary.Trim())
    Write-Output ("COUNTS:  失败={0} 通过={1} 已跳过={2} 总计={3}" -f $r.Failed, $r.Passed, $r.Skipped, $r.Total)
}
Write-Output ("EXITCODE: {0}" -f $ExitCode)
exit 0
