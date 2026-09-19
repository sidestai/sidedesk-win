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

## 发布（tag 触发 CI 自动打包）

```bash
git tag v1.0.626 && git push origin v1.0.626
```

打 tag `v*` 后 `.github/workflows/release.yml` 自动执行：Release 构建 → 读 exe FileVersion 前三段作 packVersion → `vpk pack` → 上传 **Actions artifact（90 天过期）** + 创建 **GitHub Release 正式条目（产物永久可下载 + 自动 changelog）**。

- 签名：读仓库 secret `VPK_SIGN_PARAMS`（未配置则出未签名内测包并警告）
- 版本号由 csproj 按构建时间自动生成（`1.0.<天数>`），tag 名应与构建产物版本一致

### 本地手工打包（调试备选）

```powershell
dotnet build src/SideDesk/SideDesk.csproj -c Release
$exe = "src\SideDesk\bin\Release\net10.0-windows10.0.19041\SideDesk.exe"
$vi = [System.Diagnostics.FileVersionInfo]::GetVersionInfo($exe)
$packVer = "$($vi.FileMajorPart).$($vi.FileMinorPart).$($vi.FileBuildPart)"
vpk pack --packId com.desktxp.sidedesk --packDir src\SideDesk\bin\Release\net10.0-windows10.0.19041 --mainExe SideDesk.exe --shortcuts None --outputDir src\SideDesk\bin\updates --exclude ".*\.pdb$|.*/logs/.*|.*\.xml$" --packVersion $packVer
```

> 注意：WinRT 投影文件（Microsoft.Windows.SDK.NET.dll / WinRT.Runtime.dll）**必须保留**在输出中——WebView2.Wpf 真实依赖它们，删除会导致 CDP 场景崩溃（历史教训见 csproj 内注释）。
