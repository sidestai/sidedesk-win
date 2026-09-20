# 架构

## 分层

```
Program.cs            Velopack 引导 → 单实例 → App 启动（无 StartupUri，OnExplicitShutdown）
  └─ App.xaml.cs      启动装配/主题切换/全局热键/托盘（160KB 巨文件，改动拆 partial）
      └─ MainWindow   侧栏主壳（AppBar 吸附、模块布局、拖拽）
          ├─ Controls/   面板控件（NativeModePanel、SidebarPanel、StickyNotePanel…）
          ├─ Windows/    22 个文件（窗口辅助类：市场、WindowFinder…；对话框/主窗口在 Views/）
          ├─ Services/   52+ 服务：AI 对话、云盘(S3/WebDAV/百度)、语音、截屏、更新…
          ├─ Models/     15 个数据模型（WindowConfig、StickyNote、S3Source…）
          └─ Framework/  Lang(i18n)、AppSettings、RuntimeLog/RuntimeMode(日志与运行模式)、TripleClickSelect
```

依赖方向单向向下：Controls/Windows → Services → Models/Framework。跨层禁止反向引用。

## 数据与资源

- **SQLite**（Microsoft.Data.Sqlite）：用户数据/会话持久化
- **langs/*.json**：13 语言词典，运行时由 `Framework/Lang.cs` 从 exe 目录加载，改翻译免重编译
- **resources/themes/*.json**：皮肤（ThemeManager 加载）
- **data-templates/builtin-templates.json**：数据看板内置模板
- 所有运行时路径基于 `AppContext.BaseDirectory`，与源码树无关

## 插件管线（Services/Plugins/）

```
PluginLoaderService    native DLL 发现/加载/卸载（exe 目录 plugins\，备用 %LocalAppData%\SideDesk\plugins）
ISideDeskPlugin        native 插件契约（接口随宿主程序集）
PluginBuildService     应用内 Roslyn 编译插件源码 → exe\plugin_dev（不依赖 csproj 文件）
HtmlPluginHost/Adapter HTML 插件宿主：WebView2 沙箱 + JS 桥（规范见 html-plugin-spec.md）
PluginMarketBridge     插件市场：下载/zip 安装/暂存
```

## i18n 管线

```
tools/i18n/keymap.json（中文键→语义键 总表）
  → gen-dicts.ps1 重建 langs/*.json（translations-override.json 补译）
  → check-i18n.ps1 校验一致性
运行时：Lang.T("语义键") + langs/_legacy.json 旧键归一化（插件市场兼容，永久保留）
```

## 更新链

Velopack（vpk pack 产出增量更新包）→ 应用内检查更新（ApiRegion 决定后端域名）。
