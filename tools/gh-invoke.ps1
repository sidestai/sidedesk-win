# =============================================================================
# gh-invoke.ps1 — gh CLI 调用统一入口（重试 + PS 5.1 stderr 防陷阱）
#
# 为什么需要它（#484，2026-10-08 批 5 连红）：
#   1. runner 出口对 api.github.com 有秒级抖动（EOF / TLS 握手断开），gh 一次失败
#      就把整个 job 打红——重试即可吸收的瞬态不该是红灯；
#   2. Windows PowerShell 5.1 下 `gh ... 2>&1` 会把 stderr 包成 ErrorRecord，叠加
#      脚本头 $ErrorActionPreference='Stop' 即升级为终止性错误，调用方写在后面的
#      $LASTEXITCODE 检查根本执行不到（close-issues-on-dev-merge.ps1:165 实锤）。
#      故本函数在调用期间局部降为 Continue，结束即还原。
#
# 用法：先 `. "$PSScriptRoot/gh-invoke.ps1"`，然后
#   $body = Invoke-Gh @('pr','view','191','--repo',$Repo,'--json','body','-q','.body')
# 契约：成功返回 stdout 合并文本（多行以 `n 连接，无输出为空串）；
#       3 次退避重试（2s/4s）全失败返回 $null——由调用方决定红灯还是跳过。
# =============================================================================
function Invoke-Gh {
    param(
        [Parameter(Mandatory = $true)][string[]]$GhArgs,
        [int]$Attempts = 3
    )
    for ($i = 1; $i -le $Attempts; $i++) {
        $prevEap = $ErrorActionPreference
        $ErrorActionPreference = 'Continue'
        try {
            $out = & gh @GhArgs 2>&1
            $code = $LASTEXITCODE
        } finally {
            $ErrorActionPreference = $prevEap
        }
        if ($code -eq 0) { return (@($out | Where-Object { $_ -is [string] }) -join "`n") }
        if ($i -lt $Attempts) {
            $err = @($out | Where-Object { $_ -isnot [string] }) | Select-Object -First 1
            $detail = if ($err) { ("$err").Trim() } else { "退出码 $code" }
            Write-Host "    [gh 重试 $i/$Attempts] $($GhArgs -join ' ') 失败：$detail —— $(2 * $i)s 后重试"
            Start-Sleep -Seconds (2 * $i)
        }
    }
    return $null
}
