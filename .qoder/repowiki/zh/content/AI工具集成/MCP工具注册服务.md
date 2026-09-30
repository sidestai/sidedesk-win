# MCP工具注册服务

<cite>
**本文引用的文件**
- [McpToolRegistryService.cs](file://Services/McpToolRegistryService.cs)
- [McpServerService.cs](file://Services/McpServerService.cs)
- [BackendWebSocketService.cs](file://Services/BackendWebSocketService.cs)
- [AIToolService.cs](file://Services/AIToolService.cs)
- [Constants.cs](file://Constants.cs)
</cite>

## 更新摘要
**变更内容**
- 从定时轮询模式升级为WebSocket推送通知机制
- 实现延迟刷新机制，合并多次推送避免重复拉取
- 添加离线检测，避免无效重试刷后端日志
- 优化网络开销，提升性能和用户体验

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
本文件聚焦于 SideDesk 的 MCP（Model Context Protocol）工具注册服务，说明其如何通过WebSocket推送通知机制统一管理"服务端清单/本地预置/内置硬编码"三类工具来源，并在登录态变化或清单变更时动态重建 MCP Server 的工具列表，使 AI 助手与外部调用方始终获得一致、可配置的工具能力。

**已更新** 服务已从传统的定时轮询模式升级为基于WebSocket的实时推送机制，显著提升了响应速度和系统效率。

## 项目结构
围绕 MCP 工具注册的核心代码分布在 Services 层：
- McpToolRegistryService：负责工具清单的拉取、缓存、哈希比对、事件通知与生效策略，现以WebSocket推送为主、轮询兜底。
- BackendWebSocketService：提供后端WebSocket连接管理，支持自动重连、心跳保活和断线检测。
- McpServerService：基于 MinimalMcp 提供 HTTP/SSE 接口，按当前注册表动态注册工具与资源。
- AIToolService：统一的工具定义与执行实现，被 MCP Server 与 AI Chat 共享。
- Constants：集中后端 API 基址等常量。

```mermaid
graph TB
subgraph "服务层"
REG["McpToolRegistryService<br/>工具注册表"]
WS["BackendWebSocketService<br/>WebSocket客户端"]
SRV["McpServerService<br/>MCP HTTP/SSE 服务"]
TOOL["AIToolService<br/>工具定义与执行"]
end
CONST["Constants<br/>后端API基址"]
REG --> CONST
REG --> WS
REG --> SRV
SRV --> TOOL
```

**图表来源**
- [McpToolRegistryService.cs:35-77](file://Services/McpToolRegistryService.cs#L35-L77)
- [BackendWebSocketService.cs:19-73](file://Services/BackendWebSocketService.cs#L19-L73)
- [McpServerService.cs:10-42](file://Services/McpServerService.cs#L10-L42)
- [AIToolService.cs:10-45](file://Services/AIToolService.cs#L10-L45)
- [Constants.cs:11-21](file://Constants.cs#L11-L21)

**章节来源**
- [McpToolRegistryService.cs:35-77](file://Services/McpToolRegistryService.cs#L35-L77)
- [BackendWebSocketService.cs:19-73](file://Services/BackendWebSocketService.cs#L19-L73)
- [McpServerService.cs:10-42](file://Services/McpServerService.cs#L10-L42)
- [AIToolService.cs:10-45](file://Services/AIToolService.cs#L10-L45)
- [Constants.cs:11-21](file://Constants.cs#L11-L21)

## 核心组件
- 工具定义模型：McpToolDef（名称、描述、参数Schema、启用状态、是否内置、更新时间）。
- 注册表服务：单例、WebSocket推送监听、延迟刷新合并、轮询兜底、哈希检测、事件通知、多来源切换。
- WebSocket服务：长连接管理、自动重连、心跳保活、消息分发。
- MCP 服务：监听端口、构建应用、动态注册工具与资源、按需重启。
- 工具服务：统一工具定义与执行入口，供 MCP 与 AI Chat 复用。

**章节来源**
- [McpToolRegistryService.cs:15-70](file://Services/McpToolRegistryService.cs#L15-L70)
- [BackendWebSocketService.cs:19-73](file://Services/BackendWebSocketService.cs#L19-L73)
- [McpServerService.cs:10-42](file://Services/McpServerService.cs#L10-L42)
- [AIToolService.cs:10-45](file://Services/AIToolService.cs#L10-L45)

## 架构总览
MCP 工具注册服务的整体流程如下：
- 启动后建立WebSocket长连接到后端，监听 mcp_registry_changed 事件。
- 收到推送后通过延迟刷新机制（500ms）合并多次推送，避免重复拉取。
- 每10分钟进行一次轮询作为兜底，确保在推送丢失时仍能同步。
- 已登录时优先使用云端清单；未登录时优先使用本地下载的官方配置；均不可用时回退到内置硬编码。
- 当清单内容发生变化（哈希不同），触发 RegistryChanged 事件，MCP 服务收到后自动重启以重新注册工具。
- MCP 服务通过 MinimalMcp 暴露 HTTP/SSE，将工具映射为函数调用，统一委托给 AIToolService 执行。

```mermaid
sequenceDiagram
participant App as "应用"
participant Reg as "McpToolRegistryService"
participant WS as "BackendWebSocketService"
participant Srv as "McpServerService"
participant Tool as "AIToolService"
participant API as "后端 /api/mcp-tool"
App->>Reg : 初始化并启动定时器
Reg->>WS : 建立WebSocket连接
loop 实时推送
WS-->>Reg : mcp_registry_changed 事件
Reg->>Reg : 延迟500ms合并推送
Reg->>API : GET /list (带Token)
API-->>Reg : 返回工具清单
Reg->>Reg : 计算哈希并比较
alt 清单变化或未激活
Reg-->>Srv : 触发 RegistryChanged
Srv->>Srv : Restart()
Srv->>Tool : 读取工具定义/执行
end
end
Note over Reg,WS : 每10分钟轮询一次作为兜底
Note over Reg,Srv : 未登录时回退本地预置或内置
```

**图表来源**
- [McpToolRegistryService.cs:72-129](file://Services/McpToolRegistryService.cs#L72-L129)
- [BackendWebSocketService.cs:142-229](file://Services/BackendWebSocketService.cs#L142-L229)
- [McpServerService.cs:30-42](file://Services/McpServerService.cs#L30-L42)
- [McpServerService.cs:95-120](file://Services/McpServerService.cs#L95-L120)
- [AIToolService.cs:10-45](file://Services/AIToolService.cs#L10-L45)

## 详细组件分析

### McpToolRegistryService（工具注册表服务）
职责
- 维护工具清单（含启用状态）、来源标记（server/local/builtin）、版本与更新时间。
- 监听WebSocket推送的 mcp_registry_changed 事件，实现实时刷新。
- 实现延迟刷新机制，合并短时间内的多次推送。
- 每10分钟轮询一次作为兜底，确保推送丢失时仍能同步。
- 未登录时加载本地预置配置，否则回退内置。
- 清单变化时触发事件，驱动 MCP 服务重建。

关键行为
- **WebSocket推送监听**：订阅 BackendWebSocketService.MessageReceived 事件，解析 mcp_registry_changed 消息。
- **延迟刷新合并**：OnRegistryChangedPush 方法实现500ms延迟合并，避免连续操作时的重复拉取。
- **轮询兜底**：每10分钟调用 SyncAsync，仅在在线状态下发送请求，避免无效重试。
- **种子同步**：首次会话将内置工具定义上传至服务端进行 upsert。
- **本地预置**：下载并保存 mcp-tools-preset.json，未登录时立即生效。
- **哈希检测**：对工具集合生成 MD5 哈希，仅当变化时更新并触发事件。
- **获取生效定义**：对外暴露 GetActiveToolDefinitions，用于 AI Chat 与 MCP 消费。

```mermaid
flowchart TD
Start(["SyncAsync 开始"]) --> CheckLogin{"是否已登录?"}
CheckLogin -- 否 --> ApplyLocal["ApplyLocalPresetOrClear()<br/>加载本地预置或清空"]
CheckLogin -- 是 --> Seed{"是否首次会话?"}
Seed -- 是 --> UploadSeed["SeedBuiltinAsync()<br/>上传内置工具种子"]
Seed -- 否 --> Fetch["FetchListAsync()<br/>拉取云端清单"]
UploadSeed --> Fetch
Fetch --> Hash["ComputeHash()<br/>计算清单哈希"]
Hash --> Changed{"是否变化?"}
Changed -- 是 --> Update["更新_tools/_hash<br/>IsActive=true, Source=server"]
Changed -- 否 --> End
Update --> Notify["RegistryChanged?.Invoke()"]
ApplyLocal --> LocalActive{"本地预置有效?"}
LocalActive -- 是 --> SetLocal["IsActive=true, Source=local<br/>RegistryChanged"]
LocalActive -- 否 --> Fallback["Source=builtin<br/>清空/tools, IsActive=false<br/>RegistryChanged"]
Notify --> End(["结束"])
Fallback --> End
```

**图表来源**
- [McpToolRegistryService.cs:72-129](file://Services/McpToolRegistryService.cs#L72-L129)
- [McpToolRegistryService.cs:135-167](file://Services/McpToolRegistryService.cs#L135-L167)
- [McpToolRegistryService.cs:169-238](file://Services/McpToolRegistryService.cs#L169-L238)
- [McpToolRegistryService.cs:247-319](file://Services/McpToolRegistryService.cs#L247-L319)

**章节来源**
- [McpToolRegistryService.cs:35-77](file://Services/McpToolRegistryService.cs#L35-L77)
- [McpToolRegistryService.cs:79-129](file://Services/McpToolRegistryService.cs#L79-L129)
- [McpToolRegistryService.cs:135-167](file://Services/McpToolRegistryService.cs#L135-L167)
- [McpToolRegistryService.cs:169-238](file://Services/McpToolRegistryService.cs#L169-L238)
- [McpToolRegistryService.cs:247-319](file://Services/McpToolRegistryService.cs#L247-L319)
- [McpToolRegistryService.cs:321-346](file://Services/McpToolRegistryService.cs#L321-L346)

### BackendWebSocketService（后端WebSocket服务）
职责
- 建立与维护后端WebSocket长连接，支持自动重连和心跳保活。
- 处理连接状态变化，触发 Connected 和 Disconnected 事件。
- 接收后端推送的消息，分发到各订阅者。
- 支持访客模式和已登录模式的连接。

关键行为
- **智能连接**：根据环境自动选择直连或网关连接，携带deviceId标识。
- **自动重连**：指数退避算法，最大10次重连尝试。
- **心跳保活**：每30秒发送ping消息保持连接活跃。
- **消息分发**：接收文本消息后触发 MessageReceived 事件。

**章节来源**
- [BackendWebSocketService.cs:19-73](file://Services/BackendWebSocketService.cs#L19-L73)
- [BackendWebSocketService.cs:142-229](file://Services/BackendWebSocketService.cs#L142-L229)
- [BackendWebSocketService.cs:234-267](file://Services/BackendWebSocketService.cs#L234-L267)
- [BackendWebSocketService.cs:298-316](file://Services/BackendWebSocketService.cs#L298-L316)

### McpServerService（MCP 服务端）
职责
- 提供 MCP HTTP/SSE 服务，监听固定端口。
- 根据注册表动态注册工具与资源；清单变化时自动重启以刷新工具列表。
- 将工具调用统一委派给 AIToolService 执行。

关键行为
- 订阅注册表事件：在运行中收到事件时异步重启。
- 构建应用：若注册表生效且存在启用工具，则按参数 Schema 解析参数名并动态注册；否则注册内置工具集。
- 资源注册：提供系统状态、窗口配置等资源端点。

```mermaid
sequenceDiagram
participant Reg as "McpToolRegistryService"
participant Srv as "McpServerService"
participant MApp as "MinimalMcp App"
participant Tool as "AIToolService"
Reg-->>Srv : RegistryChanged
Srv->>Srv : Restart()
Srv->>Srv : BuildMcpApp()
alt 注册表生效且有启用工具
Srv->>MApp : AddTool(动态, 参数由Schema解析)
Srv->>MApp : AddResource(...)
else 未登录/无启用工具
Srv->>MApp : AddTool(内置工具集)
Srv->>MApp : AddResource(...)
end
MApp-->>Tool : 工具执行委托
```

**图表来源**
- [McpServerService.cs:30-42](file://Services/McpServerService.cs#L30-L42)
- [McpServerService.cs:44-100](file://Services/McpServerService.cs#L44-L100)
- [McpServerService.cs:102-177](file://Services/McpServerService.cs#L102-L177)
- [McpServerService.cs:210-292](file://Services/McpServerService.cs#L210-L292)

**章节来源**
- [McpServerService.cs:10-42](file://Services/McpServerService.cs#L10-L42)
- [McpServerService.cs:44-100](file://Services/McpServerService.cs#L44-L100)
- [McpServerService.cs:102-177](file://Services/McpServerService.cs#L102-L177)
- [McpServerService.cs:179-208](file://Services/McpServerService.cs#L179-L208)
- [McpServerService.cs:210-292](file://Services/McpServerService.cs#L210-L292)

### AIToolService（工具定义与执行）
职责
- 提供 OpenAI function calling 格式的工具定义数组。
- 统一执行工具调用，返回 JSON 字符串结果。
- 实现各类工具逻辑（设置、布局、便签、剪贴板、番茄钟等），被 MCP 与 AI Chat 共用。

关键点
- 工具定义集中管理，便于 MCP 与服务端种子同步。
- 执行器支持未知工具的错误返回，保证健壮性。
- 部分操作需切换到 UI 线程（如主题切换、布局切换、面板刷新）。

**章节来源**
- [AIToolService.cs:10-45](file://Services/AIToolService.cs#L10-L45)
- [AIToolService.cs:47-90](file://Services/AIToolService.cs#L47-L90)
- [AIToolService.cs:92-748](file://Services/AIToolService.cs#L92-L748)

## 依赖关系分析
- McpToolRegistryService 依赖 Constants.URLs.ServerBaseUrl 确定后端 API 地址。
- McpToolRegistryService 依赖 BackendWebSocketService 接收实时推送通知。
- McpServerService 依赖 McpToolRegistryService 的事件来感知清单变化并重启。
- McpServerService 与 AIToolService 解耦：通过统一执行入口完成工具调用。
- AIToolService 依赖应用状态（App、WindowConfigs、WebSocketServerService 等）实现具体功能。

```mermaid
graph LR
C["Constants<br/>URLs.ServerBaseUrl"] --> R["McpToolRegistryService"]
R --> |WebSocket推送| W["BackendWebSocketService"]
R --> |事件| S["McpServerService"]
S --> T["AIToolService"]
```

**图表来源**
- [Constants.cs:11-21](file://Constants.cs#L11-L21)
- [McpToolRegistryService.cs:35-77](file://Services/McpToolRegistryService.cs#L35-L77)
- [BackendWebSocketService.cs:19-73](file://Services/BackendWebSocketService.cs#L19-L73)
- [McpServerService.cs:30-42](file://Services/McpServerService.cs#L30-L42)
- [McpServerService.cs:102-177](file://Services/McpServerService.cs#L102-L177)

**章节来源**
- [Constants.cs:11-21](file://Constants.cs#L11-L21)
- [McpToolRegistryService.cs:35-77](file://Services/McpToolRegistryService.cs#L35-L77)
- [BackendWebSocketService.cs:19-73](file://Services/BackendWebSocketService.cs#L19-L73)
- [McpServerService.cs:30-42](file://Services/McpServerService.cs#L30-L42)
- [McpServerService.cs:102-177](file://Services/McpServerService.cs#L102-L177)

## 性能与可靠性
- **实时推送**：通过WebSocket实现毫秒级响应，替代传统轮询的高延迟。
- **延迟合并**：500ms延迟刷新机制，合并短时间内多次推送，减少网络请求。
- **智能轮询**：每10分钟轮询一次作为兜底，仅在在线状态下发送请求。
- **增量更新**：通过哈希比对仅在清单变化时触发重建，减少不必要的重启。
- **超时控制**：HTTP 请求设置合理超时，避免阻塞主流程。
- **容错处理**：网络异常、JSON 解析异常均有捕获与降级策略（保持现状或回退内置）。
- **自动重连**：WebSocket支持指数退避重连，最大10次尝试，确保连接稳定性。
- **心跳保活**：每30秒发送ping消息，防止连接超时断开。
- **线程安全**：工具列表读写加锁，事件触发在后台任务中进行，避免 UI 线程阻塞。

## 故障排查指南
常见问题与建议
- **无法建立WebSocket连接**：检查网络连接和后端地址（Constants.URLs.ServerBaseUrl），确认防火墙设置允许WebSocket连接。
- **推送消息未生效**：查看是否收到 mcp_registry_changed 事件；检查延迟刷新机制是否正常工作。
- **无法拉取云端清单**：检查网络连通性与后端地址，确认 Token 有效；查看WebSocket连接状态。
- **未登录模式无工具**：确认本地预置文件是否存在且格式正确；否则将回退内置。
- **工具未生效**：查看是否触发了 RegistryChanged；必要时手动触发 DownloadPresetAsync 或重启应用。
- **MCP 服务未启动**：确认 IsRunning 状态；若端口占用或启动失败，查看调试输出中的异常信息。
- **工具执行报错**：检查 AIToolService.ExecuteTool 返回的 error 字段，定位参数或业务逻辑问题。
- **频繁重连**：检查网络连接稳定性；查看重连日志了解具体原因。

**章节来源**
- [McpToolRegistryService.cs:79-129](file://Services/McpToolRegistryService.cs#L79-L129)
- [McpToolRegistryService.cs:201-238](file://Services/McpToolRegistryService.cs#L201-L238)
- [BackendWebSocketService.cs:142-229](file://Services/BackendWebSocketService.cs#L142-L229)
- [McpServerService.cs:44-100](file://Services/McpServerService.cs#L44-L100)
- [AIToolService.cs:47-90](file://Services/AIToolService.cs#L47-L90)

## 结论
MCP 工具注册服务通过WebSocket推送通知机制，结合延迟刷新合并和轮询兜底策略，实现了工具能力的实时管理与高效更新。相比传统的定时轮询模式，新方案显著降低了网络开销和响应延迟，同时保持了系统的可靠性和容错能力。McpServerService 与 AIToolService 的解耦设计确保了工具定义与执行的复用性与一致性，为 AI 助手与外部调用提供了稳定可靠的扩展能力。

**已更新** 新的WebSocket推送机制使得工具配置变更能够即时反映到系统中，大幅提升了用户体验和系统性能。