# SideDesk 模块 `tool` 挂载形态对接说明

**读者**：第三方模块作者（sidecar 二进制，任意语言）。
**目标**：把你的模块挂到宿主「工具」入口，用户点开就是你在 `sideui/v1` 里声明的那张面板。
**前提**：你的模块已经能跑通 `card` 或 `background`，或者你正准备从头写一个 sidecar 模块。

> 本文档只讲 `tool` 相关部分。完整模块协议（握手、能力授权、命令路由、`sideui/v1` 节点白名单）见仓内 `docs/plugins.md`「第三方模块（sidecar）」章。

---

## 一、`tool` 是什么

宿主提供四种挂载形态，`mounts` 数组多选：

| 值 | 宿主挂载点 | 激活时机 | 你要画什么 |
|---|---|---|---|
| `card` | 左侧卡片流的一枚模块卡 | 卡片首次渲染 | 卡片小界面（宽 ~300px） |
| `background` | 无 UI | 宿主启动即拉起 | 不画——只提供能力/命令 |
| **`tool`** | **设置 → 工具页「模块工具与悬浮窗」区，以及侧栏右键「工具」子菜单** | **用户首次点开工具面板** | **一张可调大小的独立窗口（默认 440×560）** |
| `overlay` | 桌面悬浮置顶小窗 | 用户首次点开悬浮窗 | 无边框浮动界面（默认 380×500） |

`tool` 与 `overlay` 的唯一区别是**宿主容器**：`tool` 是普通可调窗、`overlay` 是置顶无边框小窗。**协议完全一样**——同一份 `sideui/v1` 声明，同一套帧通道。你可以只声明 `tool`，也可以 `["tool", "overlay"]` 一起声明让用户自选。

### 与 `card` 的关键差别

- **卡片**在用户还没点开时就活着（面板一显示就懒激活），生命周期跟着侧栏面板；
- **工具**只在用户**主动点击**「打开工具面板」时才拉起 sidecar，关掉面板 sidecar 就撤（进程回收，声明与状态清空）。
- 因此 `tool` 更适合「重界面 + 偶尔用」的场景（配置器、编辑器、查询工具），`card` 更适合「轻界面 + 常驻看板」。

---

## 二、三步接入

### 步骤 1：改 `module.json`

```json
{
  "id": "your-module",
  "name": "Your Module",
  "nameI18n": { "zh-CN": "你的模块", "en": "Your Module" },
  "version": "1.0.0",
  "description": "一句话说清楚这个工具做什么",
  "descriptionI18n": { "zh-CN": "...", "en": "..." },
  "author": "You",
  "entry": "your-module.exe",
  "mounts": ["tool"],
  "capabilities": [],
  "provides": [],
  "supersedes": [],
  "icon": "icon.svg",
  "minHostVersion": "1.0.0",
  "apiVersion": 1
}
```

**必须**：
- `mounts` 数组包含字符串 `"tool"`（小写，ordinal 精确匹配）。
- `entry` 指向模块目录内的可执行文件（相对路径）。宿主按 `%LocalAppData%\SideDesk\modules\<id>\<entry>` 定位。

**可选**：
- 同时挂多个形态：`"mounts": ["card", "tool"]` 完全合法。宿主对每种形态独立激活（卡片跟卡片走、工具跟工具走），互不干扰。
- `icon` 建议给 `.svg`（宿主矢量渲染，随主题填色）。

### 步骤 2：握手 + 声明界面

进程被拉起后，**第一件事**是通过 stdout 发一帧 `initialize`（JSON-RPC 2.0，NDJSON 一行一帧，UTF-8）：

```json
{"jsonrpc":"2.0","id":"1","method":"initialize","params":{"protocolVersion":"sidecar/v1","moduleId":"your-module"}}
```

宿主校验通过后回：

```json
{"jsonrpc":"2.0","id":"1","result":{"protocolVersion":"sidecar/v1"}}
```

握手成功后，**立即**发一帧 `ui.declare` 通知（无 `id`），把界面声明塞进 `params.json`：

```json
{"jsonrpc":"2.0","method":"ui.declare","params":{"json":"{\n  \"root\": { ... sideui/v1 声明 ... }\n}"}}
```

**注意**：
- `params.json` 的值是**一段字符串**，字符串本身是 `sideui/v1` 的 JSON 文本（JSON 是 YAML 1.2 的子集，宿主那条 YamlDotNet 校验管线原样吃下）。你不必引 YAML 库。
- 旧字段 `params.yaml` 仍认，兼容已在跑的模块——新写的一律用 `json`。
- 每次 `ui.declare` **整集替换**：宿主用新声明重画整个面板，不合并。想改一个按钮也要发完整声明。

### 步骤 3：推数据 + 收动作

**推数据**：用 `event` 通知帧，`topic` 固定为 `"state"`，`payload` 是**顶层键即绑定词表**的对象：

```json
{"jsonrpc":"2.0","method":"event","params":{"topic":"state","payload":{"status":"就绪","items":[{"name":"A"},{"name":"B"}]}}}
```

声明里写 `{status}` / `{items.name}` 就能取到。**顶层键**由你定，宿主不替你造词、也不做嵌套解析。

**收动作**：用户在界面上点按钮/输文字/拖文件时，宿主发**请求帧**（有 `id`，等你回 `result`）：

```json
{"jsonrpc":"2.0","id":"42","method":"your.action.name","params":{"value":"用户在 TextBox 里输入的文本"}}
```

- `method` 就是你在声明里给按钮/输入框写的动作名。
- **无值动作**（`click` / `drop`）**不带 `params`**——不要写空 `params: {}`，宿主根本不发这个字段。
- **带值动作**（`TextBox` 的 `submit` / `input`、`Select` 的 `change`）带 `params.value`，值是字符串。业务字段名由你自己在模块侧解析（宿主不规定）。

你回一帧 result（可以是空对象）：

```json
{"jsonrpc":"2.0","id":"42","result":{}}
```

或者错误：

```json
{"jsonrpc":"2.0","id":"42","error":{"code":-32000,"message":"业务失败原因"}}
```

**每个请求都必须回**（成功或失败二选一）——不回宿主会一直挂着 pending 表；进程死亡时宿主会把所有 pending 以 `Exited` 完成，但那是崩溃路径，不是正常流程。

---

## 三、生命周期与单实例语义

宿主对 `tool` 挂载面的生命周期契约：

| 用户操作 | 宿主行为 |
|---|---|
| 首次点击「打开工具面板」 | 拉起 sidecar 进程 → 等 `initialize` → 收 `ui.declare` → 渲染窗口 |
| **面板已开，再次点击同一模块的工具入口** | **前置激活既有窗口，不新建、不重启进程** |
| 面板最小化后再次点击 | 还原 + 前置激活 |
| 关闭面板窗口 | 进程被杀（kill-on-close），运行时撤退，声明与状态清空 |
| 卸载模块 | 目录删除，授权记账抹除（重装不继承旧授权） |

**含义**：
- 你**不用**在模块侧做单实例锁——宿主保证同一模块同一形态最多一个面板。
- 你**不用**持久化"上次的界面状态"——每次开窗都是冷启动，从头声明。想跨会话记住东西走 `store.*` 能力族（另有文档）。
- 你**可以**在进程里做长时间任务（比如后台拉数据），但进程寿命 = 面板寿命，用户关窗即中止。真要常驻，请声明 `background` 形态（宿主启动即拉起，独立于任何 UI）。

---

## 四、`sideui/v1` 声明速览

完整节点白名单见 `docs/plugins.md`「模块 UI 白名单能力矩阵」。这里只给一个能跑的最小样例，覆盖工具面板常见结构：

```json
{
  "root": {
    "type": "Stack",
    "orientation": "Vertical",
    "spacing": 8,
    "children": [
      { "type": "Text", "text": "{title}", "style": "h2" },
      { "type": "Text", "text": "状态：{status}" },
      {
        "type": "Repeat",
        "source": "{items}",
        "template": {
          "type": "Box",
          "child": { "type": "Text", "text": "{name}" }
        }
      },
      {
        "type": "TextBox",
        "placeholder": "输入内容后回车",
        "submit": "your.submit"
      },
      {
        "type": "Button",
        "text": "刷新",
        "click": "your.refresh"
      }
    ]
  }
}
```

对应 state：

```json
{"title":"我的工具","status":"就绪","items":[{"name":"甲"},{"name":"乙"}]}
```

对应动作请求（宿主发给模块）：

```json
{"jsonrpc":"2.0","id":"7","method":"your.submit","params":{"value":"用户输入的文字"}}
{"jsonrpc":"2.0","id":"8","method":"your.refresh"}
```

**校验规则**：不合规的声明宿主会**拒绝渲染 + 日志点名**（不静默回退到空界面）。日志在宿主 `RuntimeLog` 分类 `Modules` 下，前缀 `[moduleUi]`。

---

## 五、最小可运行样例（Node.js）

一个能挂 `tool` 的完整 sidecar，60 行：

```javascript
#!/usr/bin/env node
// your-module.exe（或 node your-module.js 打包成 exe）
const readline = require('readline');

const rl = readline.createInterface({ input: process.stdin });
const send = (obj) => process.stdout.write(JSON.stringify(obj) + '\n');

let counter = 0;

rl.on('line', (line) => {
  let frame;
  try { frame = JSON.parse(line); } catch { return; }

  // 1. 握手（模块先发；宿主回应带同 id 的 result）
  if (frame.method === 'initialize' && frame.id) {
    // 宿主不会主动发 initialize；这是模块 → 宿主的第一帧
    // 这里只是防御性分支，正常不会走到
    return;
  }

  // 2. 处理宿主下发的动作请求
  if (frame.id && frame.method) {
    if (frame.method === 'your.refresh') {
      counter++;
      pushState();
      send({ jsonrpc: '2.0', id: frame.id, result: {} });
    } else if (frame.method === 'your.submit') {
      const value = frame.params?.value ?? '';
      console.error(`[your-module] 收到提交：${value}`); // stderr 供诊断
      send({ jsonrpc: '2.0', id: frame.id, result: {} });
    } else {
      send({ jsonrpc: '2.0', id: frame.id, error: { code: -32601, message: `未知方法 ${frame.method}` } });
    }
    return;
  }

  // 3. 宿主对 initialize 的 result 回复
  if (frame.id && frame.result?.protocolVersion === 'sidecar/v1') {
    declareUi();
    pushState();
  }
});

// 模块启动第一件事：发 initialize
send({
  jsonrpc: '2.0', id: '1', method: 'initialize',
  params: { protocolVersion: 'sidecar/v1', moduleId: 'your-module' }
});

function declareUi() {
  const decl = {
    root: {
      type: 'Stack', orientation: 'Vertical', spacing: 8,
      children: [
        { type: 'Text', text: '{title}', style: 'h2' },
        { type: 'Text', text: '计数器：{counter}' },
        { type: 'Button', text: '+1', click: 'your.refresh' },
        { type: 'TextBox', placeholder: '输入并回车', submit: 'your.submit' }
      ]
    }
  };
  send({ jsonrpc: '2.0', method: 'ui.declare', params: { json: JSON.stringify(decl) } });
}

function pushState() {
  send({
    jsonrpc: '2.0', method: 'event',
    params: { topic: 'state', payload: { title: '我的工具', counter: String(counter) } }
  });
}
```

**打包**：`your-module.js` 用 `pkg` / `nexe` 打成 `your-module.exe`，与 `module.json` 一起 zip 到 `%LocalAppData%\SideDesk\modules\your-module\`。

**参考实现**：Rust 版看 [Vcode](https://github.com/MrKop-git/Vcode)（`ui.rs` 是声明载荷、`protocol.rs` 是帧通道、Vcode 仓 tools 目录下的 `e2e-protocol.py` 是扮演宿主的协议驱动，可以脱离 SideDesk 单跑测试）。

---

## 六、常见错误与调试

| 症状 | 大概率原因 | 排查 |
|---|---|---|
| 工具页看不到你的模块 | `mounts` 里没写 `"tool"`，或大小写不对 | 必须是 ordinal 精确匹配的小写 `"tool"` |
| 点了「打开工具面板」窗口空白 + 一直转 | sidecar 没起，或起了但没在 5 秒内发 `initialize` | 看宿主日志（`RuntimeLog` 分类 `Modules`）；stderr 末尾 16 行会附在异常里 |
| 窗口显示「等待声明」永久不变 | 握手成功了但没发 `ui.declare`，或声明不合规被拒 | 日志找 `[moduleUi]` 前缀的拒绝原因（节点/令牌不在白名单） |
| 按钮点了没反应 | 宿主发的动作请求你没回 result | 每个带 `id` 的请求必须回一帧 result 或 error，缺一不可 |
| 声明改了但界面没更新 | `ui.declare` 是**通知帧**，不能带 `id`；带了宿主当请求处理，你不等 result 就死锁 | 通知帧严格无 `id`，只有 `jsonrpc` / `method` / `params` 三键 |
| `{status}` 显示成字面量 | state 里没这个顶层键，或值是 `null` | 顶层键必须存在且非空；数字要转字符串（`Text` 只吃 string） |
| 关掉面板再打开，之前推的 state 丢了 | 关窗即杀进程，运行时撤退——这是设计不是 bug | 每次开窗从头 `ui.declare` + 推 state；想跨会话持久化走 `store.*` 能力 |
| 宿主日志报"能力被拒" | `capabilities` 没声明用到的能力族，或用户没授权 | 缺省授权是 `undecided` = 恒拒（fail-closed）；能力清单见 ADR-0019 |

**协议驱动测试**：不想起宿主手动点，可以用 Vcode 仓 tools 目录下的 `e2e-protocol.py` 当假宿主，把 sidecar 拉起来喂帧看回复。

**宿主日志位置**：`%LocalAppData%\SideDesk\logs\`（滚动文件），过滤 `Modules` 分类。

---

## 七、能力授权（tool 相关的最小子集）

`tool` 挂载本身**不需要**任何能力——你只是在宿主窗口里画界面。但如果你在 sidecar 里想：

- **读写持久数据**：`capabilities: ["store"]`
- **发 HTTP 请求出网**：`capabilities: ["http"]`
- **调宿主命令总线**：`capabilities: ["commands"]`
- **读剪贴板 / 通知 / 文件系统**：见 `docs/plugins.md` 能力族清单

能力是**运行期逐次校验**（不是安装期一次性放行），首次调用时宿主会弹授权对话框；用户拒绝后该能力对你**永久拒绝**直到卸载重装。设计时请假设**能力可能被拒**，给降级路径。

---

## 八、变更历史与相关 issue

- **#708**：`mounts` 字段引入，`tool` / `overlay` 挂载形态落地。
- **ADR-0017**：`sideui/v1` 节点与令牌白名单。
- **ADR-0018**：Sidecar 协议（NDJSON / JSON-RPC 2.0 / 硬规则三条）。
- **ADR-0019**：能力授权模型（fail-closed，运行期逐次校验）。
- **#667**：带值动作（`TextBox` `submit`/`input`、`Select` `change`）参数形状。

问题反馈：宿主仓 GitHub Issues（`gozhhu/sidedesk-win`），标签 `area/modules`。

---

## 附录 A：帧通道速查

**方向**：模块 → 宿主

| 帧类型 | 形状 | 用途 |
|---|---|---|
| 请求 | `{jsonrpc, id, method, params?}` | 只有 `initialize` 一个（模块侧唯一请求） |
| 通知 | `{jsonrpc, method, params}` | `ui.declare` / `event` |
| 响应 | `{jsonrpc, id, result}` 或 `{jsonrpc, id, error}` | 回复宿主下发的动作请求 |

**方向**：宿主 → 模块

| 帧类型 | 形状 | 用途 |
|---|---|---|
| 响应 | `{jsonrpc, id, result}` | 回复 `initialize` |
| 请求 | `{jsonrpc, id, method, params?}` | 用户在界面上触发的动作（`method` = 你在声明里给的动作名） |

**编码**：UTF-8，NDJSON（每帧一行，`\n` 分隔，行内不能有裸换行）。
**stderr**：仅供诊断（宿主保留末尾 16 行附在崩溃报告里），不参与协议。

## 附录 B：一个完整的会话轨迹

```
→ {"jsonrpc":"2.0","id":"1","method":"initialize","params":{"protocolVersion":"sidecar/v1","moduleId":"your-module"}}
← {"jsonrpc":"2.0","id":"1","result":{"protocolVersion":"sidecar/v1"}}
→ {"jsonrpc":"2.0","method":"ui.declare","params":{"json":"{\"root\":{...}}"}}
→ {"jsonrpc":"2.0","method":"event","params":{"topic":"state","payload":{"title":"我的工具","counter":"0"}}}
  ... 用户点「+1」按钮 ...
← {"jsonrpc":"2.0","id":"42","method":"your.refresh"}
→ {"jsonrpc":"2.0","method":"event","params":{"topic":"state","payload":{"title":"我的工具","counter":"1"}}}
→ {"jsonrpc":"2.0","id":"42","result":{}}
  ... 用户在 TextBox 输入 "hello" 回车 ...
← {"jsonrpc":"2.0","id":"43","method":"your.submit","params":{"value":"hello"}}
→ {"jsonrpc":"2.0","id":"43","result":{}}
  ... 用户关闭面板窗口 ...
  [宿主杀进程]
```

`→` = 模块发给宿主（写 stdout）；`←` = 宿主发给模块（读 stdin）。
