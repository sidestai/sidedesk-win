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

## 发布（tag 触发 CI 自动打包，三环境分流）

| 环境 | 触发 | 签名 | 产物 |
|---|---|---|---|
| **staging（内测）** | `git tag v1.0.626-beta && git push origin v1.0.626-beta`（或 Actions 手动触发） | 不签 | prerelease Release + artifact（名称带 staging） |
| **production** | `git tag v1.0.626 && git push origin v1.0.626` | `VPK_SIGN_PARAMS`（未配则警告出未签名包） | 正式 Release（自动 changelog） |

流程：Release 构建 → 读 exe FileVersion 前三段作 packVersion → `vpk pack` → artifact（90 天）+ GitHub Release（永久，staging 标 Pre-release）。

- Environments 审批门（production 需主人批准后才能跑）：**待管理员**在 settings→Environments 建 `staging`/`production` 后，取消 release.yml 中 `environment:` 行注释
- 已知边界：beta 包为**手动安装内测**——应用内更新源单一（Constants.cs 指向生产 CDN），beta 自动更新通道切换需应用侧改造（后续 issue）
- 生产更新源上传（cdn.bigjing.com）需 CDN 凭证 secret，暂未接入：Release 产物目前需手工发布到更新源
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

### Whisper 语音模型预置（issue #44，随包分发）

安装包携带 whisper-tiny（约 132MB，本地离线语音识别，见 `docs/decisions/0006-whisper-asr.md`）：

- **release.yml 自动**：打包前用 `tools/whisper-downloader` 把模型下载进 `packDir/models/`（SDK 从 Microsoft Foundry 目录拉取，首个 CI 运行约 25s）
- **本地手工打包**：先执行
  ```powershell
  dotnet run --project tools/whisper-downloader -- src\SideDeskin\Release
et10.0-windows10.0.19041\models
  ```
  再照常 `vpk pack`（模型目录无 .xml/.pdb，现有 --exclude 不误伤）
- **开发机跑 Debug**：同样命令把目标目录换成 `src\SideDeskin\Debug
et10.0-windows10.0.19041\models` 即可
  （运行时 `ModelCacheDir` 固定指向 `{exe目录}/models`；无模型时自动回落系统 SAPI，功能不中断）
- 模型文件**不入 git**；Velopack delta 对未变化的模型文件不重传（更新包不重复 132MB）
