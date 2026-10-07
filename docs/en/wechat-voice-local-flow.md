# WeChat PC voice input: client **local** flow (empirically organized)

> **English edition.** Source of truth: [wechat-voice-local-flow.md](../wechat-voice-local-flow.md) (Chinese). Translated 2026-10-07. The Chinese version is authoritative; this translation follows on a best-effort basis.

- Date: 2026-09-28
- Subject: WeChat PC 4.1.15.13 (`C:\Program Files\Tencent\Weixin\4.1.15.13`)
- Method: static forensics (WRE + Kuna) + **runtime measurement** (`wre-agent` read-only-attaches to live memory +
  a self-written multi-target canary tracer; 7/15 function entries counter-stubbed)
- **This file only covers the "local" stretch**: from pressing the hotkey to the audio leaving the machine. Cloud recognition itself is not observable.

> **Evidence-level labels**: each conclusion is suffixed with [measured] / [static] / [inferred].
> [measured] = measured in the live WeChat process; [static] = read out of the binary;
> [inferred] = deduced from the former two, **not directly verified**.

---

## 1. One-sentence overview

```
hold Ctrl+Win
  │
  ├─① session orchestration (Weixin.dll)      read config, build session state
  ├─② capture (WASAPI / WebRTC ADM)           grab the microphone, **explicitly wants raw audio**
  ├─③ encoding (VoipEngine.dll)               Opus
  └─④ uplink (ilink + Cronet)                 goes out to Tencent Cloud's ASR
                                               (not observable locally after this)
```

**Local audio pre-processing: none.** No self-developed DSP, no WebRTC APM, and system APO **is explicitly turned off by itself**.
WeChat is **sending up raw microphone audio**; recognition quality relies on **the cloud large model**. [measured + static]

---

## 2. Ring-by-ring detail

### ① Session orchestration — `Weixin.dll`

| Fact | Evidence |
|---|---|
| The orchestration code is in the **`Weixin.dll` main module**, not a plugin — source file names like `xeditor_app_voice_input_bridge.cc`, `xeditor_app.cc`, `xeditor_pbmsg_util.h` are compiled in directly | [static] |
| There is a **config-key dispatch table** `sub_186a704b0` (RVA `0x6a704b0`): it composes the key name by enum `a0 ∈ [0x24,0x5a]` then reads it as a bool | [static] |
| That dispatch table is **called 3 times per voice-input session** | [measured] +3 |
| Among the keys it reads are **`clicfg_xwechat_voice_input_ilink`** and **`clicfg_xwechat_voice_input_opus`** — i.e. the two switches "uplink via ilink" and "use Opus" | [static] |
| The same key family also has `clicfg_xwechat_voice_message_trans_ilink*` (**voice message transcription**, another feature) | [static] |

**An easy misjudgment**: the large family of strings `ClientEnter/ExitVoiceInput`, `ClientStart/Update/EndVoiceInputComposition`,
`VoiceInputSessionInfo`, `IVoiceInput*` is the **XEditor app-side session/UI state machine**.
Among them `ClientEnterVoiceInputSuccess` (RVA `0x21ca4f0`) is **0 in every voice input I measured —
including the runs confirmed to produce characters**. ⇒ **It is not on the "producing text" chain, and must not be used as a success flag.** [measured]

### ② Capture — WASAPI, and it **explicitly wants raw audio**

The capture initialization function `sub_18694ae80` (RVA `0x694ae80`), decompiled + reviewed at the instruction level:

```c
sub_18694ae80(ADM object a0, int a1 /*channels*/) {
    log("%s({channels=%d})", "SetCommunicationsCategoryAndMaybeRawCaptureMode", a1);

    // QueryInterface to get IAudioClient2 (the IID literal appears only once in the whole DLL)
    hr = (*(a0 + 0x210))->QueryInterface(IID_IAudioClient2, &client);

    props = *(AudioClientProperties*)0x189a9df20;   // {cbSize=16, bIsOffload=0, eCategory=3, Options=0}
    if (a1 == 1001)          props.eCategory = 0;    // AudioCategory_Other  ← measured to take this path
    if (a1 == 1001 || 1<=a1<=8) props.Options = 1;   // AUDCLNT_STREAMOPTIONS_RAW

    hr = client->SetClientProperties(&props);        // vtable +0x80
    if (FAILED(hr)) log("... (ERROR: IAudioClient2::SetClientProperties=[...])");  // log only, no fallback
}
```

**Runtime measurement (the hardest part of this section)**:

| Measurement | Result |
|---|---|
| How many times this function is called per session | **1** (stub count) |
| What the passed-in `a1` is | **1001** (change the stub to `mov [rax],edx` to read the arg directly; `0x8903e9 & 0xFFFF`) |
| Did `SetClientProperties` succeed or fail | **succeed** (counter planted on the success/failure branches after the call; the branches are mutually exclusive: failure 0 / success +1) |
| `winmm!waveInOpen / waveInStart / PrepareHeader / AddBuffer / Close` | **all 0** — also 0 in the session that produced characters |

**⇒ Conclusion**: `a1 = 1001` is a sentinel value in the code, corresponding to
**`AudioCategory_Other` + `AUDCLNT_STREAMOPTIONS_RAW`**.
That is, WeChat **actively** requests "raw capture": neither the `Communications` category nor **passing through endpoint effects (APO)**.
The capture API is **WASAPI (WebRTC ADM)**, **not WinMM**. [measured]

**Static corroboration**:

- The `Communications` property literal `0x189a9df20` is referenced **only once** in the whole DLL (this function above);
  there is another identical literal `0x1899d4640`, **referenced 0 times (dead data)**
- The `IAudioClient2` IID literal appears **only once** in the whole DLL (also this function)
- ⇒ **`Weixin.dll` does not set the `Communications` category on any stream** [static]

**Known residual hole**: if the property and IID are **inline-constructed** on the stack with `mov` immediates, this bypasses the literals above.
Cannot be 100% ruled out (uncommon for a compiler), but **doesn't affect this section's measured conclusion** — `a1 = 1001` was measured directly.

### ③ Encoding — `VoipEngine.dll` (dynamically loaded)

| Fact | Evidence |
|---|---|
| In the voice-input session, **`VoipEngine!VoiceOpus_Create` is called 1 time** | [measured] +1 |
| In the same session, **`VoipEngine!VoiceOpusStream_Create` is 0** | [measured] |
| ⇒ **Encoding goes through the `VoiceOpus_*` family, not `VoiceOpusStream_*`** | [measured] |
| `VoipEngine.dll`'s exports do include `VoiceOpus_Create` / `VoiceOpusStream_*` / `SKP_Silk_SDK_*` / `VCodec*` | [static] |
| `VoipEngine.dll` does **not export** any `XVE_*` / AEC / AGC / VAD / ASR symbols — its internal Tencent NN front end (`mcfusion_aec` / `cfn_ns` / `wave_agc` / `NNAEC` / `wave_vad`) and ASR tap (`XVE_GetAudioDataForAsr`, `mcfusion_aec_16k_asr.xnet`) are **unreachable by name**, and serve calls/subtitles | [static] |

### ④ Uplink — ilink + Cronet

| Fact | Evidence |
|---|---|
| The uplink thread entry `ilink_stream.dll+0xa4d20` is **entered 1 time per voice-input session** | [measured] +1 |
| At **the very moment voice input starts** (three independent sessions, identical signature every time), simultaneously created: `ilink_stream.dll` thread ×1 + `mmcronet.dll` (Cronet) thread ×2 | [measured] |
| The config switches `clicfg_xwechat_voice_input_ilink` / `_opus` are read by ①'s dispatch table | [static] |
| ⇒ **Uplink = Opus over ilink to the cloud**, consistent with the captured "Opus / ~1.6 kB packets / `extshort.weixin.qq.com` + MMTLS" | [measured + inferred] |

**A pitfall of the thread start-address probe (recorded for reference)**: the two **new-thread entries** `Weixin.dll+0x637ab0` / `+0x11c2f0` are **generic trampolines**
(the MSVC thread proxy of `GetCurrentThread` + `DuplicateHandle` + `SetLastError`), which
**merely indicate "a C++ thread was spawned", not which subsystem**. What is discriminating are the **cross-module** ones
(`ilink_stream` / `mmcronet`). Also, Tencent uses the old-style `SetThreadName` (via `RaiseException(0x406D1388)`), so
`GetThreadDescription` **cannot read the name** (0 read out of 128 threads). [measured]

### ⑤ Cloud ASR and text return — **not observable locally**

- Recognition is **in the cloud**; locally there is no NN front end [measured: self-developed DSP and WebRTC APM have zero hits]
- The returned text is injected into the input box via XEditor
- Goes out and is encrypted (MMTLS), **not observable locally**; can only be reflected indirectly by UI behavior

### ⑥ The logging path: shut off entirely

| Channel | Status |
|---|---|
| `%APPDATA%\Tencent\xwechat\log\mm_*.xlog` | **encrypted** (entropy 8.00; in 26.11 million bytes `78 9c` appears 361 times ≈ the random expectation) [measured] |
| `OutputDebugString` | `Weixin.dll` **does not import it** [static] |
| Internal log function `sub_186948800` | its first statement is `if (!*(int8*)(a0+0x270)) return;` — an **object-level log switch** [static] |

---

## 3. Key address table (WeChat 4.1.15.13, ImageBase `0x180000000`)

| Item | RVA / VA |
|---|---|
| Capture init `sub_18694ae80` | RVA `0x694ae80` |
| └ `SetClientProperties` call | RVA `0x694af38` (`call [rax+0x80]`) |
| └ **failure branch** | RVA `0x694af45` |
| └ **success branch** | RVA `0x694afb4` |
| `AudioClientProperties` constant (referenced) | VA `0x189a9df20` = `{16,0,3,0}` |
| same (dead data) | VA `0x1899d4640` |
| `IAudioClient2` IID | VA `0x189a9f3f8` |
| ADM function name string | VA `0x189a9ea78` |
| clicfg key dispatch table `sub_186a704b0` | RVA `0x6a704b0` |
| `clicfg_xwechat_voice_input_ilink` string | VA `0x189ac7d28` |
| Thread trampoline `sub_180637ab0` | RVA `0x637ab0` |
| `ilink_stream.dll` uplink thread entry | RVA `0xa4d20` |
| `VoipEngine!VoiceOpus_Create` | RVA `0x6505e0` |

**Code caves** (for patching, all `0xCC`-filled): `Weixin.dll .text` RVA `0x70ae993`(1645B) /
`winmm.dll fothk` RVA `0x1e015`(4075B) / `MMDevAPI.dll fothk` RVA `0x79015`(4075B).
**Writable counter slot**: `Weixin.dll .data` RVA `0xb4e3c36` (410-byte all-zero region).

---

## 4. Explicitly "unknown"

1. **Why the same `SetClientProperties` call always `E_INVALIDARG` in my PowerShell probe process, yet succeeds in the WeChat process** — unexplained, not papered over.
2. **The source of ducking (attenuating system volume while speaking)** — it has been proven that `Weixin.dll` does not set
   `Communications` on any stream, so it **should not come from its capture stream**; most likely some render-side stream or the prompt tone,
   and that chain **has no target set**. (In `XPlayer.bin` there exist the literals `cat=3` and `cat=3+RAW`,
   but **whether they are referenced is unverified**.)
3. **Cloud protocol details** — goes out encrypted, not observable locally.
4. **The handoff of audio from capture to encoding** — the queue/resampling/format conversion in between has no concrete function-level evidence.

---

## 5. Reproduction method

```bash
# static
WRE=/home/wangyi/wre-target-kunapath/debug/wre
export WRE_KUNA_BIN=/home/wangyi/wre-wt-r1/.tools/kuna/kuna
V="/mnt/c/Program Files/Tencent/Weixin/4.1.15.13/Weixin.dll"
$WRE xref    "$V" --target 0x189a9df20 --va          # references to the property constant (=1)
$WRE xref    "$V" --target 0x1899d4640 --va          # the second one (=0, dead data)
$WRE decompile "$V" --symbol 0x18694ae80 --show 9000 # capture init

# runtime (needs the cross-compiled wre-agent.exe, read-only)
python3 /home/wangyi/patchtrace3.py <Weixin main-process PID> <wait seconds>
#   after arming, hold Ctrl+Win and say a sentence that produces characters; on detecting the ilink uplink thread move, it finalizes and auto-restores
```

**The tracer's three safety gates** (all added after hitting pitfalls):
① The overwrite length must land on an **instruction boundary** (determined with `objdump`; pad with NOP if it overruns);
② the forwarder thunk (`jmp [rip+disp32]`) must be **overwritten whole with the RIP displacement recomputed**;
③ before patching, **read the live bytes and compare with the file first**; abort on mismatch; restore goes through `try/finally` and **executes unconditionally**.

> ⚠️ The first version used a fixed 5-byte overwrite and crashed WeChat once (`ilink_stream+0xa4d20` starts with
> `push rbx` + `sub rsp,0x20`, and the 4-byte instruction got cut at its 3rd byte). The minidump post-mortem is in
> `docs/wechat-voice-pipeline.md` section 8.
