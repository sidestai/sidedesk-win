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

## 实测：繁体输出是**系统性**的（2026-09-28）

ADR-0014/0016 收尾时把 Whisper 档真机跑通（此前该档的 E2E 需要模型，本机一直没预置），
顺手量了转写质量，发现一个**产品级缺陷**：

同一批 TTS 普通话，**8 句里 6 句出繁体**：

| 说 | 转写 |
|---|---|
| 这个要三百二十块钱。 | `這個要320塊錢` |
| 今天下午三点开会。 | `今天下午3點開會` |
| 请把这个文件发给我。 | `請把這個文件發給我` |
| 我们要不要约个时间再谈。 | `我們要不要約個時間在談` |
| 这个问题需要尽快解决。 | `這個問題需要儘快解決` |
| 你先看看这个方案行不行。 | `你先看看這個方案行不行` |

（另有 tiny 模型的听错：`问题`→`位置`、`记录`→`记路`，那属模型精度，不在本条。）

**已排除的修法**：Whisper 的常见手法是给一句简体引导语（initial prompt）把字形掰回来。
**本 SDK 走不通** —— `OpenAIAudioClient.AudioSettings` **没有 `Prompt`**
（程序集里确有 `set_Prompt`，但属于 chat 的 settings 类型，不在音频接口上）。

**剩下的路，都还没有证据**：

1. **简繁转换后处理**（OpenCC 那一类）。麻烦在简繁不是一一映射
   （`幹`→`干`/`幹`、`後`→`后`/`後`），字级替换表会出错，正经做法要引依赖；
   而这条链的产品红线是"不改用户说的话"，转换本身就是在改字，得先想清楚边界。
2. **换模型别名**（`whisper-tiny` → 更大的）。繁体倾向是否随规模下降**没有测过**，
   而包体代价是确定的（tiny 已知 132MB）。
3. **接受它**。Whisper 档是 `auto` 档的**第二顺位**（首选 SenseVoice 实测全简体），
   遇到它需要 SenseVoice 模型缺失。**但"兜底档"不等于"可以输出用户看不懂的字"**，
   所以这一条要当成有意识的取舍写下来，而不是默认沉默。

**没有动产品代码**：以上三条各有代价，且都需要新的证据。当前状态是**已知缺陷**，
不是已修缺陷。相关：SenseVoice 档实测**全简体**（见 `SenseVoiceItnBehaviorTests` 与
ADR-0016 §8.3）。
