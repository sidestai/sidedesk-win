# WeChat PC Voice Pipeline Forensics (Static)

> **English edition.** Source of truth: [wechat-voice-pipeline.md](../wechat-voice-pipeline.md) (Chinese). Translated 2026-10-07. The Chinese version is authoritative; this translation follows on a best-effort basis.

- Date: 2026-09-27 (**v2: overturns the v1 conclusion**)
- Method: static analysis (PE export table / import table / strings / RTTI), **no execution, no injection, no network activity triggered**
- Targets: `C:\Program Files\Tencent\Weixin\4.1.15.13\` and `%APPDATA%\Tencent\xwechat\XPlugin\Plugins\`

> **The v1 conclusion was wrong; this document has been rewritten.** v1 took `VoipEngine.dll` to be where the voice-input frontend lives, and on that basis wrote a whole comparison of "WeChat has a full NN audio frontend, SideDesk is a bare microphone." **That premise does not hold.**
>
> ---
>
> # ⚠️ v3 Correction (evening of 2026-09-27, the second correction the same day)
>
> **v2's core causal claim, "WeChat uses the Communications category → gets the system APO for free," likewise has no evidence, and there is now counter-evidence.**
> After decompiling the capture-initialization function down to the instruction level (see "6. v3: Capture initialization decompiled to the instruction level"):
>
> - It does set `eCategory = AudioCategory_Communications` (reading the `.rdata` constant `0x189a9df20`, whose 3rd dword = 3), **but the same function also sets `Options = AUDCLNT_STREAMOPTIONS_RAW`**;
> - The semantics of `RAW` is to **bypass endpoint audio effects** (APO). Both are written into the same `AudioClientProperties`.
>
> Therefore v2's "WeChat gets the system AEC/denoise/AGC for free" **cannot stand as a conclusion**. Moreover:
> `Weixin.dll` **also has no** WebRTC APM of its own (`WebRtcAec` / `EchoCancellationImpl` /
> `GainControlImpl` / `WebRtcVad` … all zero hits). **Whether there is any preprocessing on the capture side is currently unknown, not known.**
>
> **Direct impact on SideDesk**: the benefit premise of `docs/voice-wasapi-capture-eval.md` — "switch to WASAPI + Communications category and get the system APO for free" — **does not hold**; it was built on top of v2. **Do not change product code on the basis of that expected benefit until the controlled experiment at the end of that document has been run.**

## 1. Where v1 went wrong

v1's reasoning was: `VoipEngine.dll` contains `mcfusion_aec_16k_asr.xnet`, `XVE_GetAudioDataForAsr`, `ap::aec::asr`, therefore voice input goes through this frontend.

**But `VoipEngine` is the call and media codec engine, not voice input.** Look at its 164 undecorated exported functions:

| Category | Exports |
|---|---|
| Call engine | `CVoipEngine`, `CreateChannelInstance`, `CreateEngineInstance`, `CreateSpeedTestChannelInstance`, `VoipSnapshotCache*` |
| Speech codecs | `VoiceOpus_*` (Opus), `SKP_Silk_SDK_**` (Silk) |
| Video codecs | `VCodec2/VCodec3*`, `WxH264Encoder_*` |
| Image codecs | `wxam_*`, `photo_sdk_*`, `CreatePhotoFrm*`, `AttachAigcToPic` |

**Not a single export has anything to do with voice input / dictation / ASR.** The `_asr` AEC path inside serves something like **real-time captions for calls**, which is a different thing from "hold Ctrl+Win and speak to convert to text."

One corroboration: the `WaveAudioModel` plugin (where the NN models live) has `filters` written as `appClientId="UniWeChatWin"`, version 10042, with only 8 model files and **no code** — it feeds models to the call engine.

## 2. v2 conclusion: voice input has **no** Tencent in-house audio preprocessing

An exhaustive scan of `Weixin.dll` (the main module) finds **not a single fingerprint of a Tencent in-house frontend**:

```
wave_agc  wave_vad  cfn_ns  mcfusion_aec  tfunet  NNAEC  AudioDataResampler
IWaveAgcInterface  IWaveVadInterface  Aec_Init  GetAudioDataForAsr
        → all hit counts are 0
```

After broadening the scan, the audio-related things in `Weixin.dll` fall into only three categories, and **none of them is Tencent's own DSP**:

| Item | Evidence | Nature |
|---|---|---|
| WebRTC **Windows capture/playback module (ADM)** | `IAudioCaptureClient::GetBuffer`, `Media.Audio.Capture.Win.*`, `wasapi_render_thread` | capture path (WASAPI) |
| Windows **system audio-effect enumeration** | `SetCommunicationsCategoryAndMaybeRawCaptureMode`, `IAudioCaptureEffectsManager`, `AcousticEchoCancellation` / `NoiseSuppression` / `AutomaticGainControl` / `BeamForming` … (a whole set of APO names) | **only enumerates system effects, not its own implementation** |
| Chromium **media** (playback side) | `third_party\chromium_media\media\audio\audio_output_resampler.cc` | playback resampling |

Controls (false leads, ruled out one by one):

- `AutomaticGainControl` / `NoiseSuppression` — they appear **together** with `AcousticEchoCancellation`, `BeamForming`, `FarFieldBeamForming` and the like; they are one whole block of the Windows `AUDIO_EFFECT_TYPE` enumeration table, not WeChat's AGC/denoise implementation.
- `howl` hits — all false positives (`ShowLowVolumeTips`, `showlove`, `showListView`).
- `suppress` hits — Chromium thread-pool `suppress_fatal_errors`.
- `resampl` hits — the playback-side `audio_output_resampler`.

**So v2's inference at the time was**: WeChat voice input's preprocessing does not go through an in-house NN but through the Windows path — capture with WASAPI and the stream set to the "Communications" category, thereby enabling the system APO on the endpoint.

> **This inference has been weakened by v3**: the same function that sets the "Communications" category also sets `AUDCLNT_STREAMOPTIONS_RAW` (bypassing the APO), and `Weixin.dll` also has no WebRTC APM of its own. **Whether there is preprocessing on the capture side is currently unknown.** See the v3 correction at the top and section 6.

## 3. What this means for SideDesk (directly actionable)

| | WeChat | SideDesk |
|---|---|---|
| Capture API | **WASAPI** (WebRTC ADM: `wasapi_capture_thread`, `IAudioClient2`) | WinMM `waveIn` (NAudio `WaveInEvent`) |
| Stream category | **Communications** (constant measured = 3) **but also requests `RAW`** | **no category set** → system enhancements not enabled |
| Audio preprocessing | **Unknown** — the system APO is blocked by RAW, and it has no APM of its own | in-house (ADR-0015's AGC + spectral subtraction + VAD) |

**This explains a phenomenon that was previously unexplained** (**the explanation has since been downgraded to a conjecture**): for a recording whose speech RMS is only −36.9 dBFS, WeChat recognizes it fine while SideDesk is clearly worse. The conjecture at the time was "the system applied AGC to WeChat's capture stream but not to SideDesk's." With the RAW counter-evidence, **that conjecture does not hold**; more likely it is simply that **the cloud large model is more robust to low levels**.

**Actionable item** (**the benefit premise no longer holds; downgraded to "to be verified"**): switch SideDesk's capture from `WaveInEvent` (WinMM) to **WASAPI with the stream set to `AudioCategory_Communications`**. NAudio 2.4.0 is already in the dependencies and provides `WasapiCapture`.

> ⚠️ **Neither premise has been verified**: ① whether audio enhancements are enabled on this machine's endpoint (setting a category ≠ the system will necessarily process); ② WeChat itself requests **RAW**, i.e. it does not consume this layer of enhancement. **First run the small experiment at the end of `docs/voice-wasapi-capture-eval.md` — "record 3 seconds for each of three categories and compare sample by sample"** — and only discuss the benefit once you have evidence that "the category actually changes the captured signal."

## 4. Still unresolved

1. **Who actually performs voice input's preprocessing** — the inference above (the system APO) has strong evidence but **no runtime confirmation**. Module snapshots are a dead end: `VoipEngine.dll` and `ilink*.dll` **are already in the process at boot** (155 modules measured, none changing over 90 seconds), so there is no "loaded only on use" difference to compare.
2. **`Weixin.dll` is 201MB but only ~1.5 million strings were extracted**, a fair part of it being compressed/embedded data, so omissions cannot be ruled out. Still, the exclusion "not a single fingerprint of an in-house frontend" is reliable.
3. `XEditor` (the chat input-box plugin) contains **no** reference to `VoipEngine` / `WaveAudioModel`, so voice input's orchestration is not calling the call engine directly there either.
4. The mini-program runtime `RadiumWMPF` (415MB) **ships its own** `VoipEngine.dll` and `liteav.dll` — that is another consumer (voice/live within mini-programs), unrelated to desktop voice input, but it shows "the same engine is reused in many places."

## 5. How to reproduce

```bash
V="/mnt/c/Program Files/Tencent/Weixin/4.1.15.13"

# 1. In-house frontend fingerprints: the main module should be 0, VoipEngine should be 55
for f in Weixin.dll VoipEngine.dll XEditor.bin WeChatUtility.bin ilink2.dll; do
  printf "%-20s %s\n" "$f" "$(strings -n 5 "$V/$f" | grep -acE 'wave_agc|cfn_ns|mcfusion_aec|NNAEC|Aec_Init|GetAudioDataForAsr')"
done

# 2. Look at VoipEngine's exports to judge who it actually serves (all codecs + the call engine)
objdump -p "$V/VoipEngine.dll" | sed -n '/Export Tables/,/^$/p' | head -40

# 3. Capture path and system-effect enumeration (these are in Weixin.dll)
strings -n 6 "$V/Weixin.dll" > /tmp/wx.txt
grep -aE "SetCommunicationsCategory|IAudioCaptureClient|AudioCategory_Communications" /tmp/wx.txt

# 4. NN models come from the plugin
ls -la "/mnt/c/Users/Administrator/AppData/Roaming/Tencent/xwechat/XPlugin/Plugins/WaveAudioModel"/*/extracted/
```

## 6. v3: Capture initialization decompiled to the instruction level (evening of 2026-09-27)

Tool: WRE (`wre-target-kunapath/debug/wre`) + Kuna 1.515, **read-only analysis, target not run**.

### 6.1 Locating the function

`xref --find "SetCommunicationsCategoryAndMaybeRawCaptureMode"` → the string is at VA `0x189a9ea78`, and **all 3 `data` references are inside the same function `0x18694ae80`**:

```
0x018694aea7  data → 0x189a9ea78（in 0x18694ae80）
0x018694af0d  data → 0x189a9ea78（in 0x18694ae80）
0x018694af66  data → 0x189a9ea78（in 0x18694ae80）
```

### 6.2 What the function does (decompilation + instruction-level double confirmation)

```c
uint8 sub_18694ae80(int8 a0 /*ADM object*/, int2 a1 /*channels*/)
{
  log("%s({channels=%d})", "SetCommunicationsCategoryAndMaybeRawCaptureMode", a1);

  // QueryInterface to obtain IAudioClient2 (on failure, log "IAudioClient2 is not supported")
  hr = (*(a0 + 0x210))->QueryInterface(IID_IAudioClient2 /*@0x189a9f3f8*/, &client);

  props = *(AudioClientProperties*)0x189a9df20;   // {cbSize,bIsOffload,eCategory,Options}
  if (a1 == 1001)            props.eCategory = 0; // AudioCategory_Other
  if (a1 == 1001 || 1<=a1<=8) props.Options  = 1; // AUDCLNT_STREAMOPTIONS_RAW

  hr = client->SetClientProperties(&props);       // vtable +0x80
  if (FAILED(hr)) log("%s => (ERROR: IAudioClient2::SetClientProperties=[%s])", ...);
  // Note: on failure it only logs; no fallback, no retry
}
```

**The key constant is obtained by reading `.rdata` directly** (VA `0x189a9df20`, 16 bytes):

```
cbSize=16 (0x10)   bIsOffload=0   eCategory=3 → AudioCategory_Communications   Options=0 (NONE)
```

In `AUDIO_STREAM_CATEGORY`, `3` is `Communications`; in `AUDCLNT_STREAMOPTIONS`, `1` is `RAW`.

**Instruction-level recheck** (first 320 bytes of `0x18694ae80`, decoded by hand):

```
+0x6c  0f 28 05 30 30 15 03     movaps xmm0,[rip+0x3153030]   ; load the four dwords of props
+0x73  0f 29 45 e0              movaps [rbp-0x20],xmm0
+0x77  41 81 fe e9 03 00 00     cmp    r14d,0x3e9            ; a1 == 1001 ?
+0x7e  75 25                    jne    +0x25
+0x80  c7 45 e8 00 00 00 00     mov    dword [rbp-0x18],0    ; eCategory = Other
+0x87  eb 24                    jmp    +0x24
+0xa5  ff cb                    dec    ebx                   ; a1 - 1
+0xa7  66 83 fb 07              cmp    bx,7
+0xab  77 07                    ja     +0x07                 ; (a1-1) > 7 → skip
+0xad  c7 45 ec 01 00 00 00     mov    dword [rbp-0x14],1    ; Options = RAW
+0xb4  48 8b 01                 mov    rax,[rcx]             ; vtable
```

`[rbp-0x18]` / `[rbp-0x14]` are exactly the 3rd and 4th dwords of `props` = `eCategory` / `Options`. **Both paths write `Options = RAW`** (`a1==1001`, and `1<=a1<=8`). kuna flagged this region with `// branch-flip`, so I did an additional instruction-level recheck, and **the conclusion matches**.

### 6.3 What this counter-evidence overturns

`RAW` = bypass endpoint audio effects. **"Setting the Communications category" and "requesting RAW capture" are written into the same `AudioClientProperties`**, so one cannot conclude "it got the system AEC/denoise/AGC" from "it set Communications."

Two additional disproofs:

| What was checked | Result |
|---|---|
| **WebRTC APM** in `Weixin.dll` (`WebRtcAec` / `AecCore` / `EchoCancellationImpl` / `GainControlImpl` / `HighPassFilter` / `WebRtcVad` / `AgcManagerDirect` / `aec3` …) | **all zero hits**. Only `webrtc::MouseCursorMonitorWin` (screen sharing, not audio) |
| The `VoiceTyping` category (the one Windows designed literally as "voice input") | **0 hits** in `Weixin.dll` → WeChat uses `Communications`, not `VoiceTyping` |

### 6.4 Which module holds the capture code (exhaustive)

Each of these modules was checked for `SetCommunicationsCategory|wasapi_capture_thread|IAudioCaptureClient`:
`owl.dll`, `ilink_stream.dll`, `ilink2.dll`, `ilink_wrapper.dll`, `wcprobe.dll`, `XNet.dll`,
`shared_andromeda.dll`, `ConfSdk.dll`, `VoipEngine.dll`, `mmcronet.dll`, `roam_server.dll`
— **all zero hits**. The ADM capture code is **only in `Weixin.dll`**.

### 6.5 The uplink hop (newly located this time)

`xref --find "clicfg_xwechat_voice_input_ilink"` → VA `0x189ac7d28`, **only 1 reference**
(a read, at `0x186a704b0`). That function is a **config-key dispatch table**:
it builds the key name from the enum `a0 ∈ [0x24, 0x5a]` and reads it back as a bool (an unknown key takes a log branch that prints the key number).

The key-name constants are read directly from `.rdata` (**not** guessed from the decompiled text):

| VA | Content | Length |
|---|---|---|
| `0x189ac7d28` | `clicfg_xwechat_voice_input_ilink` | 32 |
| `0x189ac7cf8` | `clicfg_xwechat_voice_message_trans_ilink` | 40 (the `ns_ilink` string in the decompilation is its last 8 bytes) |

There are more keys of the same kind (`strings`, full):

```
clicfg_xwechat_voice_input_ilink          clicfg_xwechat_voice_input_opus
clicfg_xwechat_voice_message_trans_ilink  clicfg_xwechat_voice_message_trans_ilink_interval
clicfg_xwechat_voice_message_trans_ilink_packet_size
clicfg_xwechat_voice_message_trans_ilink_use_ylab
clicfg_xwechat_voice_msg_trans           clicfg_xwechat_voice_download_opus_config
clicfg_xwechat_chatinput_voice_key
```

**That is: voice input's uplink has two paths controlled by explicit switches — `ilink` and `opus`.**
This is consistent with the earlier packet capture "Opus / ~1.6 kB packets / `extshort.weixin.qq.com` + MMTLS";
**uplink = Opus over ilink to the cloud**, and this hop now has static evidence.

### 6.6 The voice-input feature's own naming (corroboration: no local capture/encode components)

The entire `VoiceInput*` family in `Weixin.dll` (`strings`, full):

```
ClientEnterVoiceInputSuccess/Fail   ClientExitVoiceInput
ClientStartVoiceInputComposition    ClientUpdateVoiceInputComposition
ClientEndVoiceInputComposition      ClientMsgNotifyVoiceInputStatus
VoiceInputSessionInfo               UpdateVoiceInputDiarization
IVoiceInputPlaceholderField … (the rest are all UI/listeners/dialogs/toast bars)
```

**There is no `VoiceInputCapture` / `VoiceInputRecorder` / `VoiceInputEncoder`.**
In other words: capture and encoding are **not** implemented by this feature itself but reuse the generic capture path — consistent with the judgment "ADM (`Weixin.dll`) + Opus (`VoipEngine.dll` exports `VoiceOpusStream_*`)."

### 6.7 `VoipEngine.dll`'s NN frontend: confirmed to be **internal to the module**

`VoipEngine.dll` does contain a full Tencent in-house frontend + an ASR output tap:

```
Frontend: mcfusion_aec(6)  cfn_ns(3)  wave_agc(4)  tfunet(2)  NNAEC(16)
      Aec_Init(8)  AudioDataResampler(6)  wave_vad(7)  IWaveAgc(1)
ASR: XVE_GetAudioDataForAsr  XVE_SetAsrOutData  aecmAsrOutBuff
      noAecAsrOut  stAsrResampler_Init  mcfusion_aec_16k_asr.xnet
```

**But among all 64 exports of `VoipEngine.dll`, there is not a single `XVE_*` / AEC / AGC / VAD / ASR**:

```
Voip engine: CVoipEngine  CreateChannelInstance  CreateEngineInstance  CreateSpeedTestChannelInstance
Codecs     : VoiceOpusStream_{Create,Init,Decode,Reset,Destroy,GetChannels,GetSampleRate,SetControl,Uninit}
          VoiceOpus_{Create,CodeToSampleRate}   SKP_Silk_SDK_*   VCodec2/3*   OfflineDecoder*
Image/photo: wxam_*  photo_sdk_*  CreatePhotoFrm*  AttachAigcToPic
```

So `Weixin.dll` **cannot call by name** that NN frontend and ASR tap — they are internal to `VoipEngine`
(serving calls and their captions), **which supports v2's exclusion**. (`VoiceOpusStream_*` is exported,
so `Weixin.dll` can use it for Opus encoding, which matches `clicfg_xwechat_voice_input_opus` exactly.)

### 6.8 Reproduction commands

```bash
WRE=/home/wangyi/wre-target-kunapath/debug/wre
export WRE_KUNA_BIN=/home/wangyi/wre-wt-r1/.tools/kuna/kuna
V="/mnt/c/Program Files/Tencent/Weixin/4.1.15.13/Weixin.dll"

# Capture-initialization function
$WRE xref "$V" --find "SetCommunicationsCategoryAndMaybeRawCaptureMode" --boundaries --timeout 2400
$WRE decompile "$V" --symbol 0x18694ae80 --timeout 1200 --show 20000

# Uplink switches
$WRE xref "$V" --find "clicfg_xwechat_voice_input_ilink" --boundaries --timeout 2400
$WRE decompile "$V" --symbol 0x186a704b0 --timeout 1200 --show 9000
```

Reading the `.rdata` constant (**this step is the hard evidence for "what the category is"**; do not rely only on the decompiled text):

```python
IB=0x180000000; RD_RVA,RD_FO=0x754d000,0x754b800   # obtained from `wre sections`
foff=lambda va: RD_FO+(va-IB-RD_RVA)
import struct
b=open(V,'rb').read()
print(struct.unpack_from("<IIII", b, foff(0x189a9df20)))   # → (16, 0, 3, 0)
print(b[foff(0x189ac7d28):foff(0x189ac7d28)+40])           # → clicfg_xwechat_voice_input_ilink
```

### 6.9 Still unresolved (honest list)

1. **Whether voice input goes through this ADM capture path at all** — the path exists in `Weixin.dll`, but **there is not yet evidence pinning it to voice input**. Possibilities: (a) it uses it; (b) it uses another path I have not found.
2. **Whether there is any preprocessing on the capture side** — the system APO is blocked by RAW, and it has no APM of its own. It may be **truly nothing**
   (raw audio straight to the cloud), or it may go through some path inside `VoipEngine` that I have not located.
   Note that `VoipEngine`'s ASR tap not being exported ≠ not being called: it may have an **exported** entry whose name does not contain `Asr`/`AEC`.
3. **Whether `AUDCLNT_STREAMOPTIONS_RAW` is actually accepted at runtime** — the code only logs and does not fall back;
   when the endpoint does not support RAW, Windows will make this `SetClientProperties` fail,
   and **in that case not even the Communications category takes effect**. This can only be verified at runtime.
4. Items 1–3 above all point to the same experiment: **runtime observation** (`bp`/`uprobe` and the like, or ETW)
   — static analysis has bottomed out here.

## 7. Runtime measurements (evening of 2026-09-27, second experiment)

### 7.1 The `bp` / `uprobe` route is a dead end (conclusion first, so others need not retry)

| Means | Mechanism | Why it does not work on WeChat |
|---|---|---|
| `wre bp` | ptrace + DWARF symbols | ptrace is a Linux mechanism; WeChat is a Windows process |
| `wre uprobe` | tracefs | tracefs is a Linux kernel mechanism; and the WSL kernel does not even mount `/sys/kernel/tracing` |

Evidence: in WSL there are 58 processes and `Weixin` gets **0** hits — Windows processes simply do not exist in the WSL kernel. This is not a permissions problem (measured `elevated = True`) but an **operating-system boundary**.

### 7.2 A thread start-address probe (read-only, non-invasive)

The workaround: `NtQueryInformationThread(ThreadQuerySetWin32StartAddress=9)`.
It is **readable cross-process**, and unlike thread names it is not limited by "Tencent uses the old-style `SetThreadName`."

Two pitfalls hit (to save others trouble):

1. `GetThreadDescription` **cannot read Tencent's thread names** — it goes through the old-style path `RaiseException(0x406D1388)`
   (`VoipEngine.dll` even exports its own `SetThreadName`). 128 threads, **0 names read**.
2. `ThreadQuerySetWin32StartAddress` requires **`THREAD_QUERY_INFORMATION` (0x0040)**;
   using `THREAD_QUERY_LIMITED_INFORMATION` (0x0800) returns `0xc0000022` (STATUS_ACCESS_DENIED).

Script: `%TEMP%\wxthreads2.ps1` (each sample prints NEW/CNT/TICK; TICK is one line per second with the CPU seconds, to ease aligning the timeline).

### 7.3 Result: the uplink hop, confirmed at runtime

Three voice inputs; the signature is **perfectly reproducible**. At the very moment each begins (the two runs at t=127.2s and t=157.4s are identical line for line), the following appear at once:

```
NEW  ilink_stream.dll+0xa4d20     <- ilink, uplink transport
NEW  mmcronet.dll+0x11df40  x2    <- Cronet network stack
NEW  Weixin.dll+0x637ab0    x2    <- generic thread trampoline (not a signature)
NEW  ntdll.dll+0x1a2e0            <- thread-pool worker
```

Then a string of short-lived `Weixin.dll+0x11c2f0` threads. Thread count 128 → 133–138, CPU about **0.35 cores**, lasting 8–10 seconds.

**This confirms the static conclusion of §6.5**: voice input's uplink = **ilink** (+ Cronet).

**But to be honest about what it cannot prove**: `Weixin.dll+0x637ab0` / `0x11c2f0` are both **generic thread trampolines**
(`sub_180637ab0` is just the MSVC thread-proxy set `GetCurrentThread` + `DuplicateHandle` + `SetLastError`),
which **only says "a C++ thread was started," not which subsystem**. So "does capture go through the ADM" is **not answered by this probe**.

The module list cannot distinguish either: `MMDevAPI.dll` / `AudioSes.dll` / `winmm.dll` **are all three present** in the process (156 modules).

### 7.4 Four-category WASAPI controlled experiment — **this overturns all of v2/v3's benefit premises**

The "is it worth doing" experiment at the end of `docs/voice-wasapi-capture-eval.md` was done directly, with a different approach: **four capture clients open the same endpoint simultaneously** (so they see the same acoustic signal and are comparable sample by sample), each set to a different `AudioClientProperties`. Script `%TEMP%\wasapi4cat.ps1`.

**Result: `IAudioClient2::SetClientProperties` returns `E_INVALIDARG (0x80070057)` on this machine.**

First ruling out "did I write it wrong" — using **four independent controls** on the same interface to prove the call path is correct:

| Control | Expected | Measured |
|---|---|---|
| `Initialize` | S_OK | `0x00000000` ✓ |
| `GetBufferSize` | S_OK + a reasonable frame count | `0x00000000`, 96000 frames = 2s@48k ✓ |
| `GetMixFormat(NULL)` | failure (E_POINTER) | `0x80004003` ✓ |
| `GetService` when not initialized | `AUDCLNT_E_NOT_INITIALIZED` | `0x88890001` ✓ |
| `GetBufferSizeLimits` after Initialize | `AUDCLNT_E_ALREADY_INITIALIZED` | `0x88890002` ✓ |

All four controls return **semantically correct** HRESULTs ⇒ vtable slot 15 really is `SetClientProperties`, and the call path is correct.

Then ruling out other explanations one by one:

| Variable | What was tried | Result |
|---|---|---|
| Endpoint | **all 7 active endpoints** (2 capture + 5 playback) | all E_INVALIDARG |
| Call order | before / after Initialize | both E_INVALIDARG |
| Struct buffer | manual `AllocHGlobal` vs `Marshal.StructureToPtr` | both E_INVALIDARG |
| `cbSize` | 4/8/12/16/18/20/24/28/32/64 | all E_INVALIDARG |
| Category | Other(0) / Communications(3) / Media(11) / VoiceTyping(14) | all E_INVALIDARG |
| `Options` | NONE(0) / RAW(1) | all E_INVALIDARG |
| Struct definition | checked against the MSDN text: `{UINT32 cbSize; BOOL bIsOffload; AUDIO_STREAM_CATEGORY eCategory; AUDCLNT_STREAMOPTIONS Options;}` = **16 bytes** | consistent with the measured `Marshal.SizeOf` = 16 |

(`SetClientProperties(NULL)` → E_INVALIDARG is a **documented** return value, not an anomaly.)

### 7.5 What this conclusion means for WeChat

**Key**: we **read WeChat's own `AudioClientProperties` constant out of its `.rdata`** (VA `0x189a9df20`)
= `{16, 0, 3, 0}` — **field-for-field identical** to the struct that "gets rejected as soon as it is passed in" above.

And WeChat's code (§6.2) **only logs; it does not fall back, does not retry**:

```c
hr = client->SetClientProperties(&props);
if (FAILED(hr)) log("%s => (ERROR: IAudioClient2::SetClientProperties=[%s])", ...);
```

⇒ **On this machine, WeChat's call fails just the same, and it silently swallows the failure.**

Therefore:

- WeChat got **neither** the `Communications` category **nor** `RAW`;
- v2/v3's "WeChat enjoys the system AEC/denoise/AGC via the Communications category" — **does not hold**;
- A more important corollary: **the idea of switching SideDesk to WASAPI + Communications category to "get the system APO for free" cannot even be set on this machine** —
  even if you write out all the P/Invoke per `voice-wasapi-capture-eval.md`, that call will fail silently.

**Residual uncertainty (must be stated)**: I cannot prove "it also necessarily fails inside the WeChat process" — I only proved "the same struct, the same interface, on all 7 endpoints of this machine, necessarily fails from a PowerShell process." In theory WeChat's process context could differ (e.g. COM apartment model, token). This is the only gap in the conclusion. Also: no known 24H2-related regression was found online (this machine is Windows 11 24H2 / 26100.9457).

### 7.6 Still unanswered

1. **Whether WeChat's capture goes through the ADM at all** — the runtime thread probe cannot answer (generic trampolines), nor can the module list.
2. **Whether there is any preprocessing on the capture side** — it now looks more likely to be "**truly nothing**" (the category cannot be set, nor can RAW,
   and it has no APM of its own), but this is still not confirmed end to end.
3. To nail down 1 and 2, only **in-process** means remain (injection / attaching a debugger / an ETW session) — all invasive, requiring a separate decision.

### 7.7 ETW: it can start a session, but cannot capture what we need

`Microsoft-Windows-Audio {AE4BD3BE-F36F-45B6-8D21-BDD6FB832853}` can start a trace session
(296 MB / 250k records in 10 seconds), but:

- The CSV exported by `tracerpt` **does not decode event names** (Event IDs are all 0); it gives only Task/Opcode numbers.
  Reading the ETL with `Get-WinEvent` can decode, but over 250k records it **does not finish within 600 seconds**.
- The provider literally has a **`CaptureMonitor`** keyword (`0x2000000000000000`),
  and `Microsoft-Windows-Audio/CaptureMonitor` is also **an event-log channel** (`IsEnabled=True`).
  **But this channel does not record shared-mode capture**: we opened a capture **ourselves** (`n=144480` samples, which definitely existed),
  and the channel's `RecordCount` was **0** both before and after. ⇒ unusable as an instrument.

**Conclusion: the ETW route yields nothing with the current toolset.** To make it useful, one would have to write a custom ETW consumer that filters by PID/keyword before parsing (`logman` cannot express PID filtering and can only dump everything to disk).

### 7.8 WRE's Windows collection leg — this leg works, and it was built precisely for this wall

**Key finding**: in the WRE repository, `crates/wre-agent/` is the **cross-platform collection agent**, and the very first sentence of its source names exactly the wall hit this time:

> The `wre` on the WSL/Linux side cannot read Windows processes (**across a kernel boundary**), while collection capabilities like `ReadProcessMemory` /
> Toolhelp **must be invoked by a process on the Windows side**. This agent is that leg.

Moreover `crates/wre-collect` is positioned as "( `meta.txt` + `*_rva0x*.bin` ) → `wre dyn-mem` to analyze directly — **a closed loop from collection to analysis**."

**There is already a cross-compiled Windows build** (no need to build it yourself):

```
wre-target-kunapath/x86_64-pc-windows-gnu/debug/wre-agent.exe      # PE32+ x86-64
```

A line-oriented JSON protocol, verbs: `describe` / `list` / `read` / `read-batch` / `dump` / `dump-select`.
**Agent-side discipline (from the source): read-only — does not write target memory, does not inject, does not debug; breakpoints are out of scope**
(`describe` truthfully states "breakpoints not implemented: requires a debugger or a kernel driver").

Coordinate contract (stated plainly in `proto.rs`): **on the wire it is a VA, on disk it is an RVA**;
in `p_<segment name>_rva0x<hex>.bin`, `<hex> = addr − meta.base`, where `meta.base` is the base of the **main module (.exe)**.

#### Measured: dump works, read works

```
$ echo '{"protocol":1,"verb":"dump","pid":32868,"out_dir":"...","main_only":true}' | wre-agent.exe
{"below_base_segments":0,"bytes":2956656,"segments":9,...}
meta.txt: pid=32868 / image=...\Weixin.exe / base=0x7ff68fb70000 / size=0x2cda30 / written=0x2d1d70
```

#### Measured: reading live-process memory by static address, byte-for-byte comparison

Using `read-batch` to read the **exact addresses** located by static analysis (runtime base of `Weixin.dll` `0x7ff925cf0000`) and compare against the on-disk file — **6/6 byte-for-byte identical**:

| Target | RVA | Result |
|---|---|---|
| `sub_18694ae80` function head (capture initialization) | `0x694ae80` | match |
| **`AudioClientProperties` constant** | `0x9a9df20` | match → live parse = `{16, 0, **3**, 0}` |
| the `clicfg_xwechat_voice_input_ilink` string | `0x9ac7d28` | match |
| the `SetCommunicationsCategoryAnd...` string | `0x9a9ea78` | match |
| `sub_186a704b0` function head (config-key dispatch) | `0x6a704b0` | match |
| `sub_180637ab0` function head (thread trampoline) | `0x637ab0` | match |

**The value of this verification**: what static analysis describes **is the very binary that is running** — no hot patches,
no in-memory unpacking, no swapped build. The `eCategory = 3` from §6 now has live evidence.

#### But this route cannot answer Q1 either

`read` / `read-batch` can only **read**. Answering "did voice input call `sub_18694ae80`"
requires a **breakpoint** — which the agent explicitly does not provide ("requires a debugger or a kernel driver").
The agent does advertise `write` / `write-batch` ("bypass page protection, for patching"), but that is **modifying target memory**,
outside this document's read-only discipline, and the risk is **crashing the WeChat the user is using**.

**Judgment: not worth doing.** The product question (whether to change SideDesk's capture path) was settled by 7.4,
and what remains is pure forensic curiosity; risking a WeChat process in active use for this answer is not worthwhile.

### 7.9 But the patch experiment was done after all — and the conclusion is **negative**

The user insisted on doing it, so it was done, and it **worked** (`wre-agent`'s `write` verb is usable,
and `write`'s request field is `bytes_hex`, not `bytes`).

**Method: canary patch.** Change the target function's 5-byte entry to `E9 rel32` jumping to a
**`0xCC` padding hole** in `.text` (RVA `0x69029ce`, measured all `0xCC` live, not guessed), with a 26-byte stub in the hole:

```
48 B8 <canary address>    mov rax, imm64          ; rax is volatile, nobody reads it at the entry
C7 00 BE BA FE CA         mov dword [rax], 0xCAFEBABE
<original 5 bytes>        replay the overwritten instructions
E9 <rel32>                jump back to entry+5
```

**Key property: the stub fully preserves the original semantics** (the original instructions execute as usual, the argument registers rcx/rdx/r8/r9 are untouched,
`mov` does not change the flags), so **even if the patch is left behind, WeChat's behavior is completely unchanged**.
The canary lands in a 410-byte all-zero region inside `.data` (verified to be 0 before and after the write); the write order is
**hole first, then entry** (reversed, the intermediate state would jump into `int3` padding), and the restore order is the reverse.
The whole "patch → wait for trigger → read canary → restore" is wrapped in **one script's `try/finally`**.

#### Positive control (prove the mechanism works before trusting a "no hit")

Using **`sub_180637ab0` (the thread-start trampoline)** as the target — it is the generic MSVC thread proxy,
WeChat starts threads all the time, **no manual trigger needed**:

```
Target function RVA 0x637ab0   window 90s
Original entry bytes: 5541574156
Result: HIT! The canary was written at second 15 => the mechanism works
Restore check entry: 5541574156 | hole all CC: True | canary 0: True
```

**The mechanism works end to end**, and the restore is clean.

#### Main experiment: `sub_18694ae80`

Same script, with the capture-initialization function as the target. The patch was **confirmed active** (entry `e9497bfbff`),
the user **completed one voice input** within the window, and reading back:

```
Entry still in patched state: e9497bfbff
Canary 16 bytes: 00000000000000000000000000000000
```

**⇒ During voice input, `sub_18694ae80` was not called.**

**The meaning of this negative result**: WebRTC ADM capture code does exist in `Weixin.dll` (§6),
but **voice input does not go through it** — at least not through this "set category/RAW" entry.
This is directionally consistent with 7.4's conclusion: WeChat got neither `Communications` nor `RAW`, because it **never even reached that step**.

**Three boundaries that must be stated**:

1. It proves only "**not called during the voice-input session**," not "never called" —
   the ADM object may be **built at startup and resident**, in which case this entry is traversed only once shortly after boot.
2. It disproves only **this one entry**. If the ADM path has another capture entry, this experiment cannot see it.
3. The stub was proven valid by the positive control, so the "no hit" is not a broken stub.

**One important incidental fact**: `sub_186948800` (the logging function) begins with `if (!*(int8*)(a0+0x270)) return;`
— an object-level logging switch. On top of that, `mm_*.xlog` is measured to be **encrypted** (entropy 8.00; `78 9c` appears 361 times
in 26.11 million bytes ≈ the random expectation), and `OutputDebugString` is **not imported** —
**the logging avenue is closed for forensics as a whole**.

## 8. Multi-target tracing: measuring 11 functions in one voice input (2026-09-27/28)

### 8.1 Method: instruction-boundary-safe detour + counters

A 22–27-byte stub is written at each target function's entry:

```
48 B8 <counter address>   mov rax, imm64        ; rax is volatile, nobody reads it at the entry
FF 00                     inc dword [rax]       ; modifies only the flags; per the x64 ABI, EFLAGS is volatile
<original N bytes>        replay the overwritten instructions
E9 <rel32>                jump back to entry+N
```

**Three safety gates (the second was added only after hitting a pitfall)**:

1. **The overwritten length must land on an instruction boundary**: N = the boundary accumulated to ≥5 bytes when
   disassembling the real bytes with `objdump -D -b binary -m i386:x86-64` (measured as 5/5/5/6/7/10 bytes),
   with the excess padded with NOPs.
   > ⚠️ **The first version used a fixed 5 bytes and crashed WeChat once.** `ilink_stream.dll+0xa4d20` begins with
   > `40 53` (push rbx) + `48 83 ec 20` (sub rsp,0x20, **4 bytes**); overwriting only 5 bytes would cut it into
   > "`push rbx` + `sub rsp, <next byte>`", and the next byte happens to be the jmp's `E9` opcode — so the stub ran
   > wild, executing into the adjacent slot's `00 48 56` (`add byte ptr [rax+0x56], cl`, rax=0) → writing to address 0x56 → AV.
   > The minidump records: `code=0xC0000005, address inside the hole 0x7ff92cd9ea0c, writing 0x56`.
2. **Forwarder thunks must be overwritten in full and relocated**: all 5 `winmm!waveIn*` exports are `48 FF 25 <disp32>`
   (7 bytes, `jmp qword ptr [rip+disp]`). Overwrite the whole instruction, and in the stub replay the same instruction but
   **recompute the RIP displacement** (`disp_new = disp_old + addr_old − addr_new`).
3. **If the replay window contains RIP-relative addressing and is not a forwarder → drop it outright**
   (`VoipEngine`'s two Opus entries `lea rdx,[rip+…]` fall in this class; dropped this round).

Two further engineering constraints: before patching, **first read the live bytes and compare against the file** (abort on mismatch);
the restore goes through `try/finally` and **runs unconditionally** (a restore was once missed because "the batch write failed but the success flag was not set").

### 8.2 Result (one voice input, a new process after a WeChat restart)

| # | Target | Delta | Reading |
|---|---|---|---|
| 1 | `Weixin.dll+0x637ab0` thread-start trampoline **[control]** | **+2** | the mechanism is working |
| 2-6 | `winmm!waveInOpen/waveInStart/PrepareHeader/AddBuffer/Close` | **all 0** | **not WinMM capture** |
| 7 | `MMDevApi!DllGetClassObject` | **+8** | WASAPI's COM entry is used heavily |
| 10 | `ilink_stream.dll+0xa4d20` uplink thread entry | **+1** | uplink = ilink (confirmed at runtime again) |
| 11 | `Weixin.dll+0x6a704b0` clicfg key dispatch | **+3** | config is read every session |
| 12 | `Weixin.dll+0x694ae80` ADM set-category | **+1** | **see 8.3 — revises 7.9's conclusion** |
| 0 | `Weixin.dll+0x21ca4f0` ClientEnterVoiceInputSuccess | +0 | see 8.2.1 |

#### 8.2.1 The scope of this measurement: **the microphone was off at the time**

The 8.2 capture happened during a **voice-input attempt with the microphone not enabled** (confirmed afterward by the user).
So it records the **initiation path**, not a complete successful session:

- The **initialization** of each stage did run (clicfg reads config, MMDevApi activation, ADM builds the capture object, ilink starts threads);
- but **there was no audio**, hence no uplink data, no cloud response, and `ClientEnterVoiceInputSuccess` did not fire.

**This does not affect 8.3's conclusion** (the ADM one really was called), but it means the `+0` items must be read separately:
`winmm!waveIn*` all 0 is a **strong disproof** (if it went through WinMM, `waveInOpen` would come first regardless of audio);
whereas `ClientEnterVoiceInputSuccess` being 0 **only means this session did not complete**, and cannot be taken as "this callback is not involved."

**Not yet done**: a control measurement of a session **with a working microphone and actual text output**. Only that can
pin down "which stage appears only on the success path" (especially Opus encoding and `ClientEnterVoiceInputSuccess`).

### 8.7 Successful-session control (2026-09-28, working microphone, text output confirmed)

All 13 targets set (including bringing back the targets with RIP-relative addressing — see 8.8). The right column is this session that **actually produced text**:

| # | Target | Mic off (8.2) | **Mic on · text out (8.7)** | Reading |
|---|---|---|---|---|
| 1 | thread-start trampoline **[control]** | +2 | **+2** | the mechanism is working |
| 2-6 | `winmm!waveIn*` ×5 | all 0 | **all 0** | **definitely not WinMM** (still 0 even with text output; the disproof strengthens) |
| 7 | `MMDevApi!DllGetClassObject` | +8 | **+8** | WASAPI |
| 8 | `VoipEngine!VoiceOpusStream_Create` | not targeted | **0** | ← this API is not used |
| 9 | `VoipEngine!VoiceOpus_Create` | not targeted | **+1** | **encoding uses the `VoiceOpus_*` family** |
| 10 | `ilink_stream` uplink thread entry | +1 | **+1** | uplink = ilink |
| 11 | `clicfg` key dispatch | +3 | **+3** | config is read every session |
| 12 | `sub_18694ae80` ADM set-category | +1 | **+1** | see below |
| 0 | `ClientEnterVoiceInputSuccess` | 0 | **0** | **still 0 even with text output** — see below |

**Three conclusions/corrections**:

1. **`ClientEnterVoiceInputSuccess` is simply not on voice input's text path.**
   This time it **did produce text**, and it is still **0**. So it **cannot serve as a control for "session success"** —
   using it as a control bit in the 8.2 round was wrong (the reservation in 8.2.1 can now be settled).
   Incidentally: the family of strings `ClientEnter/ExitVoiceInput`, `Client*VoiceInputComposition`
   cited earlier in this document is the **XEditor app-side session/UI state machine**, not "the voice-input main path."
2. **Encoding uses `VoipEngine!VoiceOpus_Create` (the `VoiceOpus_*` family), not `VoiceOpusStream_*`.**
   `VoiceOpusStream_Create` = 0 and `VoiceOpus_Create` = +1, negative and positive within the same session,
   so the distinction is reliable. (This document previously listed `VoiceOpusStream_*` as a candidate; it is now corrected to `VoiceOpus_*`.)
3. **`sub_18694ae80` is +1 in two consecutive sessions, inconsistent with the 0 in the 7.9 canary experiment.**
   The two measured **different process instances**: the 7.9 canary was installed on a process that
   had **already done several voice inputs beforehand**, whereas this one is **a new process after a crash-restart**, with two consecutive sessions.
   All that can be said is "**this entry really does get called, and not only on the first time in a process**";
   why 7.9's was 0 **is not explained clearly, and is recorded honestly here** — do not paper it over with "initialized once at startup."

### 8.8 Generalized RIP relocation (bringing back the two targets dropped last round)

8.1's 3rd safety gate ("drop anything with RIP-relative addressing") was too conservative. x86-64 RIP-relative addressing
**is always disp32** and **is the instruction's last 4 bytes** — so as long as you can locate the instruction boundary,
relocation is just changing those 4 bytes:

```
disp_new = disp_old + addr_old_insn − addr_new_insn
```

`VoipEngine`'s two `sub rsp,0x48 | lea rdx,[rip+0x92a795]` (cover=11) are brought in on this basis,
and a **runtime self-check** was added: after writing the patch, read back the bytes in the stub and verify
`(old position + instruction length) + old displacement == (new position + instruction length) + new displacement`
(i.e. **the target address must be unchanged**). This round: `RIP relocation check ✓ (7 targets / 7 sites)`, 13 targets, zero dropped.

### 8.3 Correction to 7.9: the ADM one **really was traversed**, only "once per process"

The 7.9 canary experiment measured `sub_18694ae80` **not called**, yet this round measured **+1**. The difference lies in **process state**:

- The WeChat instance in 7.9 had **already done several voice inputs beforehand** → the ADM capture object
  was **already built and resident**, and this "set category/RAW" entry is traversed only once at **first** initialization, never again afterward;
- this round is **a brand-new process after a crash-restart** → the first voice input triggered ADM initialization → **+1**.

This is exactly the 1st boundary that 7.9 itself wrote down ("proves only not called during the session, not never called;
the ADM object may be built at startup and resident") — now confirmed.

**⇒ Corrected conclusion: WeChat voice input's capture really does go through the WebRTC ADM (WASAPI) path**,
and `SetCommunicationsCategoryAndMaybeRawCaptureMode` is called once at the first capture initialization in a process.
(And 7.4 still holds: that call **necessarily returns E_INVALIDARG** on this machine, so neither the category nor RAW **was set**.)

### 8.4 The full picture of voice-input text (as of 2026-09-28)

```
Hold Ctrl+Win
  └─ entry/orchestration (Weixin.dll)
       ├─ clicfg key dispatch sub_186a704b0        ← measured +3, config read every session
       │    └─ clicfg_xwechat_voice_input_ilink / _opus  decides the uplink path and encoding
       ├─ WebRTC ADM capture (WASAPI)
       │    ├─ MMDevApi!DllGetClassObject     ← measured +8
       │    ├─ IAudioClient2::SetClientProperties (Communications + RAW)
       │    │    ⚠ always E_INVALIDARG on this machine ⇒ neither category nor RAW was set (7.4)
       │    └─ winmm!waveIn*                  ← measured all 0, **not WinMM**
       └─ uplink: ilink (ilink_stream + Cronet threads) ← measured +1
            └─ Opus encoding (VoipEngine!VoiceOpusStream_* exports; not targeted this round)
                 └─ cloud ASR  ← recognition is in the cloud, no local NN frontend
                      └─ text returned → XEditor injects into the input box
```

### 8.5 Two stages still not directly measured

1. **Opus encoding**: `VoipEngine!VoiceOpusStream_Create` / `VoiceOpus_Create` were dropped because the replay window contained
   RIP-relative addressing. Measuring them requires RIP-displacement relocation first (same method as 8.1's item 2; not hard, just not done).
2. **Cloud ASR and text return**: goes over the network and is encrypted (MMTLS), so it cannot be observed locally; it can only be
   reflected indirectly by callbacks like `ClientEnterVoiceInputSuccess`.

### 8.6 Reproduction

```bash
# requires wre-agent.exe (the cross-compiled Windows collection leg, read-only)
python3 patchtrace3.py <Weixin main-process PID> <wait seconds>
# after arming, hold Ctrl+Win and speak a sentence; the script detects the ilink uplink thread moving, then concludes and auto-restores
```

Script location: `/home/wangyi/patchtrace3.py`. Depends on `objdump` (to get instruction boundaries) and `wre-agent` (to read/write live memory).
