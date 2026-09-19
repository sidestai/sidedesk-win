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

## 模式二：HTML 插件（WebView2 沙箱）

- 规范全文：[html-plugin-spec.md](html-plugin-spec.md)（apiVersion 1）
- 宿主：`HtmlPluginHost`（WebView2 + JS 桥）+ `HtmlPluginAdapter`
- 示例：`plugins/HelloWorldHtml`（纯静态，无 csproj）
- `plugin.json` 的 `entry`/`xaml`/`moduleHtml` 均为插件目录内相对路径

## 插件市场

`PluginMarketBridge` 负责市场插件下载、zip 解包安装到插件目录；市场插件可能仍以中文旧键调用 `Lang.T("中文")`——因此 `langs/_legacy.json` 旧键归一化层**永久保留**。

## 现有插件

| 插件 | 模式 | 用途 |
|---|---|---|
| SystemCleaner | native | 系统清理（开发用，进宿主运行目录） |
| DeskClock | native | 时钟（市场样例） |
| HelloWorld | native | 最小示例（市场样例） |
| HelloWorldHtml | html | HTML 插件最小示例 |
