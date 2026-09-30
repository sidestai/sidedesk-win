# AI聊天Web窗口

<cite>
**本文引用的文件**   
- [Windows/AIChatWebWindow.xaml.cs](file://Windows/AIChatWebWindow.xaml.cs)
- [Windows/AIChatWebWindow.xaml](file://Windows/AIChatWebWindow.xaml)
- [Services/HttpServerService.cs](file://Services/HttpServerService.cs)
- [Models/AIConfig.cs](file://Models/AIConfig.cs)
- [Services/AIToolService.cs](file://Services/AIToolService.cs)
- [Models/WindowConfig.cs](file://Models/WindowConfig.cs)
- [Constants.cs](file://Constants.cs)
- [App.xaml.cs](file://App.xaml.cs)
- [Controls/NativeModePanel.xaml.cs](file://Controls/NativeModePanel.xaml.cs)
- [AIChatDialog.cs](file://AIChatDialog.cs)
- [Windows/DigitalEmployeeWebWindow.xaml.cs](file://Windows/DigitalEmployeeWebWindow.xaml.cs)
</cite>

## 更新摘要
**已进行的更改**   
- 更新了前端URL构建方式，统一使用 Constants.URLs.ServerBaseUrl 常量
- 移除了条件编译块，采用简洁的字符串拼接方式
- 增强了URL管理的集中化和可维护性

## 目录
1. [简介](#简介)
2. [项目结构](#项目结构)
3. [核心组件](#核心组件)
4. [架构总览](#架构总览)
5. [详细组件分析](#详细组件分析)
6. [依赖关系分析](#依赖关系分析)
7. [性能与可靠性](#性能与可靠性)
8. [故障排查指南](#故障排查指南)
9. [结论](#结论)

## 简介
本模块为 SideDesk 的"AI聊天Web窗口"，通过 WPF 内嵌 WebView2 加载前端聊天页面，并将 LLM 调用经本机 HTTP 代理（127.0.0.1:HttpServerPort）转发，确保 API Key 不出本机。同时提供 Function Calling 工具集，允许 AI 直接操作 SideDesk 内部能力（如便签、剪贴板历史/收藏、番茄闹钟、系统状态等）。

**更新** 前端URL构建现已统一使用集中式常量管理，提升了代码的可维护性和一致性。

## 项目结构
- 窗口层：WPF 窗口 + WebView2 承载前端页面
- 服务层：本地 HTTP Server 负责配置读取、工具执行、LLM 转发
- 模型层：AI 配置、窗口面板数据模型
- 集成点：主应用启动时初始化服务；侧边栏触发打开 Web 窗口

```mermaid
graph TB
UI["WPF 窗口<br/>AIChatWebWindow"] --> WV["WebView2<br/>加载前端页面"]
WV --> HTTP["本地HTTP服务<br/>HttpServerService"]
HTTP --> CFG["AI配置管理<br/>AIConfigManager"]
HTTP --> TOOLS["工具执行器<br/>AIToolService"]
TOOLS --> APP["应用运行时<br/>App/WindowConfigs"]
TOOLS --> WS["WebSocket服务端<br/>WebSocketServerService"]
TOOLS --> CLIP["剪贴板服务<br/>ClipboardService"]
TOOLS --> STICKY["便签管理器<br/>StickyNoteManager"]
CONSTANTS["常量管理<br/>Constants.URLs.ServerBaseUrl"] --> UI
```

**图表来源** 
- [Windows/AIChatWebWindow.xaml.cs:1-56](file://Windows/AIChatWebWindow.xaml.cs#L1-L56)
- [Services/HttpServerService.cs:1-411](file://Services/HttpServerService.cs#L1-L411)
- [Models/AIConfig.cs:1-129](file://Models/AIConfig.cs#L1-L129)
- [Services/AIToolService.cs:1-748](file://Services/AIToolService.cs#L1-L748)
- [Models/WindowConfig.cs:1-522](file://Models/WindowConfig.cs#L1-L522)
- [Constants.cs:1-24](file://Constants.cs#L1-L24)

**章节来源**
- [Windows/AIChatWebWindow.xaml.cs:1-56](file://Windows/AIChatWebWindow.xaml.cs#L1-L56)
- [Windows/AIChatWebWindow.xaml:1-44](file://Windows/AIChatWebWindow.xaml#L1-L44)
- [Services/HttpServerService.cs:1-411](file://Services/HttpServerService.cs#L1-L411)
- [Models/AIConfig.cs:1-129](file://Models/AIConfig.cs#L1-L129)
- [Services/AIToolService.cs:1-748](file://Services/AIToolService.cs#L1-L748)
- [Models/WindowConfig.cs:1-522](file://Models/WindowConfig.cs#L1-L522)
- [Constants.cs:1-24](file://Constants.cs#L1-L24)
- [App.xaml.cs:1-200](file://App.xaml.cs#L1-L200)
- [Controls/NativeModePanel.xaml.cs:7269-7310](file://Controls/NativeModePanel.xaml.cs#L7269-L7310)

## 核心组件
- AIChatWebWindow：WPF 窗口，内嵌 WebView2，注入代理地址与登录态 token，加载前端 /#/ai-chat
- HttpServerService：本地轻量 HTTP 服务，提供 /ai-chat/* 端点（配置读写、工具执行、LLM 转发）
- AIToolService：Function Calling 工具定义与执行，对接系统状态、设置、窗口、WS 客户端、便签、剪贴板、番茄闹钟等
- AIConfigManager：本地 AI 配置（模型选择、API Key、自定义模型ID）持久化
- WindowConfigManager：窗口与面板数据模型及持久化（SQLite + JSON 快照兜底）

**更新** 所有前端URL构建现在都通过 Constants.URLs.ServerBaseUrl 统一管理，确保了URL的一致性和可维护性。

**章节来源**
- [Windows/AIChatWebWindow.xaml.cs:1-56](file://Windows/AIChatWebWindow.xaml.cs#L1-L56)
- [Services/HttpServerService.cs:1-411](file://Services/HttpServerService.cs#L1-L411)
- [Services/AIToolService.cs:1-748](file://Services/AIToolService.cs#L1-L748)
- [Models/AIConfig.cs:1-129](file://Models/AIConfig.cs#L1-L129)
- [Models/WindowConfig.cs:1-522](file://Models/WindowConfig.cs#L1-L522)

## 架构总览
AI Chat 的端到端流程如下：
- 用户点击侧边栏"AI 对话"按钮，创建并显示 AIChatWebWindow
- WebView2 初始化后导航到前端页面，附带 proxy 与 token 参数
- 前端通过本地 HTTP 服务访问 /ai-chat/config、/ai-chat/tools、/ai-chat/tool、/ai-chat/completions
- 本地服务根据请求路由到配置管理、工具执行或 LLM 转发逻辑
- 工具执行可调用系统状态、设置、窗口、WS、便签、剪贴板、番茄闹钟等能力

```mermaid
sequenceDiagram
participant User as "用户"
participant Panel as "侧边栏(NativeModePanel)"
participant Win as "AIChatWebWindow"
participant WV as "WebView2"
participant Front as "前端页面(/#/ai-chat)"
participant HTTP as "HttpServerService"
participant Tools as "AIToolService"
participant App as "App/WindowConfigs"
User->>Panel : 点击"AI 对话"
Panel->>Win : 创建并显示窗口
Win->>WV : EnsureCoreWebView2Async()
Win->>WV : Navigate("/#/ai-chat?proxy=...&token=...")
WV->>Front : 加载前端页面
Front->>HTTP : GET /ai-chat/config
HTTP-->>Front : 返回配置(脱敏)
Front->>HTTP : GET /ai-chat/tools
HTTP-->>Front : 返回工具定义
Front->>HTTP : POST /ai-chat/tool {name,args}
HTTP->>Tools : ExecuteTool(name,args)
Tools->>App : 读取/修改系统状态、设置、窗口、便签、剪贴板、番茄闹钟
Tools-->>HTTP : 结果JSON
HTTP-->>Front : 工具执行结果
Front->>HTTP : POST /ai-chat/completions (流式)
HTTP-->>Front : 流式响应(透传上游LLM)
```

**图表来源** 
- [Controls/NativeModePanel.xaml.cs:7269-7310](file://Controls/NativeModePanel.xaml.cs#L7269-L7310)
- [Windows/AIChatWebWindow.xaml.cs:1-56](file://Windows/AIChatWebWindow.xaml.cs#L1-L56)
- [Services/HttpServerService.cs:180-296](file://Services/HttpServerService.cs#L180-L296)
- [Services/AIToolService.cs:1-748](file://Services/AIToolService.cs#L1-L748)

## 详细组件分析

### AIChatWebWindow（WPF 窗口 + WebView2）
- 职责
  - 初始化 WebView2，启用默认上下文菜单，隐藏状态栏
  - 注入本地代理地址与登录态 token，导航至前端聊天页
  - 自定义标题栏支持拖拽与关闭
- 关键实现要点
  - **更新** 基址来自 Constants.URLs.ServerBaseUrl + "/#/ai-chat"，使用集中式常量管理
  - 代理地址取自 HttpServerService.CurrentPort
  - 异常处理：WebView2 初始化失败提示错误信息

```mermaid
classDiagram
class AIChatWebWindow {
-string ChatBaseUrl
+AIChatWebWindow()
-TitleBar_MouseLeftButtonDown(sender,e)
-CloseBtn_Click(sender,e)
-AIChatWebWindow_Loaded(sender,e)
}
```

**更新** ChatBaseUrl 现在基于 Constants.URLs.ServerBaseUrl 构建，提供了更好的URL管理和环境切换能力。

**图表来源** 
- [Windows/AIChatWebWindow.xaml.cs:1-56](file://Windows/AIChatWebWindow.xaml.cs#L1-L56)
- [Windows/AIChatWebWindow.xaml:1-44](file://Windows/AIChatWebWindow.xaml#L1-L44)

**章节来源**
- [Windows/AIChatWebWindow.xaml.cs:1-56](file://Windows/AIChatWebWindow.xaml.cs#L1-L56)
- [Windows/AIChatWebWindow.xaml:1-44](file://Windows/AIChatWebWindow.xaml#L1-L44)
- [Constants.cs:1-24](file://Constants.cs#L1-L24)

### DigitalEmployeeWebWindow（数字员工后台窗口）
- 职责
  - 内嵌 WebView2 加载数字员工管理页面
  - 自动为所有请求注入 Authorization: Bearer 头
  - 通过 query 参数传递 token 供页面读取
- 关键实现要点
  - **更新** 前端基础地址使用 Constants.URLs.ServerBaseUrl + "/#"
  - 支持可选的员工名称参数定位特定员工
  - 完善的异常处理和用户反馈

**章节来源**
- [Windows/DigitalEmployeeWebWindow.xaml.cs:1-66](file://Windows/DigitalEmployeeWebWindow.xaml.cs#L1-L66)

### HttpServerService（本地 HTTP 代理）
- 职责
  - 监听 127.0.0.1:{port}/，提供 /status、/notify、/ai-chat/* 等接口
  - CORS 支持跨域访问（前端 localhost:3007）
  - /ai-chat/config：读取/保存本地 AI 配置（API Key 脱敏）
  - /ai-chat/tools：返回当前生效的工具定义（注册表优先）
  - /ai-chat/tool：执行单个工具，返回 JSON 结果
  - /ai-chat/completions：注入 Authorization 头，流式转发至上游 LLM
- 关键实现要点
  - 使用 System.Net.HttpListener 实现轻量服务
  - 长超时 HttpClient 用于流式响应
  - 安全策略：API Key 仅在本机内存中持有，不暴露给前端

```mermaid
flowchart TD
Start(["请求进入"]) --> Route{"路径匹配"}
Route --> |/status| Status["返回服务状态"]
Route --> |/notify| Notify["解析通知并推送到通知队列"]
Route --> |/ai-chat/config| Config["GET: 返回脱敏配置<br/>POST: 保存配置"]
Route --> |/ai-chat/tools| ToolsDef["返回工具定义"]
Route --> |/ai-chat/tool| ToolExec["解析参数并执行工具"]
Route --> |/ai-chat/completions| Proxy["注入Authorization并流式转发"]
ToolExec --> Result["返回JSON结果"]
Proxy --> Stream["流式输出响应"]
```

**图表来源** 
- [Services/HttpServerService.cs:108-296](file://Services/HttpServerService.cs#L108-L296)

**章节来源**
- [Services/HttpServerService.cs:1-411](file://Services/HttpServerService.cs#L1-L411)

### AIToolService（Function Calling 工具集）
- 职责
  - 提供 OpenAI function calling 格式的 tools 列表
  - 统一入口 ExecuteTool 分发具体工具方法
  - 覆盖系统状态、设置、主题/布局切换、窗口列表、WS 客户端、便签增删查、剪贴板历史/收藏、番茄闹钟控制等
- 关键实现要点
  - 工具参数校验与错误返回
  - UI 线程调度（Dispatcher.Invoke）更新主题、布局、刷新面板
  - 剪贴板服务按需启动，确保 MCP/AI 始终可访问最近复制历史
  - 番茄闹钟支持多组件作用域、模式切换、开始/停止、计数汇总

```mermaid
classDiagram
class AIToolService {
+GetToolDefinitions() object[]
+ExecuteTool(toolName, argumentsJson) string
+Tool_GetStatus() object
+Tool_GetSettings() object
+Tool_SetTheme(themeMode) object
+Tool_SetLayout(layout) object
+Tool_ListWindows() object
+Tool_ListWsClients() object
+Tool_BroadcastWs(message) object
+Tool_ListNotes() object
+Tool_SearchNotes(keyword) object
+Tool_AddNote(content, window, panel) object
+Tool_DeleteNote(target, window, confirm) object
+Tool_ListClipboardHistory() object
+Tool_SearchClipboardHistory(keyword) object
+Tool_ListClipboardFavorites() object
+Tool_SearchClipboardFavorites(keyword) object
+Tool_GetPomodoroStatus(window) object
+Tool_StartPomodoro(window) object
+Tool_StopPomodoro(window) object
+Tool_StartShortBreak(window) object
+Tool_StartLongBreak(window) object
+Tool_GetPomodoroCount(window) object
}
```

**图表来源** 
- [Services/AIToolService.cs:1-748](file://Services/AIToolService.cs#L1-L748)

**章节来源**
- [Services/AIToolService.cs:1-748](file://Services/AIToolService.cs#L1-L748)

### AIConfigManager（AI 配置管理）
- 职责
  - 维护支持的模型列表（DeepSeek、OpenAI、通义千问、自定义）
  - 本地持久化 selectedModelId、apiKey、customModelId
  - 提供 GetSelectedModel 获取当前模型信息
- 关键实现要点
  - 单例缓存 + 锁保护
  - 首次无配置时默认选择 DeepSeek

**章节来源**
- [Models/AIConfig.cs:1-129](file://Models/AIConfig.cs#L1-L129)

### WindowConfigManager（窗口与面板数据）
- 职责
  - 管理窗口与面板数据结构（含便签、剪贴板收藏、番茄闹钟等）
  - SQLite 主存储 + JSON 快照兜底，损坏时自动降级恢复
  - 旧版全局便签一次性迁移
- 关键实现要点
  - Save 时原子写入 SQLite，并导出 JSON 快照
  - 云同步行级变更通知

**章节来源**
- [Models/WindowConfig.cs:1-522](file://Models/WindowConfig.cs#L1-L522)

### 常量管理（Constants）
- 职责
  - 集中管理应用常量，包括 URL 基址
  - 提供统一的开发环境和发布环境配置
  - 简化环境切换和部署配置
- 关键实现要点
  - **更新** ServerBaseUrl 统一了前端和后端API的基础地址
  - 支持开发环境指向 Vite 开发服务器
  - 发布时可轻松切换到实际部署地址

**章节来源**
- [Constants.cs:1-24](file://Constants.cs#L1-L24)

### 集成与触发
- 侧边栏 NativeModePanel 在点击"AI 对话"时创建并显示 AIChatWebWindow，位置与尺寸基于主窗口计算
- 若已存在则激活；否则新建窗口并 Show

**章节来源**
- [Controls/NativeModePanel.xaml.cs:7269-7310](file://Controls/NativeModePanel.xaml.cs#L7269-L7310)

## 依赖关系分析
- AIChatWebWindow 依赖：
  - **更新** Constants.URLs.ServerBaseUrl（前端基址，集中化管理）
  - HttpServerService.CurrentPort（代理端口）
  - App.AppSettings.AccountToken（登录态 token）
- HttpServerService 依赖：
  - AIConfigManager（配置读写）
  - AIToolService（工具执行）
  - WebSocketServerService（WS 客户端查询/广播）
  - ClipboardService（剪贴板历史/收藏）
  - StickyNoteManager（便签）
  - McpToolRegistryService（工具注册表）
- AIToolService 依赖：
  - App/WindowConfigs（窗口与面板数据）
  - WebSocketServerService（WS 客户端）
  - ClipboardService（剪贴板）
  - StickyNoteManager（便签）
  - PomodoroSettings（番茄闹钟状态）

```mermaid
graph LR
AIChatWebWindow --> HttpServerService
AIChatWebWindow --> Constants
AIChatWebWindow --> App
DigitalEmployeeWebWindow --> Constants
HttpServerService --> AIConfigManager
HttpServerService --> AIToolService
HttpServerService --> WebSocketServerService
HttpServerService --> ClipboardService
HttpServerService --> StickyNoteManager
HttpServerService --> McpToolRegistryService
AIToolService --> App
AIToolService --> WindowConfigs
AIToolService --> WebSocketServerService
AIToolService --> ClipboardService
AIToolService --> StickyNoteManager
```

**更新** 新增了 DigitalEmployeeWebWindow 对 Constants 的依赖，体现了统一的URL管理模式。

**图表来源** 
- [Windows/AIChatWebWindow.xaml.cs:1-56](file://Windows/AIChatWebWindow.xaml.cs#L1-L56)
- [Windows/DigitalEmployeeWebWindow.xaml.cs:1-66](file://Windows/DigitalEmployeeWebWindow.xaml.cs#L1-L66)
- [Services/HttpServerService.cs:1-411](file://Services/HttpServerService.cs#L1-L411)
- [Services/AIToolService.cs:1-748](file://Services/AIToolService.cs#L1-L748)
- [Models/AIConfig.cs:1-129](file://Models/AIConfig.cs#L1-L129)
- [Models/WindowConfig.cs:1-522](file://Models/WindowConfig.cs#L1-L522)
- [Constants.cs:1-24](file://Constants.cs#L1-L24)

**章节来源**
- [Windows/AIChatWebWindow.xaml.cs:1-56](file://Windows/AIChatWebWindow.xaml.cs#L1-L56)
- [Windows/DigitalEmployeeWebWindow.xaml.cs:1-66](file://Windows/DigitalEmployeeWebWindow.xaml.cs#L1-L66)
- [Services/HttpServerService.cs:1-411](file://Services/HttpServerService.cs#L1-L411)
- [Services/AIToolService.cs:1-748](file://Services/AIToolService.cs#L1-L748)
- [Models/AIConfig.cs:1-129](file://Models/AIConfig.cs#L1-L129)
- [Models/WindowConfig.cs:1-522](file://Models/WindowConfig.cs#L1-L522)
- [Constants.cs:1-24](file://Constants.cs#L1-L24)

## 性能与可靠性
- 流式转发：/ai-chat/completions 使用流式响应，避免大消息阻塞
- 长超时：代理 HttpClient 设置 5 分钟超时，适配长对话场景
- 降级恢复：WindowConfigManager 在 SQLite 损坏时回退 JSON 快照，保障可用性
- 线程安全：AIConfigManager 使用锁保护并发读写
- UI 线程调度：主题/布局切换、面板刷新均在 Dispatcher 上执行，避免跨线程异常
- **更新** 集中式URL管理减少了重复代码，提高了代码质量和维护效率

## 故障排查指南
- WebView2 初始化失败
  - 现象：窗口加载时报错提示"WebView2 初始化失败"
  - 排查：确认 WebView2 运行时已安装；检查日志输出
  - 参考实现：异常捕获与 MessageBox 提示
- 本地 HTTP 服务未启动或端口冲突
  - 现象：前端无法访问 /ai-chat/*
  - 排查：确认 App 启动时是否启用了 HttpServerService；检查端口占用
  - 参考实现：Start/Stop 与 AcceptLoopAsync
- API Key 未配置或无效
  - 现象：/ai-chat/completions 返回未配置错误
  - 排查：通过 /ai-chat/config 查看 hasApiKey；在前端设置中填写
  - 参考实现：ProxyCompletionsAsync 中的校验
- 工具执行失败
  - 现象：/ai-chat/tool 返回 error 字段
  - 排查：检查参数是否正确；确认相关服务（WS、剪贴板、便签）可用
  - 参考实现：ExecuteTool 的 switch 分支与异常处理
- 番茄闹钟无组件
  - 现象：工具返回"未找到番茄闹钟组件"
  - 排查：在对应窗口添加"番茄闹钟"模块；或通过名称/序号定位
  - 参考实现：TryResolvePomodoroPanels 与 CollectPomodoroPanels
- **更新** 前端URL配置问题
  - 现象：页面无法加载或连接错误
  - 排查：检查 Constants.URLs.ServerBaseUrl 配置是否正确；确认端口3007是否被占用
  - 参考实现：Constants.cs 中的 ServerBaseUrl 定义

**章节来源**
- [Windows/AIChatWebWindow.xaml.cs:33-54](file://Windows/AIChatWebWindow.xaml.cs#L33-L54)
- [Windows/DigitalEmployeeWebWindow.xaml.cs:32-64](file://Windows/DigitalEmployeeWebWindow.xaml.cs#L32-L64)
- [Services/HttpServerService.cs:180-296](file://Services/HttpServerService.cs#L180-L296)
- [Services/AIToolService.cs:514-692](file://Services/AIToolService.cs#L514-L692)
- [Constants.cs:15-21](file://Constants.cs#L15-L21)

## 结论
AI 聊天 Web 窗口以"本地代理 + 前端页面 + 工具执行"的模式，将 LLM 调用安全地限制在本机，并通过丰富的 Function Calling 能力打通 SideDesk 的系统功能。整体架构清晰、扩展性强，具备完善的降级与错误处理机制，适合在生产环境中稳定运行。

**更新** 通过引入集中式的 URL 管理（Constants.URLs.ServerBaseUrl），代码的可维护性和环境切换能力得到了显著提升。这种改进不仅适用于 AI 聊天窗口，也为其他需要前端页面的组件提供了统一的 URL 管理方案，体现了良好的软件设计原则。

[本节为总结性内容，无需源码引用]