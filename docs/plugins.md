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

### plugin.json 多语言名称/描述

`nameI18n` / `descriptionI18n` 为「语言键 → 文案」字典（如 `{ "en": "System Cleaner" }`），宿主展示时按 `Lang.Current` 解析：精确匹配 → 区域前缀匹配（`zh` 命中 `zh-CN`/`zh-TW`）→ 回落默认 `name`/`description` 字段。存量插件无 i18n 字段时行为不变。对应模型 `PluginConfig.DisplayName` / `DisplayDescription`。

## 模式二：HTML 插件（WebView2 沙箱）

- 规范全文：[html-plugin-spec.md](html-plugin-spec.md)（apiVersion 1）
- 宿主：`HtmlPluginHost`（WebView2 + JS 桥）+ `HtmlPluginAdapter`
- 示例：`plugins/HelloWorldHtml`（纯静态，无 csproj）、`plugins/TavernAI`（酒馆 AI 游戏，`aiChat` 桥参考实现）
- `plugin.json` 的 `entry`/`xaml`/`moduleHtml` 均为插件目录内相对路径
- 桥方法：`getConfig` / `setConfig` / `openUrl` / `aiChat`（AI 代理，宿主用已配置的对话模型代发请求，密钥绝不下发插件，见规范 §6.3）/ `aiInfo`（当前选中模型的身份元数据，供「形象随模型切换」类插件，见规范 §6.4）；`aiChat` / `aiInfo` 均需 manifest 声明 `permissions:["ai"]`（默认拒绝）
- manifest 图标：`icon` 推荐写包内 `.svg` 相对路径，宿主菜单/列表矢量渲染随主题换色（issue #200）；存量 emoji 按文本渲染兼容，不新增（红线 #10）

## 插件市场

`PluginMarketBridge` 负责市场插件下载、zip 解包安装到插件目录；市场插件可能仍以中文旧键调用 `Lang.T("中文")`——因此 `langs/_legacy.json` 旧键归一化层**永久保留**。

## 现有插件

| 插件 | 模式 | 用途 |
|---|---|---|
| SystemCleaner | native | 系统清理（开发用，进宿主运行目录） |
| DeskClock | native | 时钟（市场样例） |
| HelloWorld | native | 最小示例（市场样例） |
| HelloWorldHtml | html | HTML 插件最小示例 |
| TavernAI | html | 酒馆 AI 游戏：剧本角色扮演 + 世界状态追踪 + 自动存档（aiChat 桥参考实现） |
| DeskPet | html | AI 桌宠：形象随选中的大模型自动换装，可陪聊（issue #188，`aiChat`/`aiInfo` 桥参考实现） |
