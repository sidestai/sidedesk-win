# LLM密钥管理

<cite>
**本文引用的文件**
- [ApiKeyService.cs](file://Services/ApiKeyService.cs)
- [SettingsWindow.LlmKeys.cs](file://SettingsWindow.LlmKeys.cs)
- [AIConfig.cs](file://Models/AIConfig.cs)
- [AITool.cs](file://Models/AITool.cs)
- [AIToolService.cs](file://Services/AIToolService.cs)
- [Constants.cs](file://Constants.cs)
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

## 简介
本仓库实现了“LLM 密钥管理”的完整能力：支持多厂商（国内与国际）大模型 API Key 的本地配置、选择与使用，并在登录且开启云同步时，将密钥安全地同步到云端；同时提供“开发者 API 密钥”管理能力（创建、列表、删除），用于团队或外部程序调用。系统通过统一的设置界面进行配置，并通过服务层封装网络请求与持久化逻辑，确保易用性与安全性。

## 项目结构
围绕 LLM 密钥管理的代码主要分布在以下位置：
- 模型与配置：Models/AIConfig.cs、Models/AITool.cs
- 设置界面：SettingsWindow.LlmKeys.cs
- 服务层：Services/ApiKeyService.cs、Services/AIToolService.cs
- 常量与后端基址：Constants.cs

```mermaid
graph TB
UI["设置页-大模型<br/>SettingsWindow.LlmKeys.cs"] --> CFG["AI配置管理<br/>Models/AIConfig.cs"]
UI --> NET["API密钥服务<br/>Services/ApiKeyService.cs"]
UI --> CONST["后端基址<br/>Constants.cs"]
AIChat["AI对话入口<br/>AIChatDialog.cs(引用)"] --> CFG
Tools["AI工具服务<br/>Services/AIToolService.cs"] --> CFG
```

图表来源
- [SettingsWindow.LlmKeys.cs:48-130](file://SettingsWindow.LlmKeys.cs#L48-L130)
- [AIConfig.cs:31-124](file://Models/AIConfig.cs#L31-L124)
- [ApiKeyService.cs:32-133](file://Services/ApiKeyService.cs#L32-L133)
- [Constants.cs:11-39](file://Constants.cs#L11-L39)

章节来源
- [SettingsWindow.LlmKeys.cs:48-130](file://SettingsWindow.LlmKeys.cs#L48-L130)
- [AIConfig.cs:31-124](file://Models/AIConfig.cs#L31-L124)
- [ApiKeyService.cs:32-133](file://Services/ApiKeyService.cs#L32-L133)
- [Constants.cs:11-39](file://Constants.cs#L11-L39)

## 核心组件
- AI配置管理（AIConfigManager）
  - 维护支持的厂商清单、当前选中的模型、按服务商存储的 API Key、云端记录映射等。
  - 负责本地持久化（优先 SQLite KV，回退 JSON 文件）、旧版单 Key 迁移、已配置厂商过滤与显示顺序。
- 设置页-大模型（SettingsWindow.LlmKeys）
  - 动态构建页面、展示已配置的 Key 列表、提供新增/编辑/删除/使用操作。
  - 在登录且开启云同步时，将 Key 保存到云端并维护服务端记录 ID。
- API 密钥服务（ApiKeyService）
  - 对接后端“开发者 API 密钥”接口（创建、列表、删除），统一鉴权与响应解析。
- 常量（Constants）
  - 定义后端基址与开发/生产环境判断。

章节来源
- [AIConfig.cs:8-29](file://Models/AIConfig.cs#L8-L29)
- [AIConfig.cs:31-223](file://Models/AIConfig.cs#L31-L223)
- [SettingsWindow.LlmKeys.cs:16-45](file://SettingsWindow.LlmKeys.cs#L16-L45)
- [ApiKeyService.cs:11-32](file://Services/ApiKeyService.cs#L11-L32)
- [Constants.cs:11-39](file://Constants.cs#L11-L39)

## 架构总览
整体流程分为两条主线：
- LLM 密钥管理：用户在设置页添加/编辑/删除/使用各厂商的 API Key，本地持久化；若满足条件则同步至云端。
- 开发者 API 密钥管理：在设置页的开发者模块中创建/查看/删除后端颁发的 API 密钥，供外部程序调用。

```mermaid
sequenceDiagram
participant U as "用户"
participant S as "设置页-大模型<br/>SettingsWindow.LlmKeys"
participant C as "AI配置管理<br/>AIConfigManager"
participant N as "API密钥服务<br/>ApiKeyService"
participant B as "后端服务器"
U->>S : 打开设置页-大模型
S->>C : 读取已配置厂商与Key
S-->>U : 渲染列表与状态提示
U->>S : 新增/编辑Key
S->>C : 保存本地配置(ApiKeys/SelectedModelId)
alt 登录且开启云同步
S->>B : POST /api/sidebar/ai-token/save
B-->>S : 返回服务端记录ID
S->>C : 记录ServerKeyIds映射
end
S-->>U : 提示保存成功/同步结果
U->>S : 删除Key
S->>C : 移除本地配置
opt 有云端记录
S->>B : POST /api/sidebar/ai-token/delete
B-->>S : 确认删除
end
S-->>U : 刷新列表
```

图表来源
- [SettingsWindow.LlmKeys.cs:456-576](file://SettingsWindow.LlmKeys.cs#L456-L576)
- [SettingsWindow.LlmKeys.cs:580-623](file://SettingsWindow.LlmKeys.cs#L580-L623)
- [AIConfig.cs:126-223](file://Models/AIConfig.cs#L126-L223)

## 详细组件分析

### 组件A：AI配置管理（AIConfigManager）
职责
- 维护支持的厂商清单（含默认 BaseUrl、默认 ModelId、申请链接、区域分组）。
- 管理当前选中模型与各厂商的 API Key。
- 管理本地持久化（SQLite KV 优先，JSON 回退）与旧版单 Key 迁移。
- 维护与服务端记录的映射（ServerKeyIds），用于覆盖更新与删除。

关键数据结构
- AIModelInfo：厂商元信息（Id、Name、ApiBaseUrl、DefaultModelId、Region、ApiKeyUrl）。
- AIConfig：全局配置（SelectedModelId、ApiKey、CustomModelId、ApiKeys、ServerKeyIds）。

复杂度与性能
- 配置加载/保存采用锁保护，避免并发写入冲突。
- 首次加载时尝试从 SQLite 读取，不存在则回退 JSON 文件，保证兼容性与性能。

错误处理
- 读写异常被捕获并忽略，保障应用稳定性。

```mermaid
classDiagram
class AIModelInfo {
+string Id
+string Name
+string ApiBaseUrl
+string DefaultModelId
+string Region
+string ApiKeyUrl
}
class AIConfig {
+string SelectedModelId
+string ApiKey
+string CustomModelId
+Dictionary~string,string~ ApiKeys
+Dictionary~string,string~ ServerKeyIds
}
class AIConfigManager {
+AIModelInfo[] SupportedModels
+GetConfig() AIConfig
+SaveConfig(config) void
+GetApiKeyFor(providerId) string
+GetConfiguredModels() AIModelInfo[]
+AddOrUpdateModel(model) void
+RemoveModel(providerId) void
+GetServerKeyId(providerId) string?
+SetServerKeyId(providerId, serverId) void
}
AIConfigManager --> AIModelInfo : "维护预设清单"
AIConfigManager --> AIConfig : "读写配置"
```

图表来源
- [AIConfig.cs:8-29](file://Models/AIConfig.cs#L8-L29)
- [AIConfig.cs:31-223](file://Models/AIConfig.cs#L31-L223)

章节来源
- [AIConfig.cs:8-29](file://Models/AIConfig.cs#L8-L29)
- [AIConfig.cs:31-223](file://Models/AIConfig.cs#L31-L223)

### 组件B：设置页-大模型（SettingsWindow.LlmKeys）
职责
- 懒构建页面，渲染已配置厂商列表、空态提示、添加按钮。
- 提供新增/编辑表单，支持选择厂商、填写名称、API Key、Base Url、Model Id。
- 保存时先落库本地，再根据条件同步到云端（维护服务端记录 ID）。
- 支持删除本地与云端记录、激活云端记录以启用代理。

交互流程
- 切换厂商时自动填充默认 BaseUrl/ModelId，并提供官方申请链接。
- 保存成功后隐藏表单并刷新列表，提示本地保存或云端同步结果。
- 删除前二次确认，必要时调用云端删除接口。

```mermaid
flowchart TD
Start(["进入设置页-大模型"]) --> Build["懒构建页面<br/>渲染标题/提示/列表/表单"]
Build --> ShowList["重建已配置列表<br/>过滤英文语言下的中国厂商"]
ShowList --> UserAction{"用户操作"}
UserAction --> |新增/编辑| FillForm["打开表单<br/>预填厂商/Key/URL/ModelId"]
FillForm --> Validate["校验必填项"]
Validate --> |通过| SaveLocal["保存本地配置<br/>更新ApiKeys/SelectedModelId"]
SaveLocal --> SyncCheck{"是否登录且开启云同步?"}
SyncCheck --> |是| SaveCloud["POST /api/sidebar/ai-token/save<br/>获取服务端记录ID"]
SyncCheck --> |否| Done["完成"]
SaveCloud --> UpdateMap["记录ServerKeyIds映射"] --> Done
UserAction --> |删除| Confirm["二次确认"]
Confirm --> RemoveLocal["移除本地配置"]
RemoveLocal --> HasCloud{"是否有云端记录?"}
HasCloud --> |是| DeleteCloud["POST /api/sidebar/ai-token/delete"]
HasCloud --> |否| Done
DeleteCloud --> Done
```

图表来源
- [SettingsWindow.LlmKeys.cs:48-130](file://SettingsWindow.LlmKeys.cs#L48-L130)
- [SettingsWindow.LlmKeys.cs:343-436](file://SettingsWindow.LlmKeys.cs#L343-L436)
- [SettingsWindow.LlmKeys.cs:456-576](file://SettingsWindow.LlmKeys.cs#L456-L576)
- [SettingsWindow.LlmKeys.cs:580-623](file://SettingsWindow.LlmKeys.cs#L580-L623)

章节来源
- [SettingsWindow.LlmKeys.cs:48-130](file://SettingsWindow.LlmKeys.cs#L48-L130)
- [SettingsWindow.LlmKeys.cs:343-436](file://SettingsWindow.LlmKeys.cs#L343-L436)
- [SettingsWindow.LlmKeys.cs:456-576](file://SettingsWindow.LlmKeys.cs#L456-L576)
- [SettingsWindow.LlmKeys.cs:580-623](file://SettingsWindow.LlmKeys.cs#L580-L623)

### 组件C：API 密钥服务（ApiKeyService）
职责
- 封装对后端“开发者 API 密钥”接口的调用（创建、列表、删除）。
- 统一鉴权（Bearer Token）与响应解析（code/msg/data）。
- 为设置页开发者模块提供数据源与操作能力。

关键接口
- ListAsync：获取我的密钥列表（仅返回前缀，不含完整 Key）。
- CreateAsync：创建密钥（仅首次返回完整 Key）。
- DeleteAsync：删除密钥（立即失效）。

```mermaid
sequenceDiagram
participant UI as "设置页-开发者模块"
participant Svc as "ApiKeyService"
participant HTTP as "HttpClient"
participant API as "后端服务器"
UI->>Svc : ListAsync()
Svc->>HTTP : GET /api/sidebar/api-key/list (带Authorization)
HTTP->>API : 发送请求
API-->>HTTP : {code,msg,data}
HTTP-->>Svc : 响应
Svc-->>UI : 列表数据
UI->>Svc : CreateAsync(name, corpId)
Svc->>HTTP : POST /api/sidebar/api-key/create
HTTP->>API : 发送请求
API-->>HTTP : {code,msg,data : {key}}
HTTP-->>Svc : 响应
Svc-->>UI : 返回完整Key
UI->>Svc : DeleteAsync(id)
Svc->>HTTP : POST /api/sidebar/api-key/delete
HTTP->>API : 发送请求
API-->>HTTP : {code,msg}
HTTP-->>Svc : 响应
Svc-->>UI : 删除结果
```

图表来源
- [ApiKeyService.cs:32-133](file://Services/ApiKeyService.cs#L32-L133)

章节来源
- [ApiKeyService.cs:32-133](file://Services/ApiKeyService.cs#L32-L133)

### 组件D：AI 工具服务（AIToolService）
职责
- 为 AI Chat 提供 Function Calling 的工具定义与执行能力。
- 与 MCP Server 共享底层操作，统一管理便签、剪贴板、番茄闹钟等工具。

说明
- 该组件虽不直接管理 LLM Key，但在使用 AI 对话时会读取当前选中的模型与 Key，因此与 AIConfigManager 紧密耦合。

章节来源
- [AIToolService.cs:10-90](file://Services/AIToolService.cs#L10-L90)

## 依赖关系分析
- SettingsWindow.LlmKeys 依赖：
  - AIConfigManager：读取/保存本地配置、获取已配置厂商、维护云端记录映射。
  - Constants：获取后端基址。
  - HttpLog：日志记录（在云端接口调用时使用）。
- ApiKeyService 依赖：
  - Constants：后端基址。
  - App.AppSettings：获取账户 Token 进行鉴权。
- AIToolService 依赖：
  - AIConfigManager：读取当前选中的模型与 Key。
  - 其他子系统：WebSocket、窗口配置、便签、剪贴板、番茄闹钟等。

```mermaid
graph LR
SW["设置页-大模型"] --> ACM["AI配置管理"]
SW --> CON["后端基址"]
SW --> HL["HTTP日志"]
AKS["API密钥服务"] --> CON
AKS --> APP["应用设置(AppSettings)"]
ATS["AI工具服务"] --> ACM
```

图表来源
- [SettingsWindow.LlmKeys.cs:48-130](file://SettingsWindow.LlmKeys.cs#L48-L130)
- [ApiKeyService.cs:32-133](file://Services/ApiKeyService.cs#L32-L133)
- [AIToolService.cs:10-90](file://Services/AIToolService.cs#L10-L90)
- [Constants.cs:11-39](file://Constants.cs#L11-L39)

章节来源
- [SettingsWindow.LlmKeys.cs:48-130](file://SettingsWindow.LlmKeys.cs#L48-L130)
- [ApiKeyService.cs:32-133](file://Services/ApiKeyService.cs#L32-L133)
- [AIToolService.cs:10-90](file://Services/AIToolService.cs#L10-L90)
- [Constants.cs:11-39](file://Constants.cs#L11-L39)

## 性能与可靠性
- 网络超时控制：
  - LLM 相关 HTTP 客户端超时设置为 15 秒，通用 API 密钥服务为 30 秒，避免长时间阻塞。
- 本地持久化策略：
  - 优先使用 SQLite KV 存储，失败或不支持时回退到 JSON 文件，提升可靠性。
- 线程安全：
  - 配置读写加锁，避免多线程竞争导致的数据不一致。
- 用户体验：
  - 表单状态提示自动消失，减少干扰；列表按预设顺序展示，保持直观。

[本节为通用指导，无需具体文件引用]

## 故障排查指南
- 无法加载密钥列表
  - 检查网络连通性与后端基址是否正确。
  - 查看调试输出中的响应码与消息，确认业务 code 是否为 200。
- 保存 Key 失败
  - 确认必填字段（API Key、自定义厂商的 BaseUrl/ModelId）是否完整。
  - 若开启云同步，检查登录状态与 Token 是否有效。
- 云端同步失败
  - 检查 /api/sidebar/ai-token/save 与 /delete 的响应，确认服务端记录是否存在。
  - 若删除后仍显示云端标记，重新刷新列表或重启应用。
- 删除 Key 未生效
  - 确认是否调用了云端删除接口；如存在服务端记录，需先删除云端再清理本地。

章节来源
- [ApiKeyService.cs:56-72](file://Services/ApiKeyService.cs#L56-L72)
- [SettingsWindow.LlmKeys.cs:456-576](file://SettingsWindow.LlmKeys.cs#L456-L576)
- [SettingsWindow.LlmKeys.cs:580-623](file://SettingsWindow.LlmKeys.cs#L580-L623)

## 结论
本项目实现了完善的 LLM 密钥管理能力：支持多厂商配置、本地持久化与可选云端同步，并提供开发者 API 密钥的创建、列表与删除功能。通过清晰的分层设计与健壮的错误处理，确保了易用性、可维护性与可靠性。建议在后续迭代中继续优化网络重试机制与错误提示，以提升用户体验。