# ADR-0006：语音识别引擎——Whisper（Foundry Local）主力 + SAPI 兜底

- 日期：2026-09-20
- 状态：已接受
- 关联：issue #44

## 背景

原实现为 Windows SAPI（`System.Speech.Recognition`，SAPI 5.3 遗留层，2006 年引擎）：
- WSR 应用于 2023-12 被微软弃用（Win11 由 Voice Access 取代），**新装 Win11 可能缺语音组件**——
  现逻辑初始化失败直接弹错误框，用户侧等于完全没有语音功能
- 听写精度老旧；zh-CN 硬编码

用户决策：集成 Foundry Local + Whisper（**最轻量** whisper-tiny）+ 双引擎自动兜底 + 模型**捆绑进安装包**。

## Spike 实证（2026-09-20，一手数据，详录 issue #44）

| 项 | 结论 |
|---|---|
| 包体积 | 托管壳 2.6MB + 单 RID 原生 12MB（进程内加载，无服务/无安装器） |
| 模型 | whisper-tiny 131.7MB；`ModelCacheDir` 可配 |
| **离线可用** | **全新状态 + 断网 + 纯预置文件**：Catalog（SDK 内嵌）列出模型 → `IsCached=True`（文件系统扫描判定，无需任何联网注册）→ 加载转写成功——**捆绑方案成立** |
| 性能 | CPU：加载 ~1s，转写 0.7-0.9s（短句） |
| 质量 | 短句近完美；长句有错字+繁体倾向（tiny 的代价，"最轻量"下限） |
| `Language` | **必须设 "zh"**，不设触发翻译行为（实测输出英文） |
| 实时流 API | `LiveAudioTranscriptionSession`/新 `AudioSession+ItemQueue` **实测均不可用**（半成品，官方标注 real-time 为 planned）——弃用 |

## 决策

### 1. 引擎抽象（双引擎）

```
IVoiceRecognizer（Services/Voice/）
├── WhisperVoiceRecognizer：NAudio 采集/远程流泵 → VoiceSegmenter 能量分段 → TranscribeAudioAsync 段级转写
└── SapiVoiceRecognizer    ：原 SAPI 逻辑原样搬入（含输入设备切换/麦克风恢复等特有物）
VoiceEngineFactory：Settings.VoiceEngine(auto/whisper/sapi) + 模型预检 → 选定；决策写日志
```

- **auto（默认）**：模型随包就位 → Whisper（新装缺 SAPI 组件时也能用）；否则 SAPI（零下载兜底）
- 三者互补：Whisper 救 SAPI 组件缺失，SAPI 救模型缺失/损坏
- 编排层（NativeModePanel 三路径状态机）只依赖接口；**停止链路改异步**（`StopAsync` 冲刷尾段——
  松开按键时最后一句必然还在分段器里，不冲刷会整句丢失）

### 2. 段级转写而非实时流

Whisper 非流式引擎按段转写；`VoiceSegmenter`（能量阈值 + 自适应噪声底 + pre-roll 回溯保句首 +
15s 强制切段）在句边界产出整段 PCM → 临时 WAV → `TranscribeAudioAsync`。句粒度与 SAPI 既有 UX 对齐。
实测依据：Foundry Local 2.0.1 的两个实时 API 均不可用（见上表）。

### 3. 模型捆绑分发

- 模型文件随 Velopack 包分发到 `{安装目录}/models/`（`Configuration.ModelCacheDir` 指向）
- 实测预置即命中（全新机器/断网零下载）；Velopack delta 对未变模型不重传
- 模型不进 git：`tools/whisper-downloader/`（引用 SDK 的下载辅助工具，release 打包与开发机同一命令，见 build.md）
- RID：Foundry 原生包要求 `RuntimeIdentifier=win-x64`；用 `AppendRuntimeIdentifierToOutputPath=false`
  保持既有输出路径（5 处打包脚本硬编码 + 插件输出路径零改动）

## 后果

- 正面：新装 Win11 不再因缺 SAPI 组件而无语音功能；中文听写显著优于 SAPI；全离线隐私保护
- 负面：安装包 +131MB；tiny 长句质量有限（模型别名切换成本极低，大模型留作后续）；RID 固定 win-x64（本就如此）
- 遗留：实时流式（边说边出部分字）待 SDK 成熟；段级延迟 = 句尾静音 600ms + 转写 0.5-1s
