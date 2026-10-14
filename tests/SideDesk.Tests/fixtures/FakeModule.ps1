# FakeModule.ps1 — 模块 Sidecar 契约测试的假模块（ADR-0018 §6 / ADR-0021 G6）
# 每个 Mode 只违反/遵守一条规则：stdout 是协议通道（NDJSON/JSON-RPC 2.0），stderr 是诊断通道。
# 握手方向是「模块先发第一帧 initialize」（ADR-0018 §3），宿主校验后回 result。
param([Parameter(Mandatory = $true)][string]$Mode)

$ErrorActionPreference = 'Stop'
# 协议是 **UTF-8** 的 NDJSON：不显式设编码，PowerShell 的 [Console]::Out/In 会走宿主 OEM 代码页
# （Wine 下实测把「你好」写成乱码），于是带值动作里的非 ASCII 值会在夹具这一侧被改坏——
# 那是夹具的假红，不是产品的锅。设编码必须在取 $Out/$Err **之前**（取到的是当时那份 writer）。
[Console]::OutputEncoding = [System.Text.Encoding]::UTF8
[Console]::InputEncoding = [System.Text.Encoding]::UTF8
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
if ($Mode -eq 'usebus') { $params.capabilities = @('log.*','test.*','http.*') }
if ($Mode -eq 'badversion') { $params.protocolVersion = 'sidecar/v0' }
if ($Mode -eq 'nomoduleid') { $params.Remove('moduleId') }
# 接管声明（ADR-0019 §3 / #214）：声明提供并接管 pomodoro.state —— 提供方是别人，
# 于是校验钩子的第三个参数（supersedes）成为判定依据。
if ($Mode -eq 'supersede') {
    $params.provides = @('pomodoro.state')
    $params.supersedes = @('pomodoro.state')
}
Send-Frame @{ jsonrpc = '2.0'; id = 'init-1'; method = 'initialize'; params = $params }

$respLine = [Console]::In.ReadLine()
if ($null -eq $respLine) { exit 2 }        # 宿主拒绝后直接杀进程 —— 读到 EOF 是拒绝的常态

function Read-ReplyWire {
    $l = [Console]::In.ReadLine()
    Send-Frame @{ jsonrpc = '2.0'; method = 'event'; params = @{ topic = 'wire'; payload = @{ line = $l } } }
    return $l
}

# ---- API Bus E2E（#162）：usebus 模式主动调用宿主能力，结果经 event 转证 ----
if ($Mode -eq 'usebus') {
    Send-Frame @{ jsonrpc = '2.0'; id = 'bus-1'; method = 'log.write'; params = @{ level = 'info'; message = 'hello from fake' } }
    $r1 = Read-ReplyWire | ConvertFrom-Json
    $logOk = ($null -ne $r1.result) -and ($true -eq $r1.result.written)

    # 未声明 store.* → 宿主必须拒（capability_not_declared, 2001）
    Send-Frame @{ jsonrpc = '2.0'; id = 'bus-2'; method = 'store.get'; params = @{ key = 'k' } }
    $r2line = Read-ReplyWire
    $r2 = $r2line | ConvertFrom-Json
    $storeRejected = ($null -ne $r2.error) -and (2001 -eq $r2.error.code)

    Send-Frame @{ jsonrpc = '2.0'; method = 'event'; params = @{ topic = 'bus-proof'; payload = @{
        step = 'log'; ok = $logOk; raw = $r1line } } }
    # SSRF 卫兵（ADR-0023）：http.fetch 打环回 → 必须被 2003 拒
    Send-Frame @{ jsonrpc = '2.0'; id = 'bus-3'; method = 'http.fetch'; params = @{ url = 'http://127.0.0.1:9/x' } }
    $r3line = Read-ReplyWire
    $r3 = $r3line | ConvertFrom-Json
    $ssrfRejected = ($null -ne $r3.error) -and (2003 -eq $r3.error.code)

    Send-Frame @{ jsonrpc = '2.0'; method = 'event'; params = @{ topic = 'bus-proof'; payload = @{
        step = 'store'; rejected = $storeRejected } } }
    Send-Frame @{ jsonrpc = '2.0'; method = 'event'; params = @{ topic = 'bus-proof'; payload = @{
        step = 'ssrf'; rejected = $ssrfRejected } } }
}

# ---- 命令总线（#389 / ADR-0031 P2）：commands 模式握手后声明命令集 ----
if ($Mode -eq 'commands') {
    Send-Frame @{ jsonrpc = '2.0'; method = 'commands.declare'; params = @{ commands = @(
        @{ name = 'echo-cmd'; description = 'echo args back' }
        @{ name = 'fail-cmd'; description = 'always fails with 1500' }
    ) } }
}

# ---- 模块 UI 声明（#657 批 3）：ui 模式握手后发声明 + 一次状态包 ----
if ($Mode -eq 'ui') {
    # 声明按 **JSON** 传（宿主那条 YamlDotNet 管线原样吃下，JSON 是 YAML 1.2 的子集）。
    # 节点/令牌必须是宿主白名单内的写法——这里刻意用与真实模块（Vcode）同款的形态：
    # Box/Stack/Text/Button + bg.panel/card/body/small + @key 与 {path} 两种文本槽位。
    $decl = @'
{
  "schema": "sideui/v1",
  "id": "fake-module",
  "title": "@nativePanel.moduleUi",
  "category": "interactive",
  "body": {
    "type": "Box",
    "props": { "color": "bg.panel", "radius": "card", "margin": "0,0,0,2" },
    "children": [
      { "type": "Stack", "props": { "spacing": 4, "margin": 8, "align": "center" },
        "children": [
          { "type": "Text", "props": { "text": "{statusText}", "size": "small", "align": "center" } },
          { "type": "Button", "if": "{ready}", "props": { "label": "@common.open", "size": "body" },
            "events": { "click": "dsh.open" } },
          { "type": "TextBox", "events": { "submit": "dsh.ask" } },
          { "type": "Repeat", "repeat": { "source": "messages", "as": "m" },
            "children": [ { "type": "Text", "props": { "text": "{m.text}", "size": "small" } } ] }
        ] }
    ]
  }
}
'@
    Send-Frame @{ jsonrpc = '2.0'; method = 'ui.declare'; params = @{ json = $decl } }
    # 状态包：顶层键摊平后供 {path} 取值。布尔按 ADR-0018 的约定给**字符串** —— 宿主条件节点
    # 按 Ordinal 比 "true"，而 PowerShell 布尔转字符串是 "True"（大写 T，踩过）。
    # `messages` 是**结构化进度**（数组、每项一个对象）：声明用 Repeat 铺开它，
    # 而不是把每条消息压进一个字符串槽——这就是"数据归数据、视图归声明"。
    Send-Frame @{ jsonrpc = '2.0'; method = 'event'; params = @{ topic = 'state'; payload = @{
        statusText = 'fake ready'; ready = 'true'; failed = 'false'
        messages = @(
            @{ role = 'user'; text = '第一条' }
            @{ role = 'assistant'; text = '第二条' }
        ) } } }
}

# ---- 握手后的调用循环 ----
while ($true) {
    $line = [Console]::In.ReadLine()
    if ($null -eq $line) { exit 0 }
    $req = $line | ConvertFrom-Json

    switch ($Mode) {
        'ui' {
            # 回环证明（#657 批 3）：收到动作就经状态包把它回传 —— 卡片上的 {statusText} 随之变化，
            # 于是"点按钮 → 模块收到 → 状态回传 → 卡片重绘"整条可断言，而不是只看"没抛异常"。
            # 带值动作（#667）把收到的值一并回传：值形状是宿主定的中性 {"value": "…"}。
            # 无值动作宿主发的是 params=null，取值前必须判空（$null.value 在严格偏好下会炸）。
            Send-Frame @{ jsonrpc = '2.0'; id = $req.id; result = @{ pong = $true } }
            $val = ''
            if ($null -ne $req.params -and $null -ne $req.params.value) { $val = [string]$req.params.value }
            Send-Frame @{ jsonrpc = '2.0'; method = 'event'; params = @{ topic = 'state'; payload = @{
                statusText = "invoked: $($req.method) value=$val" } } }
        }
        'die-on-invoke' {
            # G6 的靶子：收到 invoke 后半路死亡，绝不应答 —— 宿主必须以 Exited 边界失败完成调用
            Send-Diag 'about to die on invoke'
            exit 3
        }
        'commands' {
            # 命令总线靶子（#389）：fail-cmd 回业务错误码 1500（Router 透传），其余回显参数
            if ($req.method -eq 'command.invoke' -and $req.params.name -eq 'fail-cmd') {
                Send-Frame @{ jsonrpc = '2.0'; id = $req.id; error = @{ code = 1500; message = 'command failed sample' } }
            } else {
                Send-Frame @{ jsonrpc = '2.0'; id = $req.id; result = @{ echoed = $req.params.args; name = $req.params.name } }
            }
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
