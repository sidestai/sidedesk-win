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
- **在线 ASR**：只留缝，不写网络代码。水位线 ↔ interim/final 的映射、编码/传输藏在哪、
  "首个 final 即权威"策略 —— 见本 ADR 后续章节（Phase 4 补）。
- 两处需要实测才能定：重采样对 CER 的影响、带噪素材上降噪三档 A/B。
