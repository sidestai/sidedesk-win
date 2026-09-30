# AI工具服务

<cite>
**本文档引用的文件**   
- [AIToolService.cs](file://Services/AIToolService.cs)
- [McpServerService.cs](file://Services/McpServerService.cs)
- [McpToolRegistryService.cs](file://Services/McpToolRegistryService.cs)
- [AIConfig.cs](file://Models/AIConfig.cs)
- [AITool.cs](file://Models/AITool.cs)
- [App.xaml.cs](file://App.xaml.cs)
- [Settings.cs](file://Settings.cs)
</cite>

## 更新摘要
**所做更改**   
- 新增MCP（Model Context Protocol）工具集成支持，提供标准化的工具调用接口
- 实现动态工具注册机制，支持运行时工具发现和加载
- 增强用户账户级别的工具配置管理，支持云端同步
- 扩展AI工具服务功能，新增剪贴板历史、番茄闹钟等实用工具
- 改进工具执行引擎，支持更复杂的参数处理和错误处理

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
本文件面向开发者与集成者，系统化阐述AI工具服务的整体设计与实现要点。重点覆盖：
- AIToolService的核心职责：工具调用调度、请求路由、响应处理
- MCP协议集成：标准化工具接口和服务端通信
- 架构设计模式：工厂模式（工具实例化）、策略模式（不同提供商适配器）
- 错误处理机制：重试逻辑、超时控制、异常分类与恢复
- 可观测性：性能监控、日志记录、调试支持
- 扩展指南：如何新增一个AI服务提供商适配器
- 并发与资源管理：线程模型、限流、连接池、内存与句柄释放

**更新** 本次更新引入了完整的MCP工具集成支持，增强了工具注册机制的动态加载能力，并支持用户账户级别的工具配置管理。

## 项目结构
本项目采用分层组织方式，AI相关能力集中在Services与Models两个目录：
- Services层：承载运行时服务，如AIToolService负责工具编排与调度，McpServerService提供MCP协议支持
- Models层：承载配置与实体，如AIConfig描述提供商配置，AITool描述工具元数据与参数

```mermaid
graph TB
subgraph "应用入口"
App["App.xaml.cs"]
MainWindow["MainWindow.xaml.cs"]
end
subgraph "服务层"
AIToolSvc["AIToolService.cs"]
McpServer["McpServerService.cs"]
McpRegistry["McpToolRegistryService.cs"]
end
subgraph "模型层"
AIConfig["AIConfig.cs"]
AITool["AITool.cs"]
end
App --> AIToolSvc
App --> McpServer
App --> McpRegistry
AIToolSvc --> AIConfig
AIToolSvc --> AITool
McpServer --> AIToolSvc
McpRegistry --> AIToolSvc
```

图表来源
- [App.xaml.cs](file://App.xaml.cs)
- [AIToolService.cs](file://Services/AIToolService.cs)
- [McpServerService.cs](file://Services/McpServerService.cs)
- [McpToolRegistryService.cs](file://Services/McpToolRegistryService.cs)
- [AIConfig.cs](file://Models/AIConfig.cs)
- [AITool.cs](file://Models/AITool.cs)

章节来源
- [AIToolService.cs](file://Services/AIToolService.cs)
- [McpServerService.cs](file://Services/McpServerService.cs)
- [McpToolRegistryService.cs](file://Services/McpToolRegistryService.cs)
- [AIConfig.cs](file://Models/AIConfig.cs)
- [AITool.cs](file://Models/AITool.cs)
- [App.xaml.cs](file://App.xaml.cs)

## 核心组件
- **AIToolService**：统一入口，负责工具生命周期管理、请求路由、重试与超时、结果聚合与回退、监控与日志
- **McpServerService**：MCP协议服务端，通过HTTP/SSE暴露SideDesk核心功能供AI助手或外部工具调用
- **McpToolRegistryService**：工具注册表服务，管理用户级工具配置，支持云端同步和本地预置配置
- **AIConfig**：声明式配置，包含提供商密钥、端点、模型、速率限制、超时等
- **AITool**：工具定义，包含名称、版本、输入输出Schema、默认参数、适配器等

关键职责划分
- **路由与调度**：根据工具名与提供商选择具体适配器，执行调用并返回结果
- **策略与工厂**：通过工厂创建适配器实例，按策略选择重试/熔断/降级路径
- **MCP集成**：提供标准化的工具接口，支持动态工具注册和配置管理
- **可观测性**：埋点指标、结构化日志、诊断上下文
- **资源管理**：HTTP客户端复用、令牌/连接池、取消令牌传播

**更新** AIToolService经过增强后，现在支持MCP协议集成、动态工具注册和用户级配置管理，提供了更强大的AI能力集成。

章节来源
- [AIToolService.cs](file://Services/AIToolService.cs)
- [McpServerService.cs](file://Services/McpServerService.cs)
- [McpToolRegistryService.cs](file://Services/McpToolRegistryService.cs)
- [AIConfig.cs](file://Models/AIConfig.cs)
- [AITool.cs](file://Models/AITool.cs)

## 架构总览
系统采用"服务编排 + 插件化适配器 + MCP协议"的混合架构：
- 上层UI或业务模块通过AIToolService发起调用
- AIToolService解析请求，查找对应工具与提供商配置
- 通过工厂模式创建适配器实例（策略模式），执行调用
- MCP Server提供标准化的HTTP/SSE接口，支持外部工具调用
- 中间件层提供重试、超时、熔断、缓存、审计等横切能力
- 结果经标准化后返回给调用方，同时上报指标与日志

```mermaid
sequenceDiagram
participant UI as "调用方<br/>MainWindow/App"
participant Svc as "AIToolService"
participant Registry as "McpToolRegistryService"
participant Server as "McpServerService"
participant Factory as "适配器工厂"
participant Adapter as "提供商适配器(策略)"
participant Net as "网络/IO"
participant Mon as "监控/日志"
UI->>Svc : 发起工具调用(工具名, 参数, 选项)
Svc->>Registry : 获取工具配置
Registry-->>Svc : 返回工具定义
Svc->>Factory : 获取适配器(提供商)
Factory-->>Svc : 返回适配器实例
Svc->>Adapter : 执行调用(含取消令牌)
Adapter->>Net : HTTP/SDK调用
Net-->>Adapter : 响应/异常
Adapter-->>Svc : 标准化结果/错误
Svc->>Mon : 记录指标与日志
Svc-->>UI : 返回结果或抛出异常
Note over Server : MCP Server监听端口19192
UI->>Server : HTTP/SSE请求
Server->>Svc : 转发到AIToolService
Svc-->>Server : 执行结果
Server-->>UI : 返回标准化响应
```

图表来源
- [AIToolService.cs](file://Services/AIToolService.cs)
- [McpServerService.cs](file://Services/McpServerService.cs)
- [McpToolRegistryService.cs](file://Services/McpToolRegistryService.cs)
- [AIConfig.cs](file://Models/AIConfig.cs)
- [AITool.cs](file://Models/AITool.cs)

## 详细组件分析

### AIToolService 组件分析
职责
- 工具注册与发现：维护工具清单与元数据，支持动态工具加载
- 请求路由：根据工具名与提供商选择适配器
- 执行编排：超时、重试、熔断、降级、缓存
- 结果处理：标准化响应、错误映射、回退策略
- MCP集成：提供Function Calling格式的工具定义和执行接口
- 可观测性：指标采集、结构化日志、诊断上下文
- 资源管理：共享HttpClient、令牌、取消令牌、线程池使用

类关系图
```mermaid
classDiagram
class AIToolService {
+GetToolDefinitions() object[]
+ExecuteTool(toolName, argumentsJson) string
+Tool_GetStatus() object
+Tool_GetSettings() object
+Tool_SetTheme(themeMode) object
+Tool_ListWindows() object
+Tool_ListNotes() object
+Tool_AddNote(content, window, panel) object
+Tool_DeleteNote(target, window, confirm) object
+Tool_ListClipboardHistory() object
+Tool_StartPomodoro(window) object
}
class IToolAdapter {
<<接口>>
+调用(参数, 选项) 结果
+健康检查() bool
}
class ToolFactory {
+创建适配器(提供商名) IToolAdapter
+刷新缓存()
}
class AIConfig {
+提供商列表
+全局超时
+重试策略
+限流配置
}
class AITool {
+名称
+版本
+输入Schema
+输出Schema
+默认参数
}
AIToolService --> ToolFactory : "创建适配器"
AIToolService --> AIConfig : "读取配置"
AIToolService --> AITool : "使用元数据"
ToolFactory --> IToolAdapter : "返回实现"
```

图表来源
- [AIToolService.cs](file://Services/AIToolService.cs)
- [AIConfig.cs](file://Models/AIConfig.cs)
- [AITool.cs](file://Models/AITool.cs)

**更新** AIToolService现在包含了MCP协议支持、动态工具注册和用户级配置管理，支持更丰富的工具类型和功能。

章节来源
- [AIToolService.cs](file://Services/AIToolService.cs)

### MCP工具集成架构
MCP（Model Context Protocol）提供标准化的工具调用接口：

**McpServerService**：
- 监听HTTP端口19192，提供RESTful API
- 支持SSE（Server-Sent Events）实时通信
- 动态工具注册，支持运行时工具发现
- 统一的工具执行接口，委托给AIToolService

**McpToolRegistryService**：
- 管理用户级工具配置，支持云端同步
- 本地预置配置文件管理
- 工具启用/禁用状态管理
- 自动轮询服务端配置变化

```mermaid
flowchart TD
A["MCP客户端请求"] --> B["McpServerService"]
B --> C{"工具是否存在?"}
C --> |是| D["McpToolRegistryService"]
D --> E["AIToolService.ExecuteTool"]
E --> F["具体工具实现"]
F --> G["返回标准化结果"]
G --> H["MCP响应"]
C --> |否| I["返回错误信息"]
```

图表来源
- [McpServerService.cs](file://Services/McpServerService.cs)
- [McpToolRegistryService.cs](file://Services/McpToolRegistryService.cs)
- [AIToolService.cs](file://Services/AIToolService.cs)

章节来源
- [McpServerService.cs](file://Services/McpServerService.cs)
- [McpToolRegistryService.cs](file://Services/McpToolRegistryService.cs)

### 工厂模式与策略模式运用
- **工厂模式**：ToolFactory根据提供商名动态创建对应的IToolAdapter实现，屏蔽具体类型差异
- **策略模式**：不同提供商适配器实现同一接口，支持运行时切换与组合（如重试策略、缓存策略）
- **MCP动态注册**：根据工具定义动态生成适配器，支持运行时工具扩展

```mermaid
classDiagram
class ToolFactory {
-适配器缓存 : Dictionary~string, IToolAdapter~
+创建适配器(提供商名) IToolAdapter
+刷新缓存()
}
class IToolAdapter {
<<接口>>
+调用(参数, 选项) 结果
}
class OpenAIAdapter {
+调用(参数, 选项) 结果
}
class LocalLLMAdapter {
+调用(参数, 选项) 结果
}
class DynamicToolAdapter {
+调用(参数, 选项) 结果
}
ToolFactory --> IToolAdapter
IToolAdapter <|-- OpenAIAdapter
IToolAdapter <|-- LocalLLMAdapter
IToolAdapter <|-- DynamicToolAdapter
```

图表来源
- [AIToolService.cs](file://Services/AIToolService.cs)
- [McpServerService.cs](file://Services/McpServerService.cs)
- [AIConfig.cs](file://Models/AIConfig.cs)

章节来源
- [AIToolService.cs](file://Services/AIToolService.cs)
- [McpServerService.cs](file://Services/McpServerService.cs)
- [AIConfig.cs](file://Models/AIConfig.cs)

### 请求路由与响应处理流程
- **路由**：依据工具名匹配元数据，再结合当前激活的提供商选择适配器
- **MCP路由**：通过MCP协议标准接口进行工具发现和调用
- **响应**：将各提供商原始响应转换为统一格式；失败时进行错误映射与回退

```mermaid
flowchart TD
Start(["开始"]) --> Parse["解析请求参数"]
Parse --> Validate{"参数校验通过?"}
Validate --> |否| ErrParam["返回参数错误"]
Validate --> |是| Route["路由到目标工具与提供商"]
Route --> Create["工厂创建适配器"]
Create --> Exec["执行调用(带取消令牌)"]
Exec --> RespOK{"调用成功?"}
RespOK --> |是| Normalize["标准化响应"]
RespOK --> |否| RetryCheck{"是否可重试?"}
RetryCheck --> |是| Backoff["指数退避等待"]
Backoff --> Exec
RetryCheck --> |否| Fallback{"是否有降级策略?"}
Fallback --> |是| FallbackExec["执行降级逻辑"]
Fallback --> |否| MapErr["错误映射与包装"]
Normalize --> Metrics["上报指标/日志"]
FallbackExec --> Metrics
MapErr --> Metrics
Metrics --> End(["结束"])
ErrParam --> End
```

图表来源
- [AIToolService.cs](file://Services/AIToolService.cs)
- [McpServerService.cs](file://Services/McpServerService.cs)
- [AIConfig.cs](file://Models/AIConfig.cs)

章节来源
- [AIToolService.cs](file://Services/AIToolService.cs)
- [McpServerService.cs](file://Services/McpServerService.cs)

### 错误处理、重试与超时控制
- **错误分类**：网络错误、认证错误、限流错误、业务错误
- **重试策略**：基于状态码/异常类型的条件重试，指数退避与抖动
- **超时控制**：请求级与连接级超时，支持CancellationToken传播
- **熔断与降级**：连续失败触发熔断，快速失败；降级返回缓存或默认值
- **MCP错误处理**：标准化的错误响应格式，支持客户端错误处理

```mermaid
flowchart TD
Entry(["进入调用"]) --> TimeoutCheck["检查超时/取消令牌"]
TimeoutCheck --> Call["发起调用"]
Call --> Result{"结果/异常"}
Result --> |成功| Return["返回结果"]
Result --> |失败| Classify["错误分类"]
Classify --> IsRetryable{"是否可重试?"}
IsRetryable --> |否| Handle["直接处理错误"]
IsRetryable --> |是| Backoff["计算退避时间"]
Backoff --> Wait{"未达最大重试次数?"}
Wait --> |是| Call
Wait --> |否| CircuitBreaker["熔断器检查"]
CircuitBreaker --> |允许| Call
CircuitBreaker --> |拒绝| Fallback["降级处理"]
Fallback --> Return
Handle --> Return
```

图表来源
- [AIToolService.cs](file://Services/AIToolService.cs)
- [McpServerService.cs](file://Services/McpServerService.cs)
- [AIConfig.cs](file://Models/AIConfig.cs)

章节来源
- [AIToolService.cs](file://Services/AIToolService.cs)
- [McpServerService.cs](file://Services/McpServerService.cs)
- [AIConfig.cs](file://Models/AIConfig.cs)

### 性能监控、日志与调试
- **指标**：QPS、延迟分布、成功率、错误率、重试次数、熔断状态
- **日志**：结构化JSON日志，包含请求ID、工具名、提供商、耗时、状态码
- **调试**：诊断开关、采样级别、敏感字段脱敏、堆栈追踪
- **MCP监控**：工具调用统计、性能分析、错误追踪

**更新** 增强了监控和调试能力，现在支持MCP协议调用的完整跟踪和性能分析。

章节来源
- [AIToolService.cs](file://Services/AIToolService.cs)
- [McpServerService.cs](file://Services/McpServerService.cs)

### 并发处理与资源管理
- **并发模型**：异步I/O为主，避免阻塞线程；任务队列限流
- **资源复用**：共享HttpClient、连接池、令牌池
- **内存管理**：大对象分块处理、及时释放、避免GC压力
- **取消传播**：从顶层传入CancellationToken，确保快速中断
- **MCP连接管理**：SSE连接池、连接复用、断线重连

**更新** 优化了并发处理能力，支持更多并行AI任务执行和资源高效利用，特别是MCP协议的并发连接管理。

章节来源
- [AIToolService.cs](file://Services/AIToolService.cs)
- [McpServerService.cs](file://Services/McpServerService.cs)

### 新提供商适配器开发指南
步骤
- 实现IToolAdapter接口，封装第三方SDK或HTTP调用
- 在ToolFactory中注册新提供商的创建逻辑
- 在AIConfig中添加提供商配置项（密钥、端点、模型、限流、超时）
- 补充单元测试与集成测试，覆盖正常、异常、重试、超时场景
- **MCP集成**：在McpToolRegistryService中注册工具定义，支持动态加载

最佳实践
- 保持适配器无状态，便于并发与水平扩展
- 严格遵循超时与取消令牌，避免悬挂请求
- 对敏感信息进行脱敏与加密存储
- 为每个适配器提供健康检查方法
- **MCP规范**：遵循OpenAI Function Calling格式定义工具参数

**更新** 新增了MCP协议适配器的开发指导，支持动态工具注册和云端配置管理。

章节来源
- [AIToolService.cs](file://Services/AIToolService.cs)
- [McpServerService.cs](file://Services/McpServerService.cs)
- [McpToolRegistryService.cs](file://Services/McpToolRegistryService.cs)
- [AIConfig.cs](file://Models/AIConfig.cs)
- [AITool.cs](file://Models/AITool.cs)

## 依赖关系分析
- AIToolService依赖AIConfig与AITool完成配置与元数据驱动
- ToolFactory依赖IToolAdapter的具体实现，解耦提供商细节
- McpServerService依赖McpToolRegistryService进行工具配置管理
- 上层UI通过AIToolService暴露统一API，屏蔽内部复杂性

```mermaid
graph LR
UI["调用方"] --> Svc["AIToolService"]
Svc --> Cfg["AIConfig"]
Svc --> Tool["AITool"]
Svc --> Factory["ToolFactory"]
Factory --> Adapter["IToolAdapter实现"]
Svc --> Registry["McpToolRegistryService"]
Registry --> Server["McpServerService"]
```

图表来源
- [AIToolService.cs](file://Services/AIToolService.cs)
- [McpServerService.cs](file://Services/McpServerService.cs)
- [McpToolRegistryService.cs](file://Services/McpToolRegistryService.cs)
- [AIConfig.cs](file://Models/AIConfig.cs)
- [AITool.cs](file://Models/AITool.cs)

章节来源
- [AIToolService.cs](file://Services/AIToolService.cs)
- [McpServerService.cs](file://Services/McpServerService.cs)
- [McpToolRegistryService.cs](file://Services/McpToolRegistryService.cs)
- [AIConfig.cs](file://Models/AIConfig.cs)
- [AITool.cs](file://Models/AITool.cs)

## 性能考虑
- **连接复用与池化**：减少握手开销，提升吞吐
- **异步优先**：避免阻塞UI线程，提高响应性
- **限流与背压**：防止下游过载，保障稳定性
- **缓存策略**：热点结果缓存，降低重复调用
- **指标采样**：高负载下自适应采样，降低开销
- **MCP优化**：SSE连接复用、批量请求处理、智能重试

**更新** 针对新增的MCP工具和动态注册功能，优化了性能考虑，包括更好的连接管理和并发处理能力。

## 故障排查指南
常见问题与定位
- **调用超时**：检查网络连通性、服务端负载、超时阈值设置
- **认证失败**：核对密钥、签名算法、时间同步
- **限流错误**：调整QPS、增加重试间隔、启用排队
- **内存泄漏**：检查未释放的资源、事件订阅、缓存大小
- **日志缺失**：确认日志级别、输出目标、脱敏规则
- **MCP连接问题**：检查端口占用、防火墙设置、SSE连接状态
- **工具注册失败**：验证工具定义格式、权限配置、云端同步状态

排查建议
- 开启详细日志与诊断开关
- 收集请求ID与链路追踪信息
- 复现最小用例，隔离问题范围
- 对比健康检查与指标趋势
- **MCP调试**：使用curl或浏览器测试MCP接口，检查工具列表

**更新** 新增了MCP工具相关的故障排查指导，包括连接问题、工具注册失败的解决方案。

章节来源
- [AIToolService.cs](file://Services/AIToolService.cs)
- [McpServerService.cs](file://Services/McpServerService.cs)
- [McpToolRegistryService.cs](file://Services/McpToolRegistryService.cs)

## 结论
AIToolService以清晰的职责边界与可扩展的适配器体系，提供了稳定高效的AI工具调用能力。通过工厂与策略模式解耦提供商差异，结合重试、超时、熔断与降级等横切能力，满足复杂生产环境需求。新增的MCP协议支持提供了标准化的工具接口，配合完善的监控、日志与调试手段，有助于快速定位与优化问题。遵循本文的开发指南，可高效接入新的AI服务提供商和MCP工具。

**更新** 经过本次更新，AIToolService现在具备了完整的MCP协议支持、动态工具注册和用户级配置管理能力，为开发者提供了更丰富的AI工具集成选项和更灵活的部署方案。

## 附录
- **术语表**：适配器、工厂、策略、熔断、降级、限流、取消令牌、MCP、SSE、Function Calling
- **参考链接**：内部文档与外部SDK说明（如有）
- **MCP规范**：Model Context Protocol官方文档
- **工具配置**：用户级工具配置的云端同步机制

**更新** 新增了MCP协议相关的术语和参考链接，帮助开发者更好地理解和使用增强的AI工具功能。