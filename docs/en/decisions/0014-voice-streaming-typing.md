# ADR-0014: WeChat-style Voice Input — In-Process Sliding-Window Streaming with Bounded Retraction

> **English edition.** Source of truth: [0014-voice-streaming-typing.md](../../decisions/0014-voice-streaming-typing.md) (Chinese). Translated 2026-10-07. The Chinese version is authoritative; this translation follows on a best-effort basis.

- Date: 2026-09-27
- Status: Accepted (in rollout: engine layer and orchestration layer connected; text polishing and dispatch see "Rollout Status")
- Related: ADR-0006 (Whisper ASR engine selection), issue #44 (multi-engine abstraction), #78 (tuning data layer), #83/#84 (voice UX)

## Background

SideDesk's voice input was originally **segment-level batch**: `VoiceSegmenter` splits segments by energy threshold, and text only appears after 600ms of trailing silence; once the orchestration layer gets the text it does `+= ` — **append only, never look back**. What the user perceives is "a whole sentence pops out only after you finish speaking", far from WeChat PC's "hold Ctrl+Win to transcribe live as you speak, where a mid-sentence correction retroactively rewrites the earlier text".

The shape derived from comparing against WeChat (packet capture + in-memory instrumentation, see `docs/voice-wechat-gap.md`) is: fixed-length small-chunk streaming uplink (Opus, ~1.6 kB/packet, ~3 packets/sec, MMTLS short connections), with the client retroactively rewriting already-displayed earlier text through an `editwhiletalk` / `reedited` state machine, and offering a "polish text" step at the end to strip filler words.

Should we **rewrite the engine layer** and swap it for a true streaming model?

**No.** The local ASR is SenseVoice-Small (`src/SideDesk/Services/Voice/SenseVoiceRecognizer.cs`), a non-autoregressive encoder-only SAN-M + CTC model that **does not itself have frame-synchronous streaming decode capability**. Every SenseVoice implementation that claims streaming support (`SenseVoice.cpp`'s `sense-voice-stream`, `transcribe.cpp`, FunASR's WebSocket, `sherpa-onnx`'s Qwen3-ASR integration) uses **chunking + simulation** — repeatedly decoding whole chunks cut at 200ms~2s, not frame-synchronous. In other words, "hook up a streaming service" and "in-process sliding window" are **algorithmically equivalent**; the difference is only in engineering shape.

So what this ADR answers is: **without rewriting the engine layer, how to turn "one utterance in, one utterance out, append-only" into "transcribe live as you speak, retroactively correctable", without dragging CPU and memory down.**

## Decision

### 1. Streaming = in-process sliding-window re-decode, no new process/binary

Reasons for choosing **in-process** over service-ification (FunASR WS / SenseVoice-API):

- sherpa-onnx is already in-process and already shipped, **zero new dependencies**;
- one fewer resident service to deploy and troubleshoot; the Velopack packaging surface is unchanged;
- the repo's gates (frozen files, 800-line limit, bidirectional registry checks) are friendly to pure-C# changes.

**The cost is known**: model load and decode both consume this process's CPU/memory (int8 ONNX about 240MB on disk, about 0.4GB in memory, `NumThreads=4`). That is what "zero deployment cost" buys.

### 2. Three source paths merged into a single watermark (`VoiceStabilizer` / `VoiceTranscript`)

Within a segment, audio has three production paths with different reliability:

| Source | Trigger | Reliability |
|---|---|---|
| Provisional chunk `CommitChunk` | segmenter's 240ms short-silence boundary (`ProvisionalSegmentReady`) | **authoritative**, appended after de-overlap |
| Whole segment `SealSegment` | existing 600ms end-of-sentence (`SegmentReady`) | **most authoritative**, replaces this segment wholesale |
| Window `ApplyPartial` | 400ms periodic re-decode (`DecodeRequested`) | **not finalized**, replaces the tail wholesale |

The merged result is a snapshot `VoiceTranscript(Text, CommittedLength, Revision, SealedLength)` (`src/SideDesk/Services/Voice/VoiceTranscript.cs`). Compared with Tencent Cloud real-time ASR's `sentence_id`/`sentence_type`: this scheme expresses "definite/indefinite" as a **watermark** rather than per-sentence status bits — because the local engine re-decodes by chunk, and the granularity of finalization is "chunk", not "sentence".

**Why whole-segment authority should "replace" rather than "append"**: within a segment, provisional chunks are cut by energy valleys, and boundaries may fall in the middle of a word; the engine's end-of-segment output is the whole-segment authoritative transcription, which disagrees with the provisional-chunk segmentation, so it can only replace wholesale — otherwise duplication or a misaligned half-sentence results.

#### 2.1 Two watermarks (restated 2026-09-28)

**The original statement was wrong; corrected here.** This section previously said "characters before `CommittedLength` are **never revised again**", but in the implementation `SealSegment` **replaces wholesale** the accumulation for the current segment with the whole-segment authoritative result — when the authoritative text is **shorter** than the provisional chunks, that number **rolls back** (whole-session measurements have shown `21 → 18`). The doc and the implementation disagreed from day one, and the sole consumer `VoiceSessionBuffer` clamps it back via `Math.Clamp` — the patch was always there, but nobody changed the contract.

The fact is that **two different semantics were crammed into one number**, so split into two:

| Field | Semantics | Monotonic? | Who uses it |
|---|---|---|---|
| `SealedLength` | **immutable** prefix: contains only **sealed-segment** text (`_sessionText`, pure append) | **monotonic non-decreasing**, constant character by character | persistence, external publishing, all consumers that "require it never change" |
| `CommittedLength` | **finalized, injectable** prefix: counts **the current segment's provisional chunks** too | may **roll back boundedly** within the current segment | live injection (the premise that "transcribe live as you speak" can work) |

Three invariants (pinned by both `VoiceStabilizerTests` and `SenseVoiceStreamingE2ETests`):

1. `0 <= SealedLength <= CommittedLength <= Text.Length` (squeeze)
2. `SealedLength` is monotonic non-decreasing
3. `CommittedLength` **never rolls back below `SealedLength`** ← this is the accurate statement of "bounded retraction"

That is: **the part stated once and no longer changed (sealed segments) has a hard guarantee; the part that may be replaced at segment end (the current segment) does not.** Conflating the two — whether asserting "monotonic" or asserting "rollback-able" — is wrong.

**Note that `VoiceInjectionSession` does not read these two watermarks** (it only takes `Text` and uses its own ledger + `TextEditPlanner` to compute backspaces and retyping). So a watermark rollback **does not** make the injection layer rewrite already-typed characters — it would anyway compute how much to retract based on the change in `Text`. The watermarks are **for the UI and persistence**. `VoiceAbHarnessTests.CountRewrites` counts rollbacks into the "rewrite" metric (its comment already declares that segment-end replacement counts too).

**Three inviolable principles**:

1. **No audio↔text time alignment** — after ITN the timestamps are unreliable; stable segmentation can only rely on the segmenter's energy valleys;
2. **Re-decode never recycles an already-finalized prefix** — the key to long sessions not exploding;
3. **Serial + merge, not concurrent** — see next item.

### 3. All decoding goes through one serial chain (`VoiceDecodeScheduler`)

sherpa-onnx's `OfflineRecognizer` is a single shared model instance; with `NumThreads=4`, concurrent `Decode` calls only starve each other. `src/SideDesk/Services/Voice/VoiceDecodeScheduler.cs` queues two kinds of tasks into one chain:

- **finalizations** (`EnqueueFinal`): never dropped, strictly ordered — dropping loses characters;
- **intermediate results** (`EnqueuePartial`): at most **the latest one** not-yet-started task is kept at any moment; older ones are dropped outright — an intermediate result's value decays with time, and pile-up only slows down finalizations.

When a new finalization arrives, `CancelPartials()` invalidates in-flight intermediate results (their conclusions will be overwritten by the authoritative result momentarily; running them is wasted). Note that sherpa-onnx's `Decode` **cannot be interrupted midway**; cancellation only guarantees "the result is discarded", not "it ends early".

### 4. Retraction is **bounded**: stable-zone/hot-zone split + adaptive downclocking

"Copying WeChat" = retroactively rewriting an entire session. But under a non-streaming model, re-decode cost grows **quadratically** with audio length (a 15s session needs about 25 re-decodes). `src/SideDesk/Services/Voice/VoicePartialWindow.cs` compresses it to constant cost with two mechanisms:

1. **The window clears at provisional boundaries**: the audio at the boundary has already been finalized by `CommitChunk`, so the window restarts from the boundary;
2. **Adaptive downclocking**: if a single decode exceeds 1.5× the beat, widen the interval (up to 4×); if below half, pull it back.

Plus the segmenter's existing 15s forced split, the window length is naturally bounded.

**Effect**: near (hot zone) is truly streaming and retroactively correctable; far (stable zone) is finalized. **This is an honest engineering boundary, not full "indefinite retraction"** — the gap versus WeChat is quantified based on this, recorded in `docs/voice-wechat-gap.md`.

The beat constants live in the `voice.stream` section of `src/SideDesk/resources/tuning.json` (`decodeIntervalMs` / `hotZoneMs` / `maxWindowMs`), effective on file change.

**Measured real-time factor (RTF)**: `实时率_解码快于实时` in `tests/SideDesk.IntegrationTests/SenseVoiceStreamingE2ETests.cs` pins it as a permanent test — 12.09s of audio, session wall clock 4.87s, **RTF upper bound 0.402** (upper bound: includes segmentation/scheduling/thread switching, not pure decode alone). That is, decode is about 2.5× real time, so the premise of the sliding window holds.

From this, back-check the reasonableness of the default constants: pure decode RTF is about 0.25; decoding a 1.5s hot-zone window ≈0.38s, just within the 400ms beat; if the window grows longer it crosses the beat, at which point adaptive downclocking takes over (exactly why it exists). **Check this number first when changing machines or models**, then decide whether to adjust `decodeIntervalMs` / `hotZoneMs`.

### 5. Two modes for where text goes, **default is paste**

| Mode | Behavior | Landing point |
|---|---|---|
| `paste` (default) | only shows live in the floating window; pastes to the focus position on release | existing path unchanged |
| `inject` | types directly into the current focus input box as you speak (WeChat-style) | `src/SideDesk/Views/MainWindow.VoiceInject.cs` + `src/SideDesk/Services/Voice/VoiceInjectionSession.cs` |

Default is `paste`: `inject` types into **any foreground application's input box**; the risk is asymmetric, so it must be explicitly enabled by the user.

The key constraints of `inject` mode (each corresponds to a real failure mode):

- **Use only a single "already-injected text" string ledger**, computing backspaces and retyping via `TextEditPlanner.Compute` (longest common prefix + wholesale retype of the tail), **no edit distance** — we don't know where the caret is in the target application, we can only guarantee "this span is what we just typed in". The backspace count is therefore predictable and capped (`Settings.VoiceInjectMaxRetract`, default 12); beyond it, degrade;
- **Backspace cut points avoid UTF-16 surrogate pairs**, otherwise half a character gets deleted (shows as a box);
- **Capturing the target window must happen before any SideDesk window is shown** (`BeginVoiceInjectionIfNeeded` is called before `StartVoiceFromHotkey`) — otherwise the foreground window would be ourselves, i.e. typing to ourselves;
- **Suspend, don't degrade, in IME composition state**: when `ImmGetCompositionStringW` detects `GCS_COMPSTR`, **don't touch the ledger**, retry next frame — in composition state a backspace deletes the IME's candidate characters, not our text;
- **On an elevated target window (UIPI), `SendInput` is silently dropped**: determine this via `SendInput`'s **return value** (0 means rejected) and degrade to paste-on-release; this is also why this feature uses `SendInput` instead of the existing `keybd_event` — the latter's failure is silent;
- **Degradation is one-way**: once degraded, no further injection attempts, avoiding the mess of "half typed, half pasted"; on wrap-up only the **remaining portion not yet typed** is pasted (`EndVoiceInjection` splits by longest common prefix);
- **The task prefix must be ruled out before the first character is typed** (`LooksLikeTask`), otherwise the task text gets typed into the target application first and then routed again.

In `inject` mode there is no pasting and no routing — users accustomed to "speak a task prefix to dispatch to the Agent" will find it stops working; the setting's hint text says so.

### 6. Text polishing: rules first, optional LLM enhancement

- **Rule layer** `src/SideDesk/Services/Voice/SpeechTextPolisher.cs`: pure functions, no IO, no network, always available. Three tiers of word lists with **separated responsibilities**, and **conservative over aggressive** — the biggest risk in polishing text is not "not cleaned enough" but deleting the user's content words (that makes people feel "it's changing what I say"):
  - `Interjections` (single-character sentence-initial fillers) stripped one by one: only include characters that "cannot be word-initial", **deliberately excluding 「额」** (as in 额度 "amount", 额外 "extra");
  - `FillerPhrases` (multi-character fillers) deleted **only when they are the entire clause, or repeated consecutively**: 「那个项目」"that project", 「这个方案」"this plan" are never harmed by mistake;
  - `RepeatCollapseWords` (reduplicated-word collapse whitelist) deliberately **excludes 「谢谢/刚刚/慢慢/常常」** — collapsing any reduplication is changing how people speak;
  - when a whole sentence is stripped empty, **fall back to the original text**; never return an empty string.
- **LLM layer** `src/SideDesk/Services/Voice/VoicePolishLlmClient.cs`: hands **the rule layer's result** (not the ASR original) to the selected chat model; the prompt is in `src/SideDesk/resources/prompts/voice-polish.md`. Reuses the model and key from `Models.AIConfigManager`, no new config entry. **Any failure returns null**, and the caller falls back to the rule layer. The return value passes three guards (length inflation, prompt echo, list-ification), blocking "the model reciting the prompt" and "the model taking the liberty of rewriting".

**The polish result is only written back to the floating window + clipboard, never retyped into the target application** (`src/SideDesk/Views/MainWindow.VoicePolish.cs`): after the session ends we can no longer know where that text landed or whether the user has edited it again; backspacing and retyping into any foreground window at that point would be "it's changing what I say". This is a **deliberate gap** versus WeChat.

## Rollout Status

| Layer | File | Status |
|---|---|---|
| Engine interface | `src/SideDesk/Services/Voice/IVoiceRecognizer.cs` | connected (+`SupportsPartialResults` / `TranscriptChanged`) |
| Segmenter | `src/SideDesk/Services/Voice/VoiceSegmenter.cs` | connected (3 new events; existing output semantics unchanged) |
| Engine implementation | `src/SideDesk/Services/Voice/SenseVoiceRecognizer.cs` | connected. `Whisper`/`SAPI` explicitly `SupportsPartialResults => false` (Whisper needs a temp WAV per segment; the IO cost of re-decoding intermediate results isn't proportional to the benefit) |
| Merge/window/scheduler | `VoiceStabilizer.cs` / `VoicePartialWindow.cs` / `VoiceDecodeScheduler.cs` | done |
| Orchestration layer | `src/SideDesk/Controls/NativeModePanel.VoiceStream.cs` + `NativeModePanel.Voice.cs` + `VoiceSessionBuffer.cs` | done (120ms throttle pump; events only set a dirty bit, don't refresh the UI) |
| Injection | `src/SideDesk/NativeMethods.VoiceInput.cs` + `VoiceInjectionSession.cs` + `TextEditPlan.cs` + `MainWindow.VoiceInject.cs` | done |
| Text polishing | `SpeechTextPolisher.cs` + `VoicePolishLlmClient.cs` + `MainWindow.VoicePolish.cs` | done |
| Settings | `Settings.cs` (`VoiceOutputMode` / `VoiceInjectMaxRetract`) + `src/SideDesk/Views/ShortcutsSettingsPage.xaml` / `ViewModels/ShortcutsSettingsViewModel.cs` ([UI-2] #72 Stage 4d batch 14: the original `SettingsWindow.Voice.cs` partial was deleted wholesale when the shortcuts page migrated out) | done |

## Consequences

**Benefits**: output changes from "a whole sentence pops out" to "typed as you speak"; a correction retroactively rewrites and retypes the earlier text; fully local, offline, no network round-trip.

**Costs and known gaps** (itemized quantification in `docs/voice-wechat-gap.md`):

1. **Bounded retraction**: the hot zone is truly streaming, the stable zone is finalized — an architectural gap, unfixable, we can only push the boundary farther out;
2. **Recognition accuracy**: SenseVoice-Small int8 versus WeChat's cloud large model is a model-size gap;
3. **Polishing doesn't modify the target application**: deliberate (see decision 6);
4. **`inject` mode compatibility**: elevated windows, IME composition state, and some hosts (e.g. certain custom-drawn input boxes) degrade to paste — an engineering-effort gap, can be improved further.

**Not done**: if Dolphin-CN-Dialect's 0.1B streaming version were natively supported by sherpa-onnx (with a streaming decoder), it would be the sweet spot for resources and streaming, listed as to-be-verified; this ADR is not blocked on it.
