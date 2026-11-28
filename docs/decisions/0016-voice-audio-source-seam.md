# ADR-0016：音频采集缝——`IAudioSource` 与 `VoiceFrontEnd`

- 日期：2026-09-28
- 状态：已接受（Phase 1 已落地）
- 关联：ADR-0014（流式与有界回改）、ADR-0015（音频前端）、`docs/wechat-voice-local-flow.md`

## 背景

`IVoiceRecognizer` 把**捕获**焊在了识别器上 —— `StartMic()` 是接口成员，两个引擎
（`SenseVoiceRecognizer` / `WhisperVoiceRecognizer`）各自搭了一整套采集与前处理接线：

- `WaveInEvent` 初始化块、`DataAvailable` 回调里的三连处理、流泵线程、`StopMic`、
  失败路径 —— **逐字重复**；
- 前处理链（留档 → 降噪 → 增益 → 分段）的接线**抄了 4 遍**，`Reset()` 序列也抄了 4 遍且顺序不一致；
- 四份拷贝里**只有一份**带会话留档 —— 于是 `SIDESK_VOICE_CAPTURE_DIR` 在 Whisper 档下**静默失效**。

后果不只是重复：**换采集通路（WASAPI）要改每一个引擎**，上在线 ASR 要再抄第三份。

另有一个隐形的地基问题：**全库零重采样代码**，`16k/16bit/mono` 是**假设**不是转换
（靠 `WaveInEvent.WaveFormat` 声明），硬编码散落 10 处、PCM16 小端解码 5 处。

## 决策

### 1. 缝开在接口**之下**，不动 `IVoiceRecognizer` 的成员集合

`IVoiceRecognizer` 的成员**逐字不变**。三条硬约束：

1. **模型缓存**：`SenseVoiceRecognizer._recognizer` 是实例字段（240MB int8，惰性加载），
   而编排层只 `Create()` 一次后反复 `StartMic()`。若改成按会话构造识别器 ⇒ 每次会话重载 240MB。
2. **集成测试是唯一注入口**：三个 E2E 走 `new SenseVoiceRecognizer()` → `StartStream(new MemoryStream(pcm))`
   （**具体类型**），而 `InternalsVisibleTo` **没给 `IntegrationTests`** ⇒ `StartStream` 必须保持 public。
3. **老路径不变的纪律**：接口不变 ⇒ 编排层（`NativeModePanel.Voice*.cs`）与全部既有测试一字不改。

### 2. 分层

```
L0  采集        IAudioSource（internal）     MicAudioSource / StreamAudioSource /（未来 WasapiAudioSource）
                契约：Format 必须 IsCanonical，否则构造期抛
                    │
L1  前端管线    VoiceFrontEnd（public）       留档原始 → 降噪 → 增益 → 分段（含 VAD）
                持 VoiceSegmenter，引擎订阅它的事件；Reset() 是唯一的复位点
                    │
L2  识别引擎    IVoiceRecognizer（public）    SenseVoice / Whisper / SAPI（+ 未来的在线档）
                成员不变；StartMic/StartStream 缩成"复位 + 转发给前端"
```

**为什么缝在 L0/L1 之间而不是 L1/L2 之间**：编码（未来的 Opus）藏在 `IAudioSource` **下面** ——
`OpusAudioSource` 内部解码后仍产规范 PCM16，**识别器永远不见编码**。
（**注意方向**：这只说"入向"——音频进本机。出向（本机送云端）的编码属于在线档自己的传输层，
在 L2 实现内部，**不属于 `IAudioSource`**。见 §7.2。）

### 3. 前端链序（逐字对齐原 `SenseVoiceRecognizer.StartMic` 的回调）

```
① 留档**原始**音频   （语料要的是麦克风原样；放在前处理之前，否则无法还原真实电平）
② 降噪              用**上一帧**的 VAD 判决更新噪声估计 —— 降噪在 VAD 上游，这是标准的一帧闭环
③ 增益归一化
④ 分段（VAD 在分段器内部）
```

### 4. 不变量（review checklist）

1. **`VoiceFrontEnd.Reset()` 是整库唯一的 `VoiceSegmenter.Reset()` 调用点**，
   且它**显式再调一次 `_vad?.Reset()`**。那一次是**冗余但有意为之**：
   `VoiceSegmenter.Reset()` 内部本来就会调，但把这条不变量挂在另一个类的私有实现上是脆的。
   `SpeechVad.Reset()` 只清收敛计数/挂起/本帧判决、**保留已学噪声底**，因此幂等。
   → 由 `VoicePipelineCharacterizationTests.分段器复位_VAD收敛状态被清_噪声底保留` 守着。
2. **`StopCapturing()` 的顺序不可换**：停源 → 等流泵自然排空（`Join(3000)`）→ 冲刷分段器。
   立刻切断会在泵读完剩余音频前结束它，丢掉尾部音频（手机路径实测复现过）。
3. **`Dispose()` 不冲刷**（`StopCapturing(flush: false)`）：释放路径上冲刷会触发
   `SegmentReady`，而调用方（异常/切引擎）并没有等着收文本。
4. **`VoiceFormat` 定义留在原地，引用集中**：`FrameMs` / `FrameBytes` 仍定义在
   `VoiceSegmenter`（它承载六组护栏测试，改动会破坏"零变更"证明），`VoiceFormat` 只做引用。
5. **泵线程句柄必须在构造期就可用**：`StreamAudioSource.Pump` 由**构造函数**创建线程后赋值，
   不在 `Start()` 里赋值。**这条是踩出来的**：Phase 1 的提交里它写在 `Start()` 内，
   而调用方在 `Start()` 之前就读了 `Pump` ⇒ 永远是 `null` ⇒ `StopCapturing` 里的 `Join`
   整段被跳过，丢尾部音频的可能重新出现。当时既有的两条前端测试都靠 `Sleep(200)`
   让泵先跑完，**恰好掩盖了它** —— 这就是"护栏文件零行变更"证明不了的东西：
   它证明的是**被搬动的那部分**没变，证明不了**新写的接线**是对的。
   → 由 `VoiceFrontEndTests.停止采集_必须等流泵把在途块喂完` 守着（已验证：退回旧写法即变红）。

### 5. 刻意**不**统一的：`SapiVoiceRecognizer`

它**同时拥有传输与模型**（`System.Speech` 自己开麦、自己收流），本仓库拿不到 PCM ——
这是"L0 无共识接口"的活证据（对照开源 ASR 的六层共识分层）。

**不强行统它是决定，不是遗漏**：SAPI 档因此永久不享受 VAD / 增益 / 留档。
它是"零下载兜底档"，`auto` 档下用户遇到它需要**同时**满足"模型缺失"与"新装 Win11 缺语音组件"。
**不做**"给 SAPI 加一条 PCM tap"这种工程。

### 6. 格式契约（Phase 2）

**规范格式 = 16kHz / 单声道 / PCM16 小端**，唯一引用点是 `VoiceFormat`。

四层防绕过，**从廉价到贵**：

1. **类型级**：所有格式边界都收 `AudioFormatInfo`；`AttachSource` 在挂载时断言
   `Format.IsCanonical`，不满足即抛 —— 这条让分层图里 L0 那行"契约"成为真的（Phase 1 时它只是注释）。
2. **单一常量源**：新代码一律 `VoiceFormat.*`，不写字面量。
3. **门禁**（`check-wiring.ps1` `[4/4]`）：`Services/Voice/**` 下 `new WaveFormat(` /
   `new SpeechAudioFormatInfo(` / `CreateIeeeFloatWaveFormat(` 的**首实参若是裸数字即 ERROR**；
   裸采样率数字（`16000`/`22050`/`44100`/`48000`）除豁免清单外一律 ERROR。
   注释先等长替换成空格再扫 —— `AudioFormatInfo` 的摘要本身就举了 `new WaveFormat(16000,…)` 当反例。
   **豁免清单里四条全部是"冻结守卫文件"的债**（那份零行变更证明还欠着），
   且未命中的豁免会报 WARN 要求删除，清单不会随代码漂移烂掉。
   → 已做过阳性对照：注入违规即 3 条 ERROR，file:line 精确。
4. **转换器**：`PcmFormatConverter.ToCanonical` 是唯一的跨格式入口。

**关于"拒绝"与"转换"的一处偏离**：计划原文写的是"非规范格式 → 拒绝 + 告警"。
**实现改成转换**，因为拒绝在 `IVoiceRecognizer.StartStream(Stream)` 冻结的前提下
**没有可拒绝的依据** —— 签名里没有格式参数，调用方不声明时根本无从判断送来的是什么。
于是改成：调用方**可以**声明（`VoiceFrontEnd.StartStream(pcm, from)`），
声明了且非规范就转换，不声明就按规范直通（零成本，与迁移前逐字节一致）。
**代价是一个已知缺口**：不声明而实际送 48k，仍然会静默识别成乱码。
**要堵它必须扩接口**，那是接在线档时的事。**不支持的位深仍然抛** —— "不猜"这条没有让步。

**债务登记**：`MicGainNormalizer.SampleRate = 16000` 与 `SpectralBands` 的 `16000.0`
是货真价实的重复常量，本轮**没改**——改它们会毁掉 Phase 1 那份"守卫文件零行变更"证明。
它们现在被门禁的豁免清单**显式列着**，比静默留着强；等那份证明不再需要时一并收口。

### 7. 在线 ASR 的缝（Phase 4：**只写文档，不写网络代码**）

#### 7.1 缝在哪

```
L0 采集     IAudioSource（internal）
              ├─ MicAudioSource / StreamAudioSource      今天
              ├─ WasapiAudioSource                        未做（见 §未决）
              └─ OpusAudioSource                          未做：手机中继的 Opus 在这里解掉
                                                          ⇒ 往下游只出规范 PCM16，**识别器永不见编码**
L1 前端     VoiceFrontEnd（留档 → 降噪 → 增益 → 分段）    在线档**照用，一字不动**
L2 识别     IVoiceRecognizer（public）
              ├─ SenseVoice / Whisper / SAPI              今天，全本地
              └─ 在线档                                    未做：**只替换这一层**
```

**在线档只替换 L2。** L0/L1 不动，理由不是省事，是它们管的事与"识别在本地还是远端"无关：
留档要对齐语料、增益要对齐麦克风电平（远端服务看不见我们的电平），这两件事在线档同样要做。

#### 7.2 一个容易放错的点：Opus 有**两个方向**

计划里那句"编码藏在 `IAudioSource` 下面"只说对了一半，写清楚免得后来人接错地方：

| 方向 | 例子 | 编码归属 | 谁看不见编码 |
|---|---|---|---|
| **入向**（音频进本机） | 手机扫码中继（Opus） | `OpusAudioSource`，在 **L0 之下** | 整条 L1/L2 都看不见 |
| **出向**（本机送云端） | 在线 ASR 的上行 | 在线档**自己的传输层**，在 L2 **实现内部** | L0/L1 与识别器的其余部分看不见 |

两者不是一个位。**出向编码不属于 `IAudioSource`** —— 那个接口管的是"音频从哪来"，不是"往哪发"。

#### 7.3 水位线 ↔ interim/final 映射表

本地状态机是 `VoiceStabilizer`（ADR-0014），云端是 interim/final 双通道。映射如下：

| 本地动作 | 在线协议对应物 | 映射规则 |
|---|---|---|
| `ApplyPartial(text, revision)` | interim result | 每个 interim 算一个新 revision，**revision 用本机的单调计数器**，不用服务端的序号 |
| `CommitChunk(text)` | final result | 每个 final 提交一次。**在线档应关掉尾-首去重叠**（服务端保证不重复），但**保留这段代码**——它是针对本地"临时块带 300ms 音频重叠"的补偿，在线档不用不等于可以删 |
| `SealSegment(text)` | **无对应** | 服务端不会给"整段权威"。替代是 7.4 的"final 即权威" |
| `Seal()` | 会话结束帧 / 超时 | 收到结束确认后调用 |
| `VoiceTranscript.CommittedLength` | **无对应** | 本地概念。**不要试图映射**——它表达的是"注入层已经打进目标窗口、不能再回改的位置" |
| 服务端 `sentence_id` / `sn` / `seq` | **不用** | 语义是"第几句"，本地 `Revision` 是"第几次快照"。混用会把快照序号当句序号，症状是乱序丢弃或重复注入 |

一条附带结论：在线档的 `SupportsPartialResults` 是 **true**（它有真流式），所以编排层走快照路径 ——
与 SenseVoice 同构，UI 侧不需要新分支。

#### 7.4 接 provider 前**必须拍板**的一条：服务端修订已 final 的文本怎么办

本地有一条硬不变量：**`CommittedLength` 之前的文本永不变动**。
`VoiceInjectionSession` 的账本建立在它上面 —— 注入是"按退格 + 重打"来改字的，
允许的回退量受 `VoiceInjectMaxRetract` 限制。部分厂商允许修订已经 final 过的结果。

| 选项 | 做法 | 代价 |
|---|---|---|
| **(A) 首个 final 即权威**（推荐） | 丢弃后续对同一段的修订 | 丢掉少量修订（多为标点、数字格式），**注入路径一行不用改** |
| (B) 用 `Revision` 表达修订 | 修订只进未定稿尾部，**不推进 `CommittedLength`** | "已显示为定稿的文字会再变"，UI 与注入都要处理回退 |

**建议取 (A)**：这个工具的主场景是"边说边把字打进别的窗口"，
回改已落字的风险与收益不对等 —— 注入安全 > 文本保真。
**(A) 是接 provider 时的默认；(B) 若要做，需要另开 ADR。**

#### 7.5 接口缺口：只有收尾通道，**没有失败通道**

`IVoiceRecognizer` 今天只有 `Completed` 一个收尾信号。在线档的失败
（断线 / 超时 / 鉴权失败 / 额度耗尽）必须能与"正常收尾"区分 ——
否则 UI 会显示识别完成，而其实一个字都没识别到。

**本期不实现，但这是接 provider 前接口必须扩的第一处。** 记在这里以免被当成"到时候再说"。

#### 7.6 明确不做

鉴权 · token 刷新 · 重连退避 · 心跳保活 · WS 客户端与协议编解码 · Opus 编解码 ·
上行带宽自适应 · 丢包补偿 · **多 provider 抽象层**。

最后一条是刻意的：**先接一个**，第二个来了再抽。现在抽是在猜协议差异的形状。

#### 7.7 格式契约对在线档的要求（好消息：不用改）

讯飞 / 腾讯云 / 阿里云 / Deepgram / Google / Azure 要的都是 **16k / 16bit / mono PCM**，
与 `VoiceFormat.Canonical` **一致**，直接可用。若某家要别的格式，
变化点是上行的编码器（7.2 的出向那一格），**不是识别器**。

### 8. Phase 5（中文 ITN）结论：**不发布**

#### 8.1 做完的部分

自建了 WeTextProcessing 的 C API DLL（上游**不发 Windows 二进制**）。`tools/wetext/` 是
**可复现的重建配方**：上游 commit、三处 MSVC 可移植性补丁、FST 下载地址、产物 sha256。

- **上游 README 的 Windows 构建命令今天跑不通**，要三处补丁：`-Wextra` 在 cl 上非法（D8021）、
  `windows.h` 的 `min`/`max` 宏撞 `numeric_limits<>::max()`、`M_LN2` 需要 `_USE_MATH_DEFINES`。
- 产物 **1.85 MB**（DLL 512 KB + FST 1.36 MB），**运行时依赖只有 MSVC 运行库** ——
  OpenFST/glog/gflags 全部静态链进那一个 DLL。
- 它自带官方 **C API**（不透明句柄 + `wetext_normalize`），比 P/Invoke C++ 类稳定得多。
- 包装类 `WenetItnProcessor` 写过并编译通过，**但随本决定的落地已删除**。
  它值得记住的两个性质：① 原生侧有两处**不可捕获**的失败 —— tagger 文件名前缀不符会
  `LOG(FATAL)` → `abort()`（`catch(...)` 接不住），FST 缺失会空指针解引用且无判空 ——
  所以校验必须**前置**到任何原生调用之前；② 返回的字符串是原生 `new[]` 出来的，
  **必须**用 `wetext_free_string` 释放。

#### 8.2 为什么不发布：它改坏常用词

实测 118 个候选，**95 个被改**。要命的不是生僻成语，是日常词：

| 输入 | 输出 | |
|---|---|---|
| 一直 | `1直` | 常用词 |
| 十分 | `10分` | 常用词 |
| 一定 | `1定` | 常用词 |
| 一样 / 一点 / 一系列 | `1样` / `1点` / `1系列` | 常用词 |
| 之一 / 唯一 / 万一 | `之1` / `唯1` / `万1` | 常用词 |
| 四面八方 | `4面8方` | 成语 |
| 半斤八两 | `半斤8两` | 成语 |
| 十万火急 | `100000火急` | 成语 |

完整清单见 `tools/wetext/measured-fst-behavior.txt`。

**这是上游这个 FST 的设计行为，不是我们用错入口**：`wetext_normalize` 就是文档里的 ITN 入口，
正例与上游 README 逐字一致（`二点五平方电线` → `2.5平方电线`）。

它撞的是本 ADR **明确不做**一节里的"不做改字"。计划里那条验收标准（"负例组一条都不得改动"）
**字面上能满足** —— PUA 哨兵实测原样穿过 ITN，mask→ITN→unmask 能让指定的负例过关，
且旁边的真数字照转。但真实失败面是**语言里最常用的那批词**，保护表永远补不全，
**每漏一个就是一次静默改字**。用一张补不完的表去换一个只服务兜底档的能力，不划算。

#### 8.3 顺带回答了一个更要紧的问题：默认档**没有**这个毛病

`SenseVoiceRecognizer` 里 `UseInverseTextNormalization = 1` 是**硬编码**的，而 SenseVoice 是
`auto` 档首选、模型已随包 —— 于是当时冒出一个真问题：**默认档是不是也有同样的毛病，只是没人测过？**

**实测答案：没有。** 模型自带的 ITN 是训练出来的、不是规则 FST，行为好得多：

| 说 | `use_itn=1` |
|---|---|
| 这个要三百二十块钱。 | 这个要**320**块钱。 ← 阳性对照：ITN 确实在动 |
| 我一直觉得这个方法十分可靠。 | **一直 / 十分 完好** |
| 这件事一定要按计划办，结果和上次一样。 | **一定 / 一样 完好** |
| 有一点需要注意，这是我们唯一的方案。 | **一点 / 唯一 完好** |

固化为 `SenseVoiceItnBehaviorTests`（**带阳性对照** —— 没有"三百二十→320"那一条，
"常用词没被改"只能证明这一档 ITN 根本没生效，是空转）。

**所以：默认档是安全的，而这个规则 FST 比默认档已有的东西严格更差。** 这比"收益面窄"更硬 ——
它是"会让结果变坏"。

#### 8.4 保留与不保留

- **保留**：`tools/wetext/`（构建配方、三处补丁、冒烟脚本、测量数据）。
- **不保留**：随包资源与包装类（已删）。

**这是"当前不发布"，不是"永远不做"。** 重启的前提是规则集不再改常用词，
或保护表能覆盖到可接受的程度 —— 两者都需要新的证据。同时也要先回答 §8.3 那个问题：
**已经有默认档的 ITN 在正常工作，新引入的必须比它明显更好，否则不值得。**

## 后果

**收益**：换采集通路 = 新增一个 `IAudioSource` 实现；换识别器不动采集；
前处理链只有一条，`Reset()` 只有一处，留档能力各档一致（Whisper 档的静默失效被修掉）。

**代价与边界**：

1. **Whisper 档恢复留档**是本 ADR 唯一有意的行为变化。它只在 `SIDESK_VOICE_CAPTURE_DIR`
   被设置时生效，产品路径从不设置 ⇒ **对 C 端逐字节不变**，只影响开发/评测。
2. **规范格式选 `int16` 而不是 `float32`**（Phase 2 落地转换器时生效）：
   六组护栏测试的量级假设（`BandNoise.NoiseCeiling=4e9`、`SpeechVad.thresholdDb`）都建立在
   int16 上；且音频回调线程**零分配是硬要求**（`SpectralBands` 类注释明写），
   100ms 块转 f32 每秒产生 64KB 垃圾。**f32 只做转换边界的中间态。**
3. **硬编码字面量已由 Phase 2 的 `VoiceFormat` + `PcmFormatConverter` + 门禁 `[4/4]` 收口**，
   残留四处（三个冻结守卫文件里的重复常量）在门禁豁免清单里记账。

## 未决 / 延后

- **WASAPI 采集**：不在本轮。原始否决理由（"设不了类别"）已证伪，但**收益仍未验证**
  （需非 PowerShell 宿主重跑四类别对照），且动机已反转（微信自选 `Other + RAW`，是在**回避**系统 APO）。
  `IAudioSource` 就是那个位。
- **在线 ASR**：只留缝，不写网络代码 —— **见 §7**（分层里只替换 L2、Opus 的两个方向、
  水位线 ↔ interim/final 映射表、"首个 final 即权威"策略、缺一条失败通道、明确不做清单）。
  接 provider 前必须先拍板的两件事：**修订策略**（§7.4）与**失败通道**（§7.5）。
- **中文 ITN（WeTextProcessing）**：**当前不发布**，见 §8。构建配方与测量数据留在 `tools/wetext/`。
- **水位线会后退 —— 已定案：不是缺陷，是**两条水位线被塞进了一个数字**。**
  `VoiceStabilizer.SealSegment` 用段权威文本整体替换临时块，而
  `CommittedLength = (session + chunks).Length` 把临时块算作已提交，段末文本更短时它会
  回退（实测 `21 → 18`）。**当初的判断是"两处只能改一处"，错了** —— 查清消费方之后发现
  事实是**两个语义共用一个字段**：`SealedLength`（只含已封段，单调不减、逐字不变）与
  `CommittedLength`（含当前段临时块，当前段内可有界回退）。
  现在拆成两个字段，不变式是 `0 <= SealedLength <= CommittedLength <= Text.Length`
  且 `SealedLength` 单调不减、`CommittedLength` 永不退到 `SealedLength` 以下。
  完整表述见 **ADR-0014 §2.1**。
  **两处连带更正**：① `VoiceInjectionSession` **并不读水位线**（只吃 `Text` + 自己的账本），
  所以回退不会让它回改已落字 —— 这一点当时的判断也是错的；② 真正的问题从来不是实现，
  是 `VoiceTranscript` / `IVoiceRecognizer` / `VoiceSessionBuffer` 三处**文档都写着"不再被修订"**，
  而 `VoiceSessionBuffer` 里那句 `Math.Clamp` 就是给这个矛盾打的补丁。文档已改，补丁保留（仍是对的）。
  这条缺陷此前**一直被掩盖**：`SenseVoiceStreamingE2ETests` 那条旧断言在"管线不产文本"时
  循环零次、恒真 —— 是上面那条音频丢失缺陷修掉之后才暴露出来的。
- 两处需要实测才能定：重采样对 CER 的影响、带噪素材上降噪三档 A/B。
