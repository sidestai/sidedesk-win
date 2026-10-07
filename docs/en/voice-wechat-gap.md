# Voice input: gap comparison with WeChat PC (ADR-0014 deliverable)

> **English edition.** Source of truth: [voice-wechat-gap.md](../voice-wechat-gap.md) (Chinese). Translated 2026-10-07. The Chinese version is authoritative; this translation follows on a best-effort basis.

- Date: 2026-09-27
- Comparison target: WeChat PC 4.1.7+'s Ctrl+Win voice input
- This solution: SideDesk voice-input WeChat-ification (see `docs/decisions/0014-voice-streaming-typing.md`)

> **Completeness of this file**: the WeChat-side data comes from packet capture + memory instrumentation and is empirically confirmed; **the SideDesk side has completed one reproducible empirical round**
> (TTS corpus; raw data in `tools/voice-ab/results/`; capture method and readings see the "TTS round measurement" section).
> Items still marked "not measured" are comparisons that **require the WeChat side** — that side can only be collected manually, following `docs/voice-ab-wechat.md`.
> This file does not write "feels about the same" conclusions.

## Item-by-item comparison

| Dimension | WeChat (measured/confirmed) | SideDesk this solution | Gap verdict |
|---|---|---|---|
| Trigger | Global Ctrl+Win press-and-hold to speak | Global hotkey, default Ctrl+B, configurable in settings | **Not a gap**: the hotkey gives more freedom (remappable key, swappable stop key) |
| Uplink form | Opus, ~1.6 kB/packet, ~3 packets/sec, `extshort.weixin.qq.com` short connection + MMTLS | In-process ONNX inference, **no network** | **Not a gap, an advantage**: offline → better privacy and latency; the cost is local CPU/memory (~240MB disk / ~0.4GB memory) |
| Character-output granularity | Speaks while emitting (confirmed by `editwhiletalk` instrumentation) | Sliding-window re-decode, beat 400ms (`tuning.json` → `voice.stream.decodeIntervalMs`) | **Measured on the SideDesk side**: first-char latency 805 / 846 / 898 ms (three corpora, see table below); producing 10 / 11 / 13 snapshots throughout means it **indeed speaks while emitting**. The frame-by-frame comparison with WeChat still awaits screen-recording measurement |
| Retro-edit range | The entire session is retro-editable (`reedited` state machine) | Hot zone true-streaming retro-editable + stable zone finalized (bounded, see ADR-0014 decision 4) | **Measured on the SideDesk side**: throughout, there occurred 7 / 8 / 11 instances of "already-displayed text being rewritten" (including authoritative replacement at segment end). **Known gap, architectural**: under a non-streaming model, re-decode cost grows quadratically with audio length; the cost can only be compressed to a constant. Cannot eliminate, only push the boundary out; the WeChat-side `reedited` count needs packet capture to align the comparison |
| Character-output position | Direct injection into the target input box | Mode a `inject` same; plus mode b `paste` fallback (**default**) | **Not measured**: need to measure injection success rate and degradation rate on four hosts: Notepad / WeChat PC / VS Code / Chrome address bar. Known scenarios that degrade: elevated target (UIPI), IME composition state (suspended rather than degraded), custom-drawn input box |
| Text cleanup | "整理文字" button; public reports say it removes filler words with AI | Rule layer auto-available (local, instantaneous, offline) + optional LLM enhancement | **Effect difference not measured**. Known **intentional gap**: SideDesk's cleanup result only back-fills the floating window + clipboard, **it does not retype into the target application** (after the session ends it cannot know where the text landed or whether the user edited it again; retyping would be "it edits what I say"). Also: the rule layer is deliberately conservative — the default word list **does not include** connectives like "然后" (then) and "就是" (just) that may carry meaning; the cost is "not fully cleaned" |
| Recognition accuracy | Cloud large model | SenseVoice-Small int8 (local) | **TTS round already measured (but this round is not discriminative, see below)**: SideDesk `norm CER 0.0%`, `raw 2.9%` (all differences come from ITN renderings like "三点→3点"). **Known gap, model-size-dependent**: the real gap can only be quantified in the real-human-recording round |
| Latency | Cloud round trip | Local 0.2–0.3s/segment + character-output beat | **Measured on the SideDesk side**: see the "TTS round measurement" table below — first-char latency ~0.8–0.9s, tail after release ~0.55–0.86s; plus a unit-test-frozen **real-time factor upper bound 0.402** (decode is about 2.5× real time; there is no queue waiting for decode). The end-to-end comparison with WeChat still needs screen-recording measurement (the WeChat side depends on the network round trip) |
| Resources | No local model | 240MB disk / ~0.4GB memory / `NumThreads=4` | **Cost item**: in exchange for zero-deployment, offline, no metered billing |
| Engine swappable | Not swappable | Factory-swappable (SenseVoice / Whisper / SAPI three-tier fallback) | **Not a gap, an advantage**: automatic fallback when the model is missing; the feature never becomes unavailable due to a missing model |

## WeChat's audio pre-processing (static forensics → **2026-09-28 runtime measurement**)

> ⚠️ v1 of this section once asserted "WeChat has an entire self-developed NN audio front end (AEC/denoise/AGC/VAD), while SideDesk is a bare microphone".
> **That premise does not hold and has been overturned.** The `VoipEngine.dll` analyzed in v1 is the **call and media codec engine**
> (its exports are all `VoiceOpus_*` / `SKP_Silk_*` / `VCodec*` / `wxam_*` / `photo_sdk_*`,
> none of them related to voice input); that `_asr` path serves **call subtitles** and the like, not press-and-hold-to-speak.

**v2 conclusion**: inside `Weixin.dll` (the main module) **there is not a single Tencent self-developed audio DSP** (`wave_agc` / `cfn_ns` /
`mcfusion_aec` / `NNAEC` / `Aec_Init` … zero hits). It has only three kinds of audio-related things, none of them its own:

1. WebRTC's **Windows capture module (ADM, WASAPI)**
2. **Enumeration of Windows system audio effects** (`AcousticEchoCancellation` / `NoiseSuppression` /
   `AutomaticGainControl` / `BeamForming` … a whole set of APO names) — it merely **reads** which effects the system has
3. Chromium media (**playback**-side resampling)

**v2's inference at the time was**: WeChat voice input's pre-processing goes through Windows' own path — capture uses WASAPI and sets the stream to the
"Communications" category (`SetCommunicationsCategoryAndMaybeRawCaptureMode`), thereby enabling system audio enhancement.

> ⚠️ **That inference was already weakened by counter-evidence the same day (v3).** After decompiling that function down to the instruction level, it was found that
> the **same function** that sets `eCategory = Communications` (the `.rdata` constant measured = 3) also sets
> `Options = AUDCLNT_STREAMOPTIONS_RAW` — **the semantics of RAW is to bypass endpoint audio effects (APO)**.
> And `Weixin.dll` has **no** WebRTC's own APM either (`WebRtcAec`/`EchoCancellationImpl`/
> `GainControlImpl`/`WebRtcVad` all zero hits).
>
> **So "WeChat gets system AEC/denoise/AGC for free" is not a conclusion. Whether the capture side has any pre-processing is currently unknown.**
> Forensics details in `docs/wechat-voice-pipeline.md` section 6.
>
> → **This "unknown" has been resolved by the v4 runtime measurement below: no pre-processing.**

| | WeChat | SideDesk |
|---|---|---|
| Capture API | **WASAPI** (WebRTC ADM) — **runtime-confirmed, and not WinMM** | WinMM `waveIn` (NAudio `WaveInEvent`) |
| Stream category | code requests **Communications + `RAW`**, but **on this machine that call always fails** (see below) | **no category set** |
| Pre-processing | **none**: no self-developed DSP, no WebRTC APM, and system APO does not apply to capture either — WeChat **explicitly requests** `AudioCategory_Other` + `AUDCLNT_STREAMOPTIONS_RAW` (`a1 = 1001`, see v5) | self-developed (ADR-0015's AGC + spectral subtraction + VAD) |

### v4: runtime measurement (2026-09-28) — the static inferences verified/falsified one by one

Using WRE's Windows capture leg (`wre-agent`, read-only) + a self-written **multi-target canary tracer**, on a **live WeChat process**,
counter stubs were planted at 13 function entries, and one voice input that **actually produced characters** was run.
The method and safety gates (including one crash post-mortem) see `docs/wechat-voice-pipeline.md` section 8.

```
[ 2-6] winmm!waveInOpen/waveInStart/PrepareHeader/AddBuffer/Close
                                         all 0   ← also 0 in the session that produced characters: **definitely not WinMM**
[ 7]   MMDevApi!DllGetClassObject         +8    ← WASAPI's COM entry is heavily used
[ 9]   VoipEngine!VoiceOpus_Create        +1    ← encoding goes through the VoiceOpus_* family
[ 8]   VoipEngine!VoiceOpusStream_Create   0    ← not VoiceOpusStream_*
[10]   ilink_stream uplink thread entry     +1    ← uplink = ilink, runtime-confirmed
[11]   Weixin.dll clicfg key dispatch       +3    ← reads config every session
[12]   Weixin.dll ADM set-category entry     +1    ← this entry is indeed called
[ 1]   thread-start trampoline (control)     +2    ← proves the mechanism is working
```

**Three hard conclusions**:

1. **Not WinMM.** This is a **strong disproof**: the session did produce characters, yet WinMM's five capture exports were **never called once**.
   (If it went through WinMM, `waveInOpen` would be called first regardless of whether there is audio.)
   ⇒ WeChat's and SideDesk's capture are **not the same kind of API** — this gap is real.
2. ~~**Pre-processing is indeed absent.**~~ ← **This item was retracted on 2026-09-28, see v5.**
   The original reasoning was "all three paths are blocked", of which the third (system APO) rested on
   "`SetClientProperties` always returns `E_INVALIDARG` on this machine" — **that basis is wrong** (v5).
   The two "absent" claims for self-developed DSP and WebRTC APM still hold; **the system-APO one is reopened**.
   > ⚠️ **2026-09-28 addendum: the second sentence of this item (the system-APO one) has been challenged by a user observation.**
   > The user measured that **system sound is attenuated while speaking** (ducking), while on this machine `UserDuckingPreference` is unset
   > (default = attenuate 80%, i.e. ducking is on). If ducking **must** occur only when `AudioCategory_Communications` is explicitly set,
   > then it would mean WeChat **did set it**, contradicting "always fails".
   >
   > **Not yet decided**: whether ducking takes effect automatically for **any** capture stream (in which case no category needs setting).
   > Note that "`SetClientProperties` always fails in my PowerShell process" is a **measurement**,
   > while "it also fails in the WeChat process" is an **inference** — and that inference is exactly the step under question.
   > The way to decide is below (using SideDesk itself as a control). **Before seeing the result, do not treat this item as settled.**
   >
   > **2026-09-28 — decided: the inference above is wrong.**
   >
   > **① Separate measurement: does ducking need a category to be set?**
   > Using WASAPI loopback capture to measure "does opening a **plain** capture stream (no category set) attenuate the sound being played":
   >
   > ```
   > ① no capture stream        RMS = 0.238368
   > ② plain capture stream     RMS = 0.215102     ratio ②/① = 0.902
   > ③ after closing the stream RMS = 0.249880     ratio ③/① = 1.048
   > ```
   > ⇒ **A plain capture stream does not trigger ducking** (it should drop to ~20%); **ducking indeed requires explicitly setting `Communications`**.
   >
   > **② Directly measure at runtime the real result of that call inside the WeChat process.**
   > Plant the counter on the **success/failure branches** after the `SetClientProperties` call inside `sub_18694ae80`
   > (`+0xc1 test eax,eax` / `+0xc3 jns →success`; the two branches are mutually exclusive):
   >
   > ```
   > [12] ADM set-category const (function entry)   +1
   > [13] ADM SetClientProperties >> failure branch <<     +0
   > [14] ADM SetClientProperties >> success branch <<     +1   ← took the success branch
   > ```
   >
   > **⇒ Inside the WeChat process this call succeeds.**
   >
   > **③ But success ≠ getting Communications.** Changing the entry's stub to `mov [rax], edx` to read the second argument
   > `a1` directly, the measured value is **`a1 = 1001`** (low 16 bits of `0x8903e9`) — that is the 6.2 sentinel value,
   > which in the code corresponds to **`eCategory = Other` + `Options = RAW`**.
   >
   > **⇒ What WeChat requests is "raw capture", neither the Communications category nor passing through system APO.
   > This line's "pre-processing = none" holds**, for the reason see v5 (not "the call failed", but "it wanted it raw itself").
   > **Still unexplained**: why the same call always `E_INVALIDARG` in my PowerShell probe process,
   > yet succeeds in the WeChat process — recorded honestly, not papered over.
   >
   > Note: the user originally wrote Ctrl+R, later clarified it is **Ctrl+Win (voice input)** that attenuates the web page volume.
3. **Uplink = Opus over ilink to the cloud.** Runtime-confirmed: ilink uplink thread entry +1,
   `VoipEngine!VoiceOpus_Create` +1. (Static side see the next paragraph.)

**One thing not fully explained**: `sub_18694ae80` is +1 in both tracer sessions, while an earlier canary experiment
(a different process instance) measured 0. All that can be said is "this entry is indeed called, and not limited to the first time in-process";
why that instance was 0 is **not explained** — do not paper it over with "initialized once at startup".

**The newly-located uplink hop**: inside `Weixin.dll` there are the two switches
`clicfg_xwechat_voice_input_ilink` and `clicfg_xwechat_voice_input_opus`,
read by a config-key dispatch table (`sub_186a704b0`) — in the measurement this dispatch table was **+3 per session**.
That is, **uplink = Opus over ilink to the cloud**,
consistent with the captured "Opus / ~1.6 kB packets / `extshort.weixin.qq.com` + MMTLS".

**Actionable item (experiment run, conclusion: don't do it)**: the original plan was to switch SideDesk's capture to WASAPI +
`AudioCategory_Communications`. **On the evening of 2026-09-27 a controlled experiment capturing with four categories simultaneously was run, and it was vetoed outright**:
`IAudioClient2::SetClientProperties` always returned `E_INVALIDARG` on **all 7 active endpoints** on this machine,
so the properties could not be set at all (four independent controls on the same interface were used to rule out the probe itself erroring).
Details see the preamble addendum and section 5 of `docs/voice-wasapi-capture-eval.md`.

**Implication for WeChat**: we **read WeChat's own `AudioClientProperties` constant from its `.rdata`**
(`{16, 0, 3, 0}`, field-for-field identical to the one the probe passes in and gets rejected), yet that WeChat code **only logs, does not fall back** —
so on this machine, **that WeChat call also fails silently**; it got neither `Communications` nor `RAW`.

The full forensic process, exclusion list, and reproduction commands are in `docs/wechat-voice-pipeline.md`.

### v5: testing "does system APO take effect at all" to the end (2026-09-28)

v3/v4 rejected the system-APO path on the basis that "`IAudioClient2::SetClientProperties` always returns
`E_INVALIDARG` on this machine". **That measurement itself is not wrong, but the extrapolation was**: it measured **my PowerShell probe process**,
not the WeChat process. This section tests it to the end — the conclusion **flipped twice**; the final result is in step 3.

#### Step 1: that call **succeeds** in the WeChat process

Plant the counter on the **success/failure branches** after that call inside `sub_18694ae80` (the two branches are mutually exclusive):

```
+0xb8  call [rax+0x80]        ← IAudioClient2::SetClientProperties
+0xbf  mov  esi,eax
+0xc1  test eax,eax
+0xc3  jns  0x134             ← success → jump to RVA 0x694afb4
+0xc5  ...                    ← failure → fall to RVA 0x694af45
```

One voice input **confirmed to produce characters**, read back:

```
[12] ADM set-category const (function entry)   +1
[13] ADM SetClientProperties >> failure branch <<     +0
[14] ADM SetClientProperties >> success branch <<     +1   ← success branch
```

⇒ **Inside the WeChat process this call succeeded.**
(Why the same call always `E_INVALIDARG` in the probe process yet succeeds in the WeChat process — **unexplained, not papered over**.)

#### Step 2 (an intermediate wrong conclusion, kept on record): inferring "got Communications" from ducking

There is an independent measurement: opening a **plain** capture stream (no category) does **not** duck —
loopback-capturing the sound being played gives ratio ②/① = 0.902, control ③/① = 1.048.
Since ducking requires explicitly setting `Communications`, and the user measured that WeChat ducks,
I at the time deduced "**WeChat indeed got Communications**".

**This reasoning was overturned in step 3 of this section** — it is an "observation + hypothesis" chain.
**Lesson: if you can measure a parameter, don't infer from behavior.**

#### Step 3: **not Communications, it is `Other` + `RAW`**

Changing the entry's stub from `inc [rax]` to `mov [rax], edx` (`89 10`), directly recording the second argument `a1`
(inside the function `movzx r14d,dx`, taking only the low 16 bits):

```
[12] Weixin.dll+0x694ae80   ADM set-category const (function entry)   a1 = 8979433 (0x8903e9)
```

`0x8903e9 & 0xFFFF = 0x3E9 = 1001` — exactly the 6.2 **sentinel value**. Per the code:

```c
if (a1 == 0x3e9) { props.eCategory = 0 /* Other */;  props.Options = 1 /* RAW */; }
```

⇒ What WeChat requests is **`AudioCategory_Other` + `AUDCLNT_STREAMOPTIONS_RAW`** —
the `MaybeRawCaptureMode` in the function name refers exactly to this "explicitly wants raw capture" path.

#### Final conclusion (measured, not deduced)

| Question | Answer | Basis |
|---|---|---|
| Did the `SetClientProperties` call succeed | **Yes** | success branch +1 / failure branch 0 |
| Did it get the `Communications` category | **No**, it is `Other` | `a1 = 1001` ⇒ `eCategory = 0` |
| Does system APO apply to the capture stream | **No**, `RAW` was explicitly requested | `a1 = 1001` ⇒ `Options = RAW` |
| Self-developed NN front end (Tencent DSP, WebRTC APM) | **None** | symbol-table sweep (v2/v3) |

**⇒ The conclusion "WeChat's capture side has no pre-processing" holds** — but **the reason differs from what v4 wrote**:
not "the call failed", but **WeChat itself explicitly asked for raw capture**.
v4's "the system-APO path is reopened" and step 2's "got Communications" above are **both retracted**.

#### Two new questions arising from this

1. **Where does ducking come from?** The capture stream category is `Other` rather than `Communications`,
   so ducking **should not come from the capture stream**. The user-measured "speaking attenuates the web page volume" should have another source
   (some render-side stream, or the voice-input prompt tone); that chain **has no target set**.
2. **`a1 = 1001` is only the value of "the last call"** — the stub slot overwrites each time and keeps no history.
   A round of "record call count" experiment is being run to fill this gap; if that function is called multiple times per session,
   it will also need to be made into "append each `a1` into an array" to see the whole picture.

## TTS round measurement (2026-09-27, SideDesk side)

The corpus is generated by `tools/voice-ab/make-corpus.ps1` (CosyVoice2-0.5B / `alex` voice, 16k/16bit/mono).
Capture method: `tests/SideDesk.IntegrationTests/VoiceAbHarnessTests.cs` — **fed raw PCM at real-time rate**
(not dumped all at once, otherwise what you measure is pure processing cost rather than user-perceived latency); the model is warmed up in advance;
raw data `tools/voice-ab/results/sidedesk.tsv`.

| Corpus | Audio | First-char latency | Tail after release | Snapshots | Retro-edit count | CER raw | CER norm |
|---|---|---|---|---|---|---|---|
| clip01 (short sentence) | 5.20s | 805 ms | 551 ms | 10 | 7 | 4.0% | **0.0%** |
| clip02 (digits + stutter) | 6.56s | 846 ms | 613 ms | 11 | 8 | 6.7% | **0.0%** |
| clip03 (long sentence, self-correction) | 10.00s | 898 ms | 855 ms | 13 | 11 | 0.0% | **0.0%** |
| **Total** | 21.76s | ~850 ms | ~670 ms | 34 | 26 | 2.9% | **0.0%** |

How to read:

- **CER norm 0.0% = not a single one misheard**. The 2.9% of `raw` is all digit-notation differences (ITN writes "三点" as "3点",
  "三十万" as "30万"), not recognition errors — this is exactly why the script reports both raw and norm readings.
- **First-char latency ~0.85s and hardly grows with sentence length**: indicating it is mainly determined by "the segmenter accumulating the first segment of speech + the first decode",
  not a cost that accumulates with audio.
- **Tail after release 0.55–0.86s**: this is the time from release to the finalized text being ready; in `paste` mode the user perceives it
  (must wait for it before pasting). Grows slowly with length; magnitude acceptable.
- **Retro-edits 7/8/11 times** (more as the audio gets longer): streaming retro-edit is indeed working. Note this count **includes segment-end authoritative replacement**,
  not the same metric as WeChat's `reedited` (pure mid-stream self-correction); don't compare the magnitudes directly.

> ⚠️ **This round is not discriminative**. The input is clean TTS, and both systems will most likely score full marks — what it proves is
> "the SideDesk chain works and its metrics are quantifiable", **not** "the two sides are at comparable real quality".
> The real gap requires the real-human-recording round (speech rate, swallowed sounds, accent, noise, filler words).

## Methodology requirements (to be followed when completing)

Avoid producing empty "feels about the same" talk:

1. **Accuracy**: run WeChat and SideDesk on **the same audio** (suggest 3 segments: short sentence / 5s / 12s, each containing spoken filler words and one self-correction),
   compare character by character, compute CER. Both audio and text must be archived, otherwise the conclusion cannot be re-verified.
2. **Latency**: character-output latency uses **frame-by-frame screen recording** or log timestamps, give milliseconds, not "very fast / slightly slow".
3. **Retro-edit range**: construct a continuous segment of 15s+ with a mid-stream self-correction, record **after which second the text stops being retro-edited** —
   that is the "bounded" measured boundary value.
4. **Injection success rate**: 20 runs each on the four hosts, record the counts of success/degraded/suspended and the degradation reasons (log category `Voice`).
5. Label each gap as **architectural (cannot fix) or engineering work (can fill)** — this is the most valuable part of this file.

## How to complete

The WeChat side **cannot be driven** (it only accepts the microphone), so it must be collected manually — follow the manual:
**`docs/voice-ab-wechat.md`** (virtual sound card loopback + record item by item + on-disk format + the command to run CER, all in there).
The key points are just three: install VB-CABLE to route file output into a virtual microphone; **exit SideDesk first** when testing WeChat;
**hold Ctrl+Win before playback** (the reverse order swallows the sentence start).

After collecting, run `tools/voice-ab/results/wechat.tsv`:

```powershell
powershell -ExecutionPolicy Bypass -File tools\voice-ab\cer.ps1 `
    -Hypothesis tools\voice-ab\results\wechat.tsv -Label 微信
```

Fill the output back into the comparison table above, and remove the "not measured" from the corresponding rows.

To re-run the SideDesk side (after changing machines / models / tuning constants):

```powershell
# The env vars must be set on the Windows side (export in WSL doesn't pass through; it silently skips all cases)
$env:SIDESK_SENSEVOICE_MODEL_DIR = '...\models\sensevoice'
$env:SIDESK_VOICE_AB_CORPUS      = '...\tools\voice-ab\corpus'
dotnet test tests\SideDesk.IntegrationTests -c Debug --filter FullyQualifiedName~VoiceAbHarness `
    --logger 'console;verbosity=detailed'
```

Key log anchors on the SideDesk side:

- Engine selection: `选定引擎 sensevoice（pref=…）` — from `src/SideDesk/Services/Voice/VoiceEngineFactory.cs`
- Single-decode cost and audio duration: `{n}ms 音频解码 {m}ms: {text}` — from
  `src/SideDesk/Services/Voice/SenseVoiceRecognizer.cs` (this is the instrumentation that "step 0 measure RTF" in the ADR-0014 rollout order depends on, used to set `decodeIntervalMs` / `hotZoneMs`)
- Injection degradation: `注入降级为松手粘贴：{原因}（已注入 {n} 字）` — from
  `src/SideDesk/Services/Voice/VoiceInjectionSession.cs`
- Text cleanup: `整理文字完成：{a} 字 → {b} 字（规则层删 {n} 字，LLM=…）` — from
  `src/SideDesk/Views/MainWindow.VoicePolish.cs`

## Conclusion (as of 2026-09-28)

**2 architectural gaps** (cannot fix, only push the boundary):

1. Retro-edit range is bounded (due to the quadratic cost of the non-streaming model);
2. Recognition accuracy limited by the local small model's size.

> **✅ This paragraph is confirmed by the v5 measurement** (it was retracted in the v4/v5 drafts at one point, and finally measured back in v5 step 3).
> WeChat's capture stream requests `Other` + `RAW` (`a1 = 1001`),
> **system APO does not apply to it** — so the explanation "the system does AGC/denoise for WeChat" **can be ruled out**;
> that WeChat recognizes better on low-level recordings can still only be attributed to **the cloud large model being more robust to low-quality audio**.
>
> **But note the lesson of v5 step 2**: this conclusion was once overturned by me "inferring from ducking behavior",
> and only corrected later by **directly measuring the parameter**. **If you can measure a parameter, don't infer from behavior.**

**2 engineering-work gaps** (can fill):

1. Compatibility of the `inject` mode on elevated windows / IME composition state / custom-drawn input boxes;
2. Coverage of the text-cleanup rule word list and the LLM polishing effect.

**3 advantages**: fully offline (privacy + no metered billing), engine swappable with fallback, customizable hotkey.

**5 items already quantified** (TTS round, SideDesk side): first-char latency ~0.85s, tail after release ~0.67s, real-time factor upper bound 0.402,
on-machine CER (norm) 0.0%, retro-edits 7–11 per clip. These are **baselines**, not comparison conclusions with WeChat.

**Still to be collected**: all WeChat-side readings (transcribed text → CER, character-output latency, `reedited` count).
Collection method and on-disk format see `docs/voice-ab-wechat.md`. After completing, this section and the "not measured" markers in the "item-by-item comparison" table are updated together.
