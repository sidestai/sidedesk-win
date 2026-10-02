# ADR-0014：语音输入微信化——进程内滑动窗口流式与有界回改

- 日期：2026-09-27
- 状态：已接受（落地中：引擎层与编排层已接，整理文字与分发见"落地状态"）
- 关联：ADR-0006（Whisper ASR 引擎选型）、issue #44（多引擎抽象）、#78（tuning 数据层）、#83/#84（语音 UX）

## 背景

SideDesk 的语音输入原本是**段级批量**：`VoiceSegmenter` 按能量阈值切段，句尾要等 600ms 静音才出字；
编排层拿到文本后 `+= ` **只追加、不回头改**。用户感知就是"说完了才蹦出一整句"，与微信 PC 的
「按住 Ctrl+Win 边说边出字、中途改口前文会被回改」差得远。

对照微信（抓包 + 内存埋点，详见 `docs/voice-wechat-gap.md`）得到的形态是：等长小分片流式上行（Opus，
~1.6 kB/包、~3 包/秒，MMTLS 短连接），客户端按 `editwhiletalk` / `reedited` 状态机**回改已显示的前文**，
末尾提供「整理文字」去水词。

要不要**重写引擎层**、把它换成真正的流式模型？

**不换。** 本机 ASR 是 SenseVoice-Small（`src/SideDesk/Services/Voice/SenseVoiceRecognizer.cs`），
encoder-only SAN-M + CTC 的非自回归模型，**本身不具备帧同步流式解码能力**。所有号称支持流式的
SenseVoice 实现（`SenseVoice.cpp` 的 `sense-voice-stream`、`transcribe.cpp`、FunASR 的 WebSocket、
`sherpa-onnx` 的 Qwen3-ASR 集成）用的都是**分块 + 模拟**——按 200ms~2s 切块反复整块解码，不是帧同步。
换言之，"接一个流式服务"与"进程内滑动窗口"在**算法上等价**，差别只在工程形状。

于是本 ADR 要回答的是：**在不重写引擎层的前提下，如何把"一句一出、只追加"变成"边说边出、可回改"，且不把
CPU 与内存拖垮。**

## 决策

### 1. 流式 = 进程内滑动窗口重解码，不引入新进程/新二进制

选**进程内**而非服务化（FunASR WS / SenseVoice-API）的理由：

- sherpa-onnx 已在进程内、已随包，**零新依赖**；
- 少一个常驻服务要部署与排障，Velopack 打包面不变；
- 仓库门禁（冻结文件、800 行上限、registry 双向检测）对纯 C# 改动友好。

**代价已知情**：模型加载与解码都吃本进程的 CPU/内存（int8 ONNX 约 240MB 硬盘、约 0.4GB 内存，
`NumThreads=4`）。这是"零部署成本"换来的。

### 2. 三路来源归并成一条水位线（`VoiceStabilizer` / `VoiceTranscript`）

段内音频有三条产出路径，可信度不同：

| 来源 | 触发 | 可信度 |
|---|---|---|
| 临时块 `CommitChunk` | 分段器 240ms 短静音边界（`ProvisionalSegmentReady`） | **权威**，去重叠后追加 |
| 整段 `SealSegment` | 既有 600ms 句尾（`SegmentReady`） | **最权威**，整体替换本段 |
| 窗口 `ApplyPartial` | 400ms 节拍重解码（`DecodeRequested`） | **未定稿**，整体替换尾部 |

归并结果是一条快照 `VoiceTranscript(Text, CommittedLength, Revision, SealedLength)`
（`src/SideDesk/Services/Voice/VoiceTranscript.cs`）。对照腾讯云实时 ASR 的
`sentence_id`/`sentence_type`：本方案把"确定/不确定"表达成**水位线**而不是逐句状态位——
因为本地引擎是按块重解码，定稿粒度是"块"不是"句"。

**为什么整段权威要"替换"而不是"追加"**：段内临时块按能量谷切，边界可能落在词中间；段末引擎给的是
整段权威转写，与临时块切分不一致，只能整体替换，否则会出现重复或错位半句。

#### 2.1 两条水位线（2026-09-28 重新表述）

**原表述是错的，这里更正。** 本节此前写的是"`CommittedLength` 之前的字符**不再被修订**"，
但实现里 `SealSegment` 会用整段权威结果**整体替换**本段累积 —— 权威文本比临时块**短**时，
这个数会**回退**（整段会话实测出现过 `21 → 18`）。文档与实现从第一天起就对不上，
而唯一一处消费方 `VoiceSessionBuffer` 是靠 `Math.Clamp` 把它夹回去的 —— 补丁一直在，
契约却没人改。

事实是**两个不同的语义被塞进了一个数字**，所以拆成两个：

| 字段 | 语义 | 单调？ | 谁用 |
|---|---|---|---|
| `SealedLength` | **不可变**前缀：只含**已封段**的文本（`_sessionText`，纯追加） | **单调不减**，逐字不变 | 落库、对外发布、一切"要求永不变动"的消费方 |
| `CommittedLength` | **已定稿、可注入**前缀：把**当前段的临时块**也算进来 | 当前段内**可有界回退** | 边说边注入（"边说边出字"能成立的前提） |

三条不变式（`VoiceStabilizerTests` 与 `SenseVoiceStreamingE2ETests` 都钉着）：

1. `0 <= SealedLength <= CommittedLength <= Text.Length`（夹逼）
2. `SealedLength` 单调不减
3. `CommittedLength` **永不退到 `SealedLength` 以下** ← 这才是"回改有界"的准确表述

也就是说：**陈述过一次就不再改的部分（已封段）有硬保证，可能被段末替换的部分（当前段）没有。**
把两者混为一谈，无论是断言"单调"还是断言"可回退"，都是错的。

**注意 `VoiceInjectionSession` 并不读这两条水位线**（它只吃 `Text`，靠自己的账本 +
`TextEditPlanner` 算退格与重打）。所以水位线回退**不会**让注入层回改已落字 ——
它本来就会按 `Text` 的变化算出该退多少。水位线是**给 UI 与落库**用的。
`VoiceAbHarnessTests.CountRewrites` 把回退计入"回改"指标（其注释已声明段末替换也算在内）。

**三条不可违背的原则**：

1. **不做音频↔文本时间对齐**——ITN 之后时间戳不可靠，稳定切分只能靠分段器的能量谷；
2. **重解码永不回炉已定稿前缀**——长会话不爆炸的关键；
3. **串行 + 合并，而非并发**——见下条。

### 3. 全部解码走同一条串行链（`VoiceDecodeScheduler`）

sherpa-onnx 的 `OfflineRecognizer` 是单个共享模型实例，`NumThreads=4` 时并发 `Decode` 只会互相饿死。
`src/SideDesk/Services/Voice/VoiceDecodeScheduler.cs` 把两类任务排进同一条链：

- **定稿**（`EnqueueFinal`）：永不丢弃、严格保序——丢了就丢字；
- **中间结果**（`EnqueuePartial`）：同一时刻至多保留**最新一个**未启动任务，旧的直接丢弃——
  中间结果的价值随时间衰减，积压只会拖慢定稿。

新的定稿到达时 `CancelPartials()` 作废在途中间结果（它的结论马上会被权威结果覆盖，白跑）。
注意 sherpa-onnx 的 `Decode` **中途不可打断**，取消只保证"结果被丢弃"，不保证"提前结束"。

### 4. 回改是**有界**的：稳定区/热区二分 + 自适应降频

"抄微信"= 回改整段会话。但非流式模型下重解码开销随音频长度**平方增长**（15s 会话要重解约 25 次）。
`src/SideDesk/Services/Voice/VoicePartialWindow.cs` 用两条机制把它压成常数开销：

1. **窗口随临时边界清空**：边界处的音频已被 `CommitChunk` 定稿，窗口随即从边界重新起算；
2. **自适应降频**：单次解码耗时超过节拍 1.5 倍就放大间隔（上限 4 倍），低于一半则收回。

再加分段器既有的 15s 强制切段，窗口长度天然有界。

**效果**：近处（热区）真流式可回改，远处（稳定区）已定稿。**这是工程上的诚实边界，不是完整的
"无限期回改"**——与微信的差距据此量化，记在 `docs/voice-wechat-gap.md`。

节拍常量放 `src/SideDesk/resources/tuning.json` 的 `voice.stream` 段（`decodeIntervalMs` /
`hotZoneMs` / `maxWindowMs`），改文件即生效。

**实测实时率（RTF）**：`tests/SideDesk.IntegrationTests/SenseVoiceStreamingE2ETests.cs` 的
`实时率_解码快于实时` 把它固化成了永久测试——12.09s 音频、会话墙钟 4.87s，**RTF 上界 0.402**
（上界：含分段/调度/线程切换，不只是纯解码）。即解码约 2.5 倍实时，滑动窗口的前提成立。

按此反推默认常量的合理性：纯解码 RTF 约 0.25，解一个 1.5s 热区窗口 ≈0.38s，刚好压在 400ms 节拍之内；
窗口继续变长就会越过节拍，此时由自适应降频接管（这正是它存在的理由）。**换机器或换模型时先看这个数**，
再决定是否调整 `decodeIntervalMs` / `hotZoneMs`。

### 5. 出字位置两种模式，**默认粘贴**

| 模式 | 行为 | 落点 |
|---|---|---|
| `paste`（默认） | 只在浮动窗实时显示，松手后粘贴到焦点位置 | 既有路径不变 |
| `inject` | 边说边直接打进当前焦点输入框（微信式） | `src/SideDesk/Views/MainWindow.VoiceInject.cs` + `src/SideDesk/Services/Voice/VoiceInjectionSession.cs` |

默认取 `paste`：`inject` 会往**任意前台应用的输入框打字**，风险不对等，必须用户显式开启。

`inject` 档的关键约束（每一条都对应一个真实失败模式）：

- **只用一个"已注入文本"字符串账本**，按 `TextEditPlanner.Compute`（最长公共前缀 + 尾部整体重打）
  算退格与重打，**不做编辑距离**——目标应用里光标在哪我们不知道，只能保证"这段是我们刚打进去的"。
  退格数因此可预测、可封顶（`Settings.VoiceInjectMaxRetract`，默认 12），超出即降级；
- **退格切点避开 UTF-16 代理对**，否则会删掉半个字符（显示成方块）；
- **抓目标窗口必须早于任何 SideDesk 窗口显示**（`BeginVoiceInjectionIfNeeded` 在 `StartVoiceFromHotkey`
  之前调用）——否则前台窗口会是我们自己，变成自己给自己打字；
- **输入法组合态下挂起而不是降级**：`ImmGetCompositionStringW` 探测到 `GCS_COMPSTR` 就**不动账本**、
  下一帧再试——组合态下退格删的是输入法候选字，不是我们的文本；
- **提权目标窗口**（UIPI）下 `SendInput` 被静默丢弃：用 `SendInput` 的**返回值**判定（为 0 即被拒），
  降级为松手粘贴；这也是本片用 `SendInput` 而不是既有 `keybd_event` 的原因——后者失败是无声的；
- **降级是单向的**：一旦降级就不再尝试注入，避免"打一半、粘一半"的错乱；收尾时只补粘**尚未打进去的
  剩余部分**（`EndVoiceInjection` 按最长公共前缀切）；
- **任务前缀必须在第一次落字之前判掉**（`LooksLikeTask`），否则任务文本会先被打进目标应用、再被路由一次。

`inject` 模式下不粘贴、不路由——习惯"说任务前缀派给 Agent"的用户会失效，设置项提示文案已写明。

### 6. 整理文字：规则打底，LLM 可选增强

- **规则层** `src/SideDesk/Services/Voice/SpeechTextPolisher.cs`：纯函数、无 IO、无网，永远可用。
  三层词表**职责分离**，且**保守优先于激进**——整理文字最大的风险不是"没删干净"，而是把用户的实义词
  删掉（那会让人觉得"它改我说话"）：
  - `Interjections`（句首单字语气词）逐个剥：只收"不可能是词首"的字，**有意不收「额」**（额度、额外）；
  - `FillerPhrases`（多字水词）**仅在整分句即它、或连续重复时**删：「那个项目」「这个方案」永不被误伤；
  - `RepeatCollapseWords`（叠字折叠白名单）刻意**不含「谢谢/刚刚/慢慢/常常」**——任意叠字都折叠是在改人说话；
  - 整句被剥空时**回落原文**，绝不返回空串。
- **LLM 层** `src/SideDesk/Services/Voice/VoicePolishLlmClient.cs`：把**规则层的结果**（不是 ASR 原文）
  交给已选中的对话模型，提示词在 `src/SideDesk/resources/prompts/voice-polish.md`。复用
  `Models.AIConfigManager` 的模型与密钥，不新增配置入口。**任何失败一律返回 null**，调用方回落规则层。
  返回值过三道守卫（长度放大、提示词回声、列表化），挡住"模型复述提示词"与"模型顺手改写"。

**整理结果只回填浮动窗 + 剪贴板，不向目标应用重新打字**（`src/SideDesk/Views/MainWindow.VoicePolish.cs`）：
会话结束后我们已无法确知那段文字落到了哪里、用户是否又改过，此时再向任意前台窗口退格重打就是
"它改我说话"。这是与微信的一处**有意差距**。

## 落地状态

| 层 | 文件 | 状态 |
|---|---|---|
| 引擎接口 | `src/SideDesk/Services/Voice/IVoiceRecognizer.cs` | 已接（+`SupportsPartialResults` / `TranscriptChanged`） |
| 分段器 | `src/SideDesk/Services/Voice/VoiceSegmenter.cs` | 已接（3 个新事件；既有产出语义不变） |
| 引擎实现 | `src/SideDesk/Services/Voice/SenseVoiceRecognizer.cs` | 已接。`Whisper`/`SAPI` 显式 `SupportsPartialResults => false`（Whisper 每段要落临时 WAV，中间结果重解码的 IO 代价与收益不成比例） |
| 归并/窗口/调度 | `VoiceStabilizer.cs` / `VoicePartialWindow.cs` / `VoiceDecodeScheduler.cs` | 已完成 |
| 编排层 | `src/SideDesk/Controls/NativeModePanel.VoiceStream.cs` + `NativeModePanel.Voice.cs` + `VoiceSessionBuffer.cs` | 已完成（120ms 节流泵；事件里只置脏位，不刷 UI） |
| 注入 | `src/SideDesk/NativeMethods.VoiceInput.cs` + `VoiceInjectionSession.cs` + `TextEditPlan.cs` + `MainWindow.VoiceInject.cs` | 已完成 |
| 整理文字 | `SpeechTextPolisher.cs` + `VoicePolishLlmClient.cs` + `MainWindow.VoicePolish.cs` | 已完成 |
| 设置 | `Settings.cs`（`VoiceOutputMode` / `VoiceInjectMaxRetract`）+ `src/SideDesk/Views/ShortcutsSettingsPage.xaml` / `ViewModels/ShortcutsSettingsViewModel.cs`（[UI-2] #72 Stage 4d 第十四批：原 `SettingsWindow.Voice.cs` 分片随快捷键页迁出而整体删除） | 已完成 |

## 后果

**收益**：出字从"整句蹦出"变成"边说边出"；改口处前文会被回退重打；本地离线、无网络往返。

**代价与已知差距**（逐项量化见 `docs/voice-wechat-gap.md`）：

1. **回改有界**：热区真流式，稳定区已定稿——架构性差距，改不掉，只能把边界推远；
2. **识别准确率**：SenseVoice-Small int8 对微信的云端大模型，是模型体量差距；
3. **整理文字不改目标应用**：有意为之（见决策 6）；
4. **`inject` 档兼容性**：提权窗口、IME 组合态、部分宿主（如某些自绘输入框）会降级为粘贴——
   工程量差距，可继续补。

**未做**：Dolphin-CN-Dialect 的 0.1B 流式版若被 sherpa-onnx 原生支持（含流式解码器），
是资源与流式的甜点，列为待核实；本 ADR 不阻塞于此。
