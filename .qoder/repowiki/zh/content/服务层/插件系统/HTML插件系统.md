# HTML插件系统

<cite>
**本文引用的文件**
- [HtmlPluginHost.cs](file://Services/Plugins/HtmlPluginHost.cs)
- [HtmlPluginAdapter.cs](file://Services/Plugins/HtmlPluginAdapter.cs)
- [PluginConfig.cs](file://Services/Plugins/PluginConfig.cs)
- [ISideDeskPlugin.cs](file://Services/Plugins/ISideDeskPlugin.cs)
- [SettingsWindow.HtmlPlugins.cs](file://SettingsWindow.HtmlPlugins.cs)
- [PluginSettingsWindow.xaml.cs](file://Windows/PluginSettingsWindow.xaml.cs)
- [PluginSettingsWindow.xaml](file://Windows/PluginSettingsWindow.xaml)
- [WebViewWindow.xaml.cs](file://Windows/WebViewWindow.xaml.cs)
- [plugin.json（HelloWorldHtml）](file://plugins/HelloWorldHtml/plugin.json)
- [module.html（HelloWorldHtml）](file://plugins/HelloWorldHtml/module.html)
- [settings.html（HelloWorldHtml）](file://plugins/HelloWorldHtml/settings.html)
</cite>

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
本仓库实现了一套“HTML 插件系统”，允许以纯前端（HTML/CSS/JS）方式开发 SideDesk 的模块与设置页。宿主通过 WebView2 为每个插件提供隔离的沙箱环境，并以 window.sideDesk 桥暴露配置读写、主题切换等能力。该模式与现有 DLL 插件体系完全兼容：通过适配器将 HTML 插件包装成统一接口，复用安装、加载、启停、卸载等流程。

## 项目结构
- 插件定义与资源位于 plugins 目录，示例包含原生 DLL 插件与 HTML 插件两种模式。
- 运行时沙箱与桥接逻辑集中在 Services/Plugins 下。
- 设置入口在 SettingsWindow 的分部类中为 HTML 插件追加“设置”按钮，打开独立的 PluginSettingsWindow 装载 settings.html。
- 示例插件 HelloWorldHtml 展示了 module.html 与 settings.html 如何通过 window.sideDesk 读取/写入私有配置并响应主题变化。

```mermaid
graph TB
A["设置窗口<br/>SettingsWindow"] --> B["创建「设置」按钮<br/>CreatePluginSettingsButton"]
B --> C["打开设置窗口<br/>PluginSettingsWindow"]
C --> D["HtmlPluginHost<br/>WebView2 沙箱"]
D --> E["插件目录<br/>plugins/<id>/"]
E --> F["module.html / settings.html"]
D --> G["window.sideDesk 桥<br/>getConfig/setConfig/openUrl/onEvent"]
G --> H["HtmlPluginDataStore<br/>本地 JSON 存储"]
```

图表来源
- [SettingsWindow.HtmlPlugins.cs:18-52](file://SettingsWindow.HtmlPlugins.cs#L18-L52)
- [PluginSettingsWindow.xaml.cs:10-28](file://Windows/PluginSettingsWindow.xaml.cs#L10-L28)
- [HtmlPluginHost.cs:40-102](file://Services/Plugins/HtmlPluginHost.cs#L40-L102)
- [HtmlPluginHost.cs:213-329](file://Services/Plugins/HtmlPluginHost.cs#L213-L329)
- [HtmlPluginHost.cs:377-426](file://Services/Plugins/HtmlPluginHost.cs#L377-L426)

章节来源
- [SettingsWindow.HtmlPlugins.cs:18-52](file://SettingsWindow.HtmlPlugins.cs#L18-L52)
- [PluginSettingsWindow.xaml.cs:10-28](file://Windows/PluginSettingsWindow.xaml.cs#L10-L28)
- [HtmlPluginHost.cs:40-102](file://Services/Plugins/HtmlPluginHost.cs#L40-L102)

## 核心组件
- HtmlPluginHost：WebView2 沙箱封装，负责虚拟主机映射、CSP 注入、导航白名单、消息桥分发、主题广播与资源释放。
- HtmlPluginAdapter：将 HtmlPluginHost 包装为 ISideDeskPlugin，使 HTML 插件可复用现有插件生命周期管理。
- PluginConfig：描述插件元数据，新增 mode、moduleHtml、settingsHtml、apiVersion 等字段以支持 HTML 模式。
- ISideDeskPlugin：统一插件契约，HTML 插件通过适配器实现该接口。
- PluginSettingsWindow：承载 HtmlPluginHost 的设置页窗口，标题与主题由宿主同步。
- HtmlPluginDataStore：按插件 id 隔离的本地 JSON 存储，供 getConfig/setConfig 持久化。

章节来源
- [HtmlPluginHost.cs:13-23](file://Services/Plugins/HtmlPluginHost.cs#L13-L23)
- [HtmlPluginAdapter.cs:6-37](file://Services/Plugins/HtmlPluginAdapter.cs#L6-L37)
- [PluginConfig.cs:54-76](file://Services/Plugins/PluginConfig.cs#L54-L76)
- [ISideDeskPlugin.cs:5-31](file://Services/Plugins/ISideDeskPlugin.cs#L5-L31)
- [PluginSettingsWindow.xaml.cs:10-28](file://Windows/PluginSettingsWindow.xaml.cs#L10-L28)
- [HtmlPluginHost.cs:377-426](file://Services/Plugins/HtmlPluginHost.cs#L377-L426)

## 架构总览
HTML 插件系统采用“沙箱 + 桥 + 适配器”的三层设计：
- 沙箱层：每个插件拥有独立虚拟主机名与只读映射，禁用 DevTools/右键菜单/外链导航，强制 CSP。
- 桥层：window.sideDesk 暴露 getConfig/setConfig/openUrl/onEvent 等方法，所有调用经 Promise 化信封 v:1 通信。
- 适配层：HtmlPluginAdapter 将 HtmlPluginHost 包装为 ISideDeskPlugin，使 HTML 插件与 DLL 插件在同一管线中运行。

```mermaid
sequenceDiagram
participant U as "用户"
participant S as "设置窗口"
participant W as "PluginSettingsWindow"
participant H as "HtmlPluginHost"
participant V as "WebView2"
participant P as "插件HTML"
participant D as "HtmlPluginDataStore"
U->>S : 点击「设置」
S->>W : 打开设置窗口(传入 PluginConfig)
W->>H : 构造 HtmlPluginHost(config, settings.html, 目录)
H->>V : 初始化并导航到 https : //sd-plugin-<id>.local/settings.html?theme=...
V-->>P : 加载 settings.html
P->>H : window.sideDesk.getConfig()
H->>D : Load(pluginId)
D-->>H : 返回配置对象
H-->>P : Promise resolve(data)
P->>H : window.sideDesk.setConfig(cfg)
H->>D : Save(pluginId, cfg)
D-->>H : 完成
H-->>P : Promise resolve(null)
Note over H,P : 主题变更时，宿主通过 onEvent('themeChanged') 推送新主题
```

图表来源
- [SettingsWindow.HtmlPlugins.cs:43-52](file://SettingsWindow.HtmlPlugins.cs#L43-L52)
- [PluginSettingsWindow.xaml.cs:17-28](file://Windows/PluginSettingsWindow.xaml.cs#L17-L28)
- [HtmlPluginHost.cs:65-102](file://Services/Plugins/HtmlPluginHost.cs#L65-L102)
- [HtmlPluginHost.cs:213-329](file://Services/Plugins/HtmlPluginHost.cs#L213-L329)
- [HtmlPluginHost.cs:333-350](file://Services/Plugins/HtmlPluginHost.cs#L333-L350)
- [HtmlPluginHost.cs:377-426](file://Services/Plugins/HtmlPluginHost.cs#L377-L426)

## 详细组件分析

### HtmlPluginHost（沙箱与桥）
- 虚拟主机与资源映射：为每个插件生成唯一虚拟主机名，并将请求映射到插件目录；对文档请求注入 CSP，阻断外链脚本与内联危险策略。
- 安全限制：禁用 DevTools、状态栏、默认右键菜单；拦截非本域导航与新窗口请求，转系统浏览器。
- 消息桥：注入 window.sideDesk，提供 getConfig/setConfig/openUrl/onEvent；所有方法调用使用版本化信封 {v:1,...}，未注册方法返回结构化错误。
- 主题广播：订阅 App.ThemeChanged，向当前文档推送 themeChanged 事件，前端据此切换 data-theme。
- 数据持久化：通过 HtmlPluginDataStore 按插件 id 隔离存储 JSON 配置。

```mermaid
flowchart TD
Start(["收到 WebMessage"]) --> Parse["解析信封 {v,id,method,params}"]
Parse --> CheckV{"v==1 ?"}
CheckV -- 否 --> Drop["丢弃消息"]
CheckV -- 是 --> Dispatch{"method"}
Dispatch --> |getConfig| ReadCfg["Load(pluginId)"]
Dispatch --> |setConfig| WriteCfg["Save(pluginId, params)"]
Dispatch --> |openUrl| Open["校验 http(s) 并打开系统浏览器"]
Dispatch --> |其他| Err["返回 unknownMethod 错误"]
ReadCfg --> RespondOk["PostWebMessageAsJson(ok:true,data)"]
WriteCfg --> RespondOk
Open --> RespondOk
Err --> RespondErr["PostWebMessageAsJson(ok:false,error)"]
```

图表来源
- [HtmlPluginHost.cs:258-329](file://Services/Plugins/HtmlPluginHost.cs#L258-L329)

章节来源
- [HtmlPluginHost.cs:65-102](file://Services/Plugins/HtmlPluginHost.cs#L65-L102)
- [HtmlPluginHost.cs:118-205](file://Services/Plugins/HtmlPluginHost.cs#L118-L205)
- [HtmlPluginHost.cs:213-329](file://Services/Plugins/HtmlPluginHost.cs#L213-L329)
- [HtmlPluginHost.cs:333-350](file://Services/Plugins/HtmlPluginHost.cs#L333-L350)
- [HtmlPluginHost.cs:377-426](file://Services/Plugins/HtmlPluginHost.cs#L377-L426)

### HtmlPluginAdapter（适配器）
- 将 HtmlPluginHost 包装为 ISideDeskPlugin，使 HTML 插件可被统一加载与管理。
- CreateUI 每次返回新的 HtmlPluginHost 实例，确保同一插件的多实例互不共享 UI 状态，仅通过 getConfig/setConfig 共享持久化数据。
- OnUnloaded 释放所有宿主实例，避免资源泄漏。

章节来源
- [HtmlPluginAdapter.cs:6-47](file://Services/Plugins/HtmlPluginAdapter.cs#L6-L47)

### PluginConfig（配置模型）
- 新增字段：mode（native/html）、moduleHtml、settingsHtml、apiVersion，用于识别 HTML 模式及页面入口。
- SourceDirectory 在扫描时填充，不参与序列化。

章节来源
- [PluginConfig.cs:54-76](file://Services/Plugins/PluginConfig.cs#L54-L76)

### 设置入口与窗口
- SettingsWindow 分部类根据插件配置是否为 html 且存在 settingsHtml，动态添加“设置”按钮。
- PluginSettingsWindow 内部嵌入 HtmlPluginHost，加载对应 settings.html，并在关闭时释放宿主。

章节来源
- [SettingsWindow.HtmlPlugins.cs:18-52](file://SettingsWindow.HtmlPlugins.cs#L18-L52)
- [PluginSettingsWindow.xaml.cs:10-28](file://Windows/PluginSettingsWindow.xaml.cs#L10-L28)
- [PluginSettingsWindow.xaml:1-10](file://Windows/PluginSettingsWindow.xaml#L1-L10)

### 示例插件：HelloWorldHtml
- plugin.json 声明 mode=html、moduleHtml、settingsHtml、apiVersion=1 等。
- module.html 展示问候语与计数器，通过 window.sideDesk.getConfig/setConfig 读写私有配置，并监听 themeChanged 切换主题。
- settings.html 提供用户名输入与保存，同样通过 window.sideDesk 进行配置读写。

章节来源
- [plugin.json（HelloWorldHtml）:1-16](file://plugins/HelloWorldHtml/plugin.json#L1-L16)
- [module.html（HelloWorldHtml）:122-171](file://plugins/HelloWorldHtml/module.html#L122-L171)
- [settings.html（HelloWorldHtml）:109-155](file://plugins/HelloWorldHtml/settings.html#L109-L155)

## 依赖关系分析
- HtmlPluginHost 依赖 WebView2 与 Newtonsoft.Json，负责沙箱、CSP、消息桥与主题广播。
- HtmlPluginAdapter 依赖 ISideDeskPlugin 接口，向上游插件管理器透明暴露 HTML 插件。
- PluginConfig 作为配置载体，贯穿扫描、加载、渲染全流程。
- 设置入口依赖 Lang 国际化资源，按钮行为触发 PluginSettingsWindow。
- 示例插件依赖 window.sideDesk API 与主题参数传递机制。

```mermaid
classDiagram
class ISideDeskPlugin {
+string Id
+string Name
+string Version
+CreateUI() UIElement
+OnLoaded() void
+OnUnloaded() void
}
class HtmlPluginAdapter {
-PluginConfig _config
-string _pluginDirectory
-HtmlPluginHost[] _hosts
+CreateUI() UIElement
+OnUnloaded() void
}
class HtmlPluginHost {
-PluginConfig _config
-string _pluginDirectory
-string _htmlFile
-string _virtualHost
+Dispose() void
}
class PluginConfig {
+string Id
+string Name
+string Version
+string Mode
+string ModuleHtml
+string SettingsHtml
+int ApiVersion
+string SourceDirectory
}
HtmlPluginAdapter --> ISideDeskPlugin : "实现"
HtmlPluginAdapter --> HtmlPluginHost : "创建/管理"
HtmlPluginHost --> PluginConfig : "使用"
```

图表来源
- [ISideDeskPlugin.cs:5-31](file://Services/Plugins/ISideDeskPlugin.cs#L5-L31)
- [HtmlPluginAdapter.cs:6-47](file://Services/Plugins/HtmlPluginAdapter.cs#L6-L47)
- [HtmlPluginHost.cs:24-52](file://Services/Plugins/HtmlPluginHost.cs#L24-L52)
- [PluginConfig.cs:8-76](file://Services/Plugins/PluginConfig.cs#L8-L76)

章节来源
- [ISideDeskPlugin.cs:5-31](file://Services/Plugins/ISideDeskPlugin.cs#L5-L31)
- [HtmlPluginAdapter.cs:6-47](file://Services/Plugins/HtmlPluginAdapter.cs#L6-L47)
- [HtmlPluginHost.cs:24-52](file://Services/Plugins/HtmlPluginHost.cs#L24-L52)
- [PluginConfig.cs:8-76](file://Services/Plugins/PluginConfig.cs#L8-L76)

## 性能考虑
- 共享 WebView2 Environment：多插件实例共用运行时，降低内存占用与启动开销。
- 按需加载与释放：每次 CreateUI 新建 HtmlPluginHost，卸载时集中 Dispose，避免资源泄漏。
- CSP 与白名单减少不必要网络请求与潜在恶意脚本执行。
- 主题广播仅在主题变化时触发，避免频繁重绘。

[本节为通用指导，无需特定文件引用]

## 故障排查指南
- WebView2 初始化失败：检查 EnsureCoreWebView2Async 异常日志，确认系统已安装 WebView2 运行时。
- 无法加载插件文档：确认虚拟主机映射正确、路径越界防护未误拦、CSP 未阻止必要资源。
- 外链被拦截：属预期行为，如需跳转请使用 openUrl 或系统浏览器。
- 配置读写失败：检查 setConfig 参数是否为 JSON 对象；查看 HtmlPluginDataStore 是否可写。
- 主题不同步：确认前端监听 themeChanged 事件并更新 data-theme。

章节来源
- [HtmlPluginHost.cs:65-113](file://Services/Plugins/HtmlPluginHost.cs#L65-L113)
- [HtmlPluginHost.cs:118-205](file://Services/Plugins/HtmlPluginHost.cs#L118-L205)
- [HtmlPluginHost.cs:258-329](file://Services/Plugins/HtmlPluginHost.cs#L258-L329)
- [HtmlPluginHost.cs:377-426](file://Services/Plugins/HtmlPluginHost.cs#L377-L426)

## 结论
HTML 插件系统通过严格的沙箱、安全的桥接与统一的适配器，实现了与 DLL 插件一致的体验与生命周期管理。开发者只需编写 HTML/CSS/JS，即可在 SideDesk 中以受控环境运行，并通过 window.sideDesk 访问宿主能力。该方案兼顾安全性、可扩展性与易用性，适合快速构建轻量级功能模块与个性化设置页。

[本节为总结，无需特定文件引用]

## 附录
- 插件清单关键字段说明（适用于 HTML 模式）：
  - mode: "html"
  - moduleHtml: 模块页文件名（相对于插件目录）
  - settingsHtml: 设置页文件名（可选）
  - apiVersion: 当前宿主支持 1
  - permissions: 预留权限列表（当前不做强制网关）

章节来源
- [PluginConfig.cs:54-76](file://Services/Plugins/PluginConfig.cs#L54-L76)
- [plugin.json（HelloWorldHtml）:1-16](file://plugins/HelloWorldHtml/plugin.json#L1-L16)