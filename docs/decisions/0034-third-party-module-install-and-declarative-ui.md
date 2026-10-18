# ADR-0034：第三方模块安装链路与模块声明式 UI 通道

- 日期：2026-10-12
- 状态：**批 1、批 2 已落地**——批 1：第三方模块本地 zip 导入/卸载 + 清单扫描 + 卸载清账；
  批 2：模块 UI 声明通道打通到渲染——`ui.declare` → 白名单校验（`UiCardHost.LoadFromText`）→
  模块卡承载（`ModuleUiRuntime` 运行器 + `ModuleUiCardBuilder`/`ModuleUiSource` + `PanelType.ModuleUi`）。
  Vcode（Rust 模块）接入见批 3
- 关联：issue #657；ADR-0018（模块 Sidecar 运行时）、ADR-0019（能力白名单与安装期授权——本 ADR **兑现其 §6「第三方模块的安装路径尚未建立」**）、ADR-0017（声明式 UI：节点/令牌白名单 + 校验先于渲染）、ADR-0020（契约单一事实源）、ADR-0027（运行时池）
- 取代关系：无

## 背景

可插拔模块（ADR-0018/0026/0027）此前**只能随包**：宿主只从 `bin/modules/<id>/` 认随包产物，
`ModuleAuthorizationWindow` 自己标注「第三方模块的安装路径尚未建立（ADR-0019 §6）」。两处因此受阻：

1. 用**独立仓库**交付的模块（如 Vcode：Rust 写的 DSH 模块）没有安装/卸载/清单链路，只能手工拷 exe；
   授权窗的数据源写死为契约生成常量，够不着它们。
2. 模块跑起来后**UI 无处安放**——模块协议（ADR-0018）只有数据（invoke/event），没有 UI 通道。
   宿主每加一个模块就要在 `NativeModePanel` 手写一张卡片（`DshModuleService`/`DshSource`/`dsh.yaml`
   那一套），与「可插拔」背道而驰。

## 决策

### 1. 模块包与落点：清单 + 安全解压 + 固定目录

- 包为 zip，根（或单层子目录）含 `module.json`：`id`/`name`/`nameI18n`/`version`/`description`/`author`/
  `entry`（相对路径可执行文件）/`capabilities`/`provides`/`supersedes`/`icon`/`minHostVersion`/`apiVersion`。
- 落点 `%LocalAppData%\SideDesk\modules\<id>\`。**不设第二份安全判据**：解压走
  `PluginInstallPipeline.SafeExtractZip`（zip slip / zip bomb 防护）与 `PeekManifestText`（取最浅清单），
  与插件安装共用同一份实现——判据漂移都是从「第二份实现」开始的（ADR-0019 §5）。
- **导入只做形态校验**（清单可解析、id 合法、entry 存在）；**能力授权不在导入处做**（见 §2）。

### 2. 授权沿用 ADR-0019 的「安装期第一时刻」

导入落盘 ≠ 授权。第三方模块在 `ModuleAuthorizationStore` 里缺省 `undecided` = 运行时恒拒（fail-closed）；
授权决定仍由安装期授权 UI 落。**卸载即清账**（`ModuleAuthorizationStore.Remove`：授权决定 + 接管确认 +
HTTP 域授权一并抹除）——否则同名模块重装会继承前一个的授权，「安装期授权」形同虚设。
（与插件「卸载保留数据」的语义**有意不同**：数据是用户的，授权是给某一份代码的。）

### 3. UI 走**声明**，不走数据总线

模块经通知帧 `ui.declare`（`params.yaml` = `sideui/v1` 声明文本）下发**布局声明**：

- 与仓内卡片**同一份协议、同一份节点/令牌白名单**；宿主 UI 层经 `UiCardHost.LoadFromText` 校验后
  `BuildDocument` 渲染。外部声明是**不可信输入**，不绕开白名单；不合规**拒绝 + 点名日志**，不静默回退。
- **数据仍走既有 `state` 事件投影**，由通用状态包供给 `{path}` 绑定。UI 通道传声明（可缓存、可校验），
  不传每帧数据——把 ADR-0018 的数据总线改造成 UI 总线，会把「一次性声明校验」变成「每帧校验 + 缓存 + 换肤重校验」。

**为什么不选「插件包 + 静态卡片文件」**：那条路要求宿主再长出一个声明来源，且静态 YAML 表达不了随状态变化的 UI
（ADR-0017 有意限制条件只允许布尔路径、禁止比较运算）；而模块本就跑在进程边界上，「声明经协议下发」与既有架构同源。

### 4. 服务层只透传文本（方向纪律）

`ModuleSidecarHost` 的 `ui.declare` 处理**只把声明文本转交订阅者**，不做校验也不碰 `UI/Yaml`——
服务层反向依赖 UI 会被方向门禁拒（`check-domain-direction`）。校验与渲染都在 UI 层，
这条边界让「模块协议」保持为一层纯数据。

## 后果

**利好**
- 兑现 ADR-0019 §6 的挂账：第三方模块有了与插件同构的安装/卸载/清单链路，且**判据不分叉**。
- 模块不再需要宿主为它手写卡片——`ui.declare` + 白名单校验复用 ADR-0017 的既有渲染器。
- 卸载清账堵住「重装继承旧授权」这条路。

**代价与边界**
1. `ui.declare` 让声明从「随包静态」变成「运行期下发」：校验要能在运行期做（已具备），
   但**声明的可信度按不可信输入对待**，白名单不能有任何豁免。
2. 安装的是**可执行文件**：导入前的用户确认是唯一的信任闸门（v1 无签名校验），
   清单里的能力声明只是**展示**，真正的拒绝在运行时授权。
3. 批 2 之前，「装上了」与「界面上看得见」之间仍有缺口——模块跑得起来但没有承载卡。

## 未决 / 延后

- ~~批 2~~：模块卡承载（`PanelType.ModuleUi` + 通用状态包 + 选中模块 + 声明/事件/生命周期的宿主侧聚合）——已落地。
- ~~批 3~~：Vcode（Rust 模块）接入与联调——已落地：真 zip 的清单/产物/声明载荷三处对拍 + 本仓 `ModuleUiChainTests` 走通
  「装上→声明→渲染成卡→动作回环→卸载」；模块作者的交付与自测清单见 `docs/plugins.md`。
- **模块市场**：后端（`sidedesk-admin-backend`，与既有 `plugin-market` 同构）与管理端（`sidedesk-admin-frontend`）
  另议；v1 只做本地 zip 导入。
- **签名/完整性**：v1 无签名校验，`sha256` 只在市场通道（插件侧已有）预留。
- **模块 SDK 形状**：ADR-0018/0019 的遗留项，仍留待后续定型。
