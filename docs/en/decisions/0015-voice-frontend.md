# ADR-0015: Voice Front-End — VAD and Spectral-Subtraction Noise Reduction (the Non-NN Stages)

> **English edition.** Source of truth: [0015-voice-frontend.md](../../decisions/0015-voice-frontend.md) (Chinese). Translated 2026-10-07. The Chinese version is authoritative; this translation follows on a best-effort basis.

- Date: 2026-09-27
- Status: Accepted (implemented)
- Related: ADR-0014 (streaming and bounded retraction), `docs/wechat-voice-pipeline.md` (WeChat front-end forensics), `docs/voice-wechat-gap.md`

## Background

> ⚠️ **The Background section was corrected on 2026-09-27.** This document originally relied on the **v1** conclusion of `docs/wechat-voice-pipeline.md` ("WeChat has an entire self-developed NN audio front-end"). **That conclusion has been overturned**: the `VoipEngine.dll` that v1 analyzed is the **call and media codec engine**, unrelated to voice input.
>
> **v2 conclusion**: In `Weixin.dll` there is not a single Tencent self-developed audio DSP; WeChat voice input relies on **Windows's own pathway** — capture via WASAPI with the stream set to the "Communications" category, thereby enabling the endpoint's **system audio enhancements (the AEC/noise-reduction/AGC APOs)**. See `docs/wechat-voice-pipeline.md` v2.
>
> **This changed the positioning of this ADR**: it is not "add the NN front-end that WeChat has", but "complete the non-NN classical stages on the self-developed route". The alternative listed at the time as "less trouble and probably better" was **switching the capture pathway directly** (WASAPI + `AudioCategory_Communications`, getting the system APO for free) — **that option was once "rejected by measurement", but that rejection was retracted on 2026-09-28, see below.**
>
> ⚠️ **Correction 2026-09-28: that "measurement rejection" was a faulty extrapolation; the option is back to being a candidate.**
> The basis at the time was "`IAudioClient2::SetClientProperties` always returns `E_INVALIDARG` on this machine" — but that held only in my **PowerShell probe process**. **Testing directly inside the WeChat process** (counters placed on the success/failure branches after the call) gives **success branch +1, failure branch 0**, and a user's real-world test shows WeChat voice input does ducking (ducking requires explicitly setting `Communications`).
> ⇒ **WeChat really does set the category**, and the "give up" in `docs/voice-wasapi-capture-eval.md` is void.
>
> **⇒ This ADR and "switching the capture pathway" are parallel candidates, not "the only viable one".** To decide, that four-category comparison experiment must be rerun in a **non-PowerShell host process**. See `docs/wechat-voice-pipeline.md` section 8 and `docs/voice-wechat-gap.md` v5.
>
> ⚠️ **Later the same day, an addendum: what WeChat wants is not Communications, it's "raw capture".**
> Real-world measurement shows WeChat's `sub_18694ae80` is called with **`a1 = 1001`** ⇒ `eCategory = Other` + `Options = RAW` — **it explicitly bypasses the system APO**. So if "switching the capture pathway" is to be taken up, **the justification cannot be "align with WeChat", only our own judgment that the system APO gives a gain**; and this is also why the conclusion in `voice-wechat-gap.md` v5 that "the gap is model size" stands (WeChat's capture side really has no preprocessing — it is raw capture **that it actively chose**).
>
> Measurement also supports "don't rush to deepen the self-developed route": on the only real-human recording available, this ADR's trio and "nothing enabled at all" have **character-identical CER** (see "Measured Results" below).

The direct trigger was a real-human recording measurement: the microphone level was about 16 dB low, causing

- **segmentation criterion failure** — `VoiceSegmenter` uses `Math.Max(_noiseFloor * 3.0, AbsoluteFloor)`, where `AbsoluteFloor = 250` is a **hardcoded absolute value**. That recording's speech RMS was only 469, so the threshold fell inside the speech level; slightly softer syllables were treated as silence, splitting segment boundaries inside words (symptom: dropped characters at sentence ends, duplicated characters at sentence starts);
- **CER 18.5%** — the same audio dropped to **6.2%** with only a +14 dB digital gain.

This work completes the non-NN stages: AGC (already added in ADR-0014 as `MicGainNormalizer`) + **VAD** + **noise reduction**. NN-type components (NN-AEC, NN-ANS) are out of scope.

## Decision

### 1. Front-end chain: archive raw → noise reduction → gain → segmentation (incl. VAD) → recognition

```
microphone/remote stream
  └─ ① VoiceSessionRecorder (optional, archives **raw** audio)
       └─ ② SpeechNoiseSuppressor (spectral subtraction, conservative)
            └─ ③ MicGainNormalizer (amplify only, never attenuate)
                 └─ ④ VoiceSegmenter (VAD-led + energy fallback)
                      └─ ⑤ recognizer (ADR-0014's sliding window + watermark)
```

**Why noise reduction first and gain after**: gain is the last stage; it guarantees the level fed to the segmenter lands in a **known** range, so the segmenter's **absolute** threshold is meaningful; if gain came first, the noise reduction's attenuation would break that guarantee. This also matches WebRTC APM's existing order (NS → AGC).

**Archiving still ahead of everything**: `VoiceSessionRecorder` writes the microphone as-is. The corpus and the WeChat A/B need the same raw signal; if preprocessing came before it, the comparison would lose meaning.

**One-frame closed loop**: noise reduction needs a VAD decision to update the noise estimate, and the VAD is in the segmenter, downstream. Noise reduction therefore uses the **previous frame's** VAD decision (`Process(..., wasSpeech)`). This is standard for this kind of front-end.

### 2. VAD: per-band noise floor + spectral SNR

Per-frame **rectangular window** + 512-point FFT (480 samples zero-padded) → 24 Mel bands → compared against a **per-band** noise floor:

```
snrDb = 10·log10( Σ band / Σ noise )；snrDb > 6dB ⇒ speech, with a 4-frame hangover after the end
```

**The real improvement over the old criterion is "per band"**: the old implementation had only a single global `_noiseFloor`; colored noise (50Hz AC hum, fan low-frequency rumble) raised the global floor as a whole, drowning the speech with it; a per-band floor raises only the bands where the noise truly exists. This holds naturally in the spectral domain and is impossible with time-domain wideband energy.

**Not overselling**: it is not a "human-voice feature"-type VAD; under stationary wideband noise it still struggles.

#### The criterion is "above the background", not "sounds like a voice", and one important semantic that follows

Precisely because the criterion is "energy significantly above the learned background", **a stationary pure tone is judged non-speech** — a stationary signal *is* the background. This is explicitly pinned in the tests (`稳态纯音_判为非语音_这是正确行为`), so nobody later "fixes" it as a bug. Real speech is detected by syllable dynamics (voiced frames strong, transition frames weak), so the VAD's test signals use **speech-like signals with syllable modulation**, not the constant sine used in the segmenter's tests.

#### Two safety designs (both discovered only after being burned)

**① Cold start must seed the noise floor.** The original version started the noise floor from 0, so the SNR was always "infinite" → every input was judged speech → never converged, and the VAD might as well not exist. Changed to **use the first frame as the seed directly**; the cost is that the first frame is always judged non-speech (irrelevant for a 30ms frame).

**② Pure VAD-led has a catastrophic failure mode; a "strong-energy veto" must be kept.** The VAD's noise floor may be learned wrong at the start of a session (e.g. it opens with continuous speech, learning speech as background), after which it says "non-speech" to real speech — under pure VAD-led, **not a single segment is produced**, worse than no VAD at all. So: once the VAD has converged it leads, but **strong energy (twice the threshold) can veto its "non-speech"**. "Strong" is required so as not to affect the main job — stationary noise usually can't reach twice the threshold, so the VAD still has the final say.

**③ The definition of convergence is a safety valve**: `IsConverged` counts the **number of frames judged non-speech**, not "frames processed". When a session opens with continuous speech it never converges, the segmenter falls back to the energy criterion the whole time, and **the behavior is byte-for-byte identical to before the VAD was added**. `VoiceSegmenter`'s constructor parameter `SpeechVad? vad = null` has the same orientation: all existing unit tests construct without it, so they simultaneously serve as regression proof that "the new code did not change the old path".

Parameters are in the `voice.vad` section of `tuning.json`.

### 3. Noise reduction: per-band Wiener-style spectral subtraction, conservative

```
snr   = band / noise                     （noise floor from per-band tracking）
gain  = max(floorGain, (snr - 1) / snr)   ← Wiener-style, naturally in [0,1]
floorGain = 10^(-12/20)                   ← attenuation capped at -12dB (conservative)
```

**Three hard constraints**:

1. **Transparency is a hard requirement**. When the noise floor is 0 (not yet learned) or all bands have high SNR, the gain is identically 1, and then `IFFT(mask · FFT(x))` **reproduces the input exactly, sample by sample** — in a clean environment it must be entirely absent. This is guarded by a dedicated test (`未见过噪声_原样放行`, sample-by-sample comparison). **For this, windowing was given up**: with windowing you'd need overlap-add for lossless reconstruction, which introduces one frame of algorithmic latency and disrupts the segmenter's fixed frame beat; and "window at analysis, un-window at synthesis" can't be undone at the Hann ends (which are exactly 0). The rectangular window buys round-trip exactness at the cost of spectral leakage — a slight bias for band-energy estimation, acceptable for this purpose.
2. **The per-band SNR is smoothed in time** (`snrSmooth`, default 0.90). Without smoothing, the instantaneous spectral variance of the noise makes the gain jump wildly frame to frame between 0.25~0.7, modulating the residual noise into **musical noise**, to which the ear is very sensitive. After smoothing, the single-frame jump drops from ~0.47 to <0.25; and the speech's SNR is itself large, so the smoothed value shoots up within a frame or two, **without sacrificing attack**.
3. **Update the noise floor only on non-speech frames**, with the decision taken from the VAD's previous-frame result.

Parameters are in the `voice.ns` section of `tuning.json`; `enabled=false` turns it off with one switch.

#### Disposition (2026-09-28): **the product default is changed to off**

This implementation is kept but **pulled out** of the product defaults. Two reasons:

1. **No evidence of benefit**: see "Measured Results" below — on clean recordings the front-end is neutral, and noisy material isn't on hand. Letting it participate by default without evidence on either side is betting.
2. **It has an inexplicable current state**: `SpectralBands` processes only 480 samples (30ms) at a time, so under the production chunk length (100ms) **only the first 30ms is denoised, and the last 70ms passes through byte-for-byte** — an effective coverage of about 30% (`VoicePipelineCharacterizationTests.百毫秒块_只有前三十毫秒被降噪_其余逐字节透传` pins it). "Off" is a state that **can be explained in one sentence**; "accidentally covers only 30%" is not.

**Not deleted**: deleting would drag along the coupling of `SpectralBands.InverseApply` / `BandNoise` and 11 tests — a commitment not easily reverted; "default off" is one line in `tuning.json`, reversible in seconds. **Nor fixed to full-frame**: that too is a C-side behavior change, and it too has no evidence — changing behavior without evidence points the wrong way, and this applies equally to "off" and to "fixed to 100%".

Two resulting **test-criterion changes** (both make the tests more explicit, not looser):

- The noise-reduction cases in `SpeechNoiseSuppressorTests` and the characterization now **explicitly pass `enabledOverride: true`**. Without explicitly enabling it, the "transparency" cases would pass because it **never started** — green-looking but testing nothing. Default values should not be a test's implicit premise.
- Added `VoicePipelineCharacterizationTests.默认关_整块一个字节都不动` to pin today's product behavior: even if the noise floor has been learned, with it off not a single byte is touched. Change it back to `true` and it turns red immediately, because that's a C-side behavior change.

**TODO (needs material)**: once noisy material is on hand, use `tools/voice-ab/cer.ps1` for a three-way A/B {off / current 30% / full-frame 100%}. If full-frame doesn't win, **delete**; if it clearly wins, **fix to full-frame** (changing the characterization above and the 11 noise-reduction tests at the same time). Note that `cer.ps1`'s `norm` regex flattens numbers to `<NUM>`; remove that regex before measuring this kind of gain.

#### A real problem dug out along the way: `Tuning` can't read nested sections (**fixed**)

That "one line in `tuning.json`, reversible in seconds" above **was originally false**, and was only discovered this time.

`Tuning`'s old implementation was `Root()[section][key]`, recognizing only "flat top-level section + direct child key". But the `voice` section nests one level deeper, so the two call conventions **each miss by one step**:

| Call form | Old implementation's behavior |
|---|---|
| `("voice.ns", "enabled")` | Looks for top-level key `voice.ns` — none, fall back |
| `("voice", "ns.enabled")` | Looks for `ns.enabled` under `voice` — doesn't split on the dot, fall back |
| `("gateway", "port")` | Flat, **works** |
| `("router", "taskPrefixes")` | Flat, **works** |

So **all 27 `voice.*` reads were hitting the code fallback**: ADR-0014's `voice.stream`, ADR-0015's `voice.gain` / `voice.vad` / `voice.ns`, and `SpeechPolishOptions.FromTuning()`'s user word list were **all dead configuration**.

**Why nobody found it**: in that version of `tuning.json` the values were **identical one by one** to the code fallbacks (400/1500/8000, 12.0/1.0/0.9/0.35/0.02/4e9, 6.0/4/8, 2000/8.0/40/0.05 all matched), so the "config is effective" and "config is not effective" worlds behaved exactly the same. **It was caught by a positive control**: changing `enabled` to `true` expecting that characterization to turn red, it stayed green — the file was being ignored.

**Fix**: both `section` and `key` are resolved as dotted paths (concatenated then `SelectToken`), so the two call conventions now hit the same config; the JSON must still be nested (the dot is a separator in the path). Because the values already equaled the fallbacks, this fix is **provably behavior-neutral** — after the fix, all 564 tests in the repo change nothing, which is the verification; added `TuningTests.嵌套section_两种调用约定都取得到` and `嵌套取不到_回退而不是抛` to pin it.

**Lesson**: a "configuration layer" that has never been verified to actually read its values is no different from a comment. The positive control (change config → expect behavior change) is the only means to falsify "the config is dead"; the case where the value happens to equal the default makes dead configuration **look exactly like live configuration**.

### 4. Zero new dependencies

FFT and window functions use `NAudio.Dsp` from NAudio 2.4.0's **transitive dependency** (in `NAudio.Core.dll`, already restored), no NuGet reference, no hand-rolling. (Note: the main `NAudio.dll` itself does not contain the Dsp namespace.)

**A pitfall hit and fixed**: NAudio's forward FFT **already includes 1/N normalization**; the inverse transform is unnormalized. Initially I divided by N again in the inverse transform, and the round-trip was off by a factor of 512. The round-trip exactness test caught it immediately.

## Measured Results (honest version: **no effect was measured**)

On the **only real-human recording** (`corpus/real01.wav`, low level), an ablation was run with **deterministic feeding** across three configurations:

| Configuration | raw CER | norm CER |
|---|---|---|
| All off (no front-end, baseline) | 8.2% | 7.7% |
| AGC only | 8.2% | 7.7% |
| Full front-end (AGC+VAD+NS) | 8.2% | 7.7% |

**The three are character-identical. On this segment the front-end is neutral** — neither improves nor regresses ("no regression" was a design goal, achieved; "improvement" was not measured).

Why no effect is explainable, not "a wasted effort":

- this recording's **floor is digital silence** (100ms-window RMS median = 1), so noise reduction has nothing to do (when the noise floor ≈ 0, the gain is identically 1, see the "transparency" section);
- its **SNR is already high**, the VAD and the energy criterion agree, and the segment boundaries don't diverge;
- AGC did raise it to the target level, but recognition quality is insensitive on this segment — **the low-level-induced mis-segmentation did not occur on this segment** (its syllable gaps are long enough, and the energy criterion also cut correctly).

**Conclusion: the front-end is "insurance for noise and extreme low level", and should be imperceptible on clean recordings.** To prove its value, a **noisy** recording (fan/keyboard/street noise floor) is needed — such material is currently unavailable. This is the **unfinished part** of this delivery.

### Also correcting an earlier wrong conclusion

Before this work, `docs/voice-wechat-gap.md` had said "low-level recording CER 18.5%, dropping to 6.2% with +14dB gain", and explained the causality from it. **That causal chain does not hold**: 18.5% was an **artifact of the measurement method in real-time-feed mode**, not recognition quality. The same audio, in the same "no front-end" configuration, is **7.7%** under deterministic feeding. The gap report has been corrected accordingly.

## Three real problems found and fixed along the way

### 1. Noise reduction breaks spectral conjugate symmetry (**the most severe**)

NAudio does a full complex FFT. `InverseApply` initially multiplied only the first half of the bins (1–255) by the band gain, **without multiplying the conjugate mirror 257–511**, so the spectrum was no longer symmetric and the inverse transform gave the wrong thing — measured as **26× amplification with clipping**, turning the recognition result into a pile of unrelated words ("红烧肉" → "红头路").

**Why the tests didn't catch it**: the round-trip exactness test used gains **all equal to 1**, so multiplying or not made no difference. Added a test "uniform attenuation 0.5 → output should be 0.5× the input", and it caught it immediately. **Lesson: a transparency test must not only test identity; it must test a non-1 gain.**

### 2. AGC's adaptation is by "number of calls" rather than "time"

`AdaptRate` was defined as "0.05 per chunk". The microphone callback's chunk length is 100ms (time constant about 2 seconds, per design), but on the real-time-feed path the chunk length is ~10ms → the time constant shrinks to 0.2 seconds → `_level` bounces up and down with syllable gaps, quiet segments drift all the way to the noise level, the gain hits the 8× cap, and **the speech segments that actually need amplification stay at 1.0×**.

Fix: all adaptation rates are scaled by chunk duration (`1-(1-rate)^(dt/0.1)`), and the initial value starts from "accumulating 100ms" rather than from a single chunk. Added a regression test "chunk lengths 3200 and 320 should give the same gain".

### 3. The measurement bench itself had two defects that could fake conclusions

- **Warm-up used the corpus under test**: warming up with `clips[0]` meant that when it was the clip to be tested, model load and residual state from the previous round leaked into the measurement — manifesting as "the first-ranked clip collapses entirely, later ones are normal", with an abnormally small first-character latency (earlier than the speech onset in the audio — a snapshot from the previous round leaked into this one). Changed to **synthetic-signal warm-up**.
- **Real-time feeding is itself nondeterministic**: the decode chain's timing fluctuates with machine state, wrap-up may not drain, the final segment's text may be lost, and the same configuration produced 24/37/53 different snapshot counts. Accuracy measurement and latency measurement must be **separated**: add `SIDESK_VOICE_AB_UNPACED=1` to feed all at once, so the CER is reproducible.

These two defects are the direct source of that false "low-level 18.5%" conclusion.

## Consequences

**Benefits**: under low level and colored noise, segment boundaries no longer cut inside words; recognition input in noisy environments is cleaner. In a clean environment, byte-for-byte no regression (guaranteed both by tests and by the constructor parameter).

**Costs and boundaries**:

1. Two 512-point FFTs per frame (VAD + NS) + one inverse transform. It runs on the audio callback thread, with all buffers pre-allocated; if measurement exceeds budget, they can be merged into a single FFT.
2. **Still not an NN front-end**. Compared with WeChat, what's missing is: AEC (not needed on this machine — no echo path), the suppression quality of NN noise reduction and NN-AEC, and end-to-end tuning of that ASR-dedicated pathway. This ADR completes the **simplest stages** of this chain.
3. VAD still struggles under stationary wideband noise; pure tones/stationary tones are judged as background (see above — this is the correct semantic).

## Verification

- Unit tests: `SpectralBandsTests` / `SpeechVadTests` / `SpeechNoiseSuppressorTests` / `VoiceSegmenterVadTests` (the last group is a **controlled experiment**: the same signal fed through a pure-energy path and a VAD path, asserting the outputs differ and stating which is right)
- Existing `VoiceSegmenterTests` / `VoiceSegmenterStreamingTests` **stay all-green unchanged** (the old path was not modified)
- End-to-end effect: `tools/voice-ab/cer.ps1` on `tools/voice-ab/corpus/real01.wav` (that low-level real-human recording) comparing the CER before and after adding the front-end
