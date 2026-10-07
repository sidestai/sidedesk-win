# 关键文件地图

找功能入口先查这里，避免在巨文件里盲搜。UI 目录职责边界（Views / UI / Windows / Controls 的新类型落点判定）见 `ui-componentization.md` 的「UI 目录职责边界」节（#390）。

## 巨型文件（改动先看 partial 结构）

> 只登记身份与职责（体量等状态数据必腐，不入表；对象级注册见 `registry.json`）

| 文件 | 内容 |
|---|---|---|
| `src/SideDesk/Views/SettingsWindow.xaml.cs` | 设置主窗体（全库最大）；`.MyData`/`.Voice` 两个 partial 均已随各自页面迁出而删除；开发者页/插件页/大模型页/关于页/程序管理页/好友页/云空间页/团队页/工具页/外观页已整页迁出（`Views/DeveloperSettingsPage.xaml`、`Views/PluginsSettingsPage.xaml`、`Views/LlmKeysSettingsPage.xaml`、`Views/AboutSettingsPage.xaml`、`Views/ProgramManagerSettingsPage.xaml`、`Views/FriendsSettingsPage.xaml`、`Views/CloudSpaceSettingsPage.xaml`、`Views/TeamsSettingsPage.xaml`、`Views/ToolsSettingsPage.xaml`、`Views/AppearanceSettingsPage.xaml`、`Views/AccountSettingsPage.xaml`、`Views/ModulesSettingsPage.xaml`、`Views/GeneralSettingsPage.xaml`、`Views/ShortcutsSettingsPage.xaml`、`Views/WindowsSettingsPage.xaml`、`Views/MyDataSettingsPage.xaml`）；诊断分片 `SettingsWindow.Diagnostics.cs` 随工具页迁出而整体删除；独立子窗口有云空间的 WebDAV / S3 编辑器（`Views/CloudSpaceEditWindow.xaml`、`Views/S3SourceEditWindow.xaml`）与团队页共用的单行输入框（`Views/TextInputWindow.xaml`）、数据看板页的两个子窗口（`Views/DataTemplateEditorWindow.xaml`、`Views/CdpTestResultWindow.xaml`）与微屏窗口页的两个子窗口（`Views/WindowStructureEditorWindow.xaml`、`Views/MySharesWindow.xaml`） |
| `src/SideDesk/App.xaml.cs` | 启动装配、主题切换、全局热键、托盘、多语言初始化（巨文件） |
| `src/SideDesk/Views/MainWindow.xaml.cs` | 侧栏主壳；已拆 `.FloatingContext` `.MobileVoice` `.VoiceHotkey` `.VoiceInject` `.VoicePolish` partial |
| `src/SideDesk/Controls/NativeModePanel.xaml.cs` | 原生模式面板（Stage 4e 后拆为 27 个 partial：AddCards / CheckIn / ClipboardCard / ClipboardHistoryCard / Countdown / CountdownCard / Dashboard / DataBlocks / Drag / DshCard / EmployeeCard / Events / FileAreaCard / FriendCard / PluginCard / Pomodoro / PomodoroCard / ScreenTime / State / StickyCard / TimerCard / TodoCard / Voice / VoiceStream / WebBaiduCard；各卡片的视觉多已迁入 `UI/Yaml/Nodes/` 的自绘节点，行为留在 partial） |

## 功能入口速查

| 功能 | 入口 |
|---|---|
| 程序入口/Velopack 引导 | `Program.cs` |
| i18n 核心（Lang.T/TF、词典加载） | `Framework/Lang.cs` |
| 设置持久化 | `Settings.cs`、`Framework/AppSettings.cs` |
| 组合根/服务装配 | `Composition/AppContainer.cs`（ADR-0025）；登记点 `App.xaml.cs` 的 `OnStartup` |
| 主题/皮肤 | `Services/ThemeManager.cs` + `Themes/*.xaml` + `resources/themes/*.json` |
| 插件加载/编译/市场 | `Services/Plugins/`（Loader/Build/MarketBridge/HtmlHost） |
| 模块运行时（可信 Sidecar / 不可信沙箱） | `Services/Modules/`（ADR-0018/0026/0027：统一契约 + 运行时池 + 能力总线）+ `contracts/{pomodoro,dsh}/v1/` |
| AI 对话 | `AIChatDialog.cs`、`Services/` 下 AI 相关服务 |
| 云盘（S3/WebDAV/百度） | `Models/S3Source.cs`、`Models/WebDavSource.cs`、`BaiduPanWindow.*`、`CloudDrivePickerWindow.*` |
| 数据看板模板 | `Models/DataDashboard.cs` + `data-templates/builtin-templates.json` |
| 语音/热键 | 引擎与流式管线 `Services/Voice/`（ADR-0014）；接线 `MainWindow.*Voice*.cs` partial |
| Win32 互操作 | `NativeMethods.cs`、`AppBarWindow.cs` |
| 命令/转换器 | `Commands.cs`、`Converters.cs` |
| ApiRegion 后端域名 | `Constants.cs`（开关定义在 csproj `Choose` 块） |
