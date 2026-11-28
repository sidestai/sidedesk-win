基于对代码的分析，我现在了解了主要的变更内容。让我更新WebSocket服务文档以反映访客连接功能的增强：

<cite>
**本文档引用的文件**
- [BackendWebSocketService.cs](file://Services/BackendWebSocketService.cs)
- [WebSocketServerService.cs](file://Services/WebSocketServerService.cs)
- [WsClientsWindow.xaml.cs](file://WsClientsWindow.xaml.cs)
- [DeviceIdService.cs](file://Services/DeviceIdService.cs)
</cite>

## 更新摘要
**所做更改**
- 新增访客连接支持功能，允许未登录用户通过设备标识建立WebSocket连接
- 增强连接认证机制，支持令牌认证和设备指纹认证两种模式
- 改进消息路由系统，支持按设备ID进行定向推送和广播
- 优化连接管理，支持身份切换时的自动重连机制

## 目录
- [概述](#概述)
- [核心架构](#核心架构)
- [连接管理](#连接管理)
- [访客连接支持](#访客连接支持)
- [消息路由](#消息路由)
- [客户端认证](#客户端认证)
- [实时通信协议](#实时通信协议)
- [心跳检测与重连](#心跳检测与重连)
- [消息序列化](#消息序列化)
- [广播功能](#广播功能)
- [性能监控](#性能监控)
- [客户端集成示例](#客户端集成示例)
- [调试工具使用](#调试工具使用)

## 概述

WebSocket服务为SideDesk应用提供了完整的实时双向通信解决方案。该服务基于.NET平台实现，支持WebSocket和WSS（WebSocket Secure）协议，为应用程序组件之间提供高效、可靠的实时数据交换能力。

主要特性包括：
- 双向实时通信支持
- WSS安全协议支持
- **新增访客连接支持** - 允许未登录用户通过设备标识建立连接
- 自动连接管理和重连机制
- 消息解析和验证
- 多模式客户端认证（令牌认证和设备指纹认证）
- 心跳检测保持连接活跃
- 广播消息分发
- 性能监控和日志记录

## 核心架构

WebSocket服务采用分层架构设计，确保高内聚低耦合：

```mermaid
graph TD
A[客户端应用] --> B[WebSocket客户端]
B --> C[BackendWebSocketService]
C --> D[连接管理器]
C --> E[消息处理器]
C --> F[认证服务]
C --> G[心跳检测器]
D --> H[连接池]
E --> I[消息路由器]
E --> J[消息验证器]
F --> K[令牌验证]
F --> L[设备指纹验证]
G --> M[超时检测]
H --> N[服务器端WebSocket]
I --> O[业务逻辑层]
J --> P[格式验证]
O --> Q[设备特定路由]
O --> R[用户特定路由]
```

**图表来源**
- [BackendWebSocketService.cs:17-50](file://Services/BackendWebSocketService.cs#L17-L50)
- [WebSocketServerService.cs:31-62](file://Services/WebSocketServerService.cs#L31-L62)
- [DeviceIdService.cs:15-20](file://Services/DeviceIdService.cs#L15-L20)

**章节来源**
- [BackendWebSocketService.cs:17-50](file://Services/BackendWebSocketService.cs#L17-L50)
- [WebSocketServerService.cs:31-62](file://Services/WebSocketServerService.cs#L31-L62)

## 连接管理

连接管理模块负责WebSocket连接的完整生命周期管理，包括连接建立、维护和销毁。

### 连接建立流程

系统支持多种连接建立方式：

1. **已登录用户连接**
   - 标准WebSocket协议握手
   - JWT令牌参数验证
   - 设备指纹附加验证
   - 资源分配和初始化

2. **访客连接（新增）**
   - 无需用户认证的轻量级连接
   - 仅依赖设备指纹标识
   - 限制的消息权限和功能
   - 适用于未登录用户的设备通知

3. **WSS安全连接**
   - SSL/TLS加密通道建立
   - 证书验证和信任链检查
   - 安全参数协商

4. **代理连接**
   - HTTP代理支持
   - 认证代理处理
   - 连接隧道建立

### 连接状态管理

每个连接维护以下状态：
- `Connected`: 连接已建立且活跃
- `Connecting`: 正在建立连接
- `Disconnected`: 连接已断开
- `Reconnecting`: 正在尝试重连
- `Error`: 连接出现错误

**章节来源**
- [BackendWebSocketService.cs:61-84](file://Services/BackendWebSocketService.cs#L61-L84)
- [BackendWebSocketService.cs:123-208](file://Services/BackendWebSocketService.cs#L123-L208)

## 访客连接支持

**新增功能** - 访客连接支持是本次更新的核心特性，允许未登录用户通过设备标识建立WebSocket连接。

### 访客连接机制

访客连接通过以下方式实现：

1. **设备指纹识别**
   - 使用`DeviceIdService`生成唯一的设备标识
   - 基于CPU ID和MAC地址的SHA256哈希
   - 硬件信息读取失败时的降级策略

2. **连接参数构建**
   - 访客模式：`?deviceId={设备ID}`
   - 已登录模式：`?token={JWT令牌}&deviceId={设备ID}`
   - 始终包含设备标识用于后续路由

3. **权限控制**
   - 访客连接具有受限的消息权限
   - 只能接收设备特定的通知
   - 无法执行需要用户认证的操作

### 身份切换处理

系统支持在访客模式和已登录模式之间的无缝切换：

```mermaid
flowchart TD
A[当前连接状态] --> B{身份是否变化}
B --> |否| C[保持现有连接]
B --> |是| D[停止旧连接]
D --> E[清理资源]
E --> F[建立新连接]
F --> G[迁移会话状态]
G --> H[恢复通信]
```

**图表来源**
- [BackendWebSocketService.cs:66-76](file://Services/BackendWebSocketService.cs#L66-L76)

**章节来源**
- [BackendWebSocketService.cs:61-84](file://Services/BackendWebSocketService.cs#L61-L84)
- [BackendWebSocketService.cs:151-157](file://Services/BackendWebSocketService.cs#L151-L157)
- [DeviceIdService.cs:23-37](file://Services/DeviceIdService.cs#L23-L37)

## 消息路由

消息路由系统确保消息能够正确地从发送方传递到接收方，支持多种路由策略。

### 路由策略

1. **点对点路由**
   - 直接客户端到客户端通信
   - 连接ID精确匹配
   - 低延迟传输

2. **设备特定路由（新增）**
   - 基于设备ID的定向推送
   - 支持访客和已登录用户
   - 设备在线状态检测

3. **用户特定路由**
   - 基于用户身份的精准投递
   - 多设备同步支持
   - 优先级队列管理

4. **广播路由**
   - 向所有连接发送消息
   - 分组广播支持
   - 优先级队列

5. **主题路由**
   - 基于主题的订阅发布模式
   - 通配符支持
   - 动态主题创建

### 消息处理管道

```mermaid
sequenceDiagram
participant Client as 客户端
participant Router as 消息路由器
participant Validator as 验证器
participant Handler as 处理器
participant Sender as 发送器
Client->>Router : 发送消息
Router->>Validator : 验证消息格式
Validator-->>Router : 验证结果
Router->>Handler : 路由到处理器
Handler->>Sender : 处理并发送响应
Sender-->>Client : 返回结果
```

**图表来源**
- [BackendWebSocketService.cs:213-245](file://Services/BackendWebSocketService.cs#L213-L245)

**章节来源**
- [BackendWebSocketService.cs:213-245](file://Services/BackendWebSocketService.cs#L213-L245)
- [WebSocketServerService.cs:220-296](file://Services/WebSocketServerService.cs#L220-L296)

## 客户端认证

认证模块确保只有授权的客户端可以连接到WebSocket服务，现已支持双模式认证。

### 认证方法

1. **令牌认证（已登录用户）**
   - JWT令牌验证
   - 过期时间检查
   - 权限范围验证
   - 用户身份绑定

2. **设备指纹认证（访客用户）**
   - 设备唯一标识验证
   - 设备注册状态检查
   - 基础权限授予
   - 访问频率限制

3. **OAuth2集成**
   - 第三方身份提供商
   - 用户会话管理
   - 权限继承

### 认证流程

```mermaid
flowchart TD
A[客户端连接] --> B[提取认证信息]
B --> C{认证类型}
C --> |JWT令牌| D[验证令牌签名]
C --> |设备ID| E[验证设备指纹]
C --> |OAuth2| F[验证访问令牌]
D --> G[检查令牌过期]
E --> H[检查设备状态]
F --> G
G --> I{认证是否通过}
H --> I
I --> |是| J[建立连接]
I --> |否| K[拒绝连接]
J --> L[设置权限上下文]
L --> M[开始通信]
```

**图表来源**
- [BackendWebSocketService.cs:151-157](file://Services/BackendWebSocketService.cs#L151-L157)

**章节来源**
- [BackendWebSocketService.cs:151-157](file://Services/BackendWebSocketService.cs#L151-L157)

## 实时通信协议

WebSocket服务定义了清晰的通信协议规范，确保客户端和服务端之间的互操作性。

### 消息格式

所有消息遵循统一的JSON格式：

```json
{
  "type": "message_type",
  "id": "unique_message_id",
  "timestamp": 1234567890,
  "data": {
    "content": "message_content"
  },
  "metadata": {
    "source": "client_id",
    "priority": "normal",
    "device_id": "device_fingerprint"
  }
}
```

### 消息类型

系统支持的消息类型：

1. **控制消息**
   - `connect`: 连接建立
   - `disconnect`: 连接断开
   - `ping`: 心跳检测
   - `pong`: 心跳响应

2. **业务消息**
   - `chat`: 聊天消息
   - `notification`: 通知消息
   - `command`: 命令执行
   - `query`: 数据查询

3. **系统消息**
   - `error`: 错误报告
   - `warning`: 警告信息
   - `status`: 状态更新

**章节来源**
- [BackendWebSocketService.cs:276-288](file://Services/BackendWebSocketService.cs#L276-L288)

## 心跳检测与重连

心跳检测机制确保连接的持续性和可靠性，自动处理网络异常和连接中断。

### 心跳机制

1. **定期心跳**
   - 默认间隔：30秒
   - 可配置超时：60秒
   - 最大重试次数：3次

2. **自适应调整**
   - 网络质量监测
   - 动态间隔调整
   - 智能超时优化

### 重连策略

```mermaid
stateDiagram-v2
[*] --> 初始连接
初始连接 --> 已连接 : 连接成功
初始连接 --> 等待重连 : 连接失败
已连接 --> 心跳检测 : 定期检查
心跳检测 --> 已连接 : 心跳成功
心跳检测 --> 等待重连 : 心跳失败
等待重连 --> 重新连接 : 重连计时器
重新连接 --> 已连接 : 重连成功
重新连接 --> 等待重连 : 重连失败
已连接 --> [*] : 正常断开
等待重连 --> [*] : 达到最大重试
```

**图表来源**
- [BackendWebSocketService.cs:191-207](file://Services/BackendWebSocketService.cs#L191-L207)

### 重连算法

系统采用指数退避算法进行智能重连：

- 第1次重连：延迟3秒
- 第2次重连：延迟6秒  
- 第3次重连：延迟12秒
- 第n次重连：延迟min(3×2^(n-1), 60)秒

**章节来源**
- [BackendWebSocketService.cs:191-207](file://Services/BackendWebSocketService.cs#L191-L207)

## 消息序列化

高效的序列化和反序列化机制确保消息传输的性能和兼容性。

### 序列化格式

1. **JSON序列化**
   - 使用System.Text.Json
   - 自定义转换器支持
   - 性能优化配置

2. **二进制序列化**
   - 高性能场景支持
   - 大对象传输优化
   - 压缩传输选项

### 版本兼容性

系统支持消息格式的向后兼容：

- 版本号字段
- 可选字段支持
- 降级处理机制
- 迁移工具

**章节来源**
- [BackendWebSocketService.cs:250-272](file://Services/BackendWebSocketService.cs#L250-L272)

## 广播功能

广播系统支持高效的消息分发，适用于实时通知和数据同步场景。

### 广播类型

1. **全局广播**
   - 向所有连接发送
   - 优先级队列
   - 失败重试机制

2. **设备特定广播（新增）**
   - 按设备ID定向发送
   - 支持访客和已登录用户
   - 设备在线状态检查

3. **用户特定广播**
   - 按用户组发送
   - 角色权限过滤
   - 批量优化

4. **主题订阅**
   - 发布订阅模式
   - 动态主题管理
   - 过滤器支持

### 性能优化

- 异步发送处理
- 内存池复用
- 批量合并发送
- 背压控制

**章节来源**
- [WebSocketServerService.cs:274-296](file://Services/WebSocketServerService.cs#L274-L296)

## 性能监控

全面的监控指标帮助识别和优化系统性能瓶颈。

### 关键指标

1. **连接指标**
   - 活跃连接数
   - 连接建立速率
   - 连接断开原因分布
   - 访客vs已登录用户比例

2. **消息指标**
   - 消息吞吐量
   - 平均延迟
   - 消息大小分布
   - 设备特定消息统计

3. **资源指标**
   - 内存使用情况
   - CPU占用率
   - 网络I/O统计

### 监控仪表板

系统提供实时监控界面，展示关键性能指标和告警信息。

**章节来源**
- [WsClientsWindow.xaml.cs:43-61](file://WsClientsWindow.xaml.cs#L43-L61)

## 客户端集成示例

### .NET客户端集成

```csharp
// 访客模式连接（未登录用户）
var guestClient = new BackendWebSocketService();
guestClient.Start(null); // null表示访客模式

// 已登录用户连接
var userClient = new BackendWebSocketService();
userClient.Start("jwt_token_here");

// 监听消息
guestClient.MessageReceived += (message) => 
{
    Console.WriteLine($"收到消息: {message}");
};

// 发送消息
await guestClient.SendAsync("{\"event\":\"ping\"}");
```

### JavaScript客户端集成

```javascript
// 基本连接示例
const ws = new WebSocket('ws://localhost:19191');

ws.onopen = () => {
    console.log('连接已建立');
    ws.send(JSON.stringify({
        type: 'register',
        data: { uniqId: 'client_123', title: 'My App' }
    }));
};

ws.onmessage = (event) => {
    const message = JSON.parse(event.data);
    console.log('收到消息:', message);
};
```

**章节来源**
- [BackendWebSocketService.cs:61-84](file://Services/BackendWebSocketService.cs#L61-L84)

## 调试工具使用

内置的调试工具帮助开发和维护人员诊断和解决WebSocket相关问题。

### 客户端管理窗口

`WsClientsWindow`提供可视化的客户端管理界面：

1. **连接列表**
   - 显示所有活跃连接
   - 连接状态监控
   - 客户端信息查看
   - 访客vs已登录用户区分

2. **消息调试**
   - 实时消息捕获
   - 消息内容查看
   - 发送测试消息

3. **性能分析**
   - 连接性能统计
   - 内存使用监控
   - 错误日志查看

### 调试命令

系统支持以下调试命令：

- `/stats`: 查看连接统计
- `/clients`: 列出所有客户端
- `/broadcast`: 发送广播消息
- `/restart`: 重启服务

**章节来源**
- [WsClientsWindow.xaml.cs:43-195](file://WsClientsWindow.xaml.cs#L43-L195)