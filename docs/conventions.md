# 代码约定

## C#

- 命名空间 `SideDesk.*`（插件工程用自己的根命名空间，如 `SystemCleaner`）
- **新代码一律 file-scoped namespace**：`namespace SideDesk.Services;`
- 注释用中文（`///` XML 注释与行内注释），公共 API 必须有 `///` 摘要
- `Nullable` + `ImplicitUsings` 已全局启用，新代码不写冗余 using
- 4 空格缩进；UTF-8（详见 `.editorconfig`）
- TODO 统一格式 `// TODO(上下文): 描述`（上下文=日期或关联功能域），禁止裸 TODO；修完即删，不用 TODO 记需求

## XAML

- 2 空格缩进
- 用户可见文案用 `{l:T 键}`（`xmlns:l="clr-namespace:SideDesk.Framework"`），禁止硬编码
- 主题资源引用走 `Themes/` 字典（DarkTheme/LightTheme/Styles/Typography），不要在控件里写死颜色

## 日志

- 一律 `Framework.RuntimeLog`（Release 可用）；**禁止新增裸 `Debug.WriteLine` 作为唯一日志**（Release 下被编译剔除 = 线上静默）
- 级别语义与 category 命名见 `docs/observability.md`；新代码用双参形态 `RuntimeLog.Info("category", "message")`
- 空 `catch { }` 禁止新增；存量触碰某文件时顺手补 `catch (Exception ex) { RuntimeLog.Warn(...); }`
- 用户可见报错走 UI（ThemedMessageBox），日志是诊断面不是报错面

## 文档维护纪律

- 文档与实况不符时：**禁止只手动补内容**——先用 `docs/workflow.md` 的「能力 ↔ 文档 映射表」反查为什么没及时更新（缺映射？缺 PR 检查项？），**修机制，机制修完再补内容**
- 改能力文件（workflows / i18n 脚本 / csproj / RuntimeLog 等）时，按映射表同步归属文档

## 巨型文件策略

App.xaml.cs（~160KB）、SettingsWindow.xaml.cs（~330KB）、MainWindow.xaml.cs（~110KB）已按功能拆出 partial（如 `SettingsWindow.ApiKey.cs`）。**在这些类上新增功能时，新建 partial 文件**而不是写回主文件；partial 命名：`<类>.<功能域>.cs`。

## 提交

- 中文 conventional commits：`feat:` `fix:` `docs:` `refactor:` `chore:` `perf:` `test:`
- 一次提交一件事；改文案的提交必须先过 `check-i18n.ps1`

## 分支

- 主开发分支 `main`；大改动走特性分支（如 `restructure/ai-coding-layout`）
