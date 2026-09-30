# OAuth2认证系统

<cite>
**本文引用的文件**
- [Services/OAuthLoginService.cs](file://Services/OAuthLoginService.cs)
- [LoginWindow.xaml.cs](file://LoginWindow.xaml.cs)
- [LoginWindow.xaml](file://LoginWindow.xaml)
- [Constants.cs](file://Constants.cs)
- [App.xaml.cs](file://App.xaml.cs)
- [Services/HttpLog.cs](file://Services/HttpLog.cs)
- [Services/ApiKeyService.cs](file://Services/ApiKeyService.cs)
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
本仓库实现了一个桌面客户端的OAuth2认证流程，支持两种登录方式：
- 内嵌WebView2登录：在应用内打开前端登录页，通过拦截网络响应提取token。
- 系统浏览器OAuth2登录（推荐）：使用授权码模式+PKCE(S256)+本地回环回调（RFC 8252），由系统默认浏览器完成授权，再换取access_token。

整体设计遵循“优先浏览器登录、失败降级到内嵌登录”的策略，确保用户体验与安全性的平衡。

## 项目结构
与OAuth2认证相关的关键文件与职责：
- Services/OAuthLoginService.cs：实现系统浏览器OAuth2登录全流程（生成PKCE参数、启动本地监听、等待回调、令牌交换）。
- LoginWindow.xaml(.cs)：内嵌WebView2登录窗，支持拦截登录接口响应提取token；提供“用浏览器打开”入口触发OAuth2流程。
- Constants.cs：集中配置后端基址、前端基址、OAuth2客户端ID等常量。
- App.xaml.cs：统一登录入口、Token校验、登录成功后持久化与后续初始化（WebSocket、云同步等）。
- Services/HttpLog.cs：HTTP请求日志记录，便于排查认证相关问题。
- Services/ApiKeyService.cs：展示已登录态下如何携带Bearer Token调用受保护API（鉴权示例）。

```mermaid
graph TB
A["应用启动(App.xaml.cs)"] --> B["验证本地Token(ValidateAccountTokenAsync)"]
B --> |有效| C["启动WebSocket/云同步/用户信息拉取"]
B --> |无效或无Token| D["打开登录窗(LoginWindow.Open)"]
D --> E["内嵌WebView2登录(拦截响应提取token)"]
D --> F["系统浏览器OAuth2登录(OAuthLoginService)"]
F --> G["本地回环回调(HttpListener)"]
G --> H["令牌交换(/api/oauth/token)"]
E --> I["登录成功事件(LoginSucceeded)"]
H --> I
I --> J["ApplyLoginSuccessCore(持久化/初始化)"]
```

图表来源
- [App.xaml.cs:338-423](file://App.xaml.cs#L338-L423)
- [App.xaml.cs:540-560](file://App.xaml.cs#L540-L560)
- [LoginWindow.xaml.cs:10-113](file://LoginWindow.xaml.cs#L10-L113)
- [Services/OAuthLoginService.cs:37-93](file://Services/OAuthLoginService.cs#L37-L93)

章节来源
- [App.xaml.cs:338-423](file://App.xaml.cs#L338-L423)
- [App.xaml.cs:540-560](file://App.xaml.cs#L540-L560)
- [LoginWindow.xaml.cs:10-113](file://LoginWindow.xaml.cs#L10-L113)
- [Services/OAuthLoginService.cs:37-93](file://Services/OAuthLoginService.cs#L37-L93)
- [Constants.cs:11-70](file://Constants.cs#L11-L70)

## 核心组件
- OAuthLoginService：负责系统浏览器OAuth2登录，包含PKCE生成、本地回环监听、回调处理、令牌交换。
- LoginWindow：内嵌WebView2登录窗，拦截登录接口响应提取token；同时提供“用浏览器打开”入口触发OAuth2流程。
- App：统一登录入口与登录成功后处理（保存token、拉取用户信息、启动长连接与对账）。
- HttpLog：记录HTTP请求/响应，辅助定位认证问题。
- ApiKeyService：演示如何在登录后以Bearer Token访问受保护API。

章节来源
- [Services/OAuthLoginService.cs:15-93](file://Services/OAuthLoginService.cs#L15-L93)
- [LoginWindow.xaml.cs:10-113](file://LoginWindow.xaml.cs#L10-L113)
- [App.xaml.cs:540-560](file://App.xaml.cs#L540-L560)
- [Services/HttpLog.cs:8-71](file://Services/HttpLog.cs#L8-L71)
- [Services/ApiKeyService.cs:32-54](file://Services/ApiKeyService.cs#L32-L54)

## 架构总览
下图展示了从应用启动到登录成功的两条路径（内嵌登录与系统浏览器OAuth2），以及登录成功后的统一处理。

```mermaid
sequenceDiagram
participant App as "应用(App)"
participant LW as "登录窗(LoginWindow)"
participant OAS as "OAuth服务(OAuthLoginService)"
participant BL as "系统浏览器"
participant Srv as "后端服务器"
participant Lsn as "本地监听(HttpListener)"
App->>LW : 打开登录窗
alt 选择系统浏览器登录
LW->>OAS : 调用LoginAsync()
OAS->>BL : 打开授权入口URL
BL->>Srv : 发起授权请求
Srv-->>BL : 重定向到前端授权页
BL->>Lsn : 回调 /callback?code&state
Lsn-->>OAS : 返回授权码
OAS->>Srv : POST /api/oauth/token (含code_verifier)
Srv-->>OAS : 返回access_token
OAS-->>LW : 返回token
LW-->>App : 触发LoginSucceeded事件
else 内嵌WebView2登录
LW->>Srv : 拦截POST /api/auth/login响应
Srv-->>LW : 响应体含token
LW-->>App : 触发LoginSucceeded事件
end
App->>App : ApplyLoginSuccessCore(持久化/初始化)
```

图表来源
- [LoginWindow.xaml.cs:51-79](file://LoginWindow.xaml.cs#L51-L79)
- [Services/OAuthLoginService.cs:37-93](file://Services/OAuthLoginService.cs#L37-L93)
- [Services/OAuthLoginService.cs:183-246](file://Services/OAuthLoginService.cs#L183-L246)
- [Services/OAuthLoginService.cs:250-290](file://Services/OAuthLoginService.cs#L250-L290)
- [App.xaml.cs:540-560](file://App.xaml.cs#L540-L560)

## 详细组件分析

### OAuthLoginService（系统浏览器OAuth2登录）
- 功能要点
  - 生成PKCE参数：code_verifier、code_challenge(S256)、state。
  - 启动本地回环监听：绑定127.0.0.1随机端口，接收回调。
  - 打开系统浏览器：跳转到后端授权入口（/api/oauth/authorize）。
  - 等待回调：校验state，拒绝错误/error，返回授权码。
  - 令牌交换：POST /api/oauth/token，携带grant_type=authorization_code、code、code_verifier、redirect_uri、client_id。
  - 超时与取消：整体登录超时180秒，令牌交换超时30秒；支持CancellationToken取消。
- 安全与健壮性
  - 使用PKCE防止授权码被截获滥用。
  - state防CSRF，回调必须匹配发起值。
  - 本地监听仅绑定loopback地址，避免外部访问。
  - 异常与失败均返回null，调用方降级到内嵌登录。

```mermaid
flowchart TD
Start(["开始"]) --> Gen["生成PKCE参数(code_verifier, code_challenge, state)"]
Gen --> Listen["启动本地回环监听(127.0.0.1:port)"]
Listen --> OpenBrowser["打开系统浏览器跳转授权入口"]
OpenBrowser --> WaitCallback{"收到回调?"}
WaitCallback --> |否| Timeout["超时/取消 → 返回null"]
WaitCallback --> |是| Validate{"校验state与code"}
Validate --> |失败| Error["返回错误HTML并返回null"]
Validate --> |成功| Exchange["POST /api/oauth/token 换取access_token"]
Exchange --> Success["返回access_token"]
Timeout --> End(["结束"])
Error --> End
Success --> End
```

图表来源
- [Services/OAuthLoginService.cs:37-93](file://Services/OAuthLoginService.cs#L37-L93)
- [Services/OAuthLoginService.cs:183-246](file://Services/OAuthLoginService.cs#L183-L246)
- [Services/OAuthLoginService.cs:250-290](file://Services/OAuthLoginService.cs#L250-L290)

章节来源
- [Services/OAuthLoginService.cs:15-93](file://Services/OAuthLoginService.cs#L15-L93)
- [Services/OAuthLoginService.cs:183-246](file://Services/OAuthLoginService.cs#L183-L246)
- [Services/OAuthLoginService.cs:250-290](file://Services/OAuthLoginService.cs#L250-L290)

### LoginWindow（内嵌WebView2登录与浏览器登录入口）
- 功能要点
  - 内嵌登录：导航到前端登录页（#/client-login），启用CDP Network域，监听responseReceived与loadingFinished，拦截目标接口（/api/auth/login）响应体，提取token。
  - 浏览器登录入口：点击“用浏览器打开”后调用OAuthLoginService.LoginAsync，成功后通过LoginSucceeded事件通知上层。
  - 状态管理：ActiveInstance防止重复弹出；LastToken/LastUserName缓存最近一次结果。
- 交互流程
  - 加载时初始化WebView2并挂接CDP事件。
  - 拦截登录接口响应体，解析token与用户名。
  - 登录成功触发LoginSucceeded事件，关闭窗口。

```mermaid
sequenceDiagram
participant LW as "登录窗(LoginWindow)"
participant WV as "WebView2"
participant Srv as "后端服务器"
LW->>WV : 导航到登录页
WV->>Srv : 发送POST /api/auth/login
Srv-->>WV : 返回响应体{code,msg,data : {token}}
WV-->>LW : DevTools事件(responseReceived/loadingFinished)
LW->>LW : 解析响应体提取token
LW-->>App : 触发LoginSucceeded事件
```

图表来源
- [LoginWindow.xaml.cs:88-113](file://LoginWindow.xaml.cs#L88-L113)
- [LoginWindow.xaml.cs:115-191](file://LoginWindow.xaml.cs#L115-L191)
- [LoginWindow.xaml.cs:193-278](file://LoginWindow.xaml.cs#L193-L278)

章节来源
- [LoginWindow.xaml.cs:10-113](file://LoginWindow.xaml.cs#L10-L113)
- [LoginWindow.xaml.cs:115-191](file://LoginWindow.xaml.cs#L115-L191)
- [LoginWindow.xaml.cs:193-278](file://LoginWindow.xaml.cs#L193-L278)
- [LoginWindow.xaml:1-22](file://LoginWindow.xaml#L1-L22)

### App（统一登录入口与登录成功处理）
- 功能要点
  - 启动时验证本地Token：调用/api/auth/userinfo，根据业务码决定继续或清除登录态。
  - 统一登录入口StartLoginAsync：订阅LoginWindow.LoginSucceeded，登录成功后执行ApplyLoginSuccessCore（保存token、拉取用户信息、启动WebSocket与云同步等）。
  - 用户信息拉取：获取昵称、头像等并保存到本地配置；账号切换时提示重启。
- 关键逻辑
  - 若Token有效：清除过期提示、标记已验证、开启云同步、启动长连接、同步工具注册表。
  - 若Token无效（401/403）：清理本地登录态，降级为访客WebSocket连接。

```mermaid
sequenceDiagram
participant App as "应用(App)"
participant LW as "登录窗(LoginWindow)"
participant Srv as "后端服务器"
App->>App : ValidateAccountTokenAsync()
App->>Srv : GET /api/auth/userinfo (带Authorization)
alt Token有效
Srv-->>App : {code : 200, data : {...}}
App->>App : 启动WebSocket/云同步/拉取用户信息
else Token无效或无Token
App->>LW : StartLoginAsync()
LW-->>App : LoginSucceeded事件
App->>App : ApplyLoginSuccessCore()
end
```

图表来源
- [App.xaml.cs:338-423](file://App.xaml.cs#L338-L423)
- [App.xaml.cs:540-560](file://App.xaml.cs#L540-L560)
- [App.xaml.cs:575-663](file://App.xaml.cs#L575-L663)

章节来源
- [App.xaml.cs:338-423](file://App.xaml.cs#L338-L423)
- [App.xaml.cs:540-560](file://App.xaml.cs#L540-L560)
- [App.xaml.cs:575-663](file://App.xaml.cs#L575-L663)

### HttpLog（网络请求日志）
- 功能要点
  - 记录所有发往后端的请求与响应，自动脱敏Authorization头（保留前缀与部分字符）。
  - 支持日志滚动（超过大小上限自动归档）。
  - 在OAuth令牌交换与用户信息拉取中用于排障。

章节来源
- [Services/HttpLog.cs:8-71](file://Services/HttpLog.cs#L8-L71)
- [Services/HttpLog.cs:73-119](file://Services/HttpLog.cs#L73-L119)

### ApiKeyService（已登录态下的API调用示例）
- 功能要点
  - 通过Bearer Token访问受保护API（如密钥列表、创建、删除）。
  - 统一解析响应格式{code,msg,data}，失败返回错误消息。
  - 展示登录后如何正确附加Authorization头。

章节来源
- [Services/ApiKeyService.cs:32-54](file://Services/ApiKeyService.cs#L32-L54)
- [Services/ApiKeyService.cs:74-134](file://Services/ApiKeyService.cs#L74-L134)

## 依赖关系分析
- OAuthLoginService依赖：
  - Constants.URLs：ServerBaseUrl、OAuthClientId。
  - System.Net.HttpListener：本地回环监听。
  - System.Diagnostics.Process：打开系统浏览器。
  - System.Security.Cryptography：SHA256生成PKCE challenge。
  - System.Text.Json：解析令牌响应。
  - Services.HttpLog：记录令牌交换请求。
- LoginWindow依赖：
  - Microsoft.Web.WebView2.Core：内嵌浏览器与CDP事件。
  - Constants.URLs：前端基址与开发环境判断。
  - Framework.Lang：国际化提示。
- App依赖：
  - Services.BackendWebSocketService：登录后建立长连接。
  - Services.CloudSyncService：登录后默认开启云同步。
  - Services.McpToolRegistryService：登录后同步工具注册表。
  - Services.HttpLog：记录用户信息拉取请求。

```mermaid
graph LR
OAS["OAuthLoginService"] --> C["Constants.URLs"]
OAS --> HL["HttpListener"]
OAS --> PR["Process"]
OAS --> HC["HttpClient"]
OAS --> HLg["HttpLog"]
LW["LoginWindow"] --> WV["WebView2 Core"]
LW --> C
App["App"] --> LW
App --> WS["BackendWebSocketService"]
App --> CS["CloudSyncService"]
App --> MCP["McpToolRegistryService"]
App --> HLg
```

图表来源
- [Services/OAuthLoginService.cs:37-93](file://Services/OAuthLoginService.cs#L37-L93)
- [LoginWindow.xaml.cs:88-113](file://LoginWindow.xaml.cs#L88-L113)
- [App.xaml.cs:338-423](file://App.xaml.cs#L338-L423)

章节来源
- [Services/OAuthLoginService.cs:37-93](file://Services/OAuthLoginService.cs#L37-L93)
- [LoginWindow.xaml.cs:88-113](file://LoginWindow.xaml.cs#L88-L113)
- [App.xaml.cs:338-423](file://App.xaml.cs#L338-L423)

## 性能与可靠性
- 超时控制
  - 浏览器登录整体超时180秒，令牌交换超时30秒，避免长时间阻塞。
- 资源管理
  - HttpListener在finally中确保Stop/Close，防止端口泄漏。
  - HttpClient使用using释放，避免连接池占用。
- 并发与取消
  - 使用CancellationToken与Task.WhenAny实现可取消的等待，提升响应性。
- 降级策略
  - 任一环节失败/超时/取消返回null，调用方降级到内嵌登录，保证可用性。
- 日志与排障
  - HttpLog记录请求/响应，便于定位网络与鉴权问题。

[本节为通用指导，不直接分析具体文件]

## 故障排查指南
- 无法打开系统浏览器
  - 检查TryOpenBrowser是否抛出异常，确认系统默认浏览器可用。
  - 查看调试输出中的“failed to launch system browser”。
- 本地端口绑定失败
  - StartLoopbackListener会重试多次，若仍失败将返回null，触发降级。
  - 检查防火墙或安全软件是否阻止127.0.0.1绑定。
- 回调state不匹配或缺少code
  - WaitForCallback会拒绝此类回调并返回错误HTML。
  - 确认前端授权页正确拼接redirect_uri与state。
- 令牌交换失败
  - ExchangeCodeForTokenAsync会记录HTTP状态码与响应体。
  - 检查grant_type、code、code_verifier、redirect_uri、client_id是否正确。
- 内嵌登录未提取到token
  - 确认拦截的目标接口路径（/api/auth/login）与响应格式。
  - 检查DevTools事件是否触发，响应体是否为base64编码。
- Token失效或过期
  - App在启动时调用/api/auth/userinfo验证Token，若返回401/403则清理本地登录态。
  - 设置界面会提示重新登录，并降级为访客WebSocket连接。

章节来源
- [Services/OAuthLoginService.cs:162-175](file://Services/OAuthLoginService.cs#L162-L175)
- [Services/OAuthLoginService.cs:113-146](file://Services/OAuthLoginService.cs#L113-L146)
- [Services/OAuthLoginService.cs:183-246](file://Services/OAuthLoginService.cs#L183-L246)
- [Services/OAuthLoginService.cs:250-290](file://Services/OAuthLoginService.cs#L250-L290)
- [LoginWindow.xaml.cs:115-191](file://LoginWindow.xaml.cs#L115-L191)
- [App.xaml.cs:338-423](file://App.xaml.cs#L338-L423)

## 结论
该OAuth2认证系统通过“系统浏览器OAuth2 + PKCE + 本地回环回调”的安全方案，结合内嵌WebView2登录作为兜底，提供了高可用且安全的登录体验。统一的登录入口与登录成功处理确保了Token持久化、用户信息同步与后续服务的正常启动。通过详细的日志与超时控制，系统在复杂网络环境下仍能保持稳定与可诊断性。

[本节为总结性内容，不直接分析具体文件]