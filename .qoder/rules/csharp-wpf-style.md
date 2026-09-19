# C#/WPF 代码风格（编辑 .cs/.xaml/.csproj 时生效）

- 命名空间 `SideDesk.*`，新代码一律 file-scoped（`namespace SideDesk.Services;`）
- Nullable 与 ImplicitUsings 全局开启，不写冗余 using；公共 API 带 `///` 中文摘要
- 缩进：C# 4 空格 / XAML 2 空格（.editorconfig 已定义，勿手动改风格）
- XAML 用户可见文案一律 `{l:T 语义键}`（xmlns:l="clr-namespace:SideDesk.Framework"），颜色/字体走 `Themes/` 字典
- 设置/配置持久化走 `Settings.cs` / `Framework/AppSettings.cs`，不新增散落的配置文件
- Win32 调用集中在 `NativeMethods.cs`，不要在其他文件散写 DllImport
- 改 `src/SideDesk/SideDesk.csproj` 时注意：源码是纯 glob 引用，勿添加显式 Compile/Page 项
