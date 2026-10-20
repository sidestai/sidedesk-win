# 插件系统

SideDesk 支持两种插件模式，宿主实现集中在 `src/SideDesk/Services/Plugins/`。

## 模式一：native DLL 插件（C#）

- 契约：实现 `ISideDeskPlugin`（随宿主程序集发布）
- 加载：`PluginLoaderService` 扫描 exe 目录 `plugins\` 与 `%LocalAppData%\SideDesk\plugins`，支持热加载/卸载
- 应用内开发：`PluginBuildService` 用 Roslyn 直接编译插件源码到 `exe\plugin_dev`（不经过 csproj/MSBuild）

**插件工程规范**（以 `plugins/SystemCleaner` 为模板）：

```xml
<ProjectReference Include="..\..\..\src\SideDesk\SideDesk.csproj">
  <Private>false</Private>
  <ExcludeAssets>runtime</ExcludeAssets>   <!-- 运行时从宿主解析，不复制宿主 -->
</ProjectReference>
```

- `EnableDynamicLoading=true`、`CopyLocalLockFileAssemblies=false`
- `plugin.json` 随输出复制（`<None Update="plugin.json"><CopyToOutputDirectory>Always`
- 输出位置约定：
  - `plugins/SystemCleaner` → 宿主 `src/SideDesk/bin/$(Configuration)/.../plugins/`（开发即用）
  - `plugins/DeskClock`、`plugins/HelloWorld` → `_PACK/market-samples/`（市场样例包）

### 宿主配置查询（PluginHostInfo）

DLL 插件经静态门面 `SideDesk.Services.Plugins.PluginHostInfo` 查询宿主当前配置（插件从宿主解析依赖，静态访问零接线）：

| 成员 | 说明 |
|---|---|
| `Language` | 当前界面语言（如 `zh-CN`、`en`），即 `Lang.Current` |
| `SupportedLanguages` | 宿主支持的语言列表 |
| `Theme` | 前端主题参数：`"dark"` / `"light"` |
| `IsLightTheme` | 是否浅色主题 |
| `HostVersion` | 宿主产品版本（去掉 `+` 构建号后缀） |
| `Changed` | 语言或主题变更时触发（**可能在非 UI 线程**，订阅方自行 Dispatcher 调度） |

另有可选契约回调 `ISideDeskPlugin.OnHostSettingsChanged()`（默认空实现，二进制兼容）：宿主在语言/主题变更后统一广播，已调度到 UI 线程，插件可直接重建界面。

### UI 主题契约（PluginTheme，issue #362 / ADR-0030）

DLL 插件取颜色/字号/圆角/样式**只允许**经静态门面 `SideDesk.Services.Plugins.PluginTheme`，禁止硬编码视觉值（`#4FC3F7`、`Brushes.White`、`FontSize=13` 之类）。词汇表是与 YAML 渲染器同一份的 `resources/ui/tokens.v1.json` 语义 token，随宿主换肤统一变化：

| 成员 | 用法 | 语义 |
|---|---|---|
| `Bind(el, prop, token)` | `PluginTheme.Bind(tb, ForegroundProperty, "text.main")` | **首选**。动态引用，换肤实时刷新；token 可带段前缀覆盖非画刷属性：`"radius:card"`、`"font:body"` |
| `GetBrush(token)` | 自绘/DrawingContext 等非 DP 场景 | 快照，不随换肤刷新；长期持有须配合 `PluginHostInfo.Changed` 重取 |
| `FontSize(token)` / `Radius(token)` | `"smallPlus"` / `"card"` | 快照数值，未知 token 回落传入的 fallback |
| `Style(token)` | `"button.primary"` / `"textBox.global"` | 宿主封装样式（含 hover/pressed/disabled 三态），优先于自写 ControlTemplate |
| `Tokens(kind)` | 列出 `brush`/`font`/`radius`/`style` 段全部合法 token | 调试与文档生成 |

未知 token 一律静默回落（不抛异常），插件可借此兼容旧版宿主。参考实现：`plugins/SystemCleaner`（XAML 只留布局，视觉值全部 code-behind 经 `PluginTheme` 绑定）。
### 命令注册（ICommandProvider，ADR-0031）

插件在 `ISideDeskPlugin` 之外**可选**实现 `SideDesk.Services.Commands.ICommandProvider`，把自己的能力注册进统一命令总线，供宿主与其他插件横向调用（跨语言，无需代码引用）：

```csharp
public class MyPlugin : ISideDeskPlugin, ICommandProvider
{
    private ICommandRegistry? _registry; // 可留存：运行期再 Declare 即动态增删

    public void RegisterCommands(ICommandRegistry registry)
    {
        _registry = registry;
        registry.Declare(new[]
        {
            new CommandDeclaration(
                "clean-temp",                       // 短名（kebab）；全名自动拼为 <插件id>.clean-temp
                "清理临时文件",                       // 一句话描述（目录展示用）
                async (args, token) => DoClean(args, token),
                ParamsSchema: null),                 // 可选：JSON Schema 子集
        });
    }
}
```

要点（语义详见 `docs/decisions/0031-command-bus.md`）：

- **全名 = `provider.command`**（如 `systemcleaner.clean-temp`）；前缀由宿主拼——插件无法替他人注册
- `Declare` 幂等整集替换；短名非法只记审计不抛（不阻断插件加载）
- 调用：`registry.InvokeAsync("其他插件.命令", args)`；互调环深度 >4 拒（4102）、per-provider 在飞 ≤16（4103）、超时默认 10s（4101）
- **卸载即摘除**：`OnUnloaded` 前宿主自动批量注销，在飞调用以 `provider_gone`（4104）终态完成
- handler 必须尊重 `CancellationToken`（注销/超时靠它尽快退出）
- 宿主侧调用（AI/MCP）与 HTML 插件、sidecar 模块注册（P2）为后续分期

**CLI 查询面**（P3 已落地）：宿主运行时 `sd.exe`（src/sd，开发者工具不随包分发）可查询与调用任意已注册命令——

```powershell
sd list                                    # 全部命令（全名 provider.command）
sd list --provider systemcleaner           # 按提供方过滤
sd describe systemcleaner.clean-temp       # 单条元数据
sd invoke systemcleaner.clean-temp --params '{"deep":true}' --timeout 5000
```

端口：env `SIDESK_BUS_PORT` > runtime-config.json `bus.port` > 默认 19193（仅绑 127.0.0.1）。

### 插件专属存储（IPluginStorageUser，ADR-0032 S2）

插件在 `ISideDeskPlugin` 之外**可选**实现 `SideDesk.Services.Plugins.IPluginStorageUser`，宿主在 `OnLoaded()` **前**注入锁死本插件 id 的 `Storage` 句柄（卸载时收回）：

```csharp
public class MyPlugin : ISideDeskPlugin, IPluginStorageUser
{
    public IPluginStorage? Storage { get; set; }   // 宿主注入；OnLoaded 起非空

    public void OnLoaded()
    {
        Storage?.Set("theme", "dark");
        var theme = Storage?.Get("theme");         // 不存在返回 null
        var keys  = Storage?.Keys();               // 全部键（字典序）
        Storage?.Delete("theme");
    }
}
```

- 底层是插件专属 SQLite（`plugin-data/<插件id>.db`，ADR-0032）：**卸载/删除插件即删文件**（重装保留数据）；句柄锁死 id——无法读写其他插件的数据
- value 为字符串；结构化数据由插件自行 JSON 序列化
- 与 HTML 插件（getConfig/setConfig）和 sidecar 模块（store.* 能力族）同库不同键空间，三端语义一致

### plugin.json 多语言名称/描述

`nameI18n` / `descriptionI18n` 为「语言键 → 文案」字典（如 `{ "en": "System Cleaner" }`），宿主展示时按 `Lang.Current` 解析：精确匹配 → 区域前缀匹配（`zh` 命中 `zh-CN`/`zh-TW`）→ 回落默认 `name`/`description` 字段。存量插件无 i18n 字段时行为不变。对应模型 `PluginConfig.DisplayName` / `DisplayDescription`。

## 模式二：HTML 插件（WebView2 沙箱）

- 规范全文：[html-plugin-spec.md](html-plugin-spec.md)（apiVersion 1）
- 宿主：`HtmlPluginHost`（WebView2 + JS 桥）+ `HtmlPluginAdapter`
- 示例：`plugins/HelloWorldHtml`（纯静态，无 csproj）、`plugins/TavernAI`（酒馆 AI 游戏，`aiChat` 桥参考实现）
- `plugin.json` 的 `entry`/`xaml`/`moduleHtml` 均为插件目录内相对路径
- 桥方法：`getConfig` / `setConfig` / `openUrl` / `aiChat`（AI 代理，宿主用已配置的对话模型代发请求，密钥绝不下发插件，见规范 §6.3）/ `aiInfo`（当前选中模型的身份元数据，供「形象随模型切换」类插件，见规范 §6.4）；`aiChat` / `aiInfo` 均需 manifest 声明 `permissions:["ai"]`（默认拒绝）
- manifest 图标：`icon` 推荐写包内 `.svg` 相对路径，宿主菜单/列表矢量渲染随主题换色（issue #200）；存量 emoji 按文本渲染兼容，不新增（红线 #10）

## plugin.json 能力字段适用边界（#437，2026-10-09 标注）

`capabilities` / `provides` / `methods` / `events` / `i18nDomain` 五个能力声明字段**仅对 sidecar 模块生效**（ADR-0019 能力网关的对象）：

- **native DLL 插件（模式一）与 HTML 插件（模式二）不消费这五字段**——宿主 `PluginConfig` 不读取（声明了不生效），授权窗/插件卡片也不呈现。「看着能声明、实则无效」即指此：写这些字段不会改变行为，也不要为它们补声明。
- **例外是 `permissions`**：安装期权限确认读它（市场安装链路展示；本地 zip 导入的确认弹窗见 #438 补齐项），属**用户授权语义**，与能力网关（宿主↔sidecar 的调用面）是两回事。
- 门禁 `check-module-manifest.ps1` 对仓库内清单**仍校验**这五字段（声明了就必须合法：能力 ∈ 注册表、方法/事件带前缀、i18n 域合规）。存量 6 插件零声明，校验当前为空转——**首个 sidecar 插件落地时自然生效**。

## 插件市场

`PluginMarketBridge` 负责市场插件下载、zip 解包安装到插件目录；市场插件可能仍以中文旧键调用 `Lang.T("中文")`——因此 `langs/_legacy.json` 旧键归一化层**永久保留**。

## 上架与分发（纯静态 HTML 插件）

> issue #196。带 csproj 的插件由各自工程构建产出（宿主 `plugins/` 或 `_PACK/market-samples`），
> 而**纯静态 HTML 插件（无 csproj）此前没有任何分发路径**——插件写完了装不上。
> 本节就是那条缺失的路径，实现是 `plugins/market/manifest.json`（清单）+ `tools/pack-plugins.ps1`（打包）。

### 两条通道

| 通道 | 谁用 | 产物落点 | 需要联网 |
|---|---|---|---|
| **随包样例** `sample` | 内置示例与参考实现 | 安装包内的 `market-samples/`（构建期由打包脚本拷入） | 否，**离线可用** |
| **远端市场** `market` | 第三方插件 | `dist/plugins/` 下的插件 zip 与 `market-index.json`，由发布方上传 CDN 与后端市场接口 | 是 |

**离线场景的答案**：`sample` 通道的插件随安装包一起分发，断网也能在设置页的插件市场里安装；
`market` 通道的索引 `url` 指向 CDN，无网时市场列表取不到，但**已安装的插件照常运行**——
插件字节全在本地，运行期只有 `aiChat`/`aiInfo` 这类桥调用需要网络（且那本来就依赖宿主已配置的模型）。

### 一切从清单出发

`plugins/market/manifest.json` **只声明「发布什么、发到哪条通道」**；插件 `id` / `version` / `permissions` /
入口文件一律从各插件目录的 `plugin.json` 读取。单一真源，避免「清单里的版本号」与「插件实际版本」两处漂移。

```jsonc
{
  "schemaVersion": 1,
  "staticPlugins": [
    { "directory": "DeskPet", "channels": ["sample"], "note": "AI 桌宠：aiChat/aiInfo 桥参考实现" }
  ]
}
```

### 上架一个纯静态插件的步骤

1. 插件目录放 `plugins/<Name>/`，含 `plugin.json`（`mode: "html"` + `moduleHtml`，可选 `settingsHtml`/`icon`）；
2. 在 `plugins/market/manifest.json` 的 `staticPlugins` 加一条：`directory` + `channels`（`sample` / `market`）；
3. 先校验：`powershell -ExecutionPolicy Bypass -File tools/pack-plugins.ps1 -Verify`（只校验不产出）；
4. 产出产物：去掉 `-Verify`，得到 `dist/plugins/<id>-<version>.zip` 与 `market-index.json`；
5. 走 `market` 通道时：把 zip 上传 CDN，用 `-BaseUrl https://cdn.example.com/plugins` 重新生成索引
   （`url` 变成绝对地址），把 `market-index.json` 交给后端市场接口；
6. 门禁：`tools/check-wiring.ps1` [5/5] 会双向校验「清单 ↔ 插件目录」——漏登记或引用了不存在的文件都会红。

**示例（TavernAI / DeskPet）**：两者都已在清单中登记为 `sample` 通道，一条命令即可产出可安装产物：

```powershell
powershell -ExecutionPolicy Bypass -File tools/pack-plugins.ps1
```

zip 内**平铺**（不含插件目录名本身），宿主 `PluginMarketBridge` 解包后能直接在根目录读到 `plugin.json`。

### 市场索引契约（`market-index.json`）

| 字段 | 说明 |
|---|---|
| `schemaVersion` | 契约版本，当前 1 |
| `generatedAt` | 生成时间（ISO 8601 带时区） |
| `baseUrl` | 生成时传入的 CDN 基址；为空时 `plugins[].url` 是相对文件名 |
| `plugins[]` | `id` / `name` / `nameI18n` / `version` / `description` / `author` / `mode` / `apiVersion` / `minHostVersion` / `permissions` / `file` / `url` / `sha256` / `sizeBytes` |

`sha256` 供发布方与后端做完整性校验；`permissions` 是安装期要展示给用户的原始能力声明（见 #214）。

### 客户端市场 REST 契约（`/api/plugin-market/list`）

客户端原生市场页（`PluginMarketPage`）从后端拉取目录，响应体与 `market-index.json` **同构**（字段见上表）：

```
GET {ServerBaseUrl}/api/plugin-market/list
```

- 成功：`200` + `PluginMarketCatalog` JSON（`schemaVersion` / `generatedAt` / `baseUrl` / `plugins[]`）；
- 失败/超时：客户端回落本地缓存 `%LocalAppData%\SideDesk\plugin-market-cache.json`（TTL 30 分钟，见 `PluginMarketService`）；
- `plugins[].url` 为绝对地址（`baseUrl` 已拼好）或相对文件名（`baseUrl` 为空时客户端自行拼接）；
- 下载后强制 `sha256` 校验，不符拒装；`minHostVersion` 不满足在 UI 层直接禁用安装按钮。

## 分发路径判定（新插件走哪条路，#391）

`plugins/` 同一目录存在三种身份，新插件按下表判定：

| 身份 | 判定条件 | 构建产物落点 | 登记处 |
|---|---|---|---|
| 随包插件（native） | 随主程序安装即用、深度依赖宿主 | 宿主 `src/SideDesk/bin/.../plugins/` | csproj 输出路径约定（模板：SystemCleaner） |
| 市场样例（native） | 教学示例、演示插件能力 | `_PACK/market-samples/` | csproj 输出路径约定（DeskClock / HelloWorld） |
| 市场插件（纯静态 HTML） | 第三方插件、无 csproj | `dist/plugins/*.zip` | `plugins/market/manifest.json` 的 `staticPlugins` |

判定顺序：能纯静态（HTML）就纯静态走 manifest；确需宿主 API/性能才写 native DLL；native 里"装机即用"进宿主 bin，"可选安装"走市场样例通道。

参考实现：随包 = SystemCleaner；市场样例 = DeskClock / HelloWorld；HTML = HelloWorldHtml（最小）、TavernAI（`aiChat` 桥）、DeskPet（`aiInfo` 桥）。

## 第三方模块（模块 sidecar，ADR-0034 / #657）

**插件与模块不是一回事**：插件（本页上半）是**宿主进程内**的 UI 扩展（native DLL 或 WebView2 里的 HTML）；
模块是**独立进程**的服务端（`Services/Modules/`，ADR-0018 的 stdio NDJSON / JSON-RPC 侧面），
在设置 → 插件页的「第三方模块」区管理。

### 与插件的关键差异

| | 插件 | 第三方模块 |
|---|---|---|
| 运行形态 | 宿主进程内（DLL / WebView2） | 独立进程（sidecar，二进制不限语言） |
| 清单 | `plugin.json` | `module.json`（`id`/`name`/`version`/`entry`/`capabilities`/`provides`/`supersedes`/…） |
| 落点 | exe 同级 `plugins/` 或 `%LocalAppData%\SideDesk\plugins` | `%LocalAppData%\SideDesk\modules\<id>\` |
| UI | `CreateUI()` 返回控件，或 HTML 页 | 经 `ui.declare` 下发 `sideui/v1` **声明**，宿主渲染器画（白名单与仓内卡片同一份） |
| 授权 | `permissions` 声明（安装期展示） | 能力族**运行期逐次校验**（ADR-0019），缺省 `undecided` = 恒拒 |
| 卸载 | 删目录，**保留数据**（ADR-0032） | 删目录 + **抹除授权记账**（重装不继承旧授权） |

### 安装（v1：本地 zip 导入）

zip 根（或单层子目录）含 `module.json` 与 `entry` 指向的可执行文件。设置 → 插件页 →「第三方模块」→「导入模块」。
导入只做**形态校验**（清单可解析、id 合法、entry 存在）；**授权不在导入处给**——首次运行前由授权窗决定。

### 模块 UI：声明而非数据

模块经通知帧 `ui.declare`（`params.yaml` = `sideui/v1` 文本）下发布局，宿主 UI 层用
`UiCardHost.LoadFromText` 按 **ADR-0017 的节点/令牌白名单**校验后渲染；不合规**拒绝 + 日志点名**，
不静默回退。绑定槽 `{path}` 的数据来自模块的 `state` 事件投影（UI 通道传声明，不传每帧数据）。
服务层只透传声明文本，校验与渲染都在 UI 层（方向门禁）。

### 模块外部调用桥（ADR-0031 §6 / #742）

除了卡片动作，外部调用方（宿主按钮、`sd.exe invoke`、127.0.0.1:19193 的 HTTP 端点）还可以用
**外部词法** `module::<moduleId>::<method>` 直接调模块自己的方法——经
`ModuleInvocationRouter`（`Services/Modules/`）唯一归一化为模块方法调用，与卡片动作走同一条链路。

调用前做一次**只读三态检查**给出四态终态，调用点据此引导：

| 终态 | 时机 | 引导 |
|---|---|---|
| `not_installed` | 清单不在模块目录 | 插件页第三方模块区 |
| `artifact_missing` | 清单在但 `entry` 产物不在 | 提示重装 |
| `spawn_failed` | 进程起不来 / 握手失败 | 提示并按原因重试 |
| `module_error` | 模块回了业务错误 | 原样展示码与文案 |

「未授权」不是这四个之一——ADR-0019 授权的是能力族，不是能不能被调；未授权在模块真去要能力时
由 `ModuleApiBus` 回 2002。

宿主侧暴露命令 `host.module-invoke`（`sd.exe invoke host.module-invoke` 或 HTTP POST 到总线端点），
参数 "{ "invocation": "module::vcode::open", "value": "..." }"。

**AI 助手按钮接管**：把设置里的 AI 助手模式值直接写成外部词法（如 `module::vcode::open`），
宿主侧栏「问 AI」按钮就会改走模块外部调用桥（`ModuleAiChatEntry`），模块没装则引导 + 回落内置逻辑
——不必实现任何接口，装上了就能被点名（#742）。

### 交付与联调（模块作者按这份清单自测）

**打包形状**：zip 根（或单层子目录）放 `module.json` 与 `entry` 指向的可执行文件——两个文件就够，
没有 SDK、没有编译期依赖（模块可以是任何语言，只要会说 stdio 上的协议）。

**清单字段**（`module.json`；除 `id`/`entry` 外都可省）：

| 字段 | 作用 | 缺省 |
|---|---|---|
| `id` | 目录名 / 虚拟主机名 / 授权记账键（小写字母数字与连字符） | **必填** |
| `kind` | **运行时形态**（#767，单选）：`exe` = 独立进程 sidecar / `dll` = 宿主进程内 .NET DLL / `html` = WebView2 沙箱。宿主按 kind 分派到三套加载器之一，清单层统一到 `module.json`（老 `plugin.json` 由 `ModuleCatalog` 兼容读取，见下）| `exe` |
| `entry` | 入口文件名（相对模块目录）；语义按 `kind` 分派：exe = 可执行文件 / dll = 程序集文件 / html = 通常留空 | **必填**（html 除外） |
| `typeName` | 仅 `kind=dll`：`IPlugin` 实现类全名（如 `SystemCleaner.Plugin`）；缺失时扫描 dll 里所有 IPlugin 实现，多实现拒绝 | 无（扫描） |
| `moduleHtml` / `settingsHtml` | 仅 `kind=html`：主界面 / 设置页 HTML 相对路径（至少给一个） | 无 |
| `name` / `nameI18n` | 显示名；`nameI18n` 是 `{语言代码: 文本}` | 回落 `id` |
| `version` | 版本 | `1.0.0` |
| `description` / `descriptionI18n` / `author` | 清单页展示 | 空 |
| `capabilities` | 声明**消费**的能力族（授权按族判，ADR-0019）；老 `plugin.json` 的 `permissions` 数组由宿主兼容映射到此字段（`capabilities` 非空则忽略 `permissions`） | `[]` |
| `provides` / `supersedes` | 声明**提供**的能力 / 接管旧提供方 | `[]` |
| `mounts` | **挂载形态声明**（#708，安装期多选）：本模块以什么形态出现在宿主里，取值白名单 `card` / `background` / `tool` / `overlay`（见下表）；与运行时声明 `ui.declare` 分工——mounts 决定挂载点与激活策略，ui.declare 决定界面长什么样 | `[]`（不挂任何 UI 面） |
| `icon` | 模块目录内 `.svg` 相对路径（矢量随主题填色） | 无图标 |
| `minHostVersion` / `apiVersion` | 最低宿主版本 / 依赖的宿主模块 API 版本 | 不校验 / `1` |

**挂载形态（`mounts` 取值，#708）**——同一份 `sideui/v1` 声明，不同宿主容器：

| 值 | 形态 | 宿主挂载点 | 激活策略 |
|---|---|---|---|
| `card` | 卡片 | 左侧卡片流的模块卡（右键卡片选模块） | 懒激活：卡片首次渲染才拉起（ADR-0018）；含 `card` 时 `card.sideui.json` 必须存在（静态门禁交叉校验） |
| `background` | 无界面后台 | 无 UI——能力仅供宿主/其他模块调用 | 宿主启动即拉（`ModuleBackgroundStarter`） |
| `tool` | 工具 | 设置 → 工具页「模块工具与悬浮窗」区 | 挂工具面板首次打开 |
| `overlay` | 悬浮窗 | 桌面悬浮小窗（对标 AI 助手/语音的浮动形态） | 挂悬浮窗首次打开 |

缺省（未声明/空数组）= 不挂任何 UI 面：模块只在被调用（能力提供/命令路由）时活着——
与 `background` 的差别是后者宿主启动即拉。白名单两处同源：静态门禁
`check-module-manifest.ps1` 与运行时 `Models/ModuleMounts.cs`（ADR-0019 §5 口径），改枚举须同步两侧。

**窗口的开关与生命周期**：声明了 `tool`/`overlay` 之后，模块可以**自己**请求开窗
（`ui.open`）、关窗（`ui.close`），并会收到 `ui.lifecycle` 的 opened / focused / closed 通知——
不需要任何 `capabilities` 声明（这是挂载形态的固有权利）。帧形状、错误码（4201/4202/4203）、
单实例语义与 `activation` 深度链接约定见 [`docs/module-window-protocol.md`](module-window-protocol.md)。

**声明与状态怎么给**（这就是模块"画界面"的全部）：

1. 握手（`initialize`）成功后，发通知帧 `ui.declare`，`params.json` = 一段 `sideui/v1` **JSON 文本**
   （JSON 是 YAML 1.2 的子集，宿主那条校验管线原样吃下，模块侧不必引 YAML 库）。
2. 数据经 `event` 帧、`topic = "state"` 下发；**payload 的顶层键**就是声明里 `{path}` 能取的词表
   （宿主不替模块造键、不嵌套解析）。
3. 卡片上的动作名原样回投模块（`invoke`），模块怎么变由自己再次发 `state` 决定。

**自测清单**（踩过的坑都在这里）：

- [ ] 声明的节点/令牌/文本槽都在白名单内——**裸字面量一律被拒**，文本要么 `@key`（词典）要么 `{path}`
- [ ] 布尔槽给**字符串** `"true"`/`"false"`（宿主条件节点按 Ordinal 比字符串；某些语言的布尔转字符串是大写 `True`）
- [ ] stdio 上 stdout **只写帧**，诊断一律走 stderr（污染会被检出并点名）
- [ ] 三条降级都不会静默空白：未选模块 / 模块未装**或产物缺失** / 未（或非法）声明——卡片各给一句明确提示
- [ ] 非法声明改一行就能复现"被拒 + 日志点名"，而不是靠猜
- [ ] 卸载即撤：目录删掉、卡片回落提示、授权记账一并抹除（重装不继承旧授权）

**参考实现**：[Vcode](https://github.com/MrKop-git/Vcode)（Rust，DeepSeek DSH 的微屏模块）——
`ui.rs` 是声明载荷、`protocol.rs` 是帧通道、`e2e-protocol.py`（在该仓的 `tools/` 下）是扮演宿主的协议驱动。

**这些保证钉在哪**（改协议/改白名单时会先红的地方）：本仓 `ModuleUiChainTests`
（装上→声明→渲染→动作回环→卸载，走生产入口）、`JsonDeclarationTests`（**真模块发出来的**声明载荷）、
`VcodeModuleUiChainTests`（**真 vcode.exe** 过宿主 UI 链路的联调：zip 导入→真声明渲染→输入框回车
对话回合（`dsh.ask`）→状态回传→引擎产物落盘；集成档，产物由 verify.yml 前置步骤交叉编译，#689）、
以及 Vcode 仓自己的协议驱动脚本（真进程跑协议）。

### 微屏声明式 UI 的能力边界（模块作者看这里）

模块能声明的就是 `nodes.v1.json` 白名单里的东西——**超出白名单的写法会被宿主拒绝**（校验器与 CI 同一份判据）。
当前边界与其成因：

| 你有这个需求 | 微屏现状 | 备注 |
|---|---|---|
| 布局（行/列/网格/重复/分组） | ✅ `Stack` `Grid` `Repeat` `Box` `Section` | 够用 |
| 纯文本 / 图标 / 徽标 / 进度 | ✅ `Text` `Icon` `Badge` `Meter` `RatioBar` `PieChart` `MetricCard` | 够用 |
| 点按钮 / 开关 / 拖文件 | ✅ `Button` `Toggle` `FileDrop` | 交互事件另有 `submit` / `input`（见下） |
| **打字输入** | ✅ `TextBox`（批 2 新增） | `submit`（回车，立即）/ `input`（文本变化，**300ms 防抖**）；值经元素 `Tag` 与带值动作两条通道交给宿主 |
| **Markdown 富文本** | ✅ `Markdown`（批 1 新增） | 复用随包的原生渲染器（标题/列表/表格/代码块/图片/数学） |
| **折叠区块** | ✅ `Collapsible`（批 1 新增） | 先给结论、详情按需展开 |
| **代码块 / 高亮 / 复制** | ✅ `CodeBlock`（批 2 新增） | 等宽 + 轻量高亮（C#/JS/TS/Python/JSON/Bash）+ 一键复制；`language` 是 choice 白名单 |
| **终端 ANSI 输出 / Diff** | ✅ `AnsiText` / `Diff`（批 2 新增） | ANSI 16 色做**语义归并**（红→danger、绿→success、其余→accent）；Diff 逐行着色 |
| **下拉选择 / 层级列表 / 图片** | ✅ `Select` / `Tree` / `Image`（批 2 新增） | `Select` 选中变化**带值**派 `change`；`Tree` 是「平铺 + `depth`」的层级列表（v1 不做折叠：模板里用 `Collapsible` 包 `Repeat` 也能表达）；`Image` **只接本地文件路径**（不接 URL，`decodeWidth` 限宽解码） |
| **内联确认条** | ✅ `ConfirmBar`（批 2 新增） | 一句话 + 确认/取消两个按钮，就地嵌在内容里；模态确认框在卡片的连续交互里太重 |
| **长列表增量追加** | ✅（批 2 新增） | `Repeat` 的集合源**逐项同引用**地是新列表前缀时，只渲染尾巴（既有项不重建）；源每次新造实例则自动回落整段重建——**不会错，只是没有加速** |
| **长列表虚拟化** | ⚠️ 可选（批 2 新增，`virtualize: true` + 有界 `height`） | 换装成 `ItemsControl` + `VirtualizingStackPanel`：**只有视口内的项会被 Measure/Arrange 并生成容器**（视口外无容器）。**但它省的是布局不是构造**——`Repeat` 的元素树在声明求值时已全部建好，回收不了内存。真省构造要改成 DataTemplate 懒生成，那是另一件事。`virtualize` 与 `columns` / `squareCells` 互斥（列排布不虚拟化），同给时按普通排列处理并记日志 |

**交互事件（当前全部）**：`click` / `change` / `drop` / `submit` / `input`。
`submit` 与 `input` 只挂在 `TextBox` 上；带值语义经 `IUiActionHost.TryInvoke(action, value)`
（**有默认实现**，旧宿主不受影响）。

**带值动作到模块的参数形状**（#667）：模块卡上的带值动作（`TextBox` 的 `submit`/`input`、
`Select` 的 `change`）会把值经 `invoke` 原样带给模块，形状是**中性的**：

```json
{"jsonrpc":"2.0","id":"…","method":"<声明里写的动作名>","params":{"value":"用户输入的那串文本"}}
```

宿主不替模块规定业务字段名——模块自己取（如 Vcode 的 `dsh.ask` 读它当提示词）。**无值动作不发
`params`**（与既有模块零差异）。

**状态里的结构化数据**（#667）：`state` 的顶层键**可以是数组或对象**，声明就能用 `Repeat` /
`{path.field}` 把它铺开、而不是把进度压成一句话：

```json
{"messages":[{"role":"user","text":"甲"},{"role":"assistant","text":"乙"}]}
```

```yaml
- type: Repeat
  repeat: { source: messages, as: m }
  children: [ { type: Text, props: { text: "{m.text}" } } ]
```

**只摊一层**：数组里每项必须是**对象**（字段 → 标量），子节点按 `{as.field}` 取字段；
标量数组项取不到字段（渲染成空）——这是有意的降级，需要字段时请把它做成对象。
再深一层（对象的字段还是对象/数组）不摊开：绑定词表只有一层，摊了也用不上。

**文本槽位的硬规矩**：所有文本槽只接受 `@key`（词典）或 `{path}`（数据绑定），
**裸字面量一律被拒**（ADR-0017 §3）——所以 Markdown / 标签这类内容要经数据源进来，不能写死在声明里。

**加一个节点要动三处**（缺一即被门禁拦）：`resources/ui/nodes.v1.json` 白名单、
`UiRenderer.RenderableTypes`、以及构建器（现在集中在 `UiHostNodeRegistry.cs` 的分派表里，
每个节点一个文件放构建体）。

### 边界（v1 如实写清）

- 装的是**可执行文件**：导入前的用户确认是唯一信任闸门，无签名校验；清单里的能力声明只是展示。
- **模块卡**（#657 批 2）已落地：添加「模块卡」后右键选择已装模块，卡片即渲染该模块声明的布局；
  未选模块 / 未装 / 未或非法声明各走一条显式提示，不静默空白。
- **授权**：第三方模块在授权窗（设置 → 插件页 →「模块授权」）与随包模块并列列出，
  缺省 `undecided` = 运行时能力调用恒拒（fail-closed）；用户在窗口里改判即时生效。
- 模块市场（后端/管理端）另议，见 ADR-0034「未决」。

## 现有插件

| 插件 | 模式 | 分发 | 用途 |
|---|---|---|---|
| SystemCleaner | native | csproj → 宿主 `plugins/` | 系统清理（开发用，进宿主运行目录） |
| DeskClock | native | csproj → `_PACK/market-samples` | 时钟（市场样例） |
| HelloWorld | native | csproj → `_PACK/market-samples` | 最小示例（市场样例） |
| HelloWorldHtml | html | `manifest.json` → sample | HTML 插件最小示例 |
| TavernAI | html | `manifest.json` → sample | 酒馆 AI 游戏：剧本角色扮演 + 世界状态追踪 + 自动存档（aiChat 桥参考实现） |
| DeskPet | html | `manifest.json` → sample | AI 桌宠：形象随选中的大模型自动换装，可陪聊（issue #188，`aiChat`/`aiInfo` 桥参考实现） |
