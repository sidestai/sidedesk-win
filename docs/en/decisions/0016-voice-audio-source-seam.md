# ADR-0016: The Audio Capture Seam — `IAudioSource` and `VoiceFrontEnd`

> **English edition.** Source of truth: [0016-voice-audio-source-seam.md](../../decisions/0016-voice-audio-source-seam.md) (Chinese). Translated 2026-10-07. The Chinese version is authoritative; this translation follows on a best-effort basis.

- Date: 2026-09-28
- Status: Accepted (Phase 1 implemented)
- Related: ADR-0014 (streaming and bounded retraction), ADR-0015 (audio front-end), `docs/wechat-voice-local-flow.md`

## Background

`IVoiceRecognizer` **welded capture** onto the recognizer — `StartMic()` is an interface member, and the two engines (`SenseVoiceRecognizer` / `WhisperVoiceRecognizer`) each built a whole set of capture and preprocessing wiring:

- the `WaveInEvent` init block, the three-in-a-row processing in the `DataAvailable` callback, the stream pump thread, `StopMic`, the failure paths — **duplicated word for word**;
- the preprocessing chain wiring (archive → NS → gain → segmentation) was **copied 4 times**, and the `Reset()` sequence was also copied 4 times with inconsistent order;
- of the four copies, **only one** had session archiving — so `SIDESK_VOICE_CAPTURE_DIR` **silently failed** on the Whisper path.

The consequence isn't just duplication: **switching the capture pathway (WASAPI) requires changing every engine**, and going online-ASR requires a third copy.

There is also an invisible foundational problem: **the whole repo has zero resampling code**, `16k/16bit/mono` is an **assumption**, not a conversion (relies on the `WaveInEvent.WaveFormat` declaration), with hardcoding scattered across 10 places and PCM16 little-endian decoding in 5 places.

## Decision

### 1. Open the seam **below** the interface, leaving `IVoiceRecognizer`'s member set untouched

`IVoiceRecognizer`'s members are **unchanged word for word**. Three hard constraints:

1. **Model caching**: `SenseVoiceRecognizer._recognizer` is an instance field (240MB int8, lazily loaded), and the orchestration layer calls `Create()` only once then repeatedly `StartMic()`. If it were changed to construct the recognizer per session ⇒ reloading 240MB per session.
2. **Integration tests are the only injection point**: three E2E tests go `new SenseVoiceRecognizer()` → `StartStream(new MemoryStream(pcm))` (**concrete type**), and `InternalsVisibleTo` **does not grant `IntegrationTests`** ⇒ `StartStream` must stay public.
3. **The discipline of the old path staying unchanged**: the interface unchanged ⇒ the orchestration layer (`NativeModePanel.Voice*.cs`) and all existing tests stay untouched.

### 2. Layering

```
L0  capture      IAudioSource（internal）     MicAudioSource / StreamAudioSource /（future WasapiAudioSource）
                 contract: Format must be IsCanonical, else throw at construction
                    │
L1  front-end pipeline    VoiceFrontEnd（public）       archive raw → NS → gain → segmentation (incl. VAD)
                 holds VoiceSegmenter; engines subscribe to its events; Reset() is the only reset point
                    │
L2  recognition engine    IVoiceRecognizer（public）    SenseVoice / Whisper / SAPI（+ future online）
                 members unchanged; StartMic/StartStream shrink to "reset + forward to the front-end"
```

**Why the seam is between L0/L1 rather than L1/L2**: encoding (future Opus) hides **below** `IAudioSource` — `OpusAudioSource` decodes internally and still produces canonical PCM16, so **the recognizer never sees the encoding**. (**Mind the direction**: this only speaks of "inbound" — audio entering the machine. Outbound (the machine sending to the cloud) encoding belongs to the online path's own transport layer, inside the L2 implementation, and **is not `IAudioSource`**. See §7.2.)

### 3. Front-end chain order (aligned word for word with the original `SenseVoiceRecognizer.StartMic` callback)

```
① archive **raw** audio   （the corpus wants the microphone as-is; placed before preprocessing, else the real level can't be restored）
② noise reduction              update the noise estimate using the **previous frame's** VAD decision — NS is upstream of VAD, this is the standard one-frame closed loop
③ gain normalization
④ segmentation（VAD inside the segmenter）
```

### 4. Invariants (review checklist)

1. **`VoiceFrontEnd.Reset()` is the repo's only call site of `VoiceSegmenter.Reset()`**, and it **additionally calls `_vad?.Reset()` explicitly**. That extra call is **redundant but deliberate**: `VoiceSegmenter.Reset()` would call it internally anyway, but hanging this invariant on another class's private implementation is fragile. `SpeechVad.Reset()` only clears the convergence counter/hangover/this-frame decision, and **keeps the learned noise floor**, so it is idempotent. → guarded by `VoicePipelineCharacterizationTests.分段器复位_VAD收敛状态被清_噪声底保留`.
2. **`StopCapturing()`'s order cannot be swapped**: stop the source → let the stream pump drain naturally (`Join(3000)`) → flush the segmenter. Cutting it off immediately would end the pump before it reads the remaining audio, losing tail audio (reproduced on the phone path in real tests).
3. **`Dispose()` does not flush** (`StopCapturing(flush: false)`): flushing on the dispose path would trigger `SegmentReady`, and the caller (exception / engine switch) isn't waiting to receive text.
4. **`VoiceFormat` definitions stay in place, references centralized**: `FrameMs` / `FrameBytes` remain defined in `VoiceSegmenter` (it carries six guard-test groups; changing them would break the "zero-change" proof); `VoiceFormat` only references.
5. **The pump thread handle must be available at construction time**: `StreamAudioSource.Pump` is assigned after the thread is created in the **constructor**, not in `Start()`. **This one was learned the hard way**: in the Phase 1 commit it was assigned inside `Start()`, and a caller read `Pump` before `Start()` ⇒ always `null` ⇒ the `Join` in `StopCapturing` was skipped entirely, and the possibility of losing tail audio reappeared. The two existing front-end tests at the time both relied on `Sleep(200)` to let the pump finish first, **which happened to mask it** — this is precisely what "the guard file's zero-line change" cannot prove: it proves **the part that was moved** didn't change, it cannot prove **the newly written wiring** is correct. → guarded by `VoiceFrontEndTests.停止采集_必须等流泵把在途块喂完` (verified: reverting to the old form turns it red).

### 5. Deliberately **not** unified: `SapiVoiceRecognizer`

It **owns both transport and model** (`System.Speech` opens the mic and receives the stream itself), and this repo can't get the PCM — live evidence of "L0 has no consensus interface" (compared against the six-layer consensus of open-source ASR).

**Not forcing it into line is a decision, not an omission**: the SAPI path therefore permanently forgoes VAD / gain / archiving. It is the "zero-download fallback path"; under the `auto` path, a user only meets it when **both** "model missing" and "fresh Win11 missing speech components" hold. **We don't do** engineering like "add a PCM tap to SAPI".

### 6. Format contract (Phase 2)

**Canonical format = 16kHz / mono / PCM16 little-endian**, with the sole reference point being `VoiceFormat`.

Four layers of bypass prevention, **from cheap to expensive**:

1. **Type level**: all format boundaries take `AudioFormatInfo`; `AttachSource` asserts `Format.IsCanonical` at mount time and throws otherwise — this makes the "contract" line in the layering diagram at L0 actually real (in Phase 1 it was only a comment).
2. **Single constant source**: new code always uses `VoiceFormat.*`, no literals.
3. **Gate** (`check-wiring.ps1` `[4/4]`): under `Services/Voice/**`, a **first argument that is a bare number** to `new WaveFormat(` / `new SpeechAudioFormatInfo(` / `CreateIeeeFloatWaveFormat(` is an ERROR; bare sample-rate numbers (`16000`/`22050`/`44100`/`48000`) are an ERROR except in the exemption list. Comments are first length-replaced with spaces before scanning — `AudioFormatInfo`'s summary itself gives `new WaveFormat(16000,…)` as a counter-example. **All four entries in the exemption list are debt of "frozen guard files"** (that zero-line-change proof is still owed), and an unmatched exemption reports a WARN requiring removal, so the list won't rot as the code drifts. → A positive control was done: injecting a violation gives 3 ERRORs, with precise file:line.
4. **Converter**: `PcmFormatConverter.ToCanonical` is the sole cross-format entry.

**One deviation on "reject" vs "convert"**: the plan text said "non-canonical format → reject + warn". **The implementation changed it to convert**, because rejection has **no basis to reject on** given the frozen `IVoiceRecognizer.StartStream(Stream)` — the signature has no format parameter, and when the caller doesn't declare it there is simply no way to tell what was handed in. So it became: the caller **may** declare (`VoiceFrontEnd.StartStream(pcm, from)`), and if declared and non-canonical it converts; if not declared it passes through as canonical (zero cost, byte-for-byte identical to before the migration). **The cost is a known gap**: not declaring while actually feeding 48k will still silently recognize as garbage. **Plugging it requires extending the interface**, which is a matter for hooking up the online path. **Unsupported bit depths still throw** — "don't guess" makes no concession.

**Debt registration**: `MicGainNormalizer.SampleRate = 16000` and `SpectralBands`'s `16000.0` are genuine duplicate constants, **left unchanged this round** — changing them would destroy the Phase 1 "guard file zero-line change" proof. They are now **explicitly listed** in the gate's exemption list, which is better than silently leaving them; they'll be closed out together once that proof is no longer needed.

### 7. The online-ASR seam (Phase 4: **documentation only, no network code**)

#### 7.1 Where the seam is

```
L0 capture   IAudioSource（internal）
              ├─ MicAudioSource / StreamAudioSource      today
              ├─ WasapiAudioSource                        not done (see §Open)
              └─ OpusAudioSource                          not done: the phone relay's Opus is decoded here
                                                          ⇒ downstream only canonical PCM16, **the recognizer never sees the encoding**
L1 front-end VoiceFrontEnd (archive → NS → gain → segmentation)    the online path **reuses it, unchanged**
L2 recognition IVoiceRecognizer（public）
              ├─ SenseVoice / Whisper / SAPI              today, all local
              └─ online path                              not done: **replaces only this layer**
```

**The online path replaces only L2.** L0/L1 stay put, not because it's less trouble, but because what they handle has nothing to do with "recognition local or remote": archiving must align with the corpus, and gain must align with the microphone level (a remote service can't see our level), and the online path needs both just the same.

#### 7.2 One thing easy to misplace: Opus has **two directions**

The plan's line "encoding hides below `IAudioSource`" is only half right; stating it clearly so nobody later hooks it up in the wrong place:

| Direction | Example | Encoding owner | Who can't see the encoding |
|---|---|---|---|
| **Inbound**（audio into the machine） | phone scan relay (Opus) | `OpusAudioSource`, **below L0** | the entire L1/L2 can't see it |
| **Outbound**（machine sends to cloud） | online ASR uplink | the online path's **own transport layer**, **inside the L2 implementation** | L0/L1 and the rest of the recognizer can't see it |

The two are not the same position. **Outbound encoding is not `IAudioSource`** — that interface handles "where the audio comes from", not "where it is sent".

#### 7.3 Watermark ↔ interim/final mapping table

The local state machine is `VoiceStabilizer` (ADR-0014); the cloud is interim/final dual-channel. The mapping is:

| Local action | Online protocol counterpart | Mapping rule |
|---|---|---|
| `ApplyPartial(text, revision)` | interim result | each interim computes a new revision; **revision uses a local monotonic counter**, not the server's serial |
| `CommitChunk(text)` | final result | commit once per final. **The online path should turn off tail-head de-overlap** (the server guarantees no duplication), but **keep this code** — it compensates for the local "provisional chunk carrying 300ms of audio overlap"; not using it online doesn't mean it can be deleted |
| `SealSegment(text)` | **no counterpart** | the server won't give "whole-segment authority". The replacement is 7.4's "first final is authority" |
| `Seal()` | session-end frame / timeout | called after receiving the end acknowledgment |
| `VoiceTranscript.CommittedLength` | **no counterpart** | a local concept. **Don't try to map it** — it expresses "the position the injection layer has already typed into the target window and can't rewrite" |
| server `sentence_id` / `sn` / `seq` | **not used** | the semantics are "which sentence"; the local `Revision` is "which snapshot". Mixing them mistakes the snapshot serial for the sentence serial; symptom: out-of-order drops or duplicate injection |

An incidental conclusion: the online path's `SupportsPartialResults` is **true** (it has true streaming), so the orchestration layer takes the snapshot path — isomorphic to SenseVoice, no new branch needed on the UI side.

#### 7.4 One thing that **must be decided** before hooking up a provider: what to do when the server revises already-final text

There is a hard local invariant: **text before `CommittedLength` never changes**. `VoiceInjectionSession`'s ledger is built on it — injection changes characters by "backspace + retype", and the allowed retraction is limited by `VoiceInjectMaxRetract`. Some vendors allow revising results that have already been finalized.

| Option | Approach | Cost |
|---|---|---|
| **(A) first final is authoritative** (recommended) | discard subsequent revisions of the same segment | lose a few revisions (mostly punctuation, number formatting); **the injection path needs no change at all** |
| (B) express revisions via `Revision` | revisions enter only the unfinalized tail, **don't advance `CommittedLength`** | "text already shown as final changes again"; the UI and injection must both handle rollback |

**Recommendation is (A)**: this tool's main scenario is "typing characters into another window as you speak"; the risk and benefit of retracting already-typed characters are asymmetric — injection safety > text fidelity. **(A) is the default when hooking up a provider; if (B) is ever done, it needs a separate ADR.**

#### 7.5 Interface gap: only a wrap-up channel, **no failure channel**

`IVoiceRecognizer` today has only one wrap-up signal, `Completed`. The online path's failures (disconnect / timeout / auth failure / quota exhausted) must be distinguishable from "normal wrap-up" — otherwise the UI shows recognition complete while not a single character was recognized.

**Not implemented this iteration, but this is the first place the interface must be extended before hooking up a provider.** Recorded here so it isn't treated as "we'll deal with it then".

#### 7.6 Explicitly not done

Auth · token refresh · reconnect backoff · heartbeat keep-alive · WS client and protocol codec · Opus codec · uplink bandwidth adaptation · packet-loss compensation · **multi-provider abstraction layer**.

The last is deliberate: **hook up one first**, and abstract when a second arrives. Abstracting now is guessing at the shape of protocol differences.

#### 7.7 What the format contract requires of the online path (good news: no change needed)

iFlytek / Tencent Cloud / Alibaba Cloud / Deepgram / Google / Azure all want **16k / 16bit / mono PCM**, **consistent** with `VoiceFormat.Canonical`, directly usable. If some vendor wants another format, the change point is the uplink encoder (7.2's outbound cell), **not the recognizer**.

### 8. Phase 5 (Chinese ITN) conclusion: **not shipped**

#### 8.1 The finished part

Built a C API DLL of WeTextProcessing (upstream **does not ship Windows binaries**). `tools/wetext/` is a **reproducible rebuild recipe**: upstream commit, three MSVC portability patches, FST download URL, artifact sha256.

- **Upstream README's Windows build command doesn't work today**, needs three patches: `-Wextra` is illegal on cl (D8021), `windows.h`'s `min`/`max` macros clash with `numeric_limits<>::max()`, `M_LN2` needs `_USE_MATH_DEFINES`.
- The artifact is **1.85 MB** (DLL 512 KB + FST 1.36 MB), with **the only runtime dependency being the MSVC runtime** — OpenFST/glog/gflags are all statically linked into that one DLL.
- It has an official **C API** (opaque handle + `wetext_normalize`), far more stable than P/Invoking a C++ class.
- The wrapper class `WenetItnProcessor` was written and compiled, **but deleted with the landing of this decision**. Two properties worth remembering: ① two **uncatchable** failures on the native side — a mismatched tagger filename prefix triggers `LOG(FATAL)` → `abort()` (which `catch(...)` can't catch), and a missing FST causes a null-pointer dereference with no null check — so validation must be **front-loaded** before any native call; ② the returned string is native `new[]`, and **must** be freed with `wetext_free_string`.

#### 8.2 Why not ship: it breaks common words

118 candidates measured, **95 were changed**. The killer isn't obscure idioms, it's everyday words:

| Input | Output | |
|---|---|---|
| 一直 | `1直` | common word |
| 十分 | `10分` | common word |
| 一定 | `1定` | common word |
| 一样 / 一点 / 一系列 | `1样` / `1点` / `1系列` | common words |
| 之一 / 唯一 / 万一 | `之1` / `唯1` / `万1` | common words |
| 四面八方 | `4面8方` | idiom |
| 半斤八两 | `半斤8两` | idiom |
| 十万火急 | `100000火急` | idiom |

The full list is in `tools/wetext/measured-fst-behavior.txt`.

**This is the design behavior of this upstream FST, not us using the wrong entry**: `wetext_normalize` is the documented ITN entry, and the positive cases match the upstream README word for word (`二点五平方电线` → `2.5平方电线`).

What it hits is the "no word changing" that this ADR's **explicitly not done** section rules out. The plan's acceptance criterion ("not one of the negative-case group may be changed") **can be satisfied literally** — the PUA sentinels measured pass through the ITN verbatim, and mask→ITN→unmask lets the designated negative cases through while the real numbers beside them still convert. But the real failure surface is **the most commonly used batch of words in the language**, the protection table can never be completed, and **every miss is a silent word change**. Trading an incompletable table for a capability that only serves the fallback path isn't worth it.

#### 8.3 An incidental answer to a more important question: the default path **doesn't** have this defect

In `SenseVoiceRecognizer`, `UseInverseTextNormalization = 1` is **hardcoded**, and SenseVoice is the `auto` path's first choice with the model already shipped — so a real question arose: **does the default path have the same defect, just untested?**

**Measured answer: no.** The model's built-in ITN is trained, not a rule FST, and behaves far better:

| Said | `use_itn=1` |
|---|---|
| 这个要三百二十块钱。 | 这个要**320**块钱。 ← positive control: ITN is indeed active |
| 我一直觉得这个方法十分可靠。 | **一直 / 十分 intact** |
| 这件事一定要按计划办，结果和上次一样。 | **一定 / 一样 intact** |
| 有一点需要注意，这是我们唯一的方案。 | **一点 / 唯一 intact** |

Pinned as `SenseVoiceItnBehaviorTests` (**with a positive control** — without the "三百二十→320" line, "common words unchanged" could only prove this path's ITN isn't active at all, i.e. spinning idle).

**So: the default path is safe, and this rule FST is strictly worse than what the default path already has.** That's harder than "narrow benefit" — it's "it makes results worse".

#### 8.4 What to keep and what not to keep

- **Keep**: `tools/wetext/` (build recipe, three patches, smoke script, measurement data).
- **Don't keep**: the shipped resource and the wrapper class (deleted).

**This is "not shipping for now", not "never doing it".** The premise for restarting is that the ruleset no longer changes common words, or the protection table can cover an acceptable degree — both need new evidence. It also requires first answering §8.3's question: **the default path's ITN already works; anything newly introduced must be clearly better than it, or it isn't worth it.**

## Consequences

**Benefits**: switching the capture pathway = adding one `IAudioSource` implementation; switching the recognizer doesn't touch capture; the preprocessing chain exists in one place, `Reset()` in one place, archiving is consistent across paths (the Whisper path's silent failure is fixed).

**Costs and boundaries**:

1. **The Whisper path regaining archiving** is this ADR's only deliberate behavior change. It takes effect only when `SIDESK_VOICE_CAPTURE_DIR` is set, and the product path never sets it ⇒ **byte-for-byte unchanged for the C side**, affecting only dev/eval.
2. **The canonical format chooses `int16` over `float32`** (effective when Phase 2 lands the converter): the six guard-test groups' magnitude assumptions (`BandNoise.NoiseCeiling=4e9`, `SpeechVad.thresholdDb`) are all built on int16; and the audio callback thread **requires zero allocation** (explicitly written in `SpectralBands`'s class comment), while converting a 100ms chunk to f32 produces 64KB of garbage per second. **f32 is used only as an intermediate at conversion boundaries.**
3. **Hardcoded literals are closed out by Phase 2's `VoiceFormat` + `PcmFormatConverter` + gate `[4/4]`**, with four residuals (duplicate constants in three frozen guard files) accounted for in the gate's exemption list.

## Open / Deferred

- **WASAPI capture**: not this round. The original rejection reason ("can't set the category") has been falsified, but **the benefit is still unverified** (needs a non-PowerShell host rerunning the four-category comparison), and the motivation has reversed (WeChat chose `Other + RAW` itself, i.e. **avoiding** the system APO). `IAudioSource` is that position.
- **Online ASR**: only the seam is left, no network code — **see §7** (in the layering, only L2 is replaced; Opus's two directions; the watermark ↔ interim/final mapping table; the "first final is authoritative" policy; the missing failure channel; the explicit not-done list). Two things that must be decided before hooking up a provider: the **revision policy** (§7.4) and the **failure channel** (§7.5).
- **Chinese ITN (WeTextProcessing)**: **not shipped for now**, see §8. The build recipe and measurement data stay in `tools/wetext/`.
- **The watermark can roll back — settled: it is not a defect, it is **two watermarks crammed into one number**.**
  `VoiceStabilizer.SealSegment` replaces the provisional chunks wholesale with the segment-authoritative text, while `CommittedLength = (session + chunks).Length` counts the provisional chunks as committed, so when the segment-end text is shorter it rolls back (measured `21 → 18`). **The original judgment was "only one of the two can be changed", which was wrong** — after checking the consumers, the fact is **two semantics share one field**: `SealedLength` (only sealed segments, monotonic non-decreasing, character-constant) and `CommittedLength` (includes the current segment's provisional chunks, boundedly rollback-able within the current segment). Now split into two fields, with the invariants `0 <= SealedLength <= CommittedLength <= Text.Length`, `SealedLength` monotonic non-decreasing, and `CommittedLength` never rolling back below `SealedLength`. Full statement in **ADR-0014 §2.1**.
  **Two related corrections**: ① `VoiceInjectionSession` **does not read the watermarks** (only takes `Text` + its own ledger), so a rollback does not make it rewrite already-typed characters — that judgment was also wrong; ② the real problem was never the implementation, it was that `VoiceTranscript` / `IVoiceRecognizer` / `VoiceSessionBuffer` all **say in their docs "no longer revised"**, and that `Math.Clamp` in `VoiceSessionBuffer` is the patch for that contradiction. The docs are changed, the patch is kept (still correct). This defect had **been masked all along**: that old assertion in `SenseVoiceStreamingE2ETests` looped zero times and was vacuously true when "the pipeline produces no text" — it was only exposed after the audio-loss defect above was fixed.
- Two things needing measurement to settle: the effect of resampling on CER, and the three-way noise-reduction A/B on noisy material.
