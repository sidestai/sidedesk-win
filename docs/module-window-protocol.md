# SideDesk 模块窗口激活协议（`ui.*` 帧族）

**读者**：第三方模块作者（sidecar 二进制，任意语言）。
**目标**：定义「宿主如何打开一个已加载模块的窗口」以及「模块如何主动请求开/关自己的窗口」的帧协议，含单实例与深度链接语义。
**前提**：你的模块已声明 `mounts` 含 `tool` 或 `overlay`，sidecar 握手（`initialize`）已通过。基础对接见 `docs/plugins.md`（模块协议与声明式 UI 全节）。

> 本协议是 `sidecar/v1` 的扩展帧族，全部走同一条 NDJSON/JSON-RPC 2.0 通道（stdin/stdout，UTF-8，一行一帧）。
> 未实现本协议的模块仍可按旧方式工作（宿主开窗后只收 `ui.declare`，不发生命周期帧）——**向后兼容，不强制升级**。

---

## 一、帧族总览

| 帧 | 方向 | 类型 | 用途 |
|---|---|---|---|
| `ui.declare` | 模块 → 宿主 | 通知（无 `id`） | 声明/更新 sideui/v1 界面（**已有**，见 `docs/plugins.md`） |
| `ui.lifecycle` | 宿主 → 模块 | 通知（无 `id`） | 窗口生命周期事件：opened / focused / closed / hidden |
| `ui.open` | 模块 → 宿主 | 请求（有 `id`） | 模块请求宿主打开或聚焦自己的窗口 |
| `ui.close` | 模块 → 宿主 | 请求（有 `id`） | 模块请求宿主关闭自己的窗口 |

**硬规则**（与 ADR-0018 §6 同口径）：
1. 每个 `ui.open` / `ui.close` 请求恰好产出一个终态：`result` 或 `error`，没有第三种。
2. 宿主维护 pending 表；sidecar 进程死亡时所有在飞请求以边界失败完成。
3. `ui.lifecycle` 是通知，模块**不得**回包（回了会被当残缺帧丢弃）。

---

## 二、宿主 → 模块：`ui.lifecycle`

窗口每次状态变化，宿主发一帧通知。模块用它感知「我被打开了 / 被聚焦了 / 被关了」，据此决定是否刷新数据、暂停后台轮询、保存草稿等。

### 帧形状

```json
{"jsonrpc":"2.0","method":"ui.lifecycle","params":{
  "surface": "tool",
  "event": "opened",
  "activation": { "page": "settings", "id": "42" }
}}
```

| 字段 | 类型 | 说明 |
|---|---|---|
| `params.surface` | string | 挂载面：`"tool"` 或 `"overlay"`（与 `mounts` 声明值一致） |
| `params.event` | string | 生命周期事件，见下表 |
| `params.activation` | object? | **仅 `opened`/`focused` 时可能出现**：深度链接载荷（谁、为什么打开我）。模块自定义键值，宿主原样透传。缺省 = 用户从工具页/侧栏菜单普通点开，无附加上下文 |

### `event` 取值

| 值 | 触发时机 | 模块该做什么 |
|---|---|---|
| `opened` | 窗口**首次创建**并 Show（此前不存在） | 初始化界面数据；若有 `activation` 按深度链接跳转 |
| `focused` | 窗口**已存在**，被再次激活（用户点任务栏/宿主单实例聚焦/`ui.open` 命中已有窗口） | 刷新易变数据；若有 `activation` 按深度链接跳转；**不要**重建整个界面 |
| `hidden` | 窗口被最小化或失去前台（可选实现，宿主可选择不发） | 暂停高频轮询/动画 |
| `closed` | 窗口关闭（用户点 ✕ / `ui.close` / 宿主撤退运行时） | 保存草稿；停止后台任务；**sidecar 进程随后会被回收**（工具形态关窗即撤） |

### 时序示例（用户点开工具面板）

```
宿主                                模块
 │                                   │
 │  （进程已起，握手已过）             │
 │                                   │
 │ ──── ui.lifecycle opened ───────► │  窗口首次创建
 │                                   │  模块准备数据
 │ ◄─── ui.declare (sideui/v1) ───── │  声明界面
 │                                   │
 │  （用户交互，action 下发）          │
 │ ──── command.invoke / action ───► │
 │ ◄─── event(state, {...}) ──────── │  推状态
 │                                   │
 │  （用户再次点击同一工具入口）        │
 │ ──── ui.lifecycle focused ──────► │  单实例：聚焦已有窗口
 │                                   │  模块刷新数据（不重建）
 │                                   │
 │  （用户关窗）                      │
 │ ──── ui.lifecycle closed ───────► │  模块保存草稿
 │                                   │  （sidecar 随后被回收）
```

---

## 三、模块 → 宿主：`ui.open`

模块主动请求宿主打开自己的窗口。典型场景：
- `background` 形态的模块检测到需要用户介入（如下载完成需确认），主动弹出工具面板；
- 模块内部逻辑跳转到某子页面，希望宿主把窗口带到前台并传深度链接；
- 卡片上的按钮触发「在完整工具面板中打开」。

### 帧形状

```json
{"jsonrpc":"2.0","id":"u1","method":"ui.open","params":{
  "surface": "tool",
  "activation": { "page": "detail", "id": "42" }
}}
```

| 字段 | 类型 | 必填 | 说明 |
|---|---|---|---|
| `params.surface` | string | 否 | `"tool"` 或 `"overlay"`。缺省 = `mounts` 数组里**第一个**可承载窗口的形态（数组顺序即优先级）。两者都没声明 = `4201`（见下方错误表） |
| `params.activation` | object? | 否 | 深度链接载荷，宿主原样透传进 `ui.lifecycle` 的 `activation`。模块自定义键值 |

### 宿主回复

**成功**（窗口已创建或已聚焦）：

```json
{"jsonrpc":"2.0","id":"u1","result":{
  "focused": false,
  "surface": "tool"
}}
```

| 字段 | 说明 |
|---|---|
| `result.focused` | `true` = 命中已有窗口，执行了聚焦/恢复（模块会先收到 `ui.lifecycle focused`）；`false` = 新建了窗口（模块会先收到 `ui.lifecycle opened`） |
| `result.surface` | 实际打开的挂载面（可能被宿主纠正，如模块请求 `overlay` 但未声明该形态则回落 `tool`） |

**失败**：

```json
{"jsonrpc":"2.0","id":"u1","error":{
  "code": 4201,
  "message": "模块未声明 tool 或 overlay 挂载形态"
}}
```

| 错误码 | 含义 | 可重试 |
|---|---|---|
| `4201` | 模块 `mounts` 不含任何 UI 形态（纯 background/card 模块请求开窗） | 否（声明问题，改 module.json） |
| `4202` | 请求的 `surface` 未在 `mounts` 中声明（如只要了 tool 却请求 overlay） | 否 |
| `4203` | 宿主窗口创建失败（UI 线程异常等） | 是（瞬态） |
| `-32602` | params 形态非法（surface 不是字符串等） | 否 |

### 单实例语义（宿主侧实现，模块只需知道行为）

宿主维护**静态窗口注册表**，键 = `surfaceKey`（`"tool:" + moduleId` / `"overlay:" + moduleId`）：

1. `ui.open` 到达 → 查注册表；
2. **命中且窗口 IsLoaded** → `Activate()` + `WindowState=Normal`（若最小化）→ 发 `ui.lifecycle focused`（带本次 `activation`）→ 回 `{focused:true}`；
3. **命中但窗口已关闭**（注册表残留）→ 摘除旧条目，走新建；
4. **未命中** → 创建 `ModuleToolWindow`/`ModuleOverlayWindow`，注册进表，Show → 发 `ui.lifecycle opened`（带 `activation`）→ 回 `{focused:false}`；
5. 窗口 `Closed` 事件 → 从注册表摘除 + 发 `ui.lifecycle closed` + 撤退运行时（`ModuleUiRuntime.Retreat`）。

**因此模块不会收到两次 `opened`**——同一挂载面同时至多一个窗口。重复 `ui.open` 只会得到 `focused`。

---

## 四、模块 → 宿主：`ui.close`

模块请求宿主关闭自己的窗口（如任务完成、用户在模块内点了「关闭面板」按钮）。

### 帧形状

```json
{"jsonrpc":"2.0","id":"u2","method":"ui.close","params":{"surface":"tool"}}
```

| 字段 | 类型 | 必填 | 说明 |
|---|---|---|---|
| `params.surface` | string | 否 | 缺省同 `ui.open` 规则 |

### 宿主回复

```json
{"jsonrpc":"2.0","id":"u2","result":{"closed":true,"surface":"tool"}}
```

| 字段 | 说明 |
|---|---|
| `result.closed` | `true` = 窗口存在并已关闭（模块会收到 `ui.lifecycle closed`）；`false` = 窗口本就不存在（幂等，不算错） |

错误码同 `ui.open`（4201/4202/-32602）。**注意**：`ui.close` 触发的是正常关窗流程——工具形态下 sidecar 会被撤退回收。模块若想「关窗但保活」，不应使用本帧（当前协议不支持后台驻留的工具模块；有需求请开 issue 讨论）。

---

## 五、深度链接（`activation`）约定

`activation` 是**模块自定义**的 JSON 对象，宿主不解析、不校验、原样透传。用途：

- 宿主侧入口（卡片按钮、侧栏菜单、通知点击）带上上下文 → 模块收到 `ui.lifecycle opened/focused` 里的 `activation` → 跳到对应子页面；
- 模块自己调 `ui.open` 带 `activation` → 宿主透传回 `ui.lifecycle` → 模块据以渲染（适合「从卡片放大到工具面板」时携带当前选中项）。

**建议键名**（非强制，模块自定）：

| 键 | 类型 | 语义 |
|---|---|---|
| `page` / `view` | string | 目标子页面标识 |
| `id` | string | 目标实体 id |
| `query` | string | 预填搜索词 |
| `source` | string | 触发来源（`"card"` / `"notification"` / `"menu"` / `"self"`），供模块埋点 |

**大小限制**：宿主对 `activation` 序列化后 ≤ 8 KB；超限截断并记日志（不报错，避免模块因埋点字段过多而开窗失败）。

---

## 六、与既有帧的关系（不重复造轮子）

| 既有机制 | 本协议是否替代 | 说明 |
|---|---|---|
| `ui.declare` | 否，共存 | 声明界面布局；`ui.lifecycle` 只管窗口生命周期，不管内容 |
| `event(state, payload)` | 否，共存 | 推数据驱动重绘；窗口开/关不是 state，走 lifecycle |
| `command.invoke` | 否，共存 | 横向命令路由（ADR-0031）；`ui.open/close` 是模块对宿主窗口系统的纵向请求，不进命令总线 |
| ApiBus 能力调用 | 否，共存 | `ui.open/close` 是**宿主内置帧**，不占能力注册表条目，无需 `capabilities` 声明即可用 |

**模块不需要在 `module.json` 的 `capabilities` 里声明任何东西就能使用 `ui.open/close`**——它们属于挂载形态的固有权利（你声明了 `tool`，自然有权请求打开它）。

---

## 七、最小实现清单（模块侧）

按优先级排序，**第 1 条是必须的，其余可选**：

1. **处理 `ui.lifecycle`**：至少识别 `opened` / `closed`。收到 `opened` 时若尚未发过 `ui.declare`，立即补发（宿主开窗后若等不到声明会停在「等待声明」降级态）。收到 `closed` 时保存状态、停后台任务。
2. **处理 `focused` + `activation`**：实现深度链接跳转（无 `activation` 时仅刷新数据）。
3. **主动 `ui.open`**：background 模块需要用户介入时弹窗。
4. **主动 `ui.close`**：任务完成后自动关窗。
5. **处理 `hidden`**：暂停高频轮询（宿主可能不发此事件，不要依赖它做正确性保障）。

### 伪代码骨架（语言无关）

```
on_frame(frame):
  if frame.method == "ui.lifecycle":
    match frame.params.event:
      "opened":
        if not declared: send_ui_declare(default_layout)
        if frame.params.activation: navigate_to(activation)
        start_data_refresh()
      "focused":
        if frame.params.activation: navigate_to(activation)
        else: refresh_volatile_data()
      "closed":
        save_draft()
        stop_background_tasks()
      "hidden":
        pause_polling()

  # 响应宿主的 ui.open 结果（如果你主动调了 ui.open）
  if frame.id == my_pending_open_id:
    if frame.result.focused: log("窗口已存在，被聚焦")
    else: log("新窗口已创建")

# 主动开窗（如 background 模块检测到需用户确认）
send_request("ui.open", { surface: "tool", activation: { page: "confirm", id: task_id } })
```

---

## 八、宿主侧实现要点（给宿主开发者，模块作者可跳过）

1. **窗口注册表**：`Windows/ModuleSurfaceWindows.cs` 加静态 `Dictionary<string, WeakReference<Window>>`，键 = surfaceKey。`ModuleToolWindow`/`ModuleOverlayWindow` 构造时注册，`Closed` 时摘除。
2. **单实例入口**：`ToolsSettingsPage` 的 `OpenModuleTool` 回调改为先查注册表——命中则 `Activate()`，未命中才 `new`。`ui.open` 帧处理复用同一入口。
3. **lifecycle 发送点**：
   - `opened`：窗口 `ContentRendered` 后（确保声明有机会先到）；
   - `focused`：注册表命中并 Activate 后；
   - `closed`：窗口 `Closed` 事件里，在 `ModuleUiRuntime.Retreat` **之前**发（之后 sidecar 就没了）；
   - `hidden`：`StateChanged` → Minimized，或 `Deactivated`（可选，一期可不发）。
4. **`ui.open/close` 帧路由**：`ModuleSidecarHost.OnRequestAsync` 的 Ready 分支里，在 ApiBus 之前拦截 `ui.*` method（它们是宿主内置帧，不走能力授权）。
5. **activation 透传**：宿主侧入口（卡片按钮、通知点击）构造 `activation` 对象 → 传给开窗入口 → 存进窗口实例 → `opened/focused` 帧带上。
6. **线程**：`ui.lifecycle` 从 UI 线程发（窗口事件天然在 UI 线程）；`WriteFrameAsync` 已有 stdin 锁，跨线程安全。
7. **向后兼容**：模块未实现本协议时，`ui.lifecycle` 发了也没人处理（通知帧无回复，不产生 pending）；`ui.open/close` 模块不会发。旧模块零影响。

---

## 八·补、实现备注（宿主侧，与正文的两处有意偏离）

落地时（#774）有两处偏离上面正文，都是为了避免"协议正确但用起来有坑"，此处显式记下：

| 偏离 | 正文写的是 | 实现取的是 | 为什么 |
|---|---|---|---|
| `ui.close` 不带 `surface` | 按与 `ui.open` 相同的缺省规则解析 | **恰好一个存活窗口时关它**；两个都在/都不在时才走缺省规则 | 模块只声明了 `overlay` 却按缺省解析成 `tool` 时，会回 `closed:false` 而它自己的窗口还开着——幂等语义没错，但用户看到的是"关不掉" |
| `opened` 的发送时机 | 窗口 `ContentRendered` 之后 | `Show()` 之后**立即** | `ContentRendered` 晚于本帧的 `result`，模块会先拿到 result 再拿到 opened，无从判断窗口是否真建起来了。立即发保证「先 opened，后 result」 |

另一处**判据边界**（不是偏离）：正文 §三 的缺省规则原文末尾有「只声明 card 则回 `tool`」，与 §三 错误表的
「纯 card 模块请求开窗 = `4201`」自相矛盾。实现按**错误表**——回 `"tool"` 会造出一个模块没声明过的窗口，
比明确拒绝更糟。正文已同步删去那半句。

## 九、版本与变更

| 日期 | 变更 | 关联 |
|---|---|---|
| 2026-10-18 | 初版：定义 `ui.lifecycle` / `ui.open` / `ui.close` 三帧 + 单实例注册表 + activation 深度链接 | #708 后续（工具挂载形态的窗口激活协议） |

本协议随 `sidecar/v1` 演进。若未来引入 `sidecar/v2`，`ui.*` 帧族保持兼容（只增字段不改语义）。
