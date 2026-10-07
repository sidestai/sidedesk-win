# ADR-0018: Module Sidecar Runtime — JSON-RPC 2.0 over NDJSON, Capability Bus and Failure Classification

> **English edition.** Source of truth: [0018-module-sidecar-runtime.md](../../decisions/0018-module-sidecar-runtime.md) (Chinese). Translated 2026-10-07. The Chinese version is authoritative; this translation follows on a best-effort basis.

- Date: 2026-09-28
- Status: **Landed** (P3 delivery: `Services/Modules/ModuleSidecarHost` + capability bus `ModuleApiBus` + failure classification/backoff circuit breaker `SidecarBackoffPolicy`; the Pomodoro and DSH modules are already integrated, contract in ADR-0020).
  The previously "separately chartered" WASM sandbox has been landed by ADR-0026/ADR-0027 (unified contract `IModuleRuntime` + runtime pool `ModuleRuntimePool`)
- Related: issue #136; ADR-0013 (contract boundary and sidecar lifecycle), ADR-0017 (declarative UI), ADR-0019 (capability whitelist and layered isolation), ADR-0020 (single source of truth for contracts)
- **Extends** ADR-0013 (generalizing the process-boundary discipline from "host ↔ its own TS sidecar" to "host ↔ N pluggable modules")
- **Supersedes** the **port snapshot** mechanism of ADR-0013 §2 (in the stdio form the whole category of ports disappears — see "Relationship with the existing gateway sidecar")

## Background

Users asked to "wrap each background module with a CLI." **The term "CLI" is inaccurate**: a traditional CLI is "execute once → return → exit," whereas module backends need **long-lived state** (the Pomodoro timer, the note editor session). The correct form is a **Sidecar process + controlled API**. This ADR defines its runtime contract.

### Three precedents to copy (all already exist, not hypothetical)

| Precedent | Location | What to copy |
|---|---|---|
| Job Object reclamation | `Services/AgentGateway/SidecarReaper.cs` | `KILL_ON_JOB_CLOSE`: if the host crashes or is force-killed, the kernel reclaims the module and its child processes along with it |
| Failure dichotomy + liveness double-check | `AgentGatewayClient.EnsureSidecarAsync` `:178-220` | "Environment unsupported" (node/entry missing, `:191` sets a **permanent latch**) vs "liveness timeout" (`:215-217` kill the orphan, **no latch**, allow retry) |
| Capability whitelist prototype | `Services/Plugins/HtmlPluginHost.cs` | The JS side exposes only 3 methods (`getConfig`/`setConfig`/`openUrl`); the envelope `{v:1,id,method,params}` **is already JSON-RPC-shaped**; `switch (method)` denies by default |

### Three gaps that must be filled (also already exist)

**① There is no distinction between "boundary failure vs business failure"** — this convention does not exist anywhere in the codebase.

**② Existing sidecars** have no terminal-state accounting — this is the most direct motivation for this ADR, and it is **broader than I recorded before putting pen to paper**:

I previously recorded it as "the SSE `event: end` result body is discarded wholesale." While writing this ADR I checked the source line by line, and **that description is inaccurate**; the real form is `AgentGatewayClient.DispatchAsync` `:323-345`:

- The loop `break`s when the stream ends (`line == null`) (`:326`), then immediately **returns `mode` unconditionally** (`:345`) — "non-null means success" is the default.
- Terminal events `done`/`failed`/`cancelled` are only fed to `NotifyEvent` (`:369-377`) for **human-readable notification** and **do not participate in the return value at all**.
- ⇒ **A sidecar dying mid-task = stream closed = returns success.**
- Moreover, the `catch { /* ignore non-event lines */ }` at `:340` silently swallows malformed frames; frames whose `kind` is not in the whitelist are `continue`d away at `:341`.

**The gap is not "a field was dropped," it is "there is no terminal-state accounting at all"** — compared with dropping a field, the former is a design absence.

**③ No reconnect / backoff / supervised restart / circuit breaking** (EADDRINUSE-type problems are also unmanaged — but see below: this ADR makes them disappear).

## Decision

### 1. Transport: NDJSON over stdio, JSON-RPC 2.0

- Downlink `invoke(method, params)`, uplink `event(topic, payload)`; one JSON frame per line.
- **No HTTP / ports / SSE** (unlike the existing gateway sidecar; rationale in the final section).
- **stderr is reserved for diagnostics**, never carries protocol. The host keeps the last N lines of the module's stderr as a ring buffer — on module crash, `Exited(exitCode, stderrTail)` must be able to hand it to the user/log.

### 2. stdout is a resource monopolized by the protocol (a real .NET trap)

Any library writing a single non-JSON line to stdout pollutes the protocol, and the symptom is "some call mysteriously times out," far from the scene. The approach: on module startup, redirect `Console.Out` to stderr; **the protocol writer holds the raw stream from `Console.OpenStandardOutput()`**.

⚠️ **Flagged as pending empirical confirmation**: whether it stays clean throughout under multi-threaded/async logging. The acceptance artifact is a unit test that "deliberately calls `Console.WriteLine` without polluting the protocol." **Do not claim this is solved before verification.**

### 3. `initialize` handshake + capability subset validation

After the module starts, the first frame must be `initialize`, carrying: module id, protocol version, the module's **declared** capabilities, the capabilities it provides (`provides`), and (from P3) the i18n key prefix. The host replies with the `initialize` result: accepted, or `HandshakeRejected(reason)`.

At handshake time the host enforces **actually-called capabilities ⊆ declared capabilities**; out-of-bounds replies `capability_not_declared`. The capability registry itself, install-time authorization, and three-layer isolation (trusted Sidecar / untrusted WASM / display-only schema) belong to **ADR-0019**; this ADR only fixes "the handshake is the validation point."

**"Query what's in the repo statically, query what's installed at runtime"**: in-repo manifests are checked by a static gate (`check-module-manifest.ps1`, see ADR-0019); third-party modules **do not enter the repo and are out of reach of the static gate**, so at install/handshake time the host must re-check with the **same criteria**. That division of labor is written into ADR-0019; the interface is recorded here.

### 4. API Bus: single-point routing; modules do not connect directly

Modules **do not communicate with each other**. The requirement that "plugins can call horizontally" is carried by **capabilities**, not by point-to-point IPC:

| Reading | Form | Verdict |
|---|---|---|
| A calls B directly | B listens on a port for A to connect | ❌ **Breaks through the capability boundary**: A can make B do what A has no right to do — precisely the LayerX "desktop-extension MCP chained calls → zero-click RCE" form |
| **Base modules = host capability providers** (chosen) | The host registers `log.*` / `store.*` / `http.*` / `test.*` as capabilities; plugins call through the Bus under "declare + authorize" | ✅ The audit surface stays in the host (the `check-registry` registry is the audit surface); the unit of reuse is a **capability** |
| A provides capabilities to B | A declares `provides: [...]` in its manifest; the host mediates and authorizes | ✅ Doable, **must be routed through the host**; the consumer still needs to be granted that capability |

The deliverable is **host capabilities + one plugin SDK** (capability list + project template + test fixtures + log adapter), moving the developer's starting point from "set up a project foundation" to "write only the interaction and business logic." The SDK shape is **deferred to P3** (done together with the capability API finalization, otherwise rework follows).

### 5. Lifecycle: lazy activation, idle exit, backoff restart, circuit breaking

State machine: `NotStarted → Starting(handshake) → Ready → Idle(idle timer) → Exited`, with the exceptional path `Crashed → Backoff → Starting`; N consecutive failures → `CircuitOpen` (circuit breaker: no more auto-restarts, the UI enters a degraded state and offers a "manual retry" exit).

**Lazy activation**: the menu/tab **renders only from the manifest** (no module instantiation, no YAML loading); `LoadYaml + spawn sidecar` happens only when first entering the visible area.
**Trade-off with prewarming** (must be tiered, otherwise they cancel each other out): `Services/UiWarmup` already has Tier 0/1/2 graded prewarming (note previews move 629–1046ms earlier to "just when the list is seen"). **Keep prewarming for the 1–2 most frequent panels; lazy-activate the rest**; the landing point directly reuses `UiWarmup`'s tiered structure, no separate mechanism.
**Collapse = suspend**: `IsVisibleChanged` / `VisibilityChanged` / `OnVisibilityChanged` have **zero hits** across the codebase — this is **newly built**, not copied. (`ModuleControl.IsLoaded` is WPF's Loaded event, **not visibility** — don't mistake it.)
Not visible → unsubscribe topics → Sidecar idle-exits → **keep the last snapshot for instant restore**.
**"Panel suspended → Sidecar idle-exits" is precisely where process isolation pays off in resources**; without suspension it merely turns N modules into N resident processes.

For memory/handle reclamation, refer to the existing `TryUnloadOrphanPlugin` (the ALC unload paradigm).

### 6. Failure classification: two axes + three hard rules (the core of this ADR)

**Axis one: boundary failure vs business failure**

|  | **Boundary failure** | **Business failure** |
|---|---|---|
| Definition | The call **did not reach business logic**, or the transport broke | It ran and failed |
| Form | **Host-synthesized**, not via a JSON-RPC response | JSON-RPC `error` |
| Kinds | `SidecarSpawnFailed` / `HandshakeTimeout` / `HandshakeRejected(reason)` / `Exited(exitCode, stderrTail)` / `ProtocolViolation(line)` / `Timeout(requestId)` / `Backpressure(queueDepth)` | Code ranges: `-32768..-32000` reserved / `1000–1999` domain / `2000–2999` capability |
| Host types | `SidecarUnavailableException { Kind, Recoverable }` | `ModuleErrorException { Code, Kind, Retryable, UserMessage }` |
| UI | **Whole-card degraded state**: stale-data badge + reason + retry. **Never show fabricated empty/zero values** | The card keeps its normal state, showing inline **only on the failing node/action** |

Three conventions for `error.data`: `kind` is machine-readable, `retryable` is a boolean, and **`userMessage` is an `@key` rather than Chinese** — module authors need not touch 13 dictionaries, nor can they break `check-i18n` by writing the wrong language.

**Axis two: `Recoverable` vs non-recoverable** (orthogonal to axis one; the host decides from it whether to auto-restart)

| Failure | Recoverable | Rationale |
|---|---|---|
| `Exited` / `Timeout` / `Backpressure` / `SidecarSpawnFailed` | ✅ | A restart after backoff may well fix it |
| `HandshakeRejected` | ❌ | Version/capability mismatch — restarting ten thousand times yields the same result |
| `ProtocolViolation` | ❌ | It is a deterministic bug; restarting only repeats it → circuit break |

**Three hard rules**:

1. Every `invoke` **must produce exactly one terminal state**: `result` | `error` | a host-synthesized boundary failure.
2. The host maintains a **pending table**; reaching the end without a terminal frame = `ProtocolViolation`, **not success**.
3. **An empty result is a business decision; no result = boundary failure. The two are never conflated.**

Rule 2 is the **mechanized immunity** to gap ② above — rather than "remember to check the return value," make "no terminal state" a state that gets detected.

### 7. Relationship with the existing gateway sidecar: not merged, but sharing reclamation

|  | gateway sidecar (existing) | Module Sidecar (this ADR) |
|---|---|---|
| Transport | HTTP + ports + SSE | **stdio + NDJSON** |
| Serves | **One** fixed TS program written by the host itself | **N** pluggable modules |
| Isolation requirement | It is "a component of the host" | It is "third-party code": only it needs the capability whitelist, handshake, and degraded UI |

**Two reasons not to merge**: ① The HTTP/port form means **N ports** for N modules → port allocation and EADDRINUSE become new problems; stdio has no ports, so that entire category of problems disappears along with the **port snapshot** mechanism of ADR-0013 §2 (the snapshot existed so that "base address and spawn args are always the same value"; under stdio there is no second value to drift).
② The isolation requirements differ.

**The only shared component is `SidecarReaper`** (the Job Object is generic).

**Applied in reverse**: this ADR's failure classification **also applies to the existing gateway** — gap ② is existing debt that does not disappear with this ADR's landing. **Suggest fixing it in a separate batch** (changes concentrated in `DispatchAsync`'s return contract and pending accounting).

## Consequences

**Benefits**
- A module crash no longer equals a host crash (process isolation), and **the crash has a name** (`Kind`) that can be shown to the user.
- "No result" goes from "silent success" to a **detected** state — eliminating a class of the hardest-to-find bugs.
- The stdio form makes an entire class of port-related problems disappear.
- Lazy activation + collapse-as-suspend make "process isolation" worthwhile **in resources**, not just architecturally pretty.

**Costs and boundaries**
1. **The failure surface goes from 1 process to N**. Each module needs an explicit "unavailable" UI expression — **exactly what the gateway lacks today**; without fixing that first, process-ification turns **one** silent failure into **N**.
2. **The risk of freezing the protocol before it is finalized**: after P3, if changing the failure classification once requires touching >5 files, the abstraction leaked.
3. Each module adds a packaging/build target (when adding a 3rd Sidecar, the config files requiring manual edits should be ≤3; beyond that means the packaging isn't abstracted well).
4. **There is one `initialize`/capability-validation implementation on each side** (host C#, SDK). This is a **deliberately accepted** duplication, justified because it serves both sides of a process boundary; but **the criteria (capability registry) must be single-source**, which belongs to ADR-0020.
5. `.vscode`/packaging scripts and the `.github` drift check must all cover new artifacts — the CI surface widens.

## Open / Deferred

- **The shape of the capability registry and install-time authorization** → ADR-0019.
- **`contracts/` codegen and `--check` drift checking** (copying ADR-0013 §1's paradigm from the TS side to the C# side) → ADR-0020.
  **Honest note: this creates two sources of truth** (TS side / C# side), but they serve two different process boundaries; forcibly unifying them requires a cross-language IDL generator, and the cost-benefit does not hold up.
- **Empirical verification of stdout discipline** (see the pending item in §2).
- **The gateway sidecar's failure-classification catch-up** (gap ②), as a separate batch.
- **The concrete SDK shape** → P3, finalized together with the capability API.
- **WASM sandbox** → already landed by ADR-0026/ADR-0027 (unified contract `IModuleRuntime` + runtime pool `ModuleRuntimePool`).
