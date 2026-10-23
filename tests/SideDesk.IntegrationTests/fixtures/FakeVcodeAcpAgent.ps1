# FakeVcodeAcpAgent.ps1 — Vcode 联调用的 ACP 引擎替身（扮演 `dsh --profile acp` 那一侧）。
#
# 协议形状与 Vcode 仓 tools/fake-acp-agent.py 一致（后者是 Linux/CI 的 Python 版；
# 本机宿主侧联调走 Wine，进程必须是 Windows 形态，故按同款行为移植成 PowerShell，
# 与 FakeModule.ps1「假侧车」的成例一致）。关键面：
#   · initialize → result；随后客户端发**通知** initialized
#   · session/new 缺 mcpServers 键 → -32602（严格校验，不替客户端兜）
#   · session/prompt 的 prompt 必须是 ContentBlock[]（拒裸字符串）
#   · 服务端请求 session/request_permission **必须等客户端应答**才继续
#     （不等就走：后面的权限应答断言会变成假的"超时未答"）
#   · 默认策略挑 reject_once —— 绝不选 allow_always（不替用户写持久授权）
#
# 与 Python 版的唯一增补：收到「制作一个简单网页」回合时，把网页**真写出来**
# （落到 $env:VCODE_FAKE_WORKDIR\index.html）——回合收口有产物可验，而不是只看几行字。
# 诊断一律走 stderr；stdout 是协议独占资源。

[Console]::OutputEncoding = [System.Text.Encoding]::UTF8
[Console]::InputEncoding = [System.Text.Encoding]::UTF8
$Out = [Console]::Out
$Err = [Console]::Error

$SessionId = 'sess-fake-1'

function Send-Frame([object]$Frame) {
    $Out.WriteLine(($Frame | ConvertTo-Json -Compress -Depth 12))
    $Out.Flush()
}

function Notify-Update([object]$Update) {
    Send-Frame @{ jsonrpc = '2.0'; method = 'session/update'; params = @{ sessionId = $SessionId; update = $Update } }
}

function Write-WebPage([string]$Prompt) {
    $dir = $env:VCODE_FAKE_WORKDIR
    if (-not $dir) { $dir = [System.IO.Path]::GetTempPath() }
    if (-not (Test-Path $dir)) { New-Item -ItemType Directory -Path $dir -Force | Out-Null }
    $path = Join-Path $dir 'index.html'
    # 产物就是一个**简单网页**：自包含（内联样式）、响应式、零外部依赖。
    $html = @"
<!doctype html>
<html lang="zh-CN">
<head>
<meta charset="utf-8">
<meta name="viewport" content="width=device-width, initial-scale=1">
<title>简单网页</title>
<style>
  :root {
    --bg: #f6f7fb; --card: #ffffff; --ink: #1f2430; --muted: #6b7280;
    --accent: #4f6df5; --accent-soft: #e8ecfe; --line: #e6e8f0;
  }
  * { box-sizing: border-box; }
  body {
    margin: 0; background: var(--bg); color: var(--ink);
    font: 16px/1.7 system-ui, "Segoe UI", "PingFang SC", "Microsoft YaHei", sans-serif;
  }
  .wrap { max-width: 880px; margin: 0 auto; padding: 0 20px; }
  header { padding: 72px 0 48px; text-align: center; }
  .badge {
    display: inline-block; padding: 4px 12px; border-radius: 999px;
    background: var(--accent-soft); color: var(--accent); font-size: 13px;
  }
  h1 { margin: 16px 0 8px; font-size: clamp(28px, 5vw, 42px); letter-spacing: .5px; }
  .sub { color: var(--muted); margin: 0 auto 20px; max-width: 560px; }
  .quote {
    margin: 0 auto; max-width: 560px; padding: 12px 18px; border-radius: 12px;
    background: var(--card); border: 1px dashed var(--line); color: var(--muted); font-size: 14px;
  }
  .btn {
    display: inline-block; margin-top: 24px; padding: 10px 22px; border-radius: 10px;
    background: var(--accent); color: #fff; text-decoration: none;
  }
  .btn:hover { filter: brightness(1.08); }
  .cards { display: grid; grid-template-columns: repeat(auto-fit, minmax(220px, 1fr)); gap: 16px; padding: 24px 0 8px; }
  .card {
    background: var(--card); border: 1px solid var(--line); border-radius: 14px;
    padding: 20px 18px;
  }
  .card h3 { margin: 0 0 8px; font-size: 17px; }
  .card p { margin: 0; color: var(--muted); font-size: 14px; }
  footer { padding: 32px 0 56px; text-align: center; color: var(--muted); font-size: 13px; }
  footer span { color: var(--accent); }
</style>
</head>
<body>
  <div class="wrap">
    <header>
      <span class="badge">Vcode 对话链路 · 回合产物</span>
      <h1>你好，世界</h1>
      <p class="sub">一个简单网页：语义化结构、响应式布局、零外部依赖。</p>
      <p class="quote">任务：$Prompt</p>
      <a class="btn" href="#features">看看内容</a>
    </header>
    <section class="cards" id="features">
      <div class="card"><h3>结构清晰</h3><p>页头、内容、页脚三段式，标题层级一眼可读。</p></div>
      <div class="card"><h3>响应式</h3><p>栅格自适应宽度，手机到桌面都不挤。</p></div>
      <div class="card"><h3>零依赖</h3><p>样式内联、无外部资源，单文件即可打开。</p></div>
    </section>
    <footer>
      由 <span>Vcode</span> 模块的 ACP 对话回合生成 · 生成时间 $((Get-Date).ToString('yyyy-MM-dd HH:mm:ss'))
    </footer>
  </div>
</body>
</html>
"@
    [System.IO.File]::WriteAllText($path, $html, (New-Object System.Text.UTF8Encoding($false)))
    $Err.WriteLine("fake-acp-agent: webpage written -> $path")
    return $path
}

$initialized = $false
$permReply = $null

while ($true) {
    $line = [Console]::In.ReadLine()
    if ($null -eq $line) { exit 0 }   # 宿主关了 stdin：正常退出路径
    $line = $line.Trim()
    if ($line -eq '') { continue }
    try { $msg = $line | ConvertFrom-Json } catch { continue }

    # ---- 客户端对「我们发的权限请求」的应答（无 method、有 id）----
    if ($null -eq $msg.method -and $msg.id -eq 'perm-1') {
        if ($msg.result) { $permReply = $msg.result } elseif ($msg.error) { $permReply = $msg.error }
        continue
    }

    $method = $msg.method
    $mid = $msg.id

    if ($method -eq 'initialize') {
        Send-Frame @{ jsonrpc = '2.0'; id = $mid; result = @{
            protocolVersion = 1; agentCapabilities = @{};
            agentInfo = @{ name = 'fake-acp-agent'; version = '0.0.1' }
        } }
    }
    elseif ($method -eq 'initialized') {
        $initialized = $true
    }
    elseif ($method -eq 'session/new') {
        $params = $msg.params
        if ($null -eq $params -or $null -eq $params.PSObject.Properties['mcpServers']) {
            Send-Frame @{ jsonrpc = '2.0'; id = $mid; error = @{ code = -32602; message = 'missing mcpServers' } }
            continue
        }
        Send-Frame @{ jsonrpc = '2.0'; id = $mid; result = @{ sessionId = $SessionId } }
    }
    elseif ($method -eq 'session/prompt') {
        if (-not $initialized) {
            Send-Frame @{ jsonrpc = '2.0'; id = $mid; error = @{ code = -32000; message = 'not initialized' } }
            continue
        }
        $asked = $msg.params.prompt
        if ($asked -isnot [System.Array] -or $asked.Count -eq 0 -or $asked[0].type -ne 'text') {
            Send-Frame @{ jsonrpc = '2.0'; id = $mid; error = @{ code = -32602; message = 'prompt must be ContentBlock[]' } }
            continue
        }
        $promptText = [string]$asked[0].text
        $Err.WriteLine("fake-acp-agent: prompt = $promptText")

        Notify-Update @{ sessionUpdate = 'agent_thought_chunk'; content = @{ type = 'text'; text = "收到任务：$promptText。先规划页面结构。" } }
        Notify-Update @{ sessionUpdate = 'tool_call'; title = '生成 index.html' }

        # 服务端请求：客户端必须应答。**在这里等应答**——不等就往下走，
        # 后面那句「权限应答=…」永远读到空，测出来会是假的"超时未答"。
        Send-Frame @{ jsonrpc = '2.0'; id = 'perm-1'; method = 'session/request_permission';
            params = @{ sessionId = $SessionId; options = @(
                @{ optionId = 'p-always'; kind = 'allow_always'; name = 'Always' },
                @{ optionId = 'p-once';   kind = 'allow_once';   name = 'Once' },
                @{ optionId = 'p-reject'; kind = 'reject_once';  name = 'Reject' }
            ) } }
        while ($null -eq $permReply) {
            $replyLine = [Console]::In.ReadLine()
            if ($null -eq $replyLine) { exit 0 }
            $replyLine = $replyLine.Trim()
            if ($replyLine -eq '') { continue }
            try { $reply = $replyLine | ConvertFrom-Json } catch { continue }
            if ($reply.id -eq 'perm-1' -and $null -eq $reply.method) {
                if ($reply.result) { $permReply = $reply.result } elseif ($reply.error) { $permReply = $reply.error }
            }
        }

        $pagePath = Write-WebPage $promptText
        Notify-Update @{ sessionUpdate = 'agent_message_chunk'; content = @{ type = 'text'; text = "网页已生成：index.html" } }
        Notify-Update @{ sessionUpdate = 'agent_message_chunk'; content = @{ type = 'text'; text = ('权限应答=' + ($permReply | ConvertTo-Json -Compress -Depth 6)) } }
        Send-Frame @{ jsonrpc = '2.0'; id = $mid; result = @{ stopReason = 'end_turn' } }
    }
    elseif ($null -ne $mid) {
        Send-Frame @{ jsonrpc = '2.0'; id = $mid; error = @{ code = -32601; message = "method not found: $method" } }
    }
}
