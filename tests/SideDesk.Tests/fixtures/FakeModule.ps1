# FakeModule.ps1 — 模块 Sidecar 契约测试的假模块（ADR-0018 §6 / ADR-0021 G6）
# 每个 Mode 只违反/遵守一条规则：stdout 是协议通道（NDJSON/JSON-RPC 2.0），stderr 是诊断通道。
# 握手方向是「模块先发第一帧 initialize」（ADR-0018 §3），宿主校验后回 result。
param([Parameter(Mandatory = $true)][string]$Mode)

$ErrorActionPreference = 'Stop'
$Out = [Console]::Out
$Err = [Console]::Error

function Send-Frame([hashtable]$Frame) {
    $Out.WriteLine(($Frame | ConvertTo-Json -Compress -Depth 6))
    $Out.Flush()
}

# stderr 写完留出读入窗口再退 —— 避免退出事件先于 stderr 泵排空缓冲的竞态
function Send-Diag([string]$Line) {
    $Err.WriteLine($Line)
    $Err.Flush()
    Start-Sleep -Milliseconds 400
}

switch ($Mode) {
    'garbage' {
        # 握手前往 stdout 打一行非 JSON —— 宿主必须检出污染但不中断协议
        $Out.WriteLine('this line is not json (pollution probe)')
        $Out.Flush()
    }
    'stderr-exit' {
        Send-Diag 'diag-line-1: booting'
        Send-Diag 'diag-line-2: dying'
        exit 7
    }
    'silent' {
        # 活着但永不说话 —— 握手超时的名字属于它
        Start-Sleep -Seconds 120
        exit 0
    }
}

# ---- 握手：模块先发 initialize（ADR-0018 §3）----
$params = @{ protocolVersion = 'sidecar/v1'; moduleId = 'fake-module' }
if ($Mode -eq 'badversion') { $params.protocolVersion = 'sidecar/v0' }
if ($Mode -eq 'nomoduleid') { $params.Remove('moduleId') }
Send-Frame @{ jsonrpc = '2.0'; id = 'init-1'; method = 'initialize'; params = $params }

$respLine = [Console]::In.ReadLine()
if ($null -eq $respLine) { exit 2 }        # 宿主拒绝后直接杀进程 —— 读到 EOF 是拒绝的常态

# ---- 握手后的调用循环 ----
while ($true) {
    $line = [Console]::In.ReadLine()
    if ($null -eq $line) { exit 0 }
    $req = $line | ConvertFrom-Json

    switch ($Mode) {
        'die-on-invoke' {
            # G6 的靶子：收到 invoke 后半路死亡，绝不应答 —— 宿主必须以 Exited 边界失败完成调用
            Send-Diag 'about to die on invoke'
            exit 3
        }
        'bizerror' {
            # 业务失败（轴一右侧）：JSON-RPC error，data 三约定（kind/retryable/userMessage=@key）
            Send-Frame @{ jsonrpc = '2.0'; id = $req.id; error = @{
                code = 1500; message = 'domain failure sample'
                data = @{ kind = 'domain_error'; retryable = $false; userMessage = '@fake/error' } } }
            exit 0
        }
        'garbage' {
            # 调用途中再污染一行，随后照常应答 —— 检出污染但协议继续
            $Out.WriteLine('mid-session pollution line')
            $Out.Flush()
            Send-Frame @{ jsonrpc = '2.0'; id = $req.id; result = @{ pong = $true; method = $req.method } }
        }
        default {
            Send-Frame @{ jsonrpc = '2.0'; id = $req.id; result = @{ pong = $true; method = $req.method } }
        }
    }
}
