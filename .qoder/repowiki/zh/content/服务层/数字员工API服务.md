# 数字员工API服务

<cite>
**本文引用的文件**   
- [DigitalEmployeeApiService.cs](file://Services/DigitalEmployeeApiService.cs)
- [DigitalEmployee.cs](file://Models/DigitalEmployee.cs)
- [DigitalEmployeeWebWindow.xaml.cs](file://Windows/DigitalEmployeeWebWindow.xaml.cs)
- [NativeModePanel.xaml.cs](file://Controls/NativeModePanel.xaml.cs)
- [HttpServerService.cs](file://Services/HttpServerService.cs)
- [WebSocketServerService.cs](file://Services/WebSocketServerService.cs)
- [App.xaml.cs](file://App.xaml.cs)
</cite>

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
10. [附录：API 定义](#附录api-定义)

## 简介
本仓库实现了“数字员工”能力，包括本地数据模型与管理、后端 API 客户端、WebView2 前端管理窗口以及多种本地服务（HTTP、WebSocket）的集成。数字员工列表在多处展示时采用“我的员工”作为唯一数据源，通过后端接口获取并同步状态；同时提供本地 HTTP 与 WebSocket 服务用于外部工具或浏览器扩展与 SideDesk 通信。

## 项目结构
围绕数字员工的关键代码分布在以下位置：
- 模型层：数字员工实体与本地管理器
- 服务层：后端 API 客户端、内置 HTTP Server、本地 WebSocket 服务端
- 界面层：数字员工管理窗口、WebView2 前端承载窗口
- 集成点：主程序启动流程中启用各项服务

```mermaid
graph TB
subgraph "模型层"
DE["DigitalEmployee<br/>数字员工实体"]
DEM["DigitalEmployeeManager<br/>本地员工库管理"]
end
subgraph "服务层"
API["DigitalEmployeeApiService<br/>后端API客户端"]
HTTP["HttpServerService<br/>内置HTTP服务"]
WS["WebSocketServerService<br/>本地WebSocket服务"]
end
subgraph "界面层"
WUI["DigitalEmployeeWindow<br/>本地管理窗口"]
WEB["DigitalEmployeeWebWindow<br/>WebView2前端窗口"]
PANEL["NativeModePanel<br/>面板集成入口"]
end
subgraph "应用宿主"
APP["App.xaml.cs<br/>应用启动与服务编排"]
end
DEM --> WUI
WUI --> WEB
PANEL --> API
PANEL --> WEB
API --> |"HTTP 请求"| 后端["后端服务(localhost:3007)"]
APP --> HTTP
APP --> WS
```

图表来源
- [DigitalEmployee.cs](file://Models/DigitalEmployee.cs)
- [DigitalEmployeeApiService.cs](file://Services/DigitalEmployeeApiService.cs)
- [DigitalEmployeeWebWindow.xaml.cs](file://Windows/DigitalEmployeeWebWindow.xaml.cs)
- [NativeModePanel.xaml.cs](file://Controls/NativeModePanel.xaml.cs)
- [HttpServerService.cs](file://Services/HttpServerService.cs)
- [WebSocketServerService.cs](file://Services/WebSocketServerService.cs)
- [App.xaml.cs](file://App.xaml.cs)

章节来源
- [DigitalEmployee.cs](file://Models/DigitalEmployee.cs)
- [DigitalEmployeeApiService.cs](file://Services/DigitalEmployeeApiService.cs)
- [DigitalEmployeeWebWindow.xaml.cs](file://Windows/DigitalEmployeeWebWindow.xaml.cs)
- [NativeModePanel.xaml.cs](file://Controls/NativeModePanel.xaml.cs)
- [HttpServerService.cs](file://Services/HttpServerService.cs)
- [WebSocketServerService.cs](file://Services/WebSocketServerService.cs)
- [App.xaml.cs](file://App.xaml.cs)

## 核心组件
- 数字员工模型与管理器
  - DigitalEmployee：包含姓名、头像路径、角色、部门、技能、联系方式、状态等字段，并提供占位显示与状态文本计算。
  - DigitalEmployeeManager：负责本地 JSON 文件的加载与保存，提供增删查与默认示例填充。
- 后端 API 客户端
  - DigitalEmployeeApiService：单例封装，统一注入 Authorization 头，解析通用响应格式 {code, msg, data}，提供“我的员工列表”和“更新设置”两个接口。
- WebView2 前端窗口
  - DigitalEmployeeWebWindow：内嵌 WebView2，自动为所有请求注入 Bearer Token，并通过 URL 参数传递 token/name 给前端页面。
- 本地服务
  - HttpServerService：基于 HttpListener 的轻量 HTTP 服务，提供 /status 与 /notify 等接口。
  - WebSocketServerService：本地 WebSocket 服务端，维护连接与消息收发，支持广播与客户端元数据更新。
- 集成入口
  - NativeModePanel：在悬停时调用后端 API 刷新员工状态，并提供打开管理窗口与 Web 页面的入口。
  - App.xaml.cs：应用启动时按需启动 WebSocket、HTTP、MCP 等服务。

章节来源
- [DigitalEmployee.cs](file://Models/DigitalEmployee.cs)
- [DigitalEmployeeApiService.cs](file://Services/DigitalEmployeeApiService.cs)
- [DigitalEmployeeWebWindow.xaml.cs](file://Windows/DigitalEmployeeWebWindow.xaml.cs)
- [HttpServerService.cs](file://Services/HttpServerService.cs)
- [WebSocketServerService.cs](file://Services/WebSocketServerService.cs)
- [NativeModePanel.xaml.cs](file://Controls/NativeModePanel.xaml.cs)
- [App.xaml.cs](file://App.xaml.cs)

## 架构总览
数字员工能力由“本地模型 + 后端 API 客户端 + 前端管理页 + 本地服务”构成。面板在交互时触发后端查询，WebView2 窗口承载前端管理页面，应用启动时按需开启 HTTP 与 WebSocket 服务供外部系统接入。

```mermaid
sequenceDiagram
participant UI as "NativeModePanel"
participant API as "DigitalEmployeeApiService"
participant BE as "后端服务(localhost : 3007)"
participant WV as "DigitalEmployeeWebWindow"
participant FE as "前端页面"
UI->>API : 获取我的员工列表(GetMyListAsync)
API->>BE : GET /api/digital-employee/my (携带Authorization)
BE-->>API : 返回{code,msg,data}
API-->>UI : 返回列表(含状态/团队/备注)
UI->>WV : 打开数字员工后台
WV->>FE : Navigate(/digital-employee?token=...)
FE-->>WV : 请求资源(自动注入Authorization)
WV-->>FE : 返回页面内容
```

图表来源
- [NativeModePanel.xaml.cs](file://Controls/NativeModePanel.xaml.cs)
- [DigitalEmployeeApiService.cs](file://Services/DigitalEmployeeApiService.cs)
- [DigitalEmployeeWebWindow.xaml.cs](file://Windows/DigitalEmployeeWebWindow.xaml.cs)

## 详细组件分析

### 数字员工模型与管理器
- 数据结构
  - DigitalEmployee：Id、Name、AvatarPath、Emoji、Role、Department、Description、Skills、Contact、Status、CreatedAt，以及只读属性 AvatarFallback、StatusText。
  - DigitalEmployeeManager：Employees 列表，Load/Save 持久化到 LocalApplicationData/digital-employees.json，提供 GetById/Add/Remove/EnsureDefault。
- 复杂度与行为
  - 列表操作时间复杂度 O(n)，适合小规模员工库。
  - EnsureDefault 首次使用填充示例数据，提升用户体验。

```mermaid
classDiagram
class DigitalEmployee {
+string Id
+string Name
+string AvatarPath
+string Emoji
+string Role
+string Department
+string Description
+string Skills
+string Contact
+string Status
+DateTime CreatedAt
+string AvatarFallback
+string StatusText
}
class DigitalEmployeeManager {
+DigitalEmployee[] Employees
+Load() DigitalEmployeeManager
+Save() void
+GetById(id) DigitalEmployee?
+Add(name) DigitalEmployee
+Remove(id) void
+EnsureDefault() void
}
DigitalEmployeeManager --> DigitalEmployee : "管理集合"
```

图表来源
- [DigitalEmployee.cs](file://Models/DigitalEmployee.cs)

章节来源
- [DigitalEmployee.cs](file://Models/DigitalEmployee.cs)

### 后端 API 客户端（数字员工）
- 设计要点
  - 单例模式，共享 HttpClient，超时 15s。
  - 统一从 App.AppSettings.AccountToken 读取 Token，并在请求头注入 Authorization: Bearer。
  - 统一解析响应体 {code, msg, data}，当 code 为 401/403 时标记 LastAuthFailed。
- 接口
  - GetMyListAsync：GET /api/digital-employee/my，返回 RemoteDigitalEmployee 列表。
  - UpdateMySettingAsync：POST /api/digital-employee/updateMySetting，支持 status/teamName/remark。

```mermaid
flowchart TD
Start(["调用 GetMyListAsync"]) --> BuildReq["构建请求<br/>添加Authorization头"]
BuildReq --> Send["发送HTTP请求"]
Send --> Resp{"响应成功?"}
Resp -- 否 --> AuthCheck{"是否401/403?"}
AuthCheck -- 是 --> MarkFail["标记LastAuthFailed=true"]
AuthCheck -- 否 --> ReturnNull["返回null"]
Resp -- 是 --> Parse["解析JSON为JObject"]
Parse --> CodeCheck{"code==200?"}
CodeCheck -- 否 --> ReturnNull
CodeCheck -- 是 --> Map["data映射为RemoteDigitalEmployee[]"]
Map --> End(["返回列表"])
```

图表来源
- [DigitalEmployeeApiService.cs](file://Services/DigitalEmployeeApiService.cs)

章节来源
- [DigitalEmployeeApiService.cs](file://Services/DigitalEmployeeApiService.cs)

### WebView2 数字员工管理窗口
- 功能
  - 初始化 CoreWebView2，禁用状态栏，启用默认上下文菜单。
  - 自动为所有请求注入 Authorization: Bearer Token。
  - 拼接 URL 参数 token 与可选 name，导航至 /digital-employee。
- 错误处理
  - 捕获异常并输出调试日志，弹窗提示初始化失败。

```mermaid
sequenceDiagram
participant Win as "DigitalEmployeeWebWindow"
participant WV as "CoreWebView2"
participant FE as "前端页面"
Win->>WV : EnsureCoreWebView2Async()
Win->>WV : AddWebResourceRequestedFilter("*")
Win->>WV : WebResourceRequested事件注入Authorization
Win->>FE : Navigate("/digital-employee?token=...&name=...")
FE-->>Win : 资源请求(已带Authorization)
```

图表来源
- [DigitalEmployeeWebWindow.xaml.cs](file://Windows/DigitalEmployeeWebWindow.xaml.cs)

章节来源
- [DigitalEmployeeWebWindow.xaml.cs](file://Windows/DigitalEmployeeWebWindow.xaml.cs)

### 面板集成与状态刷新
- 交互流程
  - 鼠标悬停员工卡片时，调用后端 API 获取最新状态，并更新指示点颜色与状态文本。
  - 点击卡片打开 WebView2 管理页面；提供“管理员工”入口打开本地管理窗口。
- 数据绑定
  - 员工选择菜单基于本地 DigitalEmployeeManager.Employees 渲染勾选状态。

```mermaid
sequenceDiagram
participant Panel as "NativeModePanel"
participant API as "DigitalEmployeeApiService"
participant BE as "后端服务"
participant UI as "UI线程"
Panel->>API : GetMyListAsync()
API->>BE : GET /api/digital-employee/my
BE-->>API : {code : 200, data : [...]}
API-->>Panel : RemoteDigitalEmployee[]
Panel->>UI : Dispatcher.Invoke更新状态色块与文本
```

图表来源
- [NativeModePanel.xaml.cs](file://Controls/NativeModePanel.xaml.cs)
- [DigitalEmployeeApiService.cs](file://Services/DigitalEmployeeApiService.cs)

章节来源
- [NativeModePanel.xaml.cs](file://Controls/NativeModePanel.xaml.cs)

### 内置 HTTP 服务
- 监听地址：http://127.0.0.1:{port}/
- 路由
  - GET / 或 /status：返回运行状态 JSON。
  - POST /notify：接收通知推送，内部调用 NotificationService 入队。
- 错误处理
  - 未匹配路由返回 404 JSON；异常时返回 500 并关闭响应。

```mermaid
flowchart TD
Req["收到HTTP请求"] --> Path["解析路径与方法"]
Path --> Check{"GET / 或 /status ?"}
Check -- 是 --> Status["构造状态JSON并返回200"]
Check -- 否 --> Notify{"POST /notify ?"}
Notify -- 是 --> ParseBody["解析JSON或整体正文"]
ParseBody --> Enqueue["Dispatcher.Invoke入队通知"]
Enqueue --> Ok["返回{ok:true}"]
Notify -- 否 --> NotFound["返回404 not found"]
```

图表来源
- [HttpServerService.cs](file://Services/HttpServerService.cs)

章节来源
- [HttpServerService.cs](file://Services/HttpServerService.cs)

### 本地 WebSocket 服务
- 监听地址：http://127.0.0.1:19191/
- 特性
  - 维护客户端连接字典与元数据（UniqId、Title、Url、TabId）。
  - 支持向指定客户端发送消息、广播消息、更新客户端元数据。
  - 非 WebSocket 请求返回 400。
- 生命周期
  - AcceptLoop 接受连接，HandleWebSocket 处理消息循环，断开时清理资源并触发事件。

```mermaid
sequenceDiagram
participant Client as "外部客户端"
participant WS as "WebSocketServerService"
participant UI as "UI线程"
Client->>WS : WebSocket握手
WS-->>Client : 建立连接
Client->>WS : 发送文本消息
WS-->>UI : MessageReceived事件(可订阅)
WS->>Client : SendAsync/BroadcastAsync
Client-->>WS : Close帧
WS-->>Client : 正常关闭并清理
```

图表来源
- [WebSocketServerService.cs](file://Services/WebSocketServerService.cs)

章节来源
- [WebSocketServerService.cs](file://Services/WebSocketServerService.cs)

### 应用启动与服务编排
- 启动顺序
  - 加载设置、窗口配置、插件、主题、虚拟桌面服务。
  - 根据配置启动 WebSocket、Backend WebSocket、通知服务、MCP、HTTP、全局热键、窗口使用时长采集等。
- 数字员工相关
  - 若 DataConnectionMode 为 extension，则启动本地 WebSocket 服务。
  - 若 EnableHttpServer 为真，则启动内置 HTTP 服务。

章节来源
- [App.xaml.cs](file://App.xaml.cs)

## 依赖关系分析
- 组件耦合
  - NativeModePanel 依赖 DigitalEmployeeApiService 与 DigitalEmployeeManager。
  - DigitalEmployeeWebWindow 依赖 App.AppSettings 中的 AccountToken。
  - App.xaml.cs 协调启动多个服务，形成松耦合的服务总线。
- 外部依赖
  - 后端服务 localhost:3007（数字员工 API 与前端页面）。
  - WebView2 运行时（用于承载前端页面）。
  - Newtonsoft.Json（JSON 序列化/反序列化）。

```mermaid
graph LR
Panel["NativeModePanel"] --> API["DigitalEmployeeApiService"]
Panel --> Manager["DigitalEmployeeManager"]
Panel --> WebWin["DigitalEmployeeWebWindow"]
WebWin --> AppCfg["App.AppSettings.Token"]
App --> HTTP["HttpServerService"]
App --> WS["WebSocketServerService"]
API --> Backend["后端服务(localhost:3007)"]
```

图表来源
- [NativeModePanel.xaml.cs](file://Controls/NativeModePanel.xaml.cs)
- [DigitalEmployeeApiService.cs](file://Services/DigitalEmployeeApiService.cs)
- [DigitalEmployeeWebWindow.xaml.cs](file://Windows/DigitalEmployeeWebWindow.xaml.cs)
- [App.xaml.cs](file://App.xaml.cs)

章节来源
- [NativeModePanel.xaml.cs](file://Controls/NativeModePanel.xaml.cs)
- [DigitalEmployeeApiService.cs](file://Services/DigitalEmployeeApiService.cs)
- [DigitalEmployeeWebWindow.xaml.cs](file://Windows/DigitalEmployeeWebWindow.xaml.cs)
- [App.xaml.cs](file://App.xaml.cs)

## 性能与可靠性
- 网络请求
  - HttpClient 复用与 15s 超时避免资源泄漏与长时间阻塞。
  - 统一响应解析减少重复逻辑，降低出错概率。
- UI 线程安全
  - 通知推送与状态更新通过 Dispatcher.Invoke 确保 UI 线程执行。
- 并发与连接管理
  - WebSocket 使用 ConcurrentDictionary 管理连接，断连时及时释放资源。
- 可扩展性
  - 服务以单例形式暴露 Instance，便于集中管理与测试替换。

[本节为通用指导，不直接分析具体文件]

## 故障排查指南
- 认证失败
  - 现象：LastAuthFailed 被置为 true，可能由于 401/403。
  - 排查：检查 App.AppSettings.AccountToken 是否为空或过期；确认后端服务可达。
- WebView2 初始化失败
  - 现象：弹窗提示初始化失败。
  - 排查：确认 WebView2 运行时已安装；检查 FrontendBaseUrl 是否正确。
- HTTP 服务不可用
  - 现象：/status 无法访问。
  - 排查：确认端口未被占用；检查 AppSettings.EnableHttpServer 与端口配置。
- WebSocket 连接失败
  - 现象：外部客户端无法连接 127.0.0.1:19191。
  - 排查：确认 DataConnectionMode 为 extension；检查防火墙与安全软件拦截。

章节来源
- [DigitalEmployeeApiService.cs](file://Services/DigitalEmployeeApiService.cs)
- [DigitalEmployeeWebWindow.xaml.cs](file://Windows/DigitalEmployeeWebWindow.xaml.cs)
- [HttpServerService.cs](file://Services/HttpServerService.cs)
- [WebSocketServerService.cs](file://Services/WebSocketServerService.cs)
- [App.xaml.cs](file://App.xaml.cs)

## 结论
数字员工 API 服务在本项目中形成了清晰的职责边界：模型层负责本地数据，服务层提供后端 API 客户端与本地服务，界面层提供管理与展示能力。通过统一的认证注入与响应解析，提升了稳定性与可维护性。配合内置 HTTP 与 WebSocket 服务，为外部系统与浏览器扩展提供了可靠的集成通道。

[本节为总结性内容，不直接分析具体文件]

## 附录：API 定义
- 获取我的数字员工列表
  - 方法：GET
  - 路径：/api/digital-employee/my
  - 请求头：Authorization: Bearer <token>
  - 响应体：{ code: 200, msg: string, data: RemoteDigitalEmployee[] }
- 更新我的员工设置
  - 方法：POST
  - 路径：/api/digital-employee/updateMySetting
  - 请求头：Authorization: Bearer <token>
  - 请求体：{ id: number, status?: string, teamName?: string, remark?: string }
  - 响应体：{ code: 200|其他, msg: string }

章节来源
- [DigitalEmployeeApiService.cs](file://Services/DigitalEmployeeApiService.cs)