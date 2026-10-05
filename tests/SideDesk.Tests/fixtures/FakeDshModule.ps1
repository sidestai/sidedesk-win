# 假 DSH 模块（#176 测试夹具，ADR-0018）：每个 Mode 只遵守/违反一条规则。
# stdout 是协议通道（NDJSON/JSON-RPC 2.0），stderr 是诊断通道——与 FakeModule.ps1 同纪律。
# 状态来源：env DSH_SIDECAR_INJECT（JSON {"state":"...","detail":"..."}），缺省 not_installed。
param([Parameter(Mandatory = $true)][string]$Mode)

$ErrorActionPreference = 'Stop'
$stdout = [Console]::OpenStandardOutput()
$writer = New-Object System.IO.StreamWriter($stdout, (New-Object System.Text.UTF8Encoding($false)))
$writer.AutoFlush = $true
[Console]::SetOut([Console]::Error)

function SendFrame([object]$frame) {
    $json = $frame | ConvertTo-Json -Depth 8 -Compress
    $writer.WriteLine($json)
}

function InjectState {
    $raw = $env:DSH_SIDECAR_INJECT
    if ($raw) {
        try { return ($raw | ConvertFrom-Json) } catch { }
    }
    return [pscustomobject]@{ state = 'not_installed' }
}

if ($Mode -eq 'silent') {
    # 握手超时路径：什么都不发，宿主 15s 超时后 HandshakeTimeout
    Start-Sleep -Seconds 120
    exit 0
}

# ---- 握手：模块先发 initialize ----
$params = @{
    protocolVersion = 'sidecar/v1'
    moduleId        = 'dsh'
    capabilities    = @()
    provides        = @('dsh.state')
}
if ($Mode -eq 'badcaps') { $params.provides = @('not.registered') }
SendFrame @{ jsonrpc = '2.0'; id = 'init-1'; method = 'initialize'; params = $params }

$reply = [Console]::In.ReadLine()
if (-not $reply) { exit 2 }
try {
    $parsed = $reply | ConvertFrom-Json
    if ($parsed.error) { exit 3 }
} catch { exit 4 }

# ---- 请求循环 ----
while ($true) {
    $line = [Console]::In.ReadLine()
    if ($null -eq $line) { break }
    if (-not $line.Trim()) { continue }
    $msg = $line | ConvertFrom-Json
    $id = $msg.id
    if (-not $msg.method) {
        SendFrame @{ jsonrpc = '2.0'; id = $id; error = @{ code = -32600; message = 'invalid request' } }
        continue
    }
    if ($msg.method -eq 'dsh.scan' -or $msg.method -eq 'dsh.open') {
        $st = InjectState
        $result = @{ state = $st.state }
        if ($st.exePath) { $result.exePath = $st.exePath }
        SendFrame @{ jsonrpc = '2.0'; id = $id; result = $result }
        $payload = @{ state = $st.state }
        if ($st.detail) { $payload.detail = $st.detail }
        SendFrame @{ jsonrpc = '2.0'; method = 'event'; params = @{ topic = 'state'; payload = $payload } }
        continue
    }
    SendFrame @{ jsonrpc = '2.0'; id = $id; error = @{ code = -32601; message = "method not found: $($msg.method)" } }
}
exit 0
