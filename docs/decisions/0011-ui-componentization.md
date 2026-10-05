# ADR-0011：UI 层组件化——补上缺失的应用架构层

- 日期：2026-09-21
- 状态：已实施（Stage 1-5 完成；#72 路线图已关闭，4a 对话框群 / 4b 通知中心 / 4d 设置页 / 4e 卡片 / Stage 5 组合根配套均已落地——见 ADR-0025）
- 关联：`docs/ui-componentization.md`（写法规范）；`src/SideDesk/ViewModels/`、`src/SideDesk/Controls/ThemedWindow.cs`、`src/SideDesk/Services/UI/DialogService.cs`

## 背景

2026-09-21 审计「UI 是否容器组件化、前端解耦干净」，实测结论：**容器骨架是真的，解耦是假的**。

| 指标 | 实测值 |
|---|---|
| XAML 声明行数 | 3,865 |
| code-behind 行数 | 26,226（**678%**——UI 实际在 C# 里命令式 `new` 出来） |
| ViewModel 文件数 | 0 |
| `DataContext` 全 UI 层使用 | 2 处；`{Binding}` 25 处 / 仅 7 个 XAML |
| UI 层 `XxxService.Instance` 直取 | **238 处** |
| 裸 `new *Dialog/Window` / `.ShowDialog()` | 39 处 / 75 处；裸 `MessageBox.Show` 198 处（统一封装 `ThemedMessageBox` 仅 50 处） |
| `Controls/NativeModePanel.xaml.cs` | 11,502 行 / 367 方法 / 24 分支 switch / `public static Instance` |
| 静态单例 | 32 个 |

**关键发现：项目已有「半套」UI 框架**——`Themes/Styles.xaml`（28 具名 + 4 隐式样式、完整 `ControlTemplate` 重写）、`Services/ThemeManager`、`Converters.cs`（9 个转换器）、以及**已投产的绑定管线**（`App.xaml` 用 `{Binding Source={x:Static AppSettings.Instance}, Path=FontColor, Converter=...}` 驱动换肤，`Framework/AppSettings.cs` 已是完整 INPC 实现）。

缺的不是"框架"，而是**应用架构层**：没有 ViewModel 体系、没有 DI/组合根、没有 `DialogService`/`NavigationService`、没有页面抽象。`docs/decisions/` 此前 10 篇 ADR 无一篇涉及 UI 分层——**现状是漂移出来的，不是决策出来的**。

## 决策

**把已跑通的绑定机制从主题层推广到业务层，补齐应用架构层；分期迁移，不推倒重来。**

具体决定：

1. **ViewModel 基建手写，不引 `CommunityToolkit.Mvvm`** —— `AppSettings` 已实现本项目的 INPC 范式（私有字段 + setter 内 `NotifyPropertyChanged`），照抄即可，与项目"依赖钉得紧"的风格一致，零新依赖。
2. **落点定为 `src/SideDesk/ViewModels/`** —— 由门禁规则倒推：`Framework/**` 改动的 PR 必须附 ADR（`tools/check-pr.ps1`），`Services/**` 每个公有类须登记 registry（红线 #6），而 `ViewModels/`、`Controls/`、`Views/` 不在任何门禁扫描范围内。
3. **ViewModel 只暴露语义，表现归 XAML** —— 如 `EnvScanLine.IsMissing` 而非 `Foreground`，样式由 `DataTemplate` + `DataTrigger` 决定。
4. **对话框统一走 `ThemedWindow` 基类 + `DialogService`** —— 基类回收散落全库的 75 处 `SourceInitialized += (e) => App.UpdateWindowDwmTheme(this)` 样板（审计计数；本次迁移已消除 1 处，全库尚有 74 处待 Stage 4a 逐批收编）。
5. **一期一 PR，每期独立可发布** —— Stage 1 基建（纯新增）→ Stage 2 试点 → Stage 3 反腐化门禁 → Stage 4 批量迁移（对话框群 / 通知中心 / SettingsWindow 16 页 / NativeModePanel 24 卡片）→ Stage 5 收尾。

## 理由

1. **不从零建框架**：审计证实样式层与绑定管线已成熟且投产，成本应花在"推广"而非"重建"上。若误判为从零建，会重复实现已有的 28 个样式与 9 个转换器。
2. **落点由门禁倒推而非凭直觉**：`ViewModels/` 的选择是为了避开 registry 的双向孤儿检测与 `Framework/` 的 ADR 强制——把合规成本降到零，让迁移得以批量化。
3. **语义/表现分离是试点的核心产出**：试点首版曾让 `EnvScanLine` 带 `Bold`/`Muted`/`MarginTop`，随即修正为语义标志。表现字段留在 VM 会让换肤与改版都要动 ViewModel，等于把耦合从 code-behind 搬到了 VM。
4. **`AppContainer` 从 Stage 1 撤下**：`App.OnStartup` 中大部分不是 `.Start()` 调用，而是订阅 App 自有事件处理器（`OnWebSocketMessageReceived`/`OnBackendWsMessage`/`OnNotificationReady`…）+ TitleLock 业务规则，抽取必然搬迁这些 handler，**不满足 Stage 1 "零行为变更"的约束**，改到独立 PR 单独验证启动装配的顺序依赖。
5. **`NativeModePanel` 排最后**：它承担 9 类职责（面板渲染/拖拽排序/持久化/分享/AI 调用/语音 ASR/Win32 窗口传送…），是全项目耦合震中，必须在基建、试点、门禁全部就位后再动。

## 后果

- **利好**：UI 首次可测——`EnvScanViewModel` 的 13 个单测脱离 WPF 与真实硬件运行，填补了 UI 层零覆盖；`ThemedWindow` 顺带修复了一个存量缺陷（整改前主题切换时**已打开的窗口不更新标题栏**，只在创建时设一次）；构建警告 539 → 535。
- **插件兼容面已核实极小**：`PluginBuildService` 把整个宿主程序集作为元数据引用交给插件作者，但 4 个 shipped 插件只用 `ISideDeskPlugin` / `Lang` / `RuntimeLog`——这三个需冻结兼容，其余宿主类型可放手重构。
- **代价**：`NativeModePanel`（11,502 行）与 `SettingsWindow`（6,830 行）的迁移是数周量级；迁移期间 UI 无自动化回归，每期必须人工手测（启动 / 吸附 / 卡片增删拖拽 / 设置切页 / 对话框 / 换肤换语言）。
- **风险**：`ModuleControl` 的 4 个配套样式（`ModuleBorder`/`ModuleHeaderTitle`/`ModuleMenuButton`/`ModuleResizeGrip`）是卡片外观契约，4e 拆 24 张卡片时必须复用，否则换肤会破相。
