# 数字员工Web窗口

<cite>
**本文引用的文件**   
- [DigitalEmployeeWebWindow.xaml](file://Windows/DigitalEmployeeWebWindow.xaml)
- [DigitalEmployeeWebWindow.xaml.cs](file://Windows/DigitalEmployeeWebWindow.xaml.cs)
- [Constants.cs](file://Constants.cs)
- [AIChatWebWindow.xaml.cs](file://Windows/AIChatWebWindow.xaml.cs)
- [MarketWindow.xaml.cs](file://Windows/MarketWindow.xaml.cs)
- [PluginEditorWindow.xaml.cs](file://Windows/PluginEditorWindow.xaml.cs)
- [NativeModePanel.xaml.cs](file://Controls/NativeModePanel.xaml.cs)
- [DigitalEmployee.cs](file://Models/DigitalEmployee.cs)
- [Settings.cs](file://Settings.cs)
</cite>

## 更新摘要
**变更内容**   
- 前端URL构建简化为使用集中式基础URL常量 `Constants.URLs.ServerBaseUrl`
- Web窗口路由现在将路由路径与 `Constants.URLs.ServerBaseUrl` 拼接，实现跨AI聊天、数字员工、市场和插件编辑器窗口的一致前端访问
- 统一了所有WebView2窗口的URL构建模式，提高了代码可维护性和配置管理的一致性

## 目录
1. [简介](#简介)
2. [项目结构](#项目结构)
3. [核心组件](#核心组件)
4. [架构总览](#架构总览)
5. [详细组件分析](#详细组件分析)
6. [依赖关系分析](#依赖关系分析)
7. [性能考量](#性能考量)
8. [故障排查指南](#故障排查指南)
9. [结论](#结论)
10. [附录](#附录)

## 简介
数字员工Web窗口是一个专门用于管理和展示数字员工的WPF窗口组件。该窗口使用WebView2技术嵌入前端数字员工管理页面，自动处理身份认证和参数传递，为数字员工提供完整的Web管理界面支持。通过统一的URL构建机制，确保与系统中其他Web窗口（AI聊天、市场、插件编辑器）保持一致的前端访问模式。

## 项目结构
- Windows：包含数字员工Web窗口及其XAML定义，以及统一的基础URL常量管理
- Controls：原生模式面板，负责调用数字员工Web窗口
- Models：数字员工数据模型
- Framework：应用设置和配置

```mermaid
graph TB
subgraph "窗口层"
DEWW["DigitalEmployeeWebWindow"]
NMP["NativeModePanel"]
AWW["AIChatWebWindow"]
MW["MarketWindow"]
PEW["PluginEditorWindow"]
end
subgraph "配置层"
CONST["Constants.URLs.ServerBaseUrl"]
end
subgraph "模型层"
DE["DigitalEmployee"]
SET["Settings"]
end
DEWW --> CONST
AWW --> CONST
MW --> CONST
PEW --> CONST
DEWW --> DE
DEWW --> SET
NMP --> DEWW
```

**图表来源** 
- [DigitalEmployeeWebWindow.xaml.cs:14-15](file://Windows/DigitalEmployeeWebWindow.xaml.cs#L14-L15)
- [AIChatWebWindow.xaml.cs:13-14](file://Windows/AIChatWebWindow.xaml.cs#L13-L14)
- [MarketWindow.xaml.cs:13-14](file://Windows/MarketWindow.xaml.cs#L13-L14)
- [PluginEditorWindow.xaml.cs:11-12](file://Windows/PluginEditorWindow.xaml.cs#L11-L12)
- [Constants.cs:11-21](file://Constants.cs#L11-L21)

**章节来源**
- [DigitalEmployeeWebWindow.xaml](file://Windows/DigitalEmployeeWebWindow.xaml)
- [DigitalEmployeeWebWindow.xaml.cs](file://Windows/DigitalEmployeeWebWindow.xaml.cs)
- [Constants.cs](file://Constants.cs)
- [NativeModePanel.xaml.cs](file://Controls/NativeModePanel.xaml.cs)

## 核心组件
- **数字员工Web窗口**：基于WPF Window的WebView2容器，负责加载和管理数字员工管理页面，使用统一的Base URL进行前端访问
- **统一URL常量**：`Constants.URLs.ServerBaseUrl` 提供集中式的前端服务器地址管理
- **数字员工模型**：定义员工的基本信息、状态和属性
- **设置服务**：提供用户认证令牌和配置信息
- **原生模式面板**：系统入口点，负责创建和显示数字员工Web窗口

**章节来源**
- [DigitalEmployeeWebWindow.xaml.cs](file://Windows/DigitalEmployeeWebWindow.xaml.cs)
- [Constants.cs](file://Constants.cs)
- [DigitalEmployee.cs](file://Models/DigitalEmployee.cs)
- [Settings.cs](file://Settings.cs)
- [NativeModePanel.xaml.cs](file://Controls/NativeModePanel.xaml.cs)

## 架构总览
数字员工Web窗口采用统一的URL构建架构，通过 `Constants.URLs.ServerBaseUrl` 集中管理前端服务器地址，确保与系统中其他Web窗口的一致性。

```mermaid
sequenceDiagram
participant UI as "原生模式面板"
participant Win as "数字员工Web窗口"
param as "URL构建器"
const as "Constants.URLs.ServerBaseUrl"
WebView as "WebView2"
Frontend as "前端页面"
UI->>Win : 创建窗口实例(传入员工对象)
Win->>param : 初始化URL构建器
param->>const : 获取基础URL
const-->>param : http : //localhost : 3007
param->>Win : 构建完整URL (/#/digital-employee?token=...)
Win->>WebView : 初始化WebView2
Win->>WebView : 注入认证头(Authorization : Bearer)
Win->>WebView : 导航到数字员工页面
WebView->>Frontend : 加载页面并传递认证信息
Frontend-->>WebView : 页面渲染完成
WebView-->>Win : 页面加载成功
```

**图表来源** 
- [DigitalEmployeeWebWindow.xaml.cs:14-15](file://Windows/DigitalEmployeeWebWindow.xaml.cs#L14-L15)
- [DigitalEmployeeWebWindow.xaml.cs:54-57](file://Windows/DigitalEmployeeWebWindow.xaml.cs#L54-L57)
- [Constants.cs:11-21](file://Constants.cs#L11-L21)

## 详细组件分析

### 数字员工Web窗口
数字员工Web窗口是核心组件，负责：
- 创建和管理WebView2实例
- 使用统一的Base URL (`Constants.URLs.ServerBaseUrl`) 构建前端访问地址
- 自动注入Bearer认证头
- 传递token和员工名称参数
- 处理窗口生命周期和错误

**更新** 现在使用集中式的URL构建模式，通过 `Constants.URLs.ServerBaseUrl + "/#"` 作为基础地址，确保与其他Web窗口的一致性。

```mermaid
flowchart TD
Start(["窗口启动"]) --> Init["初始化WebView2"]
Init --> GetBase["获取基础URL<br/>Constants.URLs.ServerBaseUrl"]
GetBase --> BuildUrl["构建完整URL<br/>/digital-employee?token=..."]
BuildUrl --> AuthCheck{"检查认证令牌"}
AuthCheck --> |有令牌| InjectAuth["注入Authorization头"]
AuthCheck --> |无令牌| SkipAuth["跳过认证注入"]
InjectAuth --> Navigate["导航到数字员工页面"]
SkipAuth --> Navigate
Navigate --> Ready{"页面加载成功?"}
Ready --> |是| Run["运行中"]
Ready --> |否| Error["显示错误提示"]
Run --> Close["关闭窗口"]
Close --> End(["结束"])
Error --> End
```

**图表来源** 
- [DigitalEmployeeWebWindow.xaml.cs:14-15](file://Windows/DigitalEmployeeWebWindow.xaml.cs#L14-L15)
- [DigitalEmployeeWebWindow.xaml.cs:54-57](file://Windows/DigitalEmployeeWebWindow.xaml.cs#L54-L57)

**章节来源**
- [DigitalEmployeeWebWindow.xaml.cs](file://Windows/DigitalEmployeeWebWindow.xaml.cs)
- [DigitalEmployeeWebWindow.xaml](file://Windows/DigitalEmployeeWebWindow.xaml)

### 统一URL常量管理
系统通过 `Constants.URLs.ServerBaseUrl` 集中管理前端服务器地址，提供以下优势：
- 单一配置点：只需修改一处即可更新所有Web窗口的访问地址
- 环境适配：开发环境和生产环境使用不同的基础地址
- 统一管理：AI聊天、数字员工、市场、插件编辑器等所有Web窗口共享同一基础地址

**更新** 新增的统一URL常量管理确保了整个系统前端访问的一致性。

**章节来源**
- [Constants.cs:11-21](file://Constants.cs#L11-L21)

### 数字员工模型
数字员工模型定义了员工的基本属性和行为：
- 基本信息：ID、姓名、头像、角色、部门等
- 状态管理：在线、忙碌、离线状态
- 辅助属性：头像回退文本、状态显示文本

**章节来源**
- [DigitalEmployee.cs](file://Models/DigitalEmployee.cs)

### 设置服务
设置服务提供用户认证和配置管理：
- AccountToken：用户登录令牌
- AccountName：账户显示名称
- AccountAvatar：用户头像
- 其他相关设置项

**章节来源**
- [Settings.cs](file://Settings.cs)

### 原生模式面板集成
原生模式面板作为系统入口点：
- 提供打开数字员工Web页面的方法
- 传递选中的员工对象到Web窗口
- 处理窗口显示逻辑

**章节来源**
- [NativeModePanel.xaml.cs](file://Controls/NativeModePanel.xaml.cs)

## 依赖关系分析
数字员工Web窗口的依赖关系经过优化，现在通过统一的URL常量管理：

```mermaid
graph LR
DEWW["DigitalEmployeeWebWindow"] --> WV["WebView2"]
DEWW --> CONST["Constants.URLs.ServerBaseUrl"]
DEWW --> DE["DigitalEmployee"]
DEWW --> SET["Settings"]
AWW["AIChatWebWindow"] --> CONST
MW["MarketWindow"] --> CONST
PEW["PluginEditorWindow"] --> CONST
NMP["NativeModePanel"] --> DEWW
```

**更新** 所有Web窗口现在都依赖统一的 `Constants.URLs.ServerBaseUrl`，实现了配置的集中化管理。

**图表来源** 
- [DigitalEmployeeWebWindow.xaml.cs:14-15](file://Windows/DigitalEmployeeWebWindow.xaml.cs#L14-L15)
- [AIChatWebWindow.xaml.cs:13-14](file://Windows/AIChatWebWindow.xaml.cs#L13-L14)
- [MarketWindow.xaml.cs:13-14](file://Windows/MarketWindow.xaml.cs#L13-L14)
- [PluginEditorWindow.xaml.cs:11-12](file://Windows/PluginEditorWindow.xaml.cs#L11-L12)
- [Constants.cs:11-21](file://Constants.cs#L11-L21)

**章节来源**
- [DigitalEmployeeWebWindow.xaml.cs](file://Windows/DigitalEmployeeWebWindow.xaml.cs)
- [Constants.cs](file://Constants.cs)
- [NativeModePanel.xaml.cs](file://Controls/NativeModePanel.xaml.cs)
- [DigitalEmployee.cs](file://Models/DigitalEmployee.cs)
- [Settings.cs](file://Settings.cs)

## 性能考量
- WebView2实例复用：避免频繁创建销毁WebView2实例
- 认证头注入优化：仅在需要时注入认证头
- 参数传递优化：使用URI编码确保参数安全传输
- URL构建优化：使用集中式Base URL减少重复配置
- 错误处理：捕获WebView2初始化异常并提供用户反馈

**更新** 新增的集中式URL管理减少了配置重复，提高了维护效率。

## 故障排查指南
- **WebView2初始化失败**：检查WebView2运行时是否安装正确
- **认证失败**：确认AccountToken有效且未过期
- **页面加载失败**：检查 `Constants.URLs.ServerBaseUrl` 配置是否正确
- **URL构建问题**：验证基础URL和路由路径拼接是否正确
- **跨窗口一致性**：确认所有Web窗口使用相同的Base URL配置

**更新** 新增了针对统一URL配置的故障排查指导。

**章节来源**
- [DigitalEmployeeWebWindow.xaml.cs](file://Windows/DigitalEmployeeWebWindow.xaml.cs)

## 结论
数字员工Web窗口通过引入统一的URL构建机制，提供了更加一致和可维护的解决方案。通过 `Constants.URLs.ServerBaseUrl` 集中管理前端服务器地址，不仅简化了数字员工窗口的实现，还与AI聊天、市场、插件编辑器等其他Web窗口保持了完全一致的访问模式。这种设计提高了代码的可维护性，降低了配置管理的复杂性，为数字员工管理提供了更好的用户体验。

## 附录
- **统一URL配置**：所有Web窗口现在使用 `Constants.URLs.ServerBaseUrl` 作为基础地址，当前设置为 `http://localhost:3007`
- **扩展性考虑**：可以添加更多配置选项和自定义功能，同时保持URL构建的一致性
- **安全性建议**：在生产环境中应使用HTTPS和更严格的认证机制
- **环境适配**：开发环境指向Vite开发服务器，生产环境需修改为实际部署地址

**更新** 新增了关于统一URL配置和环境适配的说明。