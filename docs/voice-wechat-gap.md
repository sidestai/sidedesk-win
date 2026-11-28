# 语音输入：与微信 PC 的差距对比（ADR-0014 交付物）

- 日期：2026-09-27
- 对照对象：微信 PC 4.1.7+ 的 Ctrl+Win 语音输入
- 本方案：SideDesk 语音输入微信化（见 `docs/decisions/0014-voice-streaming-typing.md`）

> **本文件的完成度**：微信侧数据来自抓包 + 内存埋点的实测确证；**SideDesk 侧已完成一轮可复现的实测**
> （TTS 语料，原始数据在 `tools/voice-ab/results/`，采法与读数见「TTS 轮实测」节）。
> 仍标「未实测」的项是**需要微信那一侧**的对比——那侧只能人工采集，照 `docs/voice-ab-wechat.md` 做。
> 本文件不写"感觉差不多"的结论。

## 逐项对照

| 维度 | 微信（已实测/已确证） | SideDesk 本方案 | 差距判定 |
|---|---|---|---|
| 触发 | 全局 Ctrl+Win 按住说话 | 全局热键，默认 Ctrl+B，设置可改 | **非差距**：热键自由度更高（可改键、可换停止键） |
| 上行形态 | Opus，~1.6 kB/包、~3 包/秒，`extshort.weixin.qq.com` 短连接 + MMTLS | 进程内 ONNX 推理，**无网络** | **非差距，是优势**：离线 → 隐私与延迟都更好；代价是本机 CPU/内存（约 240MB 硬盘 / 约 0.4GB 内存） |
| 出字粒度 | 边说边出（`editwhiletalk` 埋点确证） | 滑动窗口重解码，节拍 400ms（`tuning.json` → `voice.stream.decodeIntervalMs`） | **SideDesk 侧已实测**：首字延迟 805 / 846 / 898 ms（三条语料，见下表），全程产出 10 / 11 / 13 个快照即**确实边说边出**。与微信的逐帧对比仍待录屏实测 |
| 回改范围 | 整段会话可回改（`reedited` 状态机） | 热区真流式可回改 + 稳定区已定稿（有界，见 ADR-0014 决策 4） | **SideDesk 侧已实测**：全程发生 7 / 8 / 11 次"已显示文本被改写"（含段末权威替换）。**已知差距，架构性**：非流式模型下重解码开销随音频长度平方增长，只能把开销压成常数。改不掉，只能把边界推远；微信侧 `reedited` 次数需抓包才能对齐比较 |
| 出字位置 | 直接注入目标输入框 | 模式 a `inject` 同；另有模式 b `paste` 兜底（**默认**） | **未实测**：需在记事本 / 微信 PC / VS Code / Chrome 地址栏四个宿主上量注入成功率与降级率。已知会降级的场景：目标提权（UIPI）、输入法组合态（挂起而非降级）、自绘输入框 |
| 整理文字 | 「整理文字」按钮，公开报道称 AI 去水词 | 规则层自动可用（本地、瞬时、无网）+ LLM 可选增强 | **未实测效果差**。已知**有意差距**：SideDesk 的整理结果只回填浮动窗 + 剪贴板，**不向目标应用重新打字**（会话结束后无法确知文本落到哪里、用户是否又改过，重打就是"它改我说话"）。另：规则层刻意保守，默认词表**不含「然后」「就是」**等可能实义的连接词，代价是"没删干净" |
| 识别准确率 | 云端大模型 | SenseVoice-Small int8（本地） | **TTS 轮已实测（但这一轮不具区分度，见下）**：SideDesk `norm CER 0.0%`、`raw 2.9%`（差异全部来自「三点→3点」这类 ITN 写法）。**已知差距，模型体量性**：真实差距要靠真人录音那轮才量得出来 |
| 延迟 | 云端往返 | 本地 0.2–0.3s/段 + 出字节拍 | **SideDesk 侧已实测**：见下方「TTS 轮实测」表——首字延迟 ~0.8–0.9s、松手后收尾 ~0.55–0.86s；另有单测固化的**实时率上界 0.402**（解码约 2.5 倍实时，不存在排队等解码）。与微信的端到端对比仍需录屏实测（微信侧依赖网络往返） |
| 资源 | 无本地模型 | 240MB 硬盘 / 约 0.4GB 内存 / `NumThreads=4` | **成本项**：换来的是零部署、离线、无按量计费 |
| 引擎可换 | 不可换 | 工厂可换（SenseVoice / Whisper / SAPI 三档回落） | **非差距，是优势**：模型缺失自动回落，功能不会因缺模型而不可用 |

## 微信的音频前处理（静态取证 → **2026-09-28 运行期实测**）

> ⚠️ 本节 v1 曾断言"微信有一整条自研 NN 音频前端（AEC/降噪/AGC/VAD），SideDesk 是裸麦克风"。
> **那个前提不成立，已推翻。** v1 分析的 `VoipEngine.dll` 是**通话与媒体编解码引擎**
> （导出全是 `VoiceOpus_*` / `SKP_Silk_*` / `VCodec*` / `wxam_*` / `photo_sdk_*`，
> 没有一个与语音输入有关），那条 `_asr` 通路服务的是**通话字幕**一类，不是按住说话。

**v2 结论**：`Weixin.dll`（主模块）里**腾讯自研的音频 DSP 一个都没有**（`wave_agc` / `cfn_ns` /
`mcfusion_aec` / `NNAEC` / `Aec_Init` … 命中全为 0）。它只有三类音频相关物，且都不是自己的：

1. WebRTC 的 **Windows 采集模块（ADM，WASAPI）**
2. **Windows 系统音频效果的枚举**（`AcousticEchoCancellation` / `NoiseSuppression` /
   `AutomaticGainControl` / `BeamForming` … 一整套 APO 名字）——只是**读**系统有哪些效果
3. Chromium media（**播放**侧重采样）

**v2 当时的推断是**：微信语音输入的前处理走 Windows 自己那条通路 —— 采集用 WASAPI 并把流设成
「通信」类别（`SetCommunicationsCategoryAndMaybeRawCaptureMode`），从而启用了系统音频增强。

> ⚠️ **该推断已于同日（v3）被反证削弱。** 把那个函数反编译到指令级后发现：设
> `eCategory = Communications`（`.rdata` 常数实测 = 3）的**同一个函数**还设了
> `Options = AUDCLNT_STREAMOPTIONS_RAW` —— **RAW 的语义是绕过端点音频效果（APO）**。
> 且 `Weixin.dll` 里也**没有** WebRTC 自己的 APM（`WebRtcAec`/`EchoCancellationImpl`/
> `GainControlImpl`/`WebRtcVad` 全 0 命中）。
>
> **所以"微信白拿系统 AEC/降噪/AGC"不是结论。采集侧有没有前处理，目前是未知。**
> 取证细节见 `docs/wechat-voice-pipeline.md` 第六节。
>
> → **这个"未知"已由下方的 v4 运行期实测解决：没有前处理。**

| | 微信 | SideDesk |
|---|---|---|
| 采集 API | **WASAPI**（WebRTC ADM）—— **运行期已实测确证，且不是 WinMM** | WinMM `waveIn`（NAudio `WaveInEvent`） |
| 流类别 | 代码里请求 **Communications + `RAW`**，但**本机该调用恒失败**（见下） | **未设类别** |
| 前处理 | **没有**：自研 DSP 无、WebRTC APM 无、系统 APO 也不作用于采集 —— 微信**显式请求** `AudioCategory_Other` + `AUDCLNT_STREAMOPTIONS_RAW`（`a1 = 1001`，见 v5） | 自研（ADR-0015 的 AGC + 谱减 + VAD） |

### v4：运行期实测（2026-09-28）—— 静态推断被逐条验证/证伪

用 WRE 的 Windows 采集腿（`wre-agent`，只读）+ 自写的**多靶金丝雀示踪器**，
在**活的微信进程**上给 13 个函数入口打计数器桩，跑一次**真正出字**的语音输入。
方法与安全闸（含一次崩溃复盘）见 `docs/wechat-voice-pipeline.md` 第八节。

```
[ 2-6] winmm!waveInOpen/waveInStart/PrepareHeader/AddBuffer/Close
                                         全 0   ← 出字的会话里也是 0：**确定不是 WinMM**
[ 7]   MMDevApi!DllGetClassObject         +8    ← WASAPI 的 COM 入口被密集使用
[ 9]   VoipEngine!VoiceOpus_Create        +1    ← 编码走 VoiceOpus_* 族
[ 8]   VoipEngine!VoiceOpusStream_Create   0    ← 不是 VoiceOpusStream_*
[10]   ilink_stream 上行线程入口           +1    ← 上行 = ilink，运行期确证
[11]   Weixin.dll clicfg 键分发            +3    ← 每会话读配置
[12]   Weixin.dll ADM 设类别入口           +1    ← 该入口确实会被调用
[ 1]   线程启动跳板（对照）                +2    ← 证明机制在工作
```

**三条硬结论**：

1. **不是 WinMM。** 这是**强否证**：会话确实出字了，而 WinMM 的五个采集导出**一次都没被调用**。
   （若走 WinMM，无论有没有音频，`waveInOpen` 都会先被调。）
   ⇒ 微信与 SideDesk 的采集**不是同一类 API** —— 这条差距是真的。
2. ~~**前处理确实没有。**~~ ← **本条已于 2026-09-28 撤回，见 v5。**
   原文的推理是"三条路都被堵死"，其中第三条（系统 APO）依据的是
   "`SetClientProperties` 在本机恒返回 `E_INVALIDARG`" —— **那个依据是错的**（v5）。
   自研 DSP 与 WebRTC APM 这两条"没有"仍然成立；**系统 APO 那条重新开放**。
   > ⚠️ **2026-09-28 补注：本条的第二句（系统 APO 那条）受到一条用户观察的挑战。**
   > 用户实测**说话时系统音会被压低**（ducking），而本机 `UserDuckingPreference` 未设置
   > （默认 = 降低 80%，即 ducking 是开的）。若 ducking **必须**由显式设
   > `AudioCategory_Communications` 才会发生，那就说明微信**设上了**，与"恒失败"矛盾。
   >
   > **尚未判定**：ducking 会不会对**任何**采集流自动生效（那就不需要设类别）。
   > 注意"`SetClientProperties` 在我这个 PowerShell 进程里恒失败"是**实测**，
   > 而"微信进程里也失败"是**推断** —— 这条推断正是被质疑的那一步。
   > 判定方法见下（用 SideDesk 自己做对照）。**在看到结果前，不要把这一条当定论。**
   >
   > **2026-09-28 已判定 —— 上面那条推断是错的。**
   >
   > **① 单独实测：ducking 需不需要设类别？**
   > 用 WASAPI 回环采集量"开一条**普通**采集流（不设任何类别）会不会压低正在播放的声音"：
   >
   > ```
   > ① 无采集流        RMS = 0.238368
   > ② 有普通采集流    RMS = 0.215102     比值 ②/① = 0.902
   > ③ 关掉采集流后    RMS = 0.249880     比值 ③/① = 1.048
   > ```
   > ⇒ **普通采集流不触发 ducking**（应掉到 ~20%），**ducking 确实需要显式设 `Communications`**。
   >
   > **② 运行期直接测微信进程里那次调用的真实结果。**
   > 把计数器打在 `sub_18694ae80` 里 `SetClientProperties` 调用之后的**成功/失败分支**上
   > （`+0xc1 test eax,eax` / `+0xc3 jns →成功`；两分支互斥）：
   >
   > ```
   > [12] ADM 设类别常 (函数入口)                   +1
   > [13] ADM SetClientProperties >> 失败分支 <<     +0
   > [14] ADM SetClientProperties >> 成功分支 <<     +1   ← 走了成功分支
   > ```
   >
   > **⇒ 微信进程里这个调用是成功的。**
   >
   > **③ 但成功 ≠ 拿到 Communications。** 把入口的桩改成 `mov [rax], edx` 直接读第二参数
   > `a1`，实测 **`a1 = 1001`**（`0x8903e9` 的低 16 位）—— 那是 6.2 的哨兵值，
   > 代码里它对应 **`eCategory = Other` + `Options = RAW`**。
   >
   > **⇒ 微信请求的是"裸采集"，既不是 Communications 类别、也绕过系统 APO。
   > 本行"前处理 = 没有"成立**，理由见 v5（不是"调用失败"，是"它自己要裸的"）。
   > **仍未解释**：为什么同一个调用在我的 PowerShell 探针进程里恒 `E_INVALIDARG`、
   > 在微信进程里却成功 —— 如实记着，不圆。
   >
   > 注：用户最初写的是 Ctrl+R，后已澄清是 **Ctrl+Win（语音输入）** 压低网页音量。
3. **上行 = Opus over ilink 到云端。** 运行期确证：ilink 上行线程入口 +1、
   `VoipEngine!VoiceOpus_Create` +1。（静态侧见下段。）

**一处未解释清楚**：`sub_18694ae80` 在示踪器的两次会话里都是 +1，而更早的金丝雀实验
（不同进程实例）测到 0。能说的只有"该入口确实会被调用，且不限于进程内首次"；
0 那次为何为 0 **没有解释清楚**，不要用"启动时初始化一次"去圆。

**由此新定位的上行那一跳**：`Weixin.dll` 里有
`clicfg_xwechat_voice_input_ilink` 与 `clicfg_xwechat_voice_input_opus` 两个开关，
由一个配置键分发表（`sub_186a704b0`）读取 —— 该分发表在实测中**每次会话 +3**。
即**上行 = Opus over ilink 到云端**，
与抓包到的"Opus / ~1.6 kB 包 / `extshort.weixin.qq.com` + MMTLS"一致。

**可行动项（已跑实验，结论：不做）**：原计划是把 SideDesk 的采集换成 WASAPI +
`AudioCategory_Communications`。**2026-09-27 晚做了四类别同时采集的对照实验，一票否决**：
`IAudioClient2::SetClientProperties` 在本机**全部 7 个活动端点**上恒返回 `E_INVALIDARG`，
属性根本设不进去（已用同接口的 4 个独立对照排除探针自身出错）。
细节见 `docs/voice-wasapi-capture-eval.md` 文首补记与第五节。

**对微信的含义**：我们**从微信自己的 `.rdata` 读出了它的 `AudioClientProperties` 常数**
（`{16, 0, 3, 0}`，与探针传进去就被拒的那个逐字段相同），而微信那段代码**只记日志、不回退** ——
所以在本机，**微信那次调用同样是静默失败的**，它既没拿到 `Communications` 也没拿到 `RAW`。

完整的取证过程、排除清单与复现命令见 `docs/wechat-voice-pipeline.md`。

### v5：把"系统 APO 到底生不生效"测到底（2026-09-28）

v3/v4 否决系统 APO 那条路，依据是"`IAudioClient2::SetClientProperties` 在本机恒返回
`E_INVALIDARG`"。**那个测量本身没错，但外推错了**：它测的是**我的 PowerShell 探针进程**，
不是微信进程。本节把它测到底 —— 结论**翻了两次**，最终结果在第三步。

#### 第一步：那次调用在微信进程里**成功**

把计数器打在 `sub_18694ae80` 里那次调用之后的**成功/失败分支**上（两分支互斥）：

```
+0xb8  call [rax+0x80]        ← IAudioClient2::SetClientProperties
+0xbf  mov  esi,eax
+0xc1  test eax,eax
+0xc3  jns  0x134             ← 成功 → 跳 RVA 0x694afb4
+0xc5  ...                    ← 失败 → 落 RVA 0x694af45
```

一次**确认出字**的语音输入，读回：

```
[12] ADM 设类别常 (函数入口)                   +1
[13] ADM SetClientProperties >> 失败分支 <<     +0
[14] ADM SetClientProperties >> 成功分支 <<     +1   ← 成功分支
```

⇒ **微信进程里这个调用成功了。**
（为什么同一个调用在探针进程里恒 `E_INVALIDARG`、在微信进程里成功 —— **未解释，不圆**。）

#### 第二步（中途的错误结论，留档）：由 ducking 反推"拿到了 Communications"

有一条独立实测：开一条**普通**采集流（不设类别）**不会** ducking ——
回环采集量播放中的声音，比值 ②/① = 0.902、对照 ③/① = 1.048。
既然 ducking 需要显式设 `Communications`，而用户实测微信会 ducking，
我当时据此推出"**微信确实拿到了 Communications**"。

**这条推理在本节第三步被推翻** —— 它是"观察 + 假设"的链条。
**教训：能测参数就别靠行为反推。**

#### 第三步：**不是 Communications，是 `Other` + `RAW`**

把入口的桩从 `inc [rax]` 换成 `mov [rax], edx`（`89 10`），直接记下第二参数 `a1`
（函数内部 `movzx r14d,dx`，只取低 16 位）：

```
[12] Weixin.dll+0x694ae80   ADM 设类别常 (函数入口)   a1 = 8979433 (0x8903e9)
```

`0x8903e9 & 0xFFFF = 0x3E9 = 1001` —— 正是 6.2 那个**哨兵值**。按代码：

```c
if (a1 == 0x3e9) { props.eCategory = 0 /* Other */;  props.Options = 1 /* RAW */; }
```

⇒ 微信请求的是 **`AudioCategory_Other` + `AUDCLNT_STREAMOPTIONS_RAW`** ——
函数名里的 `MaybeRawCaptureMode` 正是指这条"明确要裸采集"的路径。

#### 最终结论（测出来的，不是推的）

| 问题 | 答案 | 依据 |
|---|---|---|
| `SetClientProperties` 调用成功吗 | **成功** | 成功分支 +1 / 失败分支 0 |
| 拿到了 `Communications` 类别吗 | **没有**，是 `Other` | `a1 = 1001` ⇒ `eCategory = 0` |
| 系统 APO 作用于采集流吗 | **不**，显式请求了 `RAW` | `a1 = 1001` ⇒ `Options = RAW` |
| 自研 NN 前端（腾讯 DSP、WebRTC APM） | **没有** | 符号表排查（v2/v3） |

**⇒ "微信采集侧没有前处理"这个结论成立** —— 但**理由与 v4 写的不同**：
不是"调用失败"，而是**微信自己显式要了裸采集**。
v4 里"系统 APO 那条重新打开"、以及上面第二步的"拿到了 Communications"，**都撤回**。

#### 由此产生的两个新问题

1. **ducking 从哪来？** 采集流类别是 `Other` 而非 `Communications`，
   所以 ducking **不该来自采集流**。用户实测的"说话压低网页音量"应另有来源
   （渲染侧某条流、或语音输入的提示音），那条链路**没有设靶**。
2. **`a1 = 1001` 只是"最后一次调用"的值** —— 桩槽每次覆写，不留历史。
   正在跑一轮"记调用次数"的实验补这个缺口；若该函数一次会话被调多次，
   还需要做成"把每次的 `a1` 追加进数组"才能看全。

## TTS 轮实测（2026-09-27，SideDesk 侧）

语料由 `tools/voice-ab/make-corpus.ps1` 生成（CosyVoice2-0.5B / `alex` 音色，16k/16bit/mono）。
采集方式：`tests/SideDesk.IntegrationTests/VoiceAbHarnessTests.cs`——**按实时速率**喂入裸 PCM
（不是一次性灌完，否则量到的是纯处理耗时而不是用户感知的延迟），模型预先热身，
原始数据 `tools/voice-ab/results/sidedesk.tsv`。

| 语料 | 音频 | 首字延迟 | 松手后收尾 | 快照数 | 回改次数 | CER raw | CER norm |
|---|---|---|---|---|---|---|---|
| clip01（短句） | 5.20s | 805 ms | 551 ms | 10 | 7 | 4.0% | **0.0%** |
| clip02（数字+结巴） | 6.56s | 846 ms | 613 ms | 11 | 8 | 6.7% | **0.0%** |
| clip03（长句改口） | 10.00s | 898 ms | 855 ms | 13 | 11 | 0.0% | **0.0%** |
| **汇总** | 21.76s | ~850 ms | ~670 ms | 34 | 26 | 2.9% | **0.0%** |

读法：

- **CER norm 0.0% = 一个都没听错**。`raw` 那 2.9% 全部是数字写法差异（ITN 把「三点」写成「3点」、
  「三十万」写成「30万」），不是识别错误——这正是脚本要同时给 raw 与 norm 两个读数的原因。
- **首字延迟 ~0.85s 且几乎不随句子变长**：说明它主要由"分段器攒够第一段语音 + 首次解码"决定，
  不是随音频累积的成本。
- **松手后收尾 0.55–0.86s**：这是松手到最终定稿文本就绪的时间，`paste` 模式下用户会感知到
  （要先等它再粘贴）。随长度缓慢增长，量级可接受。
- **回改 7/8/11 次**（音频越长越多）：流式回改确实在工作。注意这个计数**含段末权威替换**，
  与微信 `reedited`（纯中途改口）不是同一个口径，不要直接比大小。

> ⚠️ **这一轮不具区分度**。输入是干净 TTS，两个系统大概率都拿满分——它证明的是
> "SideDesk 这条链路是通的、指标是可量的"，**不是**"两边真实水平相当"。
> 真实差距要看真人录音那一轮（语速、吞音、口音、噪声、口水词）。

## 方法论要求（补完时必须遵守）

避免产出"感觉差不多"的空话：

1. **准确率**：用**同一段音频**（建议 3 段：短句 / 5s / 12s，各含口语水词与一次改口）跑微信与 SideDesk，
   逐字比对，算 CER。音频与文本都要留档，否则结论不可复核。
2. **延迟**：出字延迟用**录屏逐帧**或日志时间戳，给出毫秒数，不给"很快/稍慢"。
3. **回改范围**：构造一个 15s 以上、中途改口的连续语段，记录**第几秒之后的文本不再被回改**——
   这就是"有界"的实测边界值。
4. **注入成功率**：四个宿主各 20 次，记录成功/降级/挂起的次数与降级原因（日志分类 `Voice`）。
5. 每项差距标注**是架构性（改不掉）还是工程量（能补）**——这是本文件最有价值的部分。

## 如何补完

微信侧**驱动不了**（它只认麦克风），必须人工采集——照做手册：
**`docs/voice-ab-wechat.md`**（虚拟声卡回环 + 逐条录制 + 落盘格式 + 跑 CER 的命令，全在里面）。
关键点只有三个：装 VB-CABLE 把文件输出接到虚拟麦克风、测微信时先退出 SideDesk、
**先按住 Ctrl+Win 再播放**（顺序反了会吞句首）。

采完把 `tools/voice-ab/results/wechat.tsv` 跑一遍：

```powershell
powershell -ExecutionPolicy Bypass -File tools\voice-ab\cer.ps1 `
    -Hypothesis tools\voice-ab\results\wechat.tsv -Label 微信
```

把输出填回上面的对照表，并去掉对应行的「未实测」。

SideDesk 侧要重跑（换机器 / 换模型 / 改 tuning 常量之后）：

```powershell
# 环境变量必须在 Windows 侧设（WSL 里 export 传不进去，会静默跳过全部用例）
$env:SIDESK_SENSEVOICE_MODEL_DIR = '...\models\sensevoice'
$env:SIDESK_VOICE_AB_CORPUS      = '...\tools\voice-ab\corpus'
dotnet test tests\SideDesk.IntegrationTests -c Debug --filter FullyQualifiedName~VoiceAbHarness `
    --logger 'console;verbosity=detailed'
```

SideDesk 侧的关键日志锚点：

- 引擎选择：`选定引擎 sensevoice（pref=…）`——来自 `src/SideDesk/Services/Voice/VoiceEngineFactory.cs`
- 单次解码耗时与音频时长：`{n}ms 音频解码 {m}ms: {text}`——来自
  `src/SideDesk/Services/Voice/SenseVoiceRecognizer.cs`（这就是 ADR-0014 落地顺序里
  「步骤 0 测 RTF」所依赖的埋点，用于定 `decodeIntervalMs` / `hotZoneMs`）
- 注入降级：`注入降级为松手粘贴：{原因}（已注入 {n} 字）`——来自
  `src/SideDesk/Services/Voice/VoiceInjectionSession.cs`
- 整理文字：`整理文字完成：{a} 字 → {b} 字（规则层删 {n} 字，LLM=…）`——来自
  `src/SideDesk/Views/MainWindow.VoicePolish.cs`

## 结论（截至 2026-09-28）

**架构性差距 2 项**（改不掉，只能推边界）：

1. 回改范围有界（非流式模型的平方开销所致）；
2. 识别准确率受本地小模型体量限制。

> **✅ 本段经 v5 实测确认成立**（中途曾在 v4/v5 初稿里被撤回，最终 v5 第三步测回来了）。
> 微信采集流请求的是 `Other` + `RAW`（`a1 = 1001`），
> **系统 APO 不作用于它** —— 所以"系统帮微信做了 AGC/降噪"这个解释**可以排除**，
> 低电平录音下微信识别更好，仍只能归因于**云端大模型对低质量音频更鲁棒**。
>
> **但注意 v5 第二步的教训**：这条结论中途被我"用 ducking 行为反推"推翻过一次，
> 后来靠**直接测参数**才纠正回来。**能测参数就别靠行为反推。**

**工程量差距 2 项**（能补）：

1. `inject` 档在提权窗口 / IME 组合态 / 自绘输入框上的兼容性；
2. 整理文字的规则词表覆盖度与 LLM 润色效果。

**优势 3 项**：完全离线（隐私 + 无按量计费）、引擎可换可回落、热键可自定义。

**已量到数的 5 项**（TTS 轮，SideDesk 侧）：首字延迟 ~0.85s、松手后收尾 ~0.67s、实时率上界 0.402、
本机 CER（norm）0.0%、回改 7–11 次/条。这些是**基线**，不是与微信的对比结论。

**仍待采集的**：微信侧全部读数（转写文本 → CER、出字延迟、`reedited` 次数）。
采法与落盘格式见 `docs/voice-ab-wechat.md`。补齐后本节与「逐项对照」表的「未实测」标记一并更新。
