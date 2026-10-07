# Evaluation: switching capture from WinMM to WASAPI (+ Communications category)

> **English edition.** Source of truth: [voice-wasapi-capture-eval.md](../voice-wasapi-capture-eval.md) (Chinese). Translated 2026-10-07. The Chinese version is authoritative; this translation follows on a best-effort basis.

- Date: 2026-09-27
- Background: `docs/wechat-voice-pipeline.md` v2 — WeChat voice input relies on **WASAPI + Communications category** to enable system audio enhancement
  (the AEC/denoise/AGC APO), whereas SideDesk uses WinMM `waveIn` and **sets no category**
- Conclusion: **Abandon.** (The original conclusion under the original title was "feasible, but one premise must be verified first"; on the evening of 2026-09-27 that premise was verified,
  and **it did not pass** — see the v3 addendum at the top and the "Recommendation" at the end)

> ⚠️ **2026-09-28 major correction: this file's "abandon" conclusion is void.**
>
> The core fact on which this file (v3) rejected the whole path is "`IAudioClient2::SetClientProperties` always returns
> `E_INVALIDARG` on this machine". **That measurement itself is not wrong, but the conclusion extrapolated wrongly** — it measured
> **my PowerShell probe process**, not the WeChat process.
>
> **Measuring the WeChat process directly at runtime** (canary counters planted on the **success/failure branches** after the
> `SetClientProperties` call inside `sub_18694ae80`; the two branches are mutually exclusive):
>
> ```
> [12] ADM set-category const (function entry)   +1   ← the function was called
> [13] ADM SetClientProperties >> failure branch <<     +0   ← did not take the failure branch
> [14] ADM SetClientProperties >> success branch <<     +1   ← took the success branch
> ```
>
> **⇒ Inside the WeChat process this call succeeded.** Corroborating: the user measured that WeChat voice input **attenuates system volume**
> (ducking) — and ducking requires explicitly setting the `Communications` category
> (measured separately: opening a plain capture stream does **not** duck; ratio 0.902 / control 1.048).
>
> **⇒ This file's conclusion should change from "abandon" back to "re-evaluate"**: the original rejection reason was wrong,
> while section 2 "Technical feasibility" (NAudio can't set the category, must P/Invoke yourself, format must be converted) is still valid.
> **Before re-running that controlled experiment (this time with a non-PowerShell host process),
> don't touch product code expecting the "free system APO" benefit, but also don't rule it out on the grounds of this file's "abandon".**
>
> What remains unclear is: **why the same call fails in my probe process yet succeeds in the WeChat process** —
> this one is not explained; recorded honestly.
>
> ### Addendum (later the same day): what WeChat requests is actually **raw capture**, not Communications
>
> Changing the entry's stub to `mov [rax], edx` to read the second argument directly, the measured value is **`a1 = 1001`** —
> that is the sentinel value in `sub_18694ae80`, corresponding to `eCategory = Other` + `Options = RAW`.
> ⇒ **What WeChat itself explicitly wants is "raw capture"**: neither the Communications category nor passing through system APO.
>
> **Two implications for this file:**
> 1. **"Abandon" is still void** — the rejection reason ("can't set it on this machine") is a wrong extrapolation; this is unchanged.
> 2. **But the motivation "do it like WeChat" is reversed** — WeChat is not enjoying system APO,
>    it is **avoiding** it. So if "switch to WASAPI + Communications category" were to be greenlit, the reason
>    could only be that **SideDesk itself judges that system APO benefits its self-developed chain**,
>    and can no longer be written as "aligning with WeChat's approach".
>
> A more direct version was made: **four capture clients opening the same endpoint simultaneously** (the same acoustic signal, comparable sample by sample),
> each with a different `AudioClientProperties`. The result failed at the very first step:
>
> **`IAudioClient2::SetClientProperties` returns `E_INVALIDARG (0x80070057)` on this machine** —
> all **7 active endpoints** (2 capture + 5 render), two call orders, `cbSize` 4~64, categories 0/3/11/14,
> `Options` 0/1, manual buffer vs `Marshal.StructureToPtr`, **without exception**.
>
> Four independent controls on the same interface have been used to rule out "I coded it wrong": `Initialize`→S_OK, `GetBufferSize`→S_OK (96000 frames),
> `GetMixFormat(NULL)`→E_POINTER, `GetService` uninitialized→`AUDCLNT_E_NOT_INITIALIZED`,
> `GetBufferSizeLimits` after initialization→`AUDCLNT_E_ALREADY_INITIALIZED` — all semantically correct.
> The struct definition has also been checked against the MSDN original (4 fields, 16 bytes).
>
> **Impact on this file**: section 2 "Technical feasibility" is still valid (NAudio can't set the category, must P/Invoke yourself, format must be converted);
> but **the "worth doing" judgment in section 3 is void** — if you can't even set it, the benefit is moot.
> Full evidence, and what it means for WeChat — ~~(WeChat's own call also fails silently)~~
> **⚠️ this sentence is void**: see the "major correction" at the top; measuring the WeChat process at runtime, that call **succeeded**
> (success branch +1, failure branch +0). It is part of this file's original first-version speculation, kept on record, but not to be trusted.
> Full evidence see `docs/wechat-voice-pipeline.md` section 7.

> ### v4 addendum (2026-09-28, after Phase 1/2 landed)
>
> This file was written before Phase 1/2. Three things have changed with this round of work, corrected one by one:
>
> **1. Section 2, table row 3 is void: no need to raise the TFM.** Measured (reading `project.assets.json` and the package directory):
> `WasapiCapture` is in **`NAudio.Wasapi` 2.4.0** — it is a **separate package**, not `NAudio.Core`;
> the asset is `lib/netstandard2.0/NAudio.Wasapi.dll`, and `NAudio.Wasapi.dll`
> **is already in the build output** (`src/SideDesk/bin/Debug/net10.0-windows10.0.19041/`).
> It comes in transitively via the `NAudio` metapackage ⇒ **usable today, zero new dependencies, no OS-minimum bump**.
> (There is also a `net9.0-windows10.0.26100` asset in the same package directory — that is the one "only obtainable by raising the TFM";
> the netstandard2.0 one has always been there. The original text treated the two as the same.)
> Incidentally noted: `WdlResamplingSampleProvider` really is in `NAudio.Core.dll` (netstandard2.0),
> so the resampler that section 2 item 2 needs is also ready-made.
>
> **2. Section 2 item 2 (format conversion) is basically done.** Phase 2 landed `VoiceFormat`
> (the single reference point for the canonical format) + `PcmFormatConverter` (`ToCanonical` / `FloatToInt16` /
> `DownmixToMono` / `Resample`, resampling via `WdlResamplingSampleProvider`).
> The 48k/2ch/float32 → 16k/mono/int16 chain **already has an implementation and 9 tests**, no need to write it again.
> What was listed at the time as a "must-solve problem" is now an **asset**.
>
> **3. Section 2 item 1 row 1 work amount drops.** The `IAudioSource` seam is already opened (ADR-0016),
> so "self-write a minimal WASAPI capture" is no longer a wiring change but **adding one `IAudioSource` implementation**:
> the source internally converts the endpoint format to the canonical format (the converter is in place), and the pipeline downstream is untouched by a single character.
>
> **Conclusion unchanged**: WASAPI **still not done**, but the reason is reduced to the original two —
> **benefit unverified** (needs a non-PowerShell host to re-run the four-category control) + **motivation reversed**
> (WeChat itself chose `Other + RAW`, i.e. is avoiding system APO).
> The three "too hard / need to raise the TFM / must convert the format myself" are **no longer reasons**.

## 1. Confirmed facts (measured this time)

| Item | Conclusion | How obtained |
|---|---|---|
| WASAPI capture usable | ✅ NAudio 2.4.0's `WasapiCapture` can open both capture endpoints | probe run live |
| Endpoint mix format | **48000Hz / 2ch / float32** — **different** from what the current pipeline assumes, 16k/mono/int16 | probe run live |
| Can NAudio set the category | ❌ **`AudioClient.SetClientProperties` is not a public API** (`AudioClientProperties`/`AudioStreamCategory` are public, but can't be set) | reflection + compile verification |
| What categories Windows has | `Other / Communications / Speech / **VoiceTyping** / FarFieldSpeech / UniformSpeech / GameChat / Media …` | reflection enumeration |
| Are there enhancements on this machine's endpoints | both capture endpoints have the effect pack `VocaEffectPack` registered; `Disable_SysFx = 0` (**not disabled**) | registry |
| **Which category WeChat uses** | ❌ **this row's original reading has been overturned**: ~~`eCategory` = 3 = `AudioCategory_Communications`~~ — that read only **the type tag of the first argument** (`a1 = 1001` is a sentinel value, not the category). **Reading the second argument directly at runtime** gives the true value **`eCategory = Other` + `Options = AUDCLNT_STREAMOPTIONS_RAW`**, i.e. **explicitly wants raw capture, bypassing system APO**. See the "Addendum" paragraph at the top | decompilation + runtime direct arg read (sentinel 1001) |

**`VoiceTyping`** is worth mentioning: Windows literally has a category dedicated to "voice input",
more apt than `Communications` (designed for calls). Which to try requires measurement.

## 2. Three must-solve problems

### 1. Setting the category: NAudio can't give it, must P/Invoke yourself

`IAudioClient2::SetClientProperties` is the only entry point for setting the category, and NAudio tucks it away privately.
Three paths:

| Approach | Cost | Assessment |
|---|---|---|
| **Self-write a minimal WASAPI capture** (P/Invoke `IMMDeviceEnumerator`/`IAudioClient`/`IAudioClient2`/`IAudioCaptureClient`) | ~300–400 lines | **Recommended**: fully controllable, and WASAPI has existed since Vista, **no change to the OS minimum** |
| Reflectively poke NAudio's private field | ~20 lines | unacceptable: depends on an unpublished implementation; breaks on any NAudio upgrade |
| ~~Raise the TFM to `net10.0-windows10.0.26100` to get NAudio's WASAPI asset~~ | ~~small~~ | ❌ **void (2026-09-28 measurement correction)** — see v4 addendum item 1 below: **no TFM bump needed at all** |

### 2. Format conversion (48k/2ch/float32 → 16k/mono/int16)

The entire existing pipeline (segmenter, sliding window, SenseVoice) **hard-assumes 16k/16bit/mono**. Two changes:

- **Resampling**: 48k→16k. NAudio has `WdlResamplingSampleProvider` (WDL resampling, usable quality),
  or write your own polyphase filter. Quality directly affects recognition; **must be measured comparatively**; don't assume "resampling is lossless".
- **Downmix + format conversion**: stereo→mono (or take just one channel? depends on the device's actual channel layout),
  float32→int16 (need scaling and clipping).

An easier path: `AUDCLNT_STREAMFLAGS_AUTOCONVERTPCM` — let Windows directly provide 16k/mono,
do no resampling yourself. **But whether this is compatible with "Communications category + APO" is unverified**, and it also resamples once itself.

### 3. Fallback and coexistence

Capture is a **life-or-death** path (break it and the whole voice feature is dead). Must:
- **Coexist** with the existing WinMM path, switch via a setting, keep WinMM as default until A/B proves better
- **Automatically fall back to WinMM** when WASAPI fails (device exclusive, Bluetooth hands-free switch, unsupported format)

## 3. Work amount and risk

**Work estimate**: new capture implementation ~300–400 lines + resampling/downmix wiring ~80 lines + setting and fallback ~60 lines
+ unit tests (format conversion, resampling, fallback) ~150 lines. **About 600–700 lines, 1–2 days** order of magnitude.

**Risks**:

| Risk | Description | Mitigation |
|---|---|---|
| **The effect may not apply to capture at all** | What is registered in the registry is an "endpoint effect", whereas AEC/denoise/AGC usually belong to "mode effects" (applied per stream category). **Which kind it is on this machine, and whether it takes effect, is unverified** | **verify first (see below)** |
| Resampling and downmix degrade recognition | one more processing step is one more chance for distortion | A/B-measure CER; don't use if it doesn't meet the bar |
| The device's "exclusive mode" or a Bluetooth hands-free switch | WASAPI shared mode can't open when the device is exclusive | auto fall back to WinMM |
| Capture latency change | WASAPI event-driven usually has lower latency, but the buffer setup differs | re-test together with ADR-0014's beat constants |

## 4. Benefit expectation (**not measured, don't treat as a promise**)

**If** system enhancement does apply to the capture stream, the benefit is:

- **A free mature AEC + denoise + AGC** — most likely better quality than ADR-0015's self-developed spectral-subtraction denoise, with zero maintenance cost
- Directly matching WeChat's path (that is its approach)

**But**: `docs/decisions/0015-voice-frontend.md`'s measurement already shows that on **clean recordings** any pre-processing is neutral
(three configurations have character-identical CER). So **the benefit is only visible on noisy / low-level material** — and that material doesn't exist yet.

## 5. Recommendation: **don't do it** (the experiment was run, vetoed outright)

The original text here proposed "spend half a day upfront on an experiment to decide if it's worth doing". **Run on the evening of 2026-09-27, the result is an outright veto.**

The experiment (more direct than the original proposal): **four capture clients opening the same endpoint simultaneously**, each with a different
`AudioClientProperties` (`Other` / `Communications` / `Communications+RAW` / `VoiceTyping`).
Opening simultaneously is key — the four clients see **the same acoustic signal**, comparable sample by sample;
recording four separate times means different acoustic conditions, and the comparison wouldn't count.

**It got stuck at the very first step**: `IAudioClient2::SetClientProperties` **always returns `E_INVALIDARG`** on this machine.
The properties were never set at all, so the later "compare the four recordings sample by sample" is naturally moot.

```
---- CAPTURE: 2 active endpoint(s) ----
  [0] {0.0.1.00000000}.{9d4a8235-...}  SetClientProperties(Comm)=0x80070057  (Comm+RAW)=0x80070057
  [1] {0.0.1.00000000}.{c83566ac-...}  SetClientProperties(Comm)=0x80070057  (Comm+RAW)=0x80070057
---- RENDER: 5 active endpoint(s) ----
  [0..4]                               SetClientProperties(Comm)=0x80070057  (Comm+RAW)=0x80070057
```

The four controls ruling out "the probe coded it wrong" (same interface, same run):

| Control | Expected | Measured |
|---|---|---|
| `Initialize` | S_OK | `0x00000000` ✓ |
| `GetBufferSize` | S_OK + sane frame count | `0x00000000`, 96000 frames ✓ |
| `GetMixFormat(NULL)` | E_POINTER | `0x80004003` ✓ |
| `GetService` (uninitialized) | `AUDCLNT_E_NOT_INITIALIZED` | `0x88890001` ✓ |
| `GetBufferSizeLimits` (initialized) | `AUDCLNT_E_ALREADY_INITIALIZED` | `0x88890002` ✓ |

**Conclusion: this path's benefit is zero, don't do it.** Go back to ADR-0015's self-developed route,
or **switch to another machine** and re-run this page's probe (scripts `%TEMP%\wasapi4cat.ps1` / `allep.ps1`) before judging —
this machine is Windows 11 24H2 (26100.9457), which cannot be generalized to other machines / driver combinations.

## Appendix: commands corresponding to the probe conclusions used this time

```powershell
# whether endpoints have enhancements and whether they're disabled (Disable_SysFx first byte 0 = not disabled)
Get-ChildItem 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\MMDevices\Audio\Capture' | ForEach-Object {
  $p = Get-ItemProperty -Path ($_.PSPath + '\Properties') -ErrorAction SilentlyContinue
  $fx = Get-ItemProperty -Path ($_.PSPath + '\FxProperties') -ErrorAction SilentlyContinue
  if ($p) { Write-Host $p.'{a45c254e-df1c-4efd-8020-67d146a850e0},2'; $fx }
}
```
