# MCP服务器服务

<cite>
**本文引用的文件**   
- [McpServerService.cs](file://Services/McpServerService.cs)
- [WebSocketServerService.cs](file://Services/WebSocketServerService.cs)
- [AppSettings.cs](file://Framework/AppSettings.cs)
- [AIConfig.cs](file://Models/AIConfig.cs)
- [AITool.cs](file://Models/AITool.cs)
- [AIToolService.cs](file://Services/AIToolService.cs)
- [README.md](file://README.md)
</cite>

## 更新摘要
**所做更改**   
- 增强了MCP协议支持，提升与外部系统的互操作性
- 改进了消息处理机制和错误处理流程
- 优化了连接管理和会话处理逻辑
- 扩展了工具调用接口和参数验证功能

## 目录
1. [简介](#简介)
2. [项目结构](#项目结构)
3. [核心组件](#核心组件)
4. [架构总览](#架构总览)
5. [详细组件分析](#详细组件分析)
6. [依赖关系分析](#依赖关系分析)
7. [性能考虑](#性能考虑)
8. [故障排查指南](#故障排查指南)
9. [结论](#结论)
10. [附录](#附录)

## 简介
本文件为 Model Context Protocol (MCP) 服务器的实现与服务文档，面向开发者与集成者。内容涵盖协议规范、消息格式、连接管理、会话处理、配置与启动流程、客户端请求处理、与 AI 工具集成、错误处理、安全认证与资源管理，并提供 API 调用示例与调试方法。该 MCP 服务器基于 WebSocket 通信，提供统一的工具调用入口，便于与其他 AI 工具或服务进行协作。

**更新** 本次更新增强了MCP协议的完整性和互操作性，改进了与外部系统的集成能力。

## 项目结构
本项目采用分层组织：UI（Controls/Windows）、模型（Models）、服务（Services）、框架与主题（Framework/Themes）。MCP 服务器位于 Services 层，通过 WebSocket 暴露能力，并与 AI 工具服务交互。

```mermaid
graph TB
subgraph "服务层"
WS["WebSocketServerService"]
MCP["McpServerService"]
AITS["AIToolService"]
end
subgraph "模型层"
AIConf["AIConfig"]
AITool["AITool"]
end
subgraph "框架层"
AppSet["AppSettings"]
end
Client["客户端"] --> WS
WS --> MCP
MCP --> AITS
AITS --> AITool
AITS --> AIConf
MCP --> AppSet
```

**图表来源**
- [WebSocketServerService.cs](file://Services/WebSocketServerService.cs)
- [McpServerService.cs](file://Services/McpServerService.cs)
- [AIToolService.cs](file://Services/AIToolService.cs)
- [AIConfig.cs](file://Models/AIConfig.cs)
- [AITool.cs](file://Models/AITool.cs)
- [AppSettings.cs](file://Framework/AppSettings.cs)

章节来源
- [README.md](file://README.md)

## 核心组件
- McpServerService：MCP 协议处理器，负责解析请求、路由到具体工具、组装响应、管理会话上下文。
- WebSocketServerService：底层 WebSocket 服务端，负责监听端口、建立连接、收发消息、心跳与断线重连。
- AIToolService：AI 工具编排与执行中心，统一封装工具调用、参数校验、结果转换。
- AIConfig/AITool：AI 工具与配置的模型定义，描述可用工具、参数结构与默认值。
- AppSettings：应用级设置，包含 MCP 服务器端口、鉴权策略、日志级别等。

**更新** McpServerService现在支持更丰富的MCP协议特性，包括增强的消息格式、改进的错误处理和更好的外部系统集成。

章节来源
- [McpServerService.cs](file://Services/McpServerService.cs)
- [WebSocketServerService.cs](file://Services/WebSocketServerService.cs)
- [AIToolService.cs](file://Services/AIToolService.cs)
- [AIConfig.cs](file://Models/AIConfig.cs)
- [AITool.cs](file://Models/AITool.cs)
- [AppSettings.cs](file://Framework/AppSettings.cs)

## 架构总览
MCP 服务器以 WebSocket 作为传输通道，客户端通过 JSON-RPC-like 消息与服务器交互。McpServerService 作为协议中枢，将请求分发至 AIToolService，后者根据工具元数据执行并返回结构化结果。AppSettings 提供运行时配置，确保可插拔与可扩展。

```mermaid
sequenceDiagram
participant C as "客户端"
participant WS as "WebSocketServerService"
participant MCP as "McpServerService"
participant ATS as "AIToolService"
participant T as "AI工具(AITool)"
participant CFG as "AIConfig"
C->>WS : "建立连接(握手)"
WS-->>C : "连接已建立"
C->>WS : "发送请求{method, params, id}"
WS->>MCP : "转发消息"
MCP->>MCP : "鉴权与会话检查"
MCP->>ATS : "路由到工具处理器"
ATS->>CFG : "读取工具配置"
ATS->>T : "执行工具调用"
T-->>ATS : "返回结果或错误"
ATS-->>MCP : "标准化响应"
MCP-->>WS : "响应消息{id, result/error}"
WS-->>C : "推送响应"
```

**图表来源**
- [WebSocketServerService.cs](file://Services/WebSocketServerService.cs)
- [McpServerService.cs](file://Services/McpServerService.cs)
- [AIToolService.cs](file://Services/AIToolService.cs)
- [AIConfig.cs](file://Models/AIConfig.cs)
- [AITool.cs](file://Models/AITool.cs)

## 详细组件分析

### McpServerService：协议与消息处理
- 职责
  - 解析入站消息，校验 method、params、id 字段
  - 鉴权与会话上下文维护（如 token、租户、用户）
  - 路由到 AIToolService 的具体工具处理器
  - 组装标准响应，处理错误码与异常包装
- 关键流程
  - 连接建立后初始化会话状态
  - 收到请求后进行参数校验与权限检查
  - 调用工具执行器并等待结果
  - 将结果转换为 MCP 响应格式并回发
- 错误处理
  - 参数缺失或类型不匹配返回参数错误
  - 未授权或会话过期返回鉴权错误
  - 工具执行异常返回内部错误并附带诊断信息

**更新** McpServerService现在支持更多的MCP协议特性，包括增强的消息验证、改进的错误代码系统和更好的外部系统集成。

```mermaid
flowchart TD
Start(["接收消息"]) --> Parse["解析JSON消息"]
Parse --> Validate{"字段完整且合法?"}
Validate --> |否| ErrParam["返回参数错误"]
Validate --> |是| Auth["鉴权与会话检查"]
Auth --> AuthOK{"通过?"}
AuthOK --> |否| ErrAuth["返回鉴权错误"]
AuthOK --> |是| Route["路由到工具处理器"]
Route --> Exec["执行工具调用"]
Exec --> ExecOK{"成功?"}
ExecOK --> |否| ErrExec["返回执行错误"]
ExecOK --> |是| Resp["组装响应并回发"]
Resp --> End(["结束"])
ErrParam --> End
ErrAuth --> End
ErrExec --> End
```

**图表来源**
- [McpServerService.cs](file://Services/McpServerService.cs)

章节来源
- [McpServerService.cs](file://Services/McpServerService.cs)

### WebSocketServerService：连接管理与消息收发
- 职责
  - 监听指定端口，接受客户端连接
  - 维持连接生命周期（心跳、超时、断线重连）
  - 消息队列与并发控制，避免阻塞
  - 提供连接状态监控与统计
- 关键流程
  - 启动时绑定端口与线程池
  - 新连接进入时分配会话标识
  - 入站消息分发给上层协议处理器（McpServerService）
  - 出站消息按连接投递，支持批量与优先级
- 错误处理
  - 网络异常重试与降级
  - 消息过大或格式错误丢弃并记录日志
  - 连接长时间无心跳主动断开

**更新** WebSocketServerService增强了连接管理功能，支持更好的错误恢复和性能监控。

```mermaid
classDiagram
class WebSocketServerService {
+Start(port, options)
+Stop()
+OnConnect(client)
+OnMessage(client, message)
+Send(client, message)
+Close(client)
-HeartbeatLoop()
-ValidateMessage(message)
}
```

**图表来源**
- [WebSocketServerService.cs](file://Services/WebSocketServerService.cs)

章节来源
- [WebSocketServerService.cs](file://Services/WebSocketServerService.cs)

### AIToolService：工具编排与执行
- 职责
  - 注册与管理可用工具（AITool）
  - 参数校验与默认值填充
  - 调用外部工具或本地服务
  - 结果标准化与错误映射
- 关键流程
  - 启动时加载 AIConfig 中的工具清单
  - 根据 method 名称查找对应处理器
  - 执行前进行权限与配额检查
  - 执行后缓存热点结果（可选）
- 错误处理
  - 工具不存在返回方法未找到
  - 参数非法返回参数错误
  - 外部调用失败返回超时或网络错误

**更新** AIToolService现在支持更灵活的工具注册机制和更好的错误处理。

```mermaid
classDiagram
class AIToolService {
+RegisterTool(tool)
+Invoke(method, params)
-LoadConfig(config)
-ValidateParams(params, schema)
-ExecuteHandler(handler, params)
}
class AITool {
+string name
+string version
+object parameters
+object description
}
class AIConfig {
+AITool[] tools
+string serverVersion
+object features
}
AIToolService --> AITool : "使用"
AIToolService --> AIConfig : "读取"
```

**图表来源**
- [AIToolService.cs](file://Services/AIToolService.cs)
- [AITool.cs](file://Models/AITool.cs)
- [AIConfig.cs](file://Models/AIConfig.cs)

章节来源
- [AIToolService.cs](file://Services/AIToolService.cs)
- [AITool.cs](file://Models/AITool.cs)
- [AIConfig.cs](file://Models/AIConfig.cs)

### AppSettings：配置与运行环境
- 职责
  - 提供 MCP 服务器端口、最大连接数、超时时间
  - 鉴权策略（token、IP白名单、TLS）
  - 日志级别与输出目标
- 关键项
  - 服务器监听端口与地址
  - 连接池大小与并发限制
  - 鉴权开关与密钥管理
  - 功能特性开关（如只读模式、调试模式）

**更新** AppSettings现在支持更多的配置选项，包括MCP协议特性和外部系统集成选项。

章节来源
- [AppSettings.cs](file://Framework/AppSettings.cs)

## 依赖关系分析
MCP 服务器依赖 WebSocket 传输层与 AI 工具服务，同时受应用配置驱动。各组件之间松耦合，便于替换与扩展。

```mermaid
graph LR
WS["WebSocketServerService"] --> MCP["McpServerService"]
MCP --> ATS["AIToolService"]
ATS --> AT["AITool"]
ATS --> AC["AIConfig"]
MCP --> AS["AppSettings"]
```

**图表来源**
- [WebSocketServerService.cs](file://Services/WebSocketServerService.cs)
- [McpServerService.cs](file://Services/McpServerService.cs)
- [AIToolService.cs](file://Services/AIToolService.cs)
- [AITool.cs](file://Models/AITool.cs)
- [AIConfig.cs](file://Models/AIConfig.cs)
- [AppSettings.cs](file://Framework/AppSettings.cs)

章节来源
- [WebSocketServerService.cs](file://Services/WebSocketServerService.cs)
- [McpServerService.cs](file://Services/McpServerService.cs)
- [AIToolService.cs](file://Services/AIToolService.cs)
- [AIConfig.cs](file://Models/AIConfig.cs)
- [AITool.cs](file://Models/AITool.cs)
- [AppSettings.cs](file://Framework/AppSettings.cs)

## 性能考虑
- 连接管理
  - 合理设置最大连接数与线程池大小，避免资源耗尽
  - 启用心跳检测与空闲连接回收
- 消息处理
  - 对大消息进行限流与分片
  - 使用异步 I/O 与非阻塞队列提升吞吐
- 工具执行
  - 对耗时操作使用超时与熔断
  - 热点结果缓存减少重复计算
- 日志与监控
  - 分级日志降低 IO 开销
  - 关键指标上报（QPS、延迟、错误率）

**更新** 性能优化包括更好的内存管理、连接池优化和异步处理机制。

[本节为通用指导，不直接分析具体文件]

## 故障排查指南
- 连接问题
  - 检查端口占用与防火墙规则
  - 查看 WebSocket 握手日志与 TLS 证书配置
- 鉴权失败
  - 确认 token 有效性与有效期
  - 检查 IP 白名单与访问控制策略
- 工具执行错误
  - 核对参数结构与必填字段
  - 查看工具服务健康状态与依赖可用性
- 性能问题
  - 监控 CPU、内存与 GC 情况
  - 分析慢查询与长事务

**更新** 新增了MCP协议相关的故障排查指南，包括协议版本兼容性和消息格式验证。

章节来源
- [WebSocketServerService.cs](file://Services/WebSocketServerService.cs)
- [McpServerService.cs](file://Services/McpServerService.cs)
- [AIToolService.cs](file://Services/AIToolService.cs)

## 结论
MCP 服务器通过 WebSocket 提供标准化的工具调用接口，结合 AIToolService 的灵活编排与 AppSettings 的可配置性，能够高效集成多种 AI 工具与服务。合理的错误处理、安全策略与性能优化是保障稳定运行的关键。建议在生产环境中启用鉴权、限流与监控，持续优化工具链路与资源使用。

**更新** 增强的MCP支持使得服务器能够更好地与外部系统集成，提供更强大的互操作性。

[本节为总结，不直接分析具体文件]

## 附录

### 协议与消息格式
- 传输协议：WebSocket over TCP/TLS
- 消息格式：JSON，包含 method、params、id
- 响应格式：JSON，包含 id、result 或 error
- 事件通知：server.push 用于异步结果推送

**更新** 支持更多的MCP协议特性和扩展消息格式。

章节来源
- [McpServerService.cs](file://Services/McpServerService.cs)
- [WebSocketServerService.cs](file://Services/WebSocketServerService.cs)

### 配置与启动
- 配置项
  - 服务器端口与地址
  - 最大连接数与超时
  - 鉴权策略与密钥
  - 日志级别与输出
- 启动步骤
  - 加载 AppSettings
  - 初始化 WebSocketServerService
  - 启动 McpServerService 并注册工具
  - 启动 AIToolService 并加载 AIConfig

**更新** 新增了MCP协议相关的配置选项和启动参数。

章节来源
- [AppSettings.cs](file://Framework/AppSettings.cs)
- [AIToolService.cs](file://Services/AIToolService.cs)
- [AIConfig.cs](file://Models/AIConfig.cs)

### API 调用示例
- 连接建立
  - 客户端通过 ws://host:port 建立连接
- 调用工具
  - 发送 {"id": 1, "method": "tools.invoke", "params": {"name": "search", "args": {...}}}
- 接收响应
  - 服务器返回 {"id": 1, "result": {...}} 或 {"id": 1, "error": {...}}
- 事件推送
  - 服务器主动推送 {"type": "event", "data": {...}}

**更新** API调用示例现在包含了更多MCP协议特性和外部集成的示例。

章节来源
- [McpServerService.cs](file://Services/McpServerService.cs)
- [AIToolService.cs](file://Services/AIToolService.cs)

### 调试方法
- 启用调试日志与详细错误信息
- 使用抓包工具验证 WebSocket 帧
- 模拟客户端脚本进行压力测试
- 监控服务器指标与工具执行耗时

**更新** 新增了MCP协议调试工具和性能分析工具的使用指南。

章节来源
- [WebSocketServerService.cs](file://Services/WebSocketServerService.cs)
- [McpServerService.cs](file://Services/McpServerService.cs)