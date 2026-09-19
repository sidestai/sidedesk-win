# 构建与打包

## 前置

- .NET SDK **10.0**（本机可用 10.0.100-rc.2；`net10.0-windows10.0.19041`）
- Windows（WPF + WinForms + WebView2）

## 主工程

```powershell
dotnet build SideDesk.slnx -c Debug                     # 主工程 + SystemCleaner 插件
dotnet build src/SideDesk/SideDesk.csproj -c Release    # 发布构建
dotnet build src/SideDesk/SideDesk.csproj -p:ApiRegion=en   # 国际版后端域名
```

- **ApiRegion**：`zh|en` 编译开关 → `API_REGION_ZH/EN` 定义常量 → 后端域名切换（见 `Constants.cs`）。缺省 zh。
- 构建后有 `[WinRT瘦身]` 步骤删除 `Microsoft.Windows.SDK.NET.dll`/`WinRT.Runtime.dll`（csproj 自定义 Target，属预期）。
- 版本号自动生成：`1.0.<距2025-01-01天数>.<HHmm>`，由 csproj 计算无需手改。

## 插件

```powershell
dotnet build plugins/SystemCleaner/SystemCleaner.csproj -c Debug   # → src/SideDesk/bin/.../plugins/SystemCleaner/
dotnet build plugins/DeskClock/DeskClock.csproj -c Debug           # → _PACK/market-samples/DeskClock/
dotnet build plugins/HelloWorld/HelloWorld.csproj -c Debug         # → _PACK/market-samples/HelloWorld/
```

DeskClock/HelloWorld 未加入 slnx（市场样例，按需单独构建）；HelloWorldHtml 无 csproj（纯静态）。

## i18n 工具链

```powershell
powershell -ExecutionPolicy Bypass -File tools/i18n/gen-dicts.ps1    # 重建词典
powershell -ExecutionPolicy Bypass -File tools/i18n/check-i18n.ps1  # 一致性校验（提交前必跑）
```

## 打包（Velopack / vpk）

```powershell
# 版本号取 Release 构建产物的 FileVersion 前三段（SemVer，粒度到天）
$exe = "<发布目录>\bin\Release\net10.0-windows10.0.19041\SideDesk.exe"
$vi = [System.Diagnostics.FileVersionInfo]::GetVersionInfo($exe)
$packVer = "$($vi.FileMajorPart).$($vi.FileMinorPart).$($vi.FileBuildPart)"

vpk pack --packId com.desktxp.sidedesk `
  --packDir <发布目录>\bin\Release\net10.0-windows10.0.19041 `
  --mainExe SideDesk.exe --shortcuts None `
  --outputDir <发布目录>\bin\updates `
  --exclude ".*\.pdb$|.*/logs/.*|.*\.xml$" `
  --packVersion $packVer
```

> 注意：发布 exe 在**独立的发布检出目录**构建（与源码仓库分离），签名参数（`--signParams`）按发布环境配置，不在本仓库硬编码。
