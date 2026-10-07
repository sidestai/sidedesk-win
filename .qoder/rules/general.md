# SideDesk 项目通则（始终生效）

- Windows 桌面侧边栏（元桌微屏）：WPF + net10.0-windows10.0.19041，主工程在 `src/SideDesk/`，解决方案 `SideDesk.slnx`。
- 构建：`dotnet build SideDesk.slnx -c Debug`；国际版加 `-p:ApiRegion=en`。
- 红线：用户可见文案禁止硬编码（`Lang.T`/`{l:T}`）；提交前跑 `tools/i18n/check-i18n.ps1`；插件引用主工程必须 `Private=false` + `ExcludeAssets=runtime`。
- 新代码 file-scoped namespace（`namespace SideDesk.X;`），中文注释。
- 巨型类（App/SettingsWindow/MainWindow）新功能写新 partial 文件，不回填主文件。
- 深入某领域前先读对应文档：构建/打包→`docs/build.md`；文案/i18n→`docs/i18n.md`；插件→`docs/plugins.md`；代码风格→`docs/conventions.md`；找代码→`docs/file-map.md`；架构→`docs/architecture.md`；新界面落点判定→`docs/ui-componentization.md`（UI 目录职责边界）。文档以中文为单一事实源，英文版在 `docs/en/`（改中文文档须同步）。
