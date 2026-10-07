# ADR-0006: Speech Recognition Engine—Whisper (Foundry Local) as Primary + SAPI as Fallback

> **English edition.** Source of truth: [0006-whisper-asr.md](../../decisions/0006-whisper-asr.md) (Chinese). Translated 2026-10-07. The Chinese version is authoritative; this translation follows on a best-effort basis.

- Date: 2026-09-20
- Status: Accepted
- Related: issue #44

## Background

The original implementation was Windows SAPI (`System.Speech.Recognition`, the SAPI 5.3 legacy layer, a 2006 engine):
- WSR applications were deprecated by Microsoft in 2023-12 (replaced by Voice Access on Win11), so **a fresh Win11 install may lack the speech component**—
  the current logic pops an error dialog directly on initialization failure, leaving users effectively without any voice functionality
- Dictation accuracy is outdated; zh-CN was hardcoded

User decision: integrate Foundry Local + Whisper (**the most lightweight** whisper-tiny) + automatic dual-engine fallback + bundle the model **into the installer**.

## Spike Evidence (2026-09-20, first-hand data, detailed in issue #44)

| Item | Conclusion |
|---|---|
| Package size | Managed shell 2.6MB + single-RID native 12MB (in-process load, no service / no installer) |
| Model | whisper-tiny 131.7MB; `ModelCacheDir` configurable |
| **Offline usability** | **Fresh state + network disconnected + purely prebundled files**: Catalog (embedded in the SDK) lists the model → `IsCached=True` (determined by filesystem scan, no online registration needed) → load and transcription succeed—**the bundling approach holds** |
| Performance | CPU: load ~1s, transcription 0.7-0.9s (short sentences) |
| Quality | Near-perfect for short sentences; long sentences have typos + a traditional-Chinese tendency (the cost of tiny, the "most lightweight" floor) |
| `Language` | **must be set to "zh"**, otherwise it triggers translation behavior (measured output in English) |
| Real-time streaming API | `LiveAudioTranscriptionSession` / the new `AudioSession+ItemQueue` **both measurably unusable** (half-finished, officially marked real-time as planned)—deprecated |

## Decision

### 1. Engine Abstraction (Dual Engine)

```
IVoiceRecognizer (Services/Voice/)
├── WhisperVoiceRecognizer: NAudio capture / remote-stream pump → VoiceSegmenter energy segmentation → TranscribeAudioAsync segment-level transcription
└── SapiVoiceRecognizer   : original SAPI logic moved in as-is (including input-device switching / microphone recovery and other specifics)
VoiceEngineFactory: Settings.VoiceEngine(auto/whisper/sapi) + model pre-check → selection; decision written to the log
```

- **auto (default)**: model in place with the package → Whisper (usable even when a fresh install lacks the SAPI component); otherwise SAPI (zero-download fallback)
- The three are complementary: Whisper rescues a missing SAPI component, SAPI rescues a missing/corrupt model
- The orchestration layer (NativeModePanel's three-path state machine) depends only on the interface; **the stop chain is made async** (`StopAsync` flushes the tail segment—
  when the key is released the last sentence is inevitably still in the segmenter, and without flushing the whole sentence is lost)

### 2. Segment-Level Transcription Rather Than Real-Time Streaming

Whisper is a non-streaming engine that transcribes by segment; `VoiceSegmenter` (energy threshold + adaptive noise floor + pre-roll lookback to preserve the sentence start +
forced segmentation at 15s) emits a whole segment of PCM at sentence boundaries → temporary WAV → `TranscribeAudioAsync`. Sentence granularity aligns with the existing SAPI UX.
Evidence: Foundry Local 2.0.1's two real-time APIs are both unusable (see the table above).

### 3. Model Bundle Distribution

- The model file is distributed with the Velopack package to `{install dir}/models/` (pointed to by `Configuration.ModelCacheDir`)
- Measured: prebundled hits directly (fresh machine / offline, zero download); Velopack delta does not re-transfer unchanged models
- The model does not go into git: `tools/whisper-downloader/` (a download helper tool referencing the SDK; release packaging and dev machines use the same command, see build.md)
- RID: the Foundry native package requires `RuntimeIdentifier=win-x64`; use `AppendRuntimeIdentifierToOutputPath=false`
  to keep the existing output paths (5 packaging scripts hardcode it + plugin output paths change zero)

## Consequences

- Positive: a fresh Win11 install no longer lacks voice functionality due to a missing SAPI component; Chinese dictation is significantly better than SAPI; fully offline privacy protection
- Negative: installer +131MB; tiny has limited quality on long sentences (switching model aliases is extremely low-cost, a larger model is left for later); RID pinned to win-x64 (it already was)
- Outstanding: real-time streaming (emitting partial characters while speaking) awaits a mature SDK; segment-level latency = 600ms of sentence-end silence + 0.5-1s transcription

## Measurement: Traditional-Chinese Output Is **Systematic** (2026-09-28)

While wrapping up ADR-0014/0016, the Whisper tier was run for real on an actual machine (previously this tier's E2E needed the model, and this machine never had it prebundled),
and in passing measured transcription quality, uncovering a **product-level defect**:

On the same batch of Mandarin TTS, **6 of 8 sentences came out in traditional Chinese**:

| Spoken | Transcription |
|---|---|
| 这个要三百二十块钱。 | `這個要320塊錢` |
| 今天下午三点开会。 | `今天下午3點開會` |
| 请把这个文件发给我。 | `請把這個文件發給我` |
| 我们要不要约个时间再谈。 | `我們要不要約個時間在談` |
| 这个问题需要尽快解决。 | `這個問題需要儘快解決` |
| 你先看看这个方案行不行。 | `你先看看這個方案行不行` |

(There are also tiny-model mishearings: `问题`→`位置`, `记录`→`记路`; those are model accuracy and not part of this item.)

**Excluded fixes**: Whisper's common trick is to give a simplified-Chinese guide sentence (initial prompt) to nudge the character forms back.
**It doesn't work with this SDK**—`OpenAIAudioClient.AudioSettings` **has no `Prompt`**
(the assembly does contain `set_Prompt`, but it belongs to the chat settings type, not on the audio interface).

**The remaining paths all lack evidence**:

1. **Simplified/traditional conversion post-processing** (the OpenCC family). The trouble is that simplified↔traditional is not a one-to-one mapping
   (`幹`→`干`/`幹`, `後`→`后`/`後`), a character-level substitution table would err, and a proper approach requires a dependency;
   moreover this chain's product red line is "don't alter what the user said", and the conversion itself is altering characters, so the boundary must be thought through first.
2. **Switch the model alias** (`whisper-tiny` → larger). Whether the traditional-Chinese tendency decreases with scale **has not been tested**,
   while the package-size cost is certain (tiny is known to be 132MB).
3. **Accept it**. The Whisper tier is the **second in line** for the `auto` tier (SenseVoice is preferred and measured all-simplified),
   encountered when the SenseVoice model is missing. **But a "fallback tier" does not mean "it may output characters the user cannot read"**,
   so this item must be written down as a deliberate trade-off, rather than silently left as default.

**No product code was changed**: each of the three options above has a cost and needs new evidence. The current state is a **known defect**,
not a fixed defect. Related: the SenseVoice tier measured **all-simplified** (see `SenseVoiceItnBehaviorTests` and
ADR-0016 §8.3).
