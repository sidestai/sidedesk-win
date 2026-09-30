# ADR-0012：接线基元与接线门禁——不让每个新 UI 功能重踩同一批坑

- 日期：2026-09-22
- 状态：部分实施（门禁已落地；基元抽取待做，验收指标见文末）
- 关联：issue #88、ADR-0011（UI 组件化）、`docs/markdown-preview.md`、`docs/ui-componentization.md`

## 背景

用户提问："是否应将整个项目窗口加载/模块解耦统一管理、统一接线，避免新功能制作又复现（同类问题）？"

诱因是 2026-09-22 做便签 Markdown 渲染时连续翻车四次：预览初始化挂死（分层窗口 + 视觉宿主 +
模板合成面）、预览底色变暗红（WPF `#AARRGGBB` 当 CSS `#RRGGBB` 用）、切换按钮迟到（首次初始化
几百毫秒到 1.5 秒）、`main.ico` 加进 resources 却漏了 csproj 声明。

先做体检再决策（数据为一手实测）：

| 缝 | 证据 |
|---|---|
| **WebView2 宿主** | **5 个文件各造一遍，合计 1212 行**；`WebResourceRequested`/`WebMessageReceived`/`AddWebResourceRequestedFilter` 各重复 4 次，`PostWebMessageAsJson` 3 次，虚拟主机映射+清理 2 次 |
| **主题配色** | 三轮三次事故：#80 弹层文字落系统默认黑 → #83 热键行脱离配色 → #87 预览底色暗红（跨域色序错） |
| **随包资源** | 本轮漏 1 次（main.ico 未声明）；存量缺口 1 处（`sqlite-vec/vec0.dll` 无 `-text` 保护） |
| **对照：i18n / 注册表** | 均为"文档 + 门禁"闭环，本轮 **0 次**踩坑 |

结论：痛点**不在"窗口加载没有统一"**，而集中在上述三条缝。踩坑结论目前只躺在各文件的注释里，
下一个 WebView2 宿主仍会重踩——因为**注释不是机制**。

## 决策

### 1. 只抽已被反复踩到的缝，不做全量重构

做：

- **`WebViewHost` 基元**（待做）：虚拟主机映射、Document 级 CSP 注入、postMessage 协议、
  主题下发、生命周期（初始化超时、布局前置、释放登记）收敛到一处；
  HtmlPluginHost / MarkdownPreviewHost / WebViewWindow / MarketWindow / WebViewModePanel
  退化为配置 + 少量专属钩子
- **`ThemeTokens` 单一取色出口**（待做）：一处把主题 Brush 解析成 WPF 色与 CSS 变量串（含色序），
  跨域映射错误从结构上不可能再发生

不做：

- **不重写 60 个视图的"窗口加载统一化"**。窗口加载不是痛点来源，全量重构的回归面覆盖整个 UI，
  且与 ADR-0011（UI 组件化，Stage 4 批量迁移）职责重叠——那是既有路线图的事，这里不另起平行工程
- 不引入新的 DI/组合根抽象：ADR-0011 已否决 `AppContainer`（启动装配顺序依赖未验证），此处不翻案

### 2. 可机械检查的部分立刻变门禁（本次已落地）

新增 `tools/check-wiring.ps1`（已接入 CI / `/test` / AGENTS.md）：

| 级别 | 规则 |
|---|---|
| ERROR | `src/SideDesk/resources/**` 下的文件必须在 csproj 被 `<Content Include>` 或 `<Resource Include>` 匹配——否则它不进 bin、不进安装包 |
| ERROR | 实例化 WebView2 家族控件（`WebView2` / `WebView2CompositionControl`）的文件必须自己 `Dispose()`，且该类型必须出现在 `App.DisposeWebView2InVisualTree` 的识别名单里 |
| WARN | 二进制资产（字体/图标/DLL）所在目录应有 `.gitattributes` 的 `-text` 声明 |

门禁**双向验证**过：注入"孤儿资源"→ 报错指名文件；撤掉释放分支 → 报错指名实例化处与后果。

顺带修复存量缺口：补 `src/SideDesk/resources/.gitattributes`。

### 3. 已知坑清单（验收②的对照表）

便签一轮暴露的 8 条坑，后续新功能"命中数 = 0"即通过：

| # | 坑 | 机制化对策 |
|---|---|---|
| P1 | 分层窗口用普通 WebView2 → 渲染不出 | 基元默认视觉宿主 |
| P2 | 视觉宿主初始化前未走布局 → 挂死 | 基元内置"可见但透明 + UpdateLayout"前置 |
| P3 | 自造 ControlTemplate 覆盖 SDK 默认 → 无合成面 | 基元不暴露模板 |
| P4 | 释放未登记 → 退出卡死 | `check-wiring` ERROR |
| P5 | WPF/CSS 色序错 → 颜色错乱 | `ThemeTokens` 单一出口 |
| P6 | 元素前景色未挂主题资源 → 不跟随主题 | `check-style` ERROR（已有） |
| P7 | 随包资源漏 csproj 声明 → 运行时找不到文件 | `check-wiring` ERROR |
| P8 | 二进制资产无 `-text` → 检出损坏 | `check-wiring` WARN |

## 后果

- **利好**：新增 WebView2 页面/宿主不再需要"照抄某个文件再踩一遍它的坑"；两条最贵的缝有红灯兜底；
  踩坑结论从注释升级为基元行为 + 门禁
- **代价**：多一道门禁（约 1 秒），以及基元抽取时的逐宿主回归（5 个宿主，其中插件宿主与市场窗
  有自定义 scheme/Bearer 头等专属逻辑，需保留钩子）
- **风险**：若基元抽象过度，会把插件宿主与市场窗的专属需求塞进配置项导致复杂度回升；
  故基元只收敛"每个宿主都必须做对"的那部分（CSP/桥/虚拟主机/生命周期），专属能力仍由各宿主自己写

## 验收（量化，两问都要回答）

| 问题 | 指标 | 基线（2026-09-22） | 目标 |
|---|---|---|---|
| 旧宿主少写多少？ | 5 个宿主总行数 | 1212 行 | 基元抽取后各宿主净减 ≥ 30%（总量 ≤ 850 行） |
| | 重复调用点数 | CSP 注入 4 / 消息桥 4 / 过滤器 4 / postMessage 3 | 各收敛为 1（基元内） |
| 下一个功能不再犯？ | 新功能走新基元时的"已知坑命中数"（P1–P8） | 便签一轮命中 6/8 | **0/8** |
| | 新增一个带页面的 WebView2 宿主需要写的样板行数 | 本轮 MarkdownPreviewHost 378 行 | ≤ 120 行 |

验收②的实测方式：挑一个真实小功能（候选：把市场窗或某个内嵌页迁到基元），全程记录命中几号坑。

## 修订（2026-09-29）：P1 声明式卡片迁移的 P1–P8 命中实测

计划的 P1 验收列了"ADR-0012 的 P1–P8 坑命中 0"，所以逐条核了一遍。
**口径说明**：本轮走的不是 WebView2 基元，而是声明式 UI（ADR-0017）；下面把每号坑按
"对本轮适用吗"分开判，不适用的写明依据，不适用的不算命中。

| 坑 | 本轮适用 | 命中 | 依据 |
|---|---|---|---|
| P1 分层窗口用普通 WebView2 | 否 | — | 两张卡不含 WebView2；`WebView` 节点在 `reserved.planned` 里，用它会被门禁拒 —— **结构性不可达** |
| P2 视觉宿主初始化前未走布局 | 否 | — | 渲染器不建视觉宿主、不依赖"布局已跑"；Measure/Arrange 由 `ModuleControl` 宿主负责 |
| P3 自造 ControlTemplate 覆盖 SDK 默认 | 否 | — | 节点白名单里没有模板概念，**YAML 表达不出 ControlTemplate** |
| P4 释放未登记 | 是 | 0 | 数据源在面板 Unloaded 释放（沿用原有订阅点的位置）；`check-wiring` P4 绿。附注：`UiCardView.Dispose` **目前无人调用**（`Changed` 解绑那条路径是死的），真正的释放靠面板既有处理器 —— 「折叠即挂起」落地时才会接上 |
| P5 色序错 / 单一取色出口 | 是 | **1（在验收工具里，不在产品路径）** | 产品代码不碰原始像素，`ThemeTokens` 的单一出口由 `tokens.v1.json` 兑现（ADR-0017 §4）。但验收工具第一版把 **Pbgra32 当 RGBA** 打包 → 明明有 18463 个 accent 像素却断言"找不到主题色" |
| P6 前景色未挂主题资源 | 是 | **门开着，已关** | `check-style` 的判据是 `new TextBlock\s*[\{\r]`，**只匹配对象初始化器写法**；渲染器是工厂 `new TextBlock()`，**它根本看不见** → 卡片省略 `color` 就正好落进这个坑且无人拦。已用默认值关上 |
| P7 随包资源漏 csproj 声明 | 是 | 0 | `resources/ui/**` 已声明、`check-wiring` 绿；**且运行时实测**（验收工具真的加载到了卡片）—— 不只是门禁绿 |
| P8 二进制资产无 `-text` | 是 | **1（已修）** | 父目录 `resources/.gitattributes` 的 `* -text -diff` 覆盖了 `resources/ui/**` → **卡片 diff 在评审里完全看不见**。实测：把一张卡片的 `size` 改一行，`git diff` 只输出 "Binary files ... differ"，`--stat` 是 "Bin 1085 -> 1070 bytes"，**0 插入 0 删除**。已按 ADR-0017 §后果 2 的承诺，在 `resources/ui/` 下加更具体的 attrs 覆盖（先例：`mdview/` 也是这么覆盖父目录的） |

**合计命中 2 条（P8 已修、P5 在工具侧已修），另 1 条（P6）门开着且已关。未达 0/8 的目标** —— 两条命中性质不同：P8 是真实代价（契约看不见），P5 不落产品路径。

### P6 的修法里发现一条不显然的规则

关 P6 时第一版是"一刀切给所有颜色槽位补默认值"，**验收工具立刻抓到它错了**：
使用统计卡的按钮差 5.33%。原因是默认值必须**按"该控件有没有主题隐式样式"分两类**：

- **TextBlock 系**（`Text` / `Icon` / `Section` 标题）：没有隐式样式 → 省略 `color` 就是继承
  → **必须给默认值**（`text.main`），否则正是 P6 那个坑。
- **Button / Toggle**：`Controls.xaml` 里有**隐式样式**，而那个样式**本身就挂了主题资源**
  （绑定 `AppSettings`，会跟随换肤）→ 省略时就该**交给样式**；给它设局部值反而会盖掉样式。
- **Meter**：`ProgressBar` 没有隐式样式 → 给默认 `accent`（这条**修好了**一个新的 P6 隐患）。

判据是"控件有没有主题隐式样式"，不是"卡片有没有写 `color`"。
这条已写进 `UiRenderer.ApplyBrush` 的注释，并由验收工具（`tools/ui-render-harness`）持续守着。
