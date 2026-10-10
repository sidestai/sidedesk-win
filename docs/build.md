# 构建与打包

## 前置

- .NET SDK **10.0**（本机可用 10.0.100-rc.2；`net10.0-windows10.0.19041`）
- Windows（WPF + WinForms + WebView2）

## 主工程

```powershell
dotnet build SideDesk.slnx -c Debug                     # 4 源工程（SideDesk + SystemCleaner + PomodoroSidecar + DshSidecar）+ 3 测试工程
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

DeskClock/HelloWorld 未加入 slnx（市场样例，按需单独构建）；DeskPet/HelloWorldHtml/TavernAI 无 csproj（纯静态 HTML 或打包样例）。SystemCleaner 进宿主 bin，其余进 _PACK 市场样例。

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

流程：Release 构建 → 读 exe FileVersion 前三段作 packVersion → `vpk pack` → artifact（**1 天**，仅作打包到发布之间的中转）+ GitHub Release（永久，staging 标 Pre-release）。

> artifact 保留期原为默认 90 天（无 `retention-days` 即继承仓库默认），2026-10-07 因私有仓存储超配额改为 1 天（#372）。留档职责在 GitHub Release，artifact 不再承担。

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
  dotnet run --project tools/whisper-downloader -- src\SideDesk\bin\Release\net10.0-windows10.0.19041\models
  ```
  再照常 `vpk pack`（模型目录无 .xml/.pdb，现有 --exclude 不误伤）
- **开发机跑 Debug**：同样命令把目标目录换成 `src\SideDesk\bin\Debug\net10.0-windows10.0.19041\models` 即可
  （运行时 `ModelCacheDir` 固定指向 `{exe目录}/models`；无模型时自动回落系统 SAPI，功能不中断）
- 模型文件**不入 git**；Velopack delta 对未变化的模型文件不重传（更新包不重复 132MB）

### SenseVoice 语音模型预置（**首选引擎**，ADR-0014，随包分发）

> ⚠️ 这一步不是可选项。`VoiceEngineFactory` 的 auto 档**先选 SenseVoice**，缺模型才静默回落 Whisper；
> 而 Whisper 档的 `SupportsPartialResults => false`——**不回落到它，整条流式链路（边说边出字、
> 中途改口回改、整理文字）就是死的**。装出来的包看着能识别，实际退回了"说完才蹦一句"的老行为。

安装包携带 SenseVoice-Small int8（`model.int8.onnx` 约 228MB + `tokens.txt`，见
`docs/decisions/0014-voice-streaming-typing.md`）：

- **release.yml 自动**：打包前用 `tools/sensevoice-downloader` 下载进 `packDir/models/sensevoice/`
- **本地手工打包**：
  ```powershell
  dotnet run --project tools/sensevoice-downloader -- src\SideDesk\bin\Release\net10.0-windows10.0.19041\models\sensevoice
  ```
  再照常 `vpk pack`
- **开发机跑 Debug**：同样命令，目标目录换成
  `src\SideDesk\bin\Debug\net10.0-windows10.0.19041\models\sensevoice`
  （运行期目录由 `SenseVoiceRecognizer.ModelDir` 决定：默认 `{exe目录}/models/sensevoice`，
  可用环境变量 `SIDESK_SENSEVOICE_MODEL_DIR` 覆盖——开发/测试缝隙，与 Whisper 的 ADR-0003 模式一致）
- **源与解压**：上游同时提供 HuggingFace 单文件与 GitHub release 打包件。**实测目标网络
  （中国大陆）HuggingFace 与 hf-mirror 均不可达，只有 GitHub release 通**，所以下载器走 tar.bz2；
  解压用系统自带 bsdtar（Windows 10+ 与 GitHub Actions 的 windows-latest 都带），**零 NuGet 依赖**。
  整包与模型文件都做 SHA-256 校验（模型哈希与上游 HF 单文件一致，互为佐证）
- **幂等**：目标目录已存在且模型哈希匹配时直接跳过，重跑不重下
- 模型文件**不入 git**；Velopack delta 对未变化的模型文件不重传
