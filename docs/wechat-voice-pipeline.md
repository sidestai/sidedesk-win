# 微信 PC 语音链路取证（静态）

- 日期：2026-09-27（**v2：推翻 v1 的结论**）
- 方法：静态分析（PE 导出表 / 导入表 / 字符串 / RTTI），**未运行、未注入、未触发任何网络行为**
- 对象：`C:\Program Files\Tencent\Weixin\4.1.15.13\` 与 `%APPDATA%\Tencent\xwechat\XPlugin\Plugins\`

> **v1 的结论是错的，本文件已重写。** v1 把 `VoipEngine.dll` 当成了语音输入的前端所在，
> 并据此写了一整套"微信有一整条 NN 音频前端，SideDesk 裸麦克风"的对比。**那个前提不成立。**
>
> ---
>
> # ⚠️ v3 更正（2026-09-27 晚，同一天的第二次更正）
>
> **v2 的核心因果"微信用 Communications 类别 → 白拿系统 APO"同样没有证据，而且有了反证。**
> 把采集初始化那个函数反编译到指令级之后（见「六、v3：采集初始化反编译到指令级」）：
>
> - 它确实设 `eCategory = AudioCategory_Communications`（读的是 `.rdata` 常数 `0x189a9df20`，
>   第 3 个 dword = 3），**但同一个函数还设 `Options = AUDCLNT_STREAMOPTIONS_RAW`**；
> - `RAW` 的语义是**绕过端点音频效果**（APO）。两者写进的是同一个 `AudioClientProperties`。
>
> 因此 v2 那条"微信白拿系统 AEC/降噪/AGC"**不能作为结论**。而且：
> `Weixin.dll` 里**也没有** WebRTC 自己的 APM（`WebRtcAec` / `EchoCancellationImpl` /
> `GainControlImpl` / `WebRtcVad` … 命中全为 0）。**采集侧到底有没有前处理，目前是未知，不是已知。**
>
> **这对 SideDesk 的直接影响**：`docs/voice-wasapi-capture-eval.md` 那条"换 WASAPI + 通信类别
> 就能白拿系统 APO"的收益前提**不成立**——它是建立在 v2 之上的。**在跑完那篇文末的对照实验之前，
> 不要按那个收益预期动产品代码。**

## 一、v1 错在哪

v1 的推理是：`VoipEngine.dll` 里有 `mcfusion_aec_16k_asr.xnet`、`XVE_GetAudioDataForAsr`、
`ap::aec::asr`，所以语音输入走这套前端。

**但 `VoipEngine` 是通话与媒体编解码引擎，不是语音输入。** 看它导出的 164 个非装饰函数：

| 类别 | 导出 |
|---|---|
| 通话引擎 | `CVoipEngine`、`CreateChannelInstance`、`CreateEngineInstance`、`CreateSpeedTestChannelInstance`、`VoipSnapshotCache*` |
| 语音编解码 | `VoiceOpus_*`（Opus）、`SKP_Silk_SDK_**`（Silk） |
| 视频编解码 | `VCodec2/VCodec3*`、`WxH264Encoder_*` |
| 图像编解码 | `wxam_*`、`photo_sdk_*`、`CreatePhotoFrm*`、`AttachAigcToPic` |

**没有任何一个导出与语音输入 / 听写 / ASR 有关。** 里面那条 `_asr` 的 AEC 通路，
服务于**通话的实时字幕**那一类功能，与"按住 Ctrl+Win 说话转文字"是两回事。

一处佐证：`WaveAudioModel` 插件（NN 模型所在）的 `filters` 写的是
`appClientId="UniWeChatWin"`，版本 10042，只有 8 个模型文件、**没有代码**——
它是给通话那套引擎喂模型的。

## 二、v2 结论：语音输入**没有**腾讯自研的音频前处理

对 `Weixin.dll`（主模块）做穷举排查，**腾讯自研前端的指纹一个都没有**：

```
wave_agc  wave_vad  cfn_ns  mcfusion_aec  tfunet  NNAEC  AudioDataResampler
IWaveAgcInterface  IWaveVadInterface  Aec_Init  GetAudioDataForAsr
        → 命中数全部为 0
```

扩大排查后，`Weixin.dll` 里与音频有关的东西只有三类，且**全都不是腾讯自己的 DSP**：

| 内容 | 证据 | 性质 |
|---|---|---|
| WebRTC **Windows 采集/播放模块（ADM）** | `IAudioCaptureClient::GetBuffer`、`Media.Audio.Capture.Win.*`、`wasapi_render_thread` | 采集通路（WASAPI） |
| Windows **系统音频效果枚举** | `SetCommunicationsCategoryAndMaybeRawCaptureMode`、`IAudioCaptureEffectsManager`、`AcousticEchoCancellation` / `NoiseSuppression` / `AutomaticGainControl` / `BeamForming` …（一整套 APO 名字） | **只是枚举系统效果，不是自己实现** |
| Chromium **media**（播放侧） | `third_party\chromium_media\media\audio\audio_output_resampler.cc` | 播放重采样 |

对照组（假线索，逐一排除）：

- `AutomaticGainControl` / `NoiseSuppression` —— 与 `AcousticEchoCancellation`、`BeamForming`、
  `FarFieldBeamForming` 等**连在一起**，是 Windows `AUDIO_EFFECT_TYPE` 那张枚举表的一整块，
  不是微信的 AGC/降噪实现。
- `howl` 命中 —— 全是误报（`ShowLowVolumeTips`、`showlove`、`showListView`）。
- `suppress` 命中 —— Chromium 线程池的 `suppress_fatal_errors`。
- `resampl` 命中 —— 播放侧的 `audio_output_resampler`。

**因此，v2 当时的推断是**：微信语音输入的前处理不走自研 NN，而是走 Windows 那条通路 ——
采集用 WASAPI 并把流设成「通信」类别，从而使能端点上的系统 APO。

> **这条推断已被 v3 削弱**：设「通信」类别的同一个函数同时设了 `AUDCLNT_STREAMOPTIONS_RAW`
> （绕过 APO），且 `Weixin.dll` 里也没有 WebRTC 自己的 APM。**采集侧有没有前处理，目前未知。**
> 见文首 v3 更正与第六节。

## 三、这对 SideDesk 意味着什么（可直接行动）

| | 微信 | SideDesk |
|---|---|---|
| 采集 API | **WASAPI**（WebRTC ADM：`wasapi_capture_thread`、`IAudioClient2`） | WinMM `waveIn`（NAudio `WaveInEvent`） |
| 流类别 | **Communications**（常数实测 = 3）**但同时请求 `RAW`** | **未设类别** → 不启用系统增强 |
| 音频前处理 | **未知** —— 系统 APO 被 RAW 挡掉、自身也无 APM | 自研（ADR-0015 的 AGC + 谱减 + VAD） |

**这解释了一个之前无法解释的现象**（**该解释已降级为猜想**）：一段语音 RMS 只有 −36.9 dBFS 的录音，
微信识别正常而 SideDesk 明显更差。当时的猜想是"系统对微信的采集流做了 AGC、对 SideDesk 的没做"。
RAW 这条反证出现后，**这个猜想不成立**；更可能只是**云端大模型对低电平更鲁棒**。

**可行动项**（**收益前提已不成立，降级为"待验"**）：把 SideDesk 的采集从 `WaveInEvent`(WinMM)
换成 **WASAPI 并把流设为 `AudioCategory_Communications`**。NAudio 2.4.0 已在依赖里，有 `WasapiCapture`。

> ⚠️ **两个前提都没验**：① 本机端点的音频增强是否开启（设了类别 ≠ 系统一定处理）；
> ② 微信自己请求的是 **RAW**，即它并没有吃这层增强。**先跑
> `docs/voice-wasapi-capture-eval.md` 文末那个"三种类别各录 3 秒逐样本比对"的小实验**，
> 拿到"类别确实改变了采集信号"的证据再谈收益。

## 四、还没查清的

1. **语音输入的前处理到底由谁执行**——上面的推断（系统 APO）有强证据，但**没有运行时确认**。
   模块快照这条路走不通：`VoipEngine.dll` 与 `ilink*.dll` **开机就已在进程里**
   （实测 155 个模块、90 秒内一个不变），不存在"用时才加载"的差异可供比对。
2. **`Weixin.dll` 有 201MB 但只手抽出 ~150 万条字符串**，相当部分是压缩/嵌入数据，
   不能保证没有遗漏。不过"自研前端的指纹一个都没有"这个排除是可靠的。
3. `XEditor`（聊天输入框插件）里**没有任何**对 `VoipEngine` / `WaveAudioModel` 的引用，
   所以语音输入的编排也不会是在那里直接调通话引擎。
4. 小程序运行时 `RadiumWMPF`（415MB）**自带一份** `VoipEngine.dll` 与 `liteav.dll`
   ——那是另一个消费者（小程序内的语音/直播），与桌面语音输入无关，但说明"同一个引擎被多处复用"。

## 五、复现方式

```bash
V="/mnt/c/Program Files/Tencent/Weixin/4.1.15.13"

# 1. 自研前端指纹：主模块应为 0，VoipEngine 应为 55
for f in Weixin.dll VoipEngine.dll XEditor.bin WeChatUtility.bin ilink2.dll; do
  printf "%-20s %s\n" "$f" "$(strings -n 5 "$V/$f" | grep -acE 'wave_agc|cfn_ns|mcfusion_aec|NNAEC|Aec_Init|GetAudioDataForAsr')"
done

# 2. 看 VoipEngine 的导出，判断它到底服务谁（全是编解码 + 通话引擎）
objdump -p "$V/VoipEngine.dll" | sed -n '/Export Tables/,/^$/p' | head -40

# 3. 采集通路与系统效果枚举（这些在 Weixin.dll 里）
strings -n 6 "$V/Weixin.dll" > /tmp/wx.txt
grep -aE "SetCommunicationsCategory|IAudioCaptureClient|AudioCategory_Communications" /tmp/wx.txt

# 4. NN 模型来自插件
ls -la "/mnt/c/Users/Administrator/AppData/Roaming/Tencent/xwechat/XPlugin/Plugins/WaveAudioModel"/*/extracted/
```

## 六、v3：采集初始化反编译到指令级（2026-09-27 晚）

工具：WRE（`wre-target-kunapath/debug/wre`）+ Kuna 1.515，**只读分析，未运行目标**。

### 6.1 找到函数

`xref --find "SetCommunicationsCategoryAndMaybeRawCaptureMode"` → 该字符串在
VA `0x189a9ea78`，**3 处 `data` 引用全在同一个函数 `0x18694ae80` 内**：

```
0x018694aea7  data → 0x189a9ea78（在 0x18694ae80）
0x018694af0d  data → 0x189a9ea78（在 0x18694ae80）
0x018694af66  data → 0x189a9ea78（在 0x18694ae80）
```

### 6.2 函数在做什么（反编译 + 指令级双重确认）

```c
uint8 sub_18694ae80(int8 a0 /*ADM 对象*/, int2 a1 /*channels*/)
{
  log("%s({channels=%d})", "SetCommunicationsCategoryAndMaybeRawCaptureMode", a1);

  // QueryInterface 取 IAudioClient2（失败则记 "IAudioClient2 is not supported"）
  hr = (*(a0 + 0x210))->QueryInterface(IID_IAudioClient2 /*@0x189a9f3f8*/, &client);

  props = *(AudioClientProperties*)0x189a9df20;   // {cbSize,bIsOffload,eCategory,Options}
  if (a1 == 1001)            props.eCategory = 0; // AudioCategory_Other
  if (a1 == 1001 || 1<=a1<=8) props.Options  = 1; // AUDCLNT_STREAMOPTIONS_RAW

  hr = client->SetClientProperties(&props);       // vtable +0x80
  if (FAILED(hr)) log("%s => (ERROR: IAudioClient2::SetClientProperties=[%s])", ...);
  // 注意：失败只记日志，不回退、不重试
}
```

**关键常数是直接读 `.rdata` 得到的**（VA `0x189a9df20`，16 字节）：

```
cbSize=16 (0x10)   bIsOffload=0   eCategory=3 → AudioCategory_Communications   Options=0 (NONE)
```

`AUDIO_STREAM_CATEGORY` 里 `3` 就是 `Communications`；`AUDCLNT_STREAMOPTIONS` 里 `1` 就是 `RAW`。

**指令级复核**（`0x18694ae80` 的前 320 字节，手工解码）：

```
+0x6c  0f 28 05 30 30 15 03     movaps xmm0,[rip+0x3153030]   ; 载入 props 四个 dword
+0x73  0f 29 45 e0              movaps [rbp-0x20],xmm0
+0x77  41 81 fe e9 03 00 00     cmp    r14d,0x3e9            ; a1 == 1001 ?
+0x7e  75 25                    jne    +0x25
+0x80  c7 45 e8 00 00 00 00     mov    dword [rbp-0x18],0    ; eCategory = Other
+0x87  eb 24                    jmp    +0x24
+0xa5  ff cb                    dec    ebx                   ; a1 - 1
+0xa7  66 83 fb 07              cmp    bx,7
+0xab  77 07                    ja     +0x07                 ; (a1-1) > 7 → 跳过
+0xad  c7 45 ec 01 00 00 00     mov    dword [rbp-0x14],1    ; Options = RAW
+0xb4  48 8b 01                 mov    rax,[rcx]             ; vtable
```

`[rbp-0x18]` / `[rbp-0x14]` 正是 `props` 的第 3、4 个 dword = `eCategory` / `Options`。
**两条路都会写 `Options = RAW`**（`a1==1001`，与 `1<=a1<=8`）。
kuna 在这段标了 `// branch-flip`，所以我另做了指令级复核，**结论一致**。

### 6.3 这条反证推翻了什么

`RAW` = 绕过端点音频效果。**"设 Communications 类别" 与 "请求 RAW 采集" 写在同一个
`AudioClientProperties` 里**，所以不能由"它设了 Communications"推出"它吃到了系统 AEC/降噪/AGC"。

补强的两个否证：

| 查什么 | 结果 |
|---|---|
| `Weixin.dll` 里的 **WebRTC APM**（`WebRtcAec` / `AecCore` / `EchoCancellationImpl` / `GainControlImpl` / `HighPassFilter` / `WebRtcVad` / `AgcManagerDirect` / `aec3` …） | **全部 0 命中**。只有 `webrtc::MouseCursorMonitorWin`（屏幕共享，非音频） |
| `VoiceTyping` 类别（Windows 里字面为"语音输入"设计的那类） | `Weixin.dll` 里 **0 命中** → 微信用的是 `Communications`，不是 `VoiceTyping` |

### 6.4 采集代码在哪个模块（穷举）

对这些模块各查 `SetCommunicationsCategory|wasapi_capture_thread|IAudioCaptureClient`：
`owl.dll`、`ilink_stream.dll`、`ilink2.dll`、`ilink_wrapper.dll`、`wcprobe.dll`、`XNet.dll`、
`shared_andromeda.dll`、`ConfSdk.dll`、`VoipEngine.dll`、`mmcronet.dll`、`roam_server.dll`
—— **全部 0 命中**。ADM 采集代码**只在 `Weixin.dll` 里**。

### 6.5 上行那一跳（本次新定位）

`xref --find "clicfg_xwechat_voice_input_ilink"` → VA `0x189ac7d28`，**只有 1 处引用**
（read，在 `0x186a704b0`）。该函数是一个**配置键分发表**：
按枚举 `a0 ∈ [0x24, 0x5a]` 拼出键名，再当 bool 读出来（未知键走一条会打印键号的日志分支）。

键名常数直接读 `.rdata` 得到（**不是**从反编译文本猜的）：

| VA | 内容 | 长度 |
|---|---|---|
| `0x189ac7d28` | `clicfg_xwechat_voice_input_ilink` | 32 |
| `0x189ac7cf8` | `clicfg_xwechat_voice_message_trans_ilink` | 40（反编译里那串 `ns_ilink` 是它的后 8 字节） |

同类键还有（`strings` 全量）：

```
clicfg_xwechat_voice_input_ilink          clicfg_xwechat_voice_input_opus
clicfg_xwechat_voice_message_trans_ilink  clicfg_xwechat_voice_message_trans_ilink_interval
clicfg_xwechat_voice_message_trans_ilink_packet_size
clicfg_xwechat_voice_message_trans_ilink_use_ylab
clicfg_xwechat_voice_msg_trans           clicfg_xwechat_voice_download_opus_config
clicfg_xwechat_chatinput_voice_key
```

**即：语音输入的上行有两条被显式开关控制的通路 —— `ilink` 与 `opus`。**
这与早先抓包到的"Opus / ~1.6 kB 包 / `extshort.weixin.qq.com` + MMTLS"一致，
**上行 = Opus over ilink 到云端**，这一跳现在有静态证据了。

### 6.6 语音输入这个 feature 自己的命名（旁证：本地没有采集/编码组件）

`Weixin.dll` 里 `VoiceInput*` 全家族（`strings` 全量）：

```
ClientEnterVoiceInputSuccess/Fail   ClientExitVoiceInput
ClientStartVoiceInputComposition    ClientUpdateVoiceInputComposition
ClientEndVoiceInputComposition      ClientMsgNotifyVoiceInputStatus
VoiceInputSessionInfo               UpdateVoiceInputDiarization
IVoiceInputPlaceholderField …（其余全是 UI/监听器/弹窗/提示条）
```

**没有一个 `VoiceInputCapture` / `VoiceInputRecorder` / `VoiceInputEncoder`。**
换句话说：采集与编码**不是**这个 feature 自己实现的，是复用通用采集通路 —— 与
"ADM（`Weixin.dll`）+ Opus（`VoipEngine.dll` 导出 `VoiceOpusStream_*`）"的判断一致。

### 6.7 `VoipEngine.dll` 那套 NN 前端：确认是**模块内部**的

`VoipEngine.dll` 里确实有一整套腾讯自研前端 + 一条 ASR 输出 tap：

```
前端：mcfusion_aec(6)  cfn_ns(3)  wave_agc(4)  tfunet(2)  NNAEC(16)
      Aec_Init(8)  AudioDataResampler(6)  wave_vad(7)  IWaveAgc(1)
ASR ：XVE_GetAudioDataForAsr  XVE_SetAsrOutData  aecmAsrOutBuff
      noAecAsrOut  stAsrResampler_Init  mcfusion_aec_16k_asr.xnet
```

**但 `VoipEngine.dll` 的全部 64 个导出里，一个 `XVE_*` / AEC / AGC / VAD / ASR 都没有**：

```
Voip 引擎：CVoipEngine  CreateChannelInstance  CreateEngineInstance  CreateSpeedTestChannelInstance
编解码   ：VoiceOpusStream_{Create,Init,Decode,Reset,Destroy,GetChannels,GetSampleRate,SetControl,Uninit}
          VoiceOpus_{Create,CodeToSampleRate}   SKP_Silk_SDK_*   VCodec2/3*   OfflineDecoder*
图像/照片：wxam_*  photo_sdk_*  CreatePhotoFrm*  AttachAigcToPic
```

所以 `Weixin.dll` **按名字调不到**那套 NN 前端与 ASR tap —— 它们是 `VoipEngine` 内部的
（服务通话及其字幕），**这条支持 v2 的排除**。（`VoiceOpusStream_*` 是导出的，
`Weixin.dll` 可以拿它做 Opus 编码，正好对上 `clicfg_xwechat_voice_input_opus`。）

### 6.8 复现命令

```bash
WRE=/home/wangyi/wre-target-kunapath/debug/wre
export WRE_KUNA_BIN=/home/wangyi/wre-wt-r1/.tools/kuna/kuna
V="/mnt/c/Program Files/Tencent/Weixin/4.1.15.13/Weixin.dll"

# 采集初始化函数
$WRE xref "$V" --find "SetCommunicationsCategoryAndMaybeRawCaptureMode" --boundaries --timeout 2400
$WRE decompile "$V" --symbol 0x18694ae80 --timeout 1200 --show 20000

# 上行开关
$WRE xref "$V" --find "clicfg_xwechat_voice_input_ilink" --boundaries --timeout 2400
$WRE decompile "$V" --symbol 0x186a704b0 --timeout 1200 --show 9000
```

读 `.rdata` 常数（**这一步才是"类别是几"的硬证据**，别只看反编译文本）：

```python
IB=0x180000000; RD_RVA,RD_FO=0x754d000,0x754b800   # `wre sections` 得到
foff=lambda va: RD_FO+(va-IB-RD_RVA)
import struct
b=open(V,'rb').read()
print(struct.unpack_from("<IIII", b, foff(0x189a9df20)))   # → (16, 0, 3, 0)
print(b[foff(0x189ac7d28):foff(0x189ac7d28)+40])           # → clicfg_xwechat_voice_input_ilink
```

### 6.9 仍未查清的（诚实清单）

1. **语音输入到底走不走这条 ADM 采集通路** —— 该通路存在于 `Weixin.dll`，但**还没有证据把它
   钉到语音输入上**。可能性（a）用的是它；（b）用的是另一条我没找到的通路。
2. **采集侧有没有前处理** —— 系统 APO 被 RAW 挡掉、自身也没有 APM。可能是**真的没有**
   （裸音频直接上云），也可能是走了 `VoipEngine` 内部某条我没定位到的路径。
   注意 `VoipEngine` 的 ASR tap 未导出 ≠ 没有被调用：它可能有**导出的**入口名字不含 `Asr`/`AEC`。
3. **`AUDCLNT_STREAMOPTIONS_RAW` 在运行期是否真的被接受** —— 代码只记日志不回退；
   Windows 在端点不支持 RAW 时会让这次 `SetClientProperties` 失败，
   **那种情况下连 Communications 类别都不会生效**。这只能运行时验。
4. 上述 1–3 都指向同一个实验：**运行期观测**（`bp`/`uprobe` 那一类，或 ETW）
   —— 静态分析到这里已经到底了。

## 七、运行期实测（2026-09-27 晚，第二个实验）

### 7.1 `bp` / `uprobe` 这条路走不通（先说结论，免得后人重试）

| 手段 | 机制 | 为什么对微信无效 |
|---|---|---|
| `wre bp` | ptrace + DWARF 符号 | ptrace 是 Linux 机制；微信是 Windows 进程 |
| `wre uprobe` | tracefs | tracefs 是 Linux 内核机制；且 WSL 内核连 `/sys/kernel/tracing` 都没挂 |

证据：WSL 里 58 个进程、`Weixin` 命中 **0** —— Windows 进程在 WSL 内核里根本不存在。
这不是权限问题（实测 `elevated = True`），是**操作系统边界**。

### 7.2 线程起始地址探针（只读，非侵入）

绕开的办法：`NtQueryInformationThread(ThreadQuerySetWin32StartAddress=9)`。
它**跨进程可读**，且不像线程名那样受限于"腾讯用的是老式 `SetThreadName`"。

踩到的两个坑（后人省事）：

1. `GetThreadDescription` **读不到腾讯的线程名** —— 它走 `RaiseException(0x406D1388)`
   那条老式路径（`VoipEngine.dll` 正好导出了自己的 `SetThreadName`）。128 个线程，**读到 0 个名字**。
2. `ThreadQuerySetWin32StartAddress` 需要 **`THREAD_QUERY_INFORMATION` (0x0040)**；
   用 `THREAD_QUERY_LIMITED_INFORMATION` (0x0800) 会拿到 `0xc0000022` (STATUS_ACCESS_DENIED)。

脚本：`%TEMP%\wxthreads2.ps1`（每次采样打印 NEW/CNT/TICK，TICK 每秒一行带 CPU 秒数，便于对齐时间轴）。

### 7.3 结果：上行那一跳，运行期确证

三次语音输入，签名**完全可复现**。每次开始的那一刻（t=127.2s 与 t=157.4s 两次逐条相同）同时冒出：

```
NEW  ilink_stream.dll+0xa4d20     <- ilink，上行传输
NEW  mmcronet.dll+0x11df40  x2    <- Cronet 网络栈
NEW  Weixin.dll+0x637ab0    x2    <- 通用线程跳板（非特征）
NEW  ntdll.dll+0x1a2e0            <- 线程池工人
```

之后一串 `Weixin.dll+0x11c2f0` 短命线程。线程数 128 → 133~138，CPU 约 **0.35 核**，持续 8~10 秒。

**这确证了第六节 6.5 的静态结论**：语音输入的上行 = **ilink**（+ Cronet）。

**但要诚实说明它证不了什么**：`Weixin.dll+0x637ab0` / `0x11c2f0` 都是**通用线程跳板**
（`sub_180637ab0` 里就是 `GetCurrentThread`+`DuplicateHandle`+`SetLastError` 那套 MSVC 线程代理），
**只说明"起了个 C++ 线程"，不说明是哪个子系统**。所以"采集走不走 ADM"这条**没被这个探针答出来**。

模块表也区分不了：`MMDevAPI.dll` / `AudioSes.dll` / `winmm.dll` **三个都在**进程里（156 个模块）。

### 7.4 四类别 WASAPI 对照实验 —— **这条推翻了 v2/v3 的全部收益前提**

`docs/voice-wasapi-capture-eval.md` 文末那个"值不值得做"的实验，
换个做法直接做了：**四个采集客户端同时打开同一端点**（这样看到的是同一份声学信号，逐样本可比），
各自设不同 `AudioClientProperties`。脚本 `%TEMP%\wasapi4cat.ps1`。

**结果：`IAudioClient2::SetClientProperties` 在本机返回 `E_INVALIDARG (0x80070057)`。**

先排除"是不是我写错了"—— 用同一个接口上的**四个独立对照**证明调用路径是对的：

| 对照 | 期望 | 实测 |
|---|---|---|
| `Initialize` | S_OK | `0x00000000` ✓ |
| `GetBufferSize` | S_OK + 合理帧数 | `0x00000000`，96000 帧 = 2s@48k ✓ |
| `GetMixFormat(NULL)` | 失败（E_POINTER） | `0x80004003` ✓ |
| `GetService` 未初始化时 | `AUDCLNT_E_NOT_INITIALIZED` | `0x88890001` ✓ |
| `GetBufferSizeLimits` Initialize 之后 | `AUDCLNT_E_ALREADY_INITIALIZED` | `0x88890002` ✓ |

四个对照全部返回**语义正确**的 HRESULT ⇒ 虚表槽 15 确实是 `SetClientProperties`，调用路径无误。

然后逐一排除其它解释：

| 变量 | 试了什么 | 结果 |
|---|---|---|
| 端点 | **全部 7 个活动端点**（2 采集 + 5 播放） | 全部 E_INVALIDARG |
| 调用顺序 | Initialize 之前 / 之后 | 都 E_INVALIDARG |
| 结构体缓冲区 | 手工 `AllocHGlobal` vs `Marshal.StructureToPtr` | 都 E_INVALIDARG |
| `cbSize` | 4/8/12/16/18/20/24/28/32/64 | 全部 E_INVALIDARG |
| 类别 | Other(0) / Communications(3) / Media(11) / VoiceTyping(14) | 全部 E_INVALIDARG |
| `Options` | NONE(0) / RAW(1) | 全部 E_INVALIDARG |
| 结构体定义 | 对照 MSDN 原文核对：`{UINT32 cbSize; BOOL bIsOffload; AUDIO_STREAM_CATEGORY eCategory; AUDCLNT_STREAMOPTIONS Options;}` = **16 字节** | 与实测 `Marshal.SizeOf` = 16 一致 |

（`SetClientProperties(NULL)` → E_INVALIDARG 是**文档规定的**返回值，不算异常。）

### 7.5 这条结论对微信意味着什么

**关键**：我们**从微信自己的 `.rdata` 里读出了它的 `AudioClientProperties` 常数**（VA `0x189a9df20`）
= `{16, 0, 3, 0}` —— 与上面那个"传进去就被拒"的结构体**逐字段相同**。

而微信那段代码（第六节 6.2）**只记日志、不回退、不重试**：

```c
hr = client->SetClientProperties(&props);
if (FAILED(hr)) log("%s => (ERROR: IAudioClient2::SetClientProperties=[%s])", ...);
```

⇒ **在本机，微信那次调用同样是失败的，而且它静默吞掉。**

因此：

- 微信**既没有**拿到 `Communications` 类别，**也没有**拿到 `RAW`；
- v2/v3 里"微信靠 Communications 类别享用系统 AEC/降噪/AGC"—— **不成立**；
- 更重要的推论：**想给 SideDesk 换 WASAPI + 通信类别来"白拿系统 APO"，在这台机器上根本设不进去** ——
  就算照 `voice-wasapi-capture-eval.md` 写完全部 P/Invoke，那个调用也会静默失败。

**残余不确定性（必须写明）**：我不能证明"微信进程里也一定失败"—— 只证明了"同样的结构体、
同样的接口、在这台机器的全部 7 个端点上、从 PowerShell 进程里必然失败"。
理论上微信的进程上下文可能不同（例如 COM 单元模型、令牌）。这是这条结论唯一的缺口。
另：网上没有查到 24H2 相关的已知回归（本机 Windows 11 24H2 / 26100.9457）。

### 7.6 仍然没答的

1. **微信的采集到底走不走 ADM** —— 运行期线程探针答不了（通用跳板），模块表也答不了。
2. **采集侧到底有没有前处理** —— 现在更可能是"**真的没有**"（类别设不进去、RAW 也设不进去、
   自身又没有 APM），但仍未经端到端证实。
3. 要钉死 1、2，只剩**进程内**手段（注入 / 附加调试器 / ETW 会话）—— 都是侵入式的，需要另行决定。

### 7.7 ETW：能起会话，但抓不到我们要的东西

`Microsoft-Windows-Audio {AE4BD3BE-F36F-45B6-8D21-BDD6FB832853}` 可起 trace 会话
（10 秒 296 MB / 25 万条），但：

- `tracerpt` 导出的 CSV **不解码事件名**（Event ID 全是 0），只给 Task/Opcode 数字；
  用 `Get-WinEvent` 读 ETL 能解码，但在 25 万条上**跑不完 600 秒**。
- 该 provider 字面上有个 **`CaptureMonitor`** 关键字（`0x2000000000000000`），
  而 `Microsoft-Windows-Audio/CaptureMonitor` 也是**一个事件日志通道**（`IsEnabled=True`）。
  **但这个通道不记录共享模式采集**：我们**自己**开了一次采集（`n=144480` 样本，确实存在），
  通道 `RecordCount` 前后都是 **0**。⇒ 作为仪器不可用。

**结论：ETW 这条路在当前工具面下没有产出。** 要让它有用，得写自定义 ETW 消费者按 PID/keyword
过滤后再解析（`logman` 表达不了 PID 过滤，只能全量落盘）。

### 7.8 WRE 的 Windows 采集腿 —— 这条腿是通的，而且正是为这堵墙造的

**关键发现**：WRE 仓库里 `crates/wre-agent/` 就是**跨平台采集代理**，源码开头第一句写的就是
本次撞上的那堵墙：

> WSL/Linux 侧的 `wre` 读不到 Windows 进程（**跨内核边界**），而 `ReadProcessMemory` /
> Toolhelp 这些采集能力**必须由 Windows 侧进程调用**。本代理就是那条腿。

而且 `crates/wre-collect` 的定位就是「（`meta.txt` + `*_rva0x*.bin`）→ `wre dyn-mem` 直接分析
——**采集到分析闭环**」。

**已经有一个交叉编译好的 Windows 版**（不用自己构建）：

```
wre-target-kunapath/x86_64-pc-windows-gnu/debug/wre-agent.exe      # PE32+ x86-64
```

行式 JSON 协议，动词：`describe` / `list` / `read` / `read-batch` / `dump` / `dump-select`。
**代理侧纪律（源码原话）：只读 —— 不写目标内存、不注入、不调试；断点不在能力面内**
（`describe` 如实声明"不实现断点：需要调试器或内核驱动"）。

坐标契约（`proto.rs` 明写）：**协议内是 VA，盘上是 RVA**；
`p_<段名>_rva0x<hex>.bin` 里的 `<hex> = addr − meta.base`，而 `meta.base` = **主模块（.exe）**基址。

#### 实测：dump 通，读通

```
$ echo '{"protocol":1,"verb":"dump","pid":32868,"out_dir":"...","main_only":true}' | wre-agent.exe
{"below_base_segments":0,"bytes":2956656,"segments":9,...}
meta.txt: pid=32868 / image=...\Weixin.exe / base=0x7ff68fb70000 / size=0x2cda30 / written=0x2d1d70
```

#### 实测：按静态地址读活体内存，逐字节比对

用 `read-batch` 读静态分析定位到的**确切地址**（`Weixin.dll` 运行期基址 `0x7ff925cf0000`），
与磁盘文件比对 —— **6/6 全部逐字节相同**：

| 目标 | RVA | 结论 |
|---|---|---|
| `sub_18694ae80` 函数头（采集初始化） | `0x694ae80` | 一致 |
| **`AudioClientProperties` 常数** | `0x9a9df20` | 一致 → 活体解析 = `{16, 0, **3**, 0}` |
| `clicfg_xwechat_voice_input_ilink` 串 | `0x9ac7d28` | 一致 |
| `SetCommunicationsCategoryAnd...` 串 | `0x9a9ea78` | 一致 |
| `sub_186a704b0` 函数头（配置键分发） | `0x6a704b0` | 一致 |
| `sub_180637ab0` 函数头（线程跳板） | `0x637ab0` | 一致 |

**这条验证的价值**：静态分析描述的**就是正在运行的那份二进制** —— 没有热补丁、
没有内存解包、没有换过构建。第六节那条 `eCategory = 3` 现在有了活体证据。

#### 但这条路也答不了 Q1

`read` / `read-batch` 只能**读**。要回答"语音输入有没有调用 `sub_18694ae80`"，
需要**断点**——而代理明确不提供（"需要调试器或内核驱动"）。
代理确实广告了 `write` / `write-batch`（"绕过页保护，打补丁用"），那是**改目标内存**，
不在本文的只读纪律内，风险是**把用户正在用的微信搞崩**。

**判断：不值得做。** 产品问题（要不要换 SideDesk 的采集通路）已经由 7.4 定论，
剩下的是纯取证兴趣；拿一个正在使用的微信进程去冒险换这个答案，不划算。

### 7.9 但补丁实验最后还是做了 —— 结论是**否定的**

用户坚持要做，于是做了，而且**做成了**（`wre-agent` 的 `write` 动词可用，
`write` 的请求字段是 `bytes_hex` 而非 `bytes`）。

**方法：金丝雀补丁。** 把目标函数入口 5 字节改成 `E9 rel32` 跳到 `.text` 里的一个
**`0xCC` 填充空洞**（RVA `0x69029ce`，实测活体全 `0xCC`，非猜测），洞里放 26 字节的桩：

```
48 B8 <金丝雀地址>        mov rax, imm64          ; rax 易失，入口处无人读
C7 00 BE BA FE CA         mov dword [rax], 0xCAFEBABE
<原 5 字节>               重放被覆盖的指令
E9 <rel32>                跳回入口+5
```

**关键性质：桩完整保留原语义**（原指令照常执行、参数寄存器 rcx/rdx/r8/r9 未被触碰、
`mov` 不改标志位），所以**即使补丁残留，微信行为也完全不变**。
金丝雀落在 `.data` 里一段 410 字节的全零区（写前后都验过是 0），写入顺序为
**先写洞、后改入口**（反过来中间态会跳进 `int3` 填充），还原顺序相反。
整个"打补丁 → 等触发 → 读金丝雀 → 还原"由**一个脚本的 `try/finally`** 包住。

#### 阳性对照（先证明机制有效，再信"未命中"）

拿 **`sub_180637ab0`（线程启动跳板）** 当靶子 —— 它是通用 MSVC 线程代理，
微信平时就在起线程，**不需要人工触发**：

```
目标函数 RVA 0x637ab0   窗口 90s
入口原字节: 5541574156
结果: 命中！第 15 秒金丝雀被写入 => 机制有效
还原复核 入口: 5541574156 | 洞全 CC: True | 金丝雀 0: True
```

**机制端到端有效**，且还原干净。

#### 主实验：`sub_18694ae80`

同一个脚本，靶子换成采集初始化函数。补丁**确认在生效状态**（入口 `e9497bfbff`），
用户在窗口内**做完了一次语音输入**，读回：

```
入口仍是补丁态: e9497bfbff
金丝雀 16 字节: 00000000000000000000000000000000
```

**⇒ 语音输入期间 `sub_18694ae80` 没有被调用。**

**这条负结果的含义**：`Weixin.dll` 里确实存在 WebRTC ADM 的采集代码（第六节），
但**语音输入不走它** —— 至少不走这个"设类别/RAW"的入口。
这与 7.4 的结论方向一致：微信既没拿到 `Communications` 也没拿到 `RAW`，因为它**根本没走到那一步**。

**必须写明的三条边界**：

1. 它只证明"**语音输入会话期间没有被调用**"，不证明"从未被调用"——
   ADM 对象可能是**启动时就建好并常驻**的，那样这个入口只在开机后不久走过一次。
2. 只否证了**这一个入口**。ADM 通路若有别的采集入口，本实验看不到。
3. 桩已由阳性对照证明有效，所以"未命中"不是桩坏了。

**顺带一个重要事实**：`sub_186948800`（日志函数）第一句是 `if (!*(int8*)(a0+0x270)) return;`
—— 一个对象级的日志开关。加上 `mm_*.xlog` 实测是**加密**的（熵 8.00，2611 万字节里
`78 9c` 出现 361 次 ≈ 随机期望），且 `OutputDebugString` **没有导入** ——
**日志这条取证路径整体关闭**。

## 八、多靶示踪：一次语音输入测 11 个函数（2026-09-27/28）

### 8.1 方法：指令边界安全的 detour + 计数器

给每个目标函数入口写一个 22~27 字节的桩：

```
48 B8 <计数位地址>      mov rax, imm64        ; rax 易失，入口处没人读
FF 00                  inc dword [rax]       ; 只改标志位，x64 ABI 里 EFLAGS 易失
<原 N 字节>            重放被覆盖的指令
E9 <rel32>             跳回入口+N
```

**三条安全闸（第二条是踩过坑才加的）**：

1. **覆盖长度必须落在指令边界上**，N = 用 `objdump -D -b binary -m i386:x86-64` 反汇编真实字节、
   累计到 ≥5 字节的那个边界（实测为 5/5/5/6/7/10 字节），超出部分用 NOP 补齐。
   > ⚠️ **第一版用了固定的 5 字节，把微信搞崩了一次。** `ilink_stream.dll+0xa4d20` 开头是
   > `40 53`（push rbx）+ `48 83 ec 20`（sub rsp,0x20，**4 字节**），只覆盖 5 字节会把它切成
   > "`push rbx` + `sub rsp, <下一个字节>`"，而下一个字节恰好是 jmp 的 `E9` 操作码 —— 桩于是跑飞，
   > 执行到相邻槽的 `00 48 56`（`add byte ptr [rax+0x56], cl`，rax=0）→ 写地址 0x56 → AV。
   > minidump 记录：`code=0xC0000005，地址在洞内 0x7ff92cd9ea0c，写 0x56`。
2. **转发器 thunk 要整条覆盖并重定位**：5 个 `winmm!waveIn*` 导出全是 `48 FF 25 <disp32>`
   （7 字节，`jmp qword ptr [rip+disp]`）。整条覆盖，桩里重放同一条指令但**重算 RIP 位移**
   （`disp_new = disp_old + addr_old − addr_new`）。
3. **重放窗口含 RIP 相对寻址且非转发器 → 直接剔除**（`VoipEngine` 的两个 Opus 入口
   `lea rdx,[rip+…]` 属于此类，本轮剔除）。

另有两条工程约束：打补丁前**先读活体字节与文件比对**（不符即中止）；
还原走 `try/finally` 且**无条件执行**（曾因"批量写失败但成功标志未置位"漏掉恢复）。

### 8.2 结果（一次语音输入，微信重启后的新进程）

| # | 靶 | 增量 | 读法 |
|---|---|---|---|
| 1 | `Weixin.dll+0x637ab0` 线程启动跳板 **[对照]** | **+2** | 机制在工作 |
| 2-6 | `winmm!waveInOpen/waveInStart/PrepareHeader/AddBuffer/Close` | **全 0** | **不是 WinMM 采集** |
| 7 | `MMDevApi!DllGetClassObject` | **+8** | WASAPI 的 COM 入口被密集使用 |
| 10 | `ilink_stream.dll+0xa4d20` 上行线程入口 | **+1** | 上行 = ilink（再次运行期确证） |
| 11 | `Weixin.dll+0x6a704b0` clicfg 键分发 | **+3** | 每次会话都读配置 |
| 12 | `Weixin.dll+0x694ae80` ADM 设类别 | **+1** | **见 8.3 —— 修正 7.9 的结论** |
| 0 | `Weixin.dll+0x21ca4f0` ClientEnterVoiceInputSuccess | +0 | 见 8.2.1 |

#### 8.2.1 这条测量的口径：**当时麦克风是关的**

8.2 那次采集发生在一次**麦克风未开启**的语音输入尝试中（事后由用户确认）。
所以它记录的是**发起路径**，不是一次完整成功的会话：

- 各环的**初始化**确实跑了（clicfg 读配置、MMDevApi 激活、ADM 建采集对象、ilink 起线程）；
- 但**没有音频**，因此没有上行数据、没有云端返回、`ClientEnterVoiceInputSuccess` 不触发。

**这不影响 8.3 的结论**（ADM 那条确实被调用过），但说明了 `+0` 的那些项要分开看：
`winmm!waveIn*` 全 0 是**强否证**（若走 WinMM，无论有没有音频都会先 `waveInOpen`）；
而 `ClientEnterVoiceInputSuccess` 为 0 则**只说明这次会话没走完**，不能当作"该回调不参与"。

**尚未做**：一次**麦克风正常、真正出字**的会话对照测量。那才能把
"哪一环只在成功路径上出现"（尤其是 Opus 编码与 `ClientEnterVoiceInputSuccess`）钉死。

### 8.7 成功会话对照（2026-09-28，麦克风正常、确认出字）

13 靶全设（含把含 RIP 相对寻址的目标纳入 —— 见 8.8）。右列是这次**真正出字**的会话：

| # | 靶 | 麦克关（8.2） | **麦克开·出字（8.7）** | 读法 |
|---|---|---|---|---|
| 1 | 线程启动跳板 **[对照]** | +2 | **+2** | 机制在工作 |
| 2-6 | `winmm!waveIn*` ×5 | 全 0 | **全 0** | **确定不走 WinMM**（出字了仍为 0，否证变强） |
| 7 | `MMDevApi!DllGetClassObject` | +8 | **+8** | WASAPI |
| 8 | `VoipEngine!VoiceOpusStream_Create` | 未设靶 | **0** | ← 不用这个 API |
| 9 | `VoipEngine!VoiceOpus_Create` | 未设靶 | **+1** | **编码走的是 `VoiceOpus_*` 这一族** |
| 10 | `ilink_stream` 上行线程入口 | +1 | **+1** | 上行 = ilink |
| 11 | `clicfg` 键分发 | +3 | **+3** | 每会话读配置 |
| 12 | `sub_18694ae80` ADM 设类别 | +1 | **+1** | 见下 |
| 0 | `ClientEnterVoiceInputSuccess` | 0 | **0** | **出字了仍然是 0** —— 见下 |

**三条结论/更正**：

1. **`ClientEnterVoiceInputSuccess` 根本不在语音输入的文字链路上。**
   这次**确实出字了**，它仍然是 **0**。所以它**不能当"会话成功"的对照** ——
   8.2 那轮我把它当控制位是错的（8.2.1 里那条保留意见现在可以定论了）。
   顺带：本文件此前引用的 `ClientEnter/ExitVoiceInput`、`Client*VoiceInputComposition`
   这一族字符串，是 **XEditor 应用侧的会话/UI 状态机**，不等于"语音输入主链路"。

2. **编码走 `VoipEngine!VoiceOpus_Create`（`VoiceOpus_*` 族），不是 `VoiceOpusStream_*`。**
   `VoiceOpusStream_Create` = 0、`VoiceOpus_Create` = +1，两者在同一会话内一负一正，
   区分是可靠的。（本文件此前把 `VoiceOpusStream_*` 列为候选，现更正为 `VoiceOpus_*`。）

3. **`sub_18694ae80` 在连续两次会话里都 +1，与 7.9 金丝雀实验的 0 不一致。**
   两者测的是**不同进程实例**：7.9 那次的金丝雀装在一个**此前已做过多次语音输入**的进程上，
   这次是**崩溃重启后的新进程**、两个连续会话。
   能说的只能是"**这个入口确实会被调用，且不限于进程内首次**"；
   7.9 那次为何为 0，**没有解释清楚，如实记在这里**，不要用"启动时初始化一次"去圆。

### 8.8 一般化 RIP 重定位（把上一轮剔除的两个靶子纳回来）

8.1 的第 3 条安全闸（"含 RIP 相对寻址就剔除"）过于保守。x86-64 的 RIP 相对寻址**一律是 disp32**，
且**是该指令的最后 4 字节** —— 所以只要能定位到指令边界，重定位就是改那 4 字节：

```
disp_new = disp_old + addr_old_insn − addr_new_insn
```

`VoipEngine` 那两条 `sub rsp,0x48 | lea rdx,[rip+0x92a795]`（cover=11）据此纳入，
并加了**运行时自校验**：写完补丁后读回桩里的字节，验证
`(原位置+指令长)+旧位移 == (新位置+指令长)+新位移`（即**目标地址必须不变**）。
本轮 `RIP 重定位校验 ✓（7 个目标 / 7 处）`，13 靶零剔除。

### 8.3 对 7.9 的修正：ADM 那条**确实走了**，只是"每进程只走一次"

7.9 的金丝雀实验测到 `sub_18694ae80` **未被调用**，本轮却测到 **+1**。差别在**进程状态**：

- 7.9 那次跑的微信实例**此前已经做过多次语音输入** → ADM 采集对象**早已建好并常驻**，
  这个"设类别/RAW"的入口只在**首次**初始化时走一次，之后不再经过；
- 本轮是**崩溃重启后的全新进程** → 首次语音输入触发了 ADM 初始化 → **+1**。

这正是 7.9 自己写下的第 1 条边界（"只证明会话期间没被调用，不证明从未被调用；
ADM 对象可能启动时就建好并常驻"）—— 现在被证实了。

**⇒ 结论更正：微信语音输入的采集确实走 WebRTC ADM（WASAPI）那条路**，
`SetCommunicationsCategoryAndMaybeRawCaptureMode` 在进程内首次采集初始化时被调用一次。
（而 7.4 那条依然成立：该调用在本机**必然返回 E_INVALIDARG**，所以类别与 RAW **都没设上**。）

### 8.4 语音输入文字的全貌（截至 2026-09-28）

```
按住 Ctrl+Win
  └─ 入口/编排（Weixin.dll）
       ├─ clicfg 键分发 sub_186a704b0        ← 实测 +3，每会话读配置
       │    └─ clicfg_xwechat_voice_input_ilink / _opus  决定上行通路与编码
       ├─ WebRTC ADM 采集（WASAPI）
       │    ├─ MMDevApi!DllGetClassObject     ← 实测 +8
       │    ├─ IAudioClient2::SetClientProperties（Communications + RAW）
       │    │    ⚠ 本机恒 E_INVALIDARG ⇒ 类别/RAW 都没设上（7.4）
       │    └─ winmm!waveIn*                  ← 实测全 0，**不走 WinMM**
       └─ 上行：ilink（ilink_stream + Cronet 线程）← 实测 +1
            └─ Opus 编码（VoipEngine!VoiceOpusStream_* 导出；本轮未设靶）
                 └─ 云端 ASR  ← 识别在云端，本地无 NN 前端
                      └─ 回传文本 → XEditor 注入输入框
```

### 8.5 仍然没有直接测到的两环

1. **Opus 编码**：`VoipEngine!VoiceOpusStream_Create` / `VoiceOpus_Create` 因重放窗口含
   RIP 相对寻址被剔除。要测需要先做 RIP 位移重定位（方法同 8.1 的第 2 条，不难，只是没做）。
2. **云端 ASR 与文本回传**：出网且加密（MMTLS），本地观测不到；只能由
   `ClientEnterVoiceInputSuccess` 这类回调间接反映。

### 8.6 复现

```bash
# 需要 wre-agent.exe（交叉编译好的 Windows 采集腿，只读）
python3 patchtrace3.py <Weixin 主进程 PID> <等待秒数>
# 布防后按住 Ctrl+Win 说一句话；脚本检测到 ilink 上行线程动过就收尾判定并自动还原
```

脚本落点：`/home/wangyi/patchtrace3.py`。依赖 `objdump`（取指令边界）与 `wre-agent`（读写活体内存）。
