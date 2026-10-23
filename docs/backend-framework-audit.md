# 后端框架化候选清单（体检）

**口径**：微屏的业务**留在微屏自己的后端**，但用**微屏自己的后端框架**封装——不是把它们搬成外部模块。
判据不是"技术上能不能搬"，而是**"它该不该按后端框架的契约组织"**：高内聚低耦合、单一职责、
数据程序分离、公共基建。

本文是一次**静态体检**的产物：给出可测的信号、逐个能力的现状与建议批次。**不是承诺**——
每个候选真要动手前，还得先按 `docs/workflow.md` 开 issue 走流程。

## 体检口径（可测信号，不是印象）

| 信号 | 含义 | 实测（`src/SideDesk/Services/`，2026-10-13） |
|---|---|---|
| **UI 依赖** | 服务里 `using System.Windows` —— **数据程序分离的反面** | **45 / 116** 个文件 |
| **外部依赖** | 网络 / 内嵌浏览器 / 系统监听 / 本地库 | `HttpClient` 31 · `WebView2` 16 · `HttpListener` 8 · `Sqlite` 6 · `WebSocket` 2 |
| **体量** | >600 行的服务（职责可能不止一个） | 12 个，`LocalDbService` 1539 行居首 |
| **可替换性** | 背后的供应商/引擎会不会换 | 逐条判断，见候选表 |

## 反面清单：这些**不该**被后端框架收编

45 个"UI 依赖"里有相当一部分**本身就是前端框架的部件**——把它们挪进后端是方向反了：

`ThemeManager` · `DialogService` · `ScreenGeometry` · `UiWarmup` · `MarkdownFlowRenderer`（含 Images/Tables）·
`MathFlowRenderer` · `MermaidRenderEngine` · `FlowDocumentMarkdownWriter` · `HtmlThemeTokens` · `PluginTheme` ·
`PluginIcons` · `WindowLogger` · `DetailsBlock` · `TodoCheckBox` · `GlobalHotkeyService` · `ScreenGeometry`

它们**就是**渲染/主题/窗口那一层。体检的意义恰在于把这两类分开：**UI 基建留在前端，业务的那部分被后端框架收编。**

## 候选表

批次是我按"边界是否清楚 × 外部依赖多重 × 崩了代价多大"排的，**不是**按体量排。

| # | 能力 | 现状与信号 | 为什么是候选 | 建议批次 |
|---|---|---|---|---|
| 1 | **内置 HTTP 面 / 浏览器扩展桥** | `HttpServerService`(611) · `BrowserExtensionService` · `WsProtocol` · `WsConnection`；**8 处 `HttpListener`** | 边界最清楚（就一个协议面）。**且它同时是已知病 #662 的解法方向**（Wine 下 `httpapi` 是空桩，整档 CI 因此红）——框架化与治病是同一件事 | **第一批** |
| 2 | **数据采集** | `DataPollingService` 5 分片（689+726+…）· `CdpPageFetcher` · `CdpBrowserService`(893) · `CdpSvgRasterizer`；分片里**有 UI 依赖** | 外部依赖最重（内嵌浏览器 + 网络），也是"崩了会带走宿主"的最强候选。已有 **数据源抽象**（`IUiDataSource`）是现成的契约起点 | **第一批** |
| 3 | **云同步 / 云盘** | `CloudSyncService` 5 分片（652+569+562+…）· `CloudDriveService` · `CloudSpaceService`；网络 + 本地库双依赖 | payload/rows/structure 已经分了片——**契约面天然存在**，是"按契约收口"的好样板 | 第二批 |
| 4 | **AI 助手 / 工具** | `AIToolService`(747) · `AIConfigService` · `McpToolRegistryService`；已有 `IAiAssistantModeProvider` 接缝 | 引擎这一层**已经接缝化了**（Vcode 就是按它做的外部引擎）。剩下的是把工具/配置也收到同一契约后 | 第二批 |
| 5 | **语音** | `Voice/*` · `MobileVoiceService`；引擎工厂（Whisper/SAPI）已存在 | 外部引擎 + 设备依赖重，且已有工厂抽象 | 第三批 |
| 6 | **市场** | `Market/*` · `DataTemplateMarketBridge` | 网络依赖清楚，但它是"可选件"，优先级低于上面几条 | 第三批 |
| 7 | **本地库** | `LocalDbService` **1539 行**（全仓最大服务） | **不是框架化候选，是拆分候选**：先按"表结构 / 事务 / 迁移 / 查询"分职责，再谈收口 | 先拆，后议 |
| — | **产品本体**：剪贴板 / 便签 / 待办 / 打卡 / 番茄 | `ClipboardService` · `StickyDesktopService` · `FocusWatchService` · `DailyActivityService` …；卡片注释写明业务"all stay host-side" | 它们是**产品本体**（不是可选件），没有可替换性诉求。建议**不动框架化**，只在内部把 UI 从业务里抽干净（把"数据程序分离"做到服务内部） | 不做 |

## 怎么算"收编完成"（验收判据）

一条能力被后端框架收编，判据应当是**可测**的，而不是靠感觉：

1. **该能力对应的服务不再 `using System.Windows`**（数据程序分离：业务不认 UI 类型）
2. **输入/输出有显式契约**（数据进、数据出；不通过 UI 元素或全局单例传递）
3. **门禁上不退化**：不新增巨类、不新增长方法、不新增领域反向依赖（`check-ui-decoupling` /
   `check-complexity` / `check-domain-direction` 已在守，收编不该把它们逼到上调基线）
4. **失败边界写清楚**：崩了是这一条能力哑掉，还是带走宿主？收编后应当能回答这个问题

## 已知边界（如实写清）

- 本文是**静态信号体检**（grep + 行数），**没有**逐个读实现——具体某个服务"能不能抽干净"要在 issue 里
  逐条核过再动手
- 45 个 UI 依赖里"业务 vs UI 基建"的分类是我按文件名与职责判断的，**边界个案可能有争议**；
  有争议的以 `docs/domains.md` 的领域划分为准
- 批次是建议顺序，不是排期承诺
