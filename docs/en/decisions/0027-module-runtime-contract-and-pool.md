# ADR-0027: Unified module runtime contract and runtime pool — wiring the sandbox layer

> **English edition.** Source of truth: [0027-module-runtime-contract-and-pool.md](../../decisions/0027-module-runtime-contract-and-pool.md) (Chinese). Translated 2026-10-07. The Chinese version is authoritative; this translation follows on a best-effort basis.

- **Status**: Shipped (`Services/Modules/ModuleRuntime.cs` + `ModuleFault.cs` + `ModuleRuntimePool.cs`; two hosts implement the contract, two bundled modules obtain their runtime from the pool)
- **Date**: 2026-10-04
- **Related**: issue #286 (untrusted layer project), #291 (sandbox concurrency and startup leak), #290 (registry misregistration); ADR-0018 (Sidecar runtime), ADR-0019 §6 (one capability API across three layers), ADR-0025 (composition root), ADR-0026 (WASM sandbox, which this ADR wires up), ADR-0023 (http capability security)
- **Reference**: DeepSeek DSec (Elastic Compute) — the shape of this ADR derives from two of its published practices: **multiple backends sharing one SDK interface** (under libdsec, FnCall / Container / MicroVM / Full VM are the same interface to the training framework) and **per-tier quota + reclaimed resource accounting**.

## 1. Background

ADR-0026 built the sandbox layer, and ADR-0019 §6 long ago stated "the three layers share one capability API". But after delivery there are two gaps:

### Gap one: the two backends have two lifecycle APIs

| | `ModuleSidecarHost` | `WasmModuleHost` |
|---|---|---|
| Start | `Task StartAsync(int)` | `void Start()` |
| State | `SidecarState State` | `bool IsStarted` |
| Exit/fault | `event Action<int> Exited` | exceptions only |
| Events | `EventReceived` | none |
| Failure type | `ModuleSidecarException` / `SidecarFailureKind` | `ModuleSandboxException` / `WasmFailureKind` |

"The three layers share one capability API" is fulfilled on the **capability surface** (both layers share `ModuleApiBus`), but not on the **runtime surface**: a caller must predict which backend it has in order to write code. ADR-0026 §Consequences 3 records this as the direct cost of "zero consumers" — the first consumer will certainly demand unification.

### Gap two: nobody knows "how many module runtimes are alive right now"

The two hosts can each create instances, but there is not one place in the repo doing **global accounting**: N cards are N resident processes, and the sandbox's engine + linear memory have no total cap in-process. The resource boundary exists only within a single instance.

## 2. Decisions

### 2.1 Unified runtime contract: `IModuleRuntime` (the layer is a property, not a branch)

```csharp
public interface IModuleRuntime : IDisposable
{
    string ModuleId { get; }
    ModuleTrustTier Tier { get; }               // Trusted / Untrusted
    ModuleRuntimeState State { get; }           // NotStarted / Starting / Ready / Exited
    IReadOnlyList<string> DeclaredCapabilities { get; }
    ModuleApiBus? ApiBus { get; set; }
    Task StartAsync(int handshakeTimeoutMs = 5000);
    Task<ModuleReply> InvokeAsync(string method, object? parameters, int timeoutMs = 10_000);
    event Action<string, JsonElement?>? EventReceived;
    event Action<ModuleRuntimeFault>? Faulted;
}
```

**`SidecarState` is renamed to `ModuleRuntimeState`** — the state machine is common to all backends, not unique to the process.

**Concurrency semantics are written into the contract**: `InvokeAsync` is concurrency-safe (same semantics as Sidecar's pending table). The sandbox backend **serializes** calls internally (see §2.6), but callers **must not rely on serialization**: after switching to the Sidecar backend the same code becomes truly concurrent — this is exactly the meaning of "each backend shares one contract".

### 2.2 Unified failure axis: `ModuleRuntimeFault` (axis one converges, axis two's distribution difference is preserved honestly)

`ModuleFaultKind` is the **union** of `SidecarFailureKind` and `WasmFailureKind`, and `ModuleFault.From(...)` does the projection. Axis two (`Recoverable`) **is not leveled at all**: 4/6 recoverable on the process side, only budget exhaustion recoverable on the sandbox side; this difference is a physical fact (honestly recorded in ADR-0026 §4) and is preserved by projection, not papered over with kind names.

`Detail` carries backend-specific forensics (Sidecar's stderr tail / the sandbox's trap code name) — what is unified is "how to read it", not "what was thrown away".

### 2.3 `ModuleRuntimeSpec`: a layered, composable environment

All the **declarations** needed for one startup are gathered into one record: identity (`ModuleId`) + trust tier (`Tier`) + creation method (`Create`) + startup-period declarations (authorization seed, capability-check switch, timeouts).

The division of labor for the criteria thus becomes readable: **the pool only knows the spec, and knows nothing about the backend** — swapping a backend does not change the pool or the caller.

> ⚠️ The criterion for `SeedGrantFamilies` is **null or not, not empty or not**. The capability families declared by `dsh` are inherently the empty set (it consumes no host capability), and using "seed only if non-empty" would miss it — and missing it means it denies at runtime forever (fail-closed).

### 2.4 `ModuleRuntimePool`: the single in-flight accounting place

- **Quota**: caps are given per tier (trusted 32 / untrusted 4). Exceeding throws `ModuleRuntimeQuotaException` (recoverable) — the same family as boundary failures, **not degrading into "return null and let the caller judge"** (ADR-0018 §6 hard rule 3). The quota check uses "reserve first, then check", otherwise concurrent `Acquire`s would all see "one slot left" and pass together.
- **Audit**: `FaultObserved` event + RuntimeLog, faults carrying the unified axis.
- **Unified release**: `Release` is idempotent; process exit/test isolation goes through `Dispose`.
- **No instance reuse**: a finalized instance is untrustworthy (ADR-0026 §6); the pool only does "create → use → release". This is co-located with DSec's "reclaim" — what is reclaimed is **resources**, not washing a dirty sandbox clean and reusing it.

**Wiring is gathered in one place**: authorization seed, capability-bus attachment, handshake-period capability check (previously **duplicated verbatim** in the two module services, ADR-0019 §5 "two implementations of one criterion"), and failure-projection subscription are all done once in `Wire`.

### 2.5 Wiring: real consumers

`DshModuleService` and `PomodoroModuleService` change from `new ModuleSidecarHost(...)` to `pool.Acquire<ModuleSidecarHost>(spec)`, and `Dispose`/`ShutdownKeepSnapshot` change to `Release`. **This is the key difference between this ADR and ADR-0026**: the sandbox layer is no longer zero-consumer — the unified contract is walked daily by two in-production bundled modules, rather than being fed only by tests.

`AppBootstrap` (ADR-0025's single assembly place) registers the pool; consumers obtain it via `ModuleRuntimePool.Current` (preferring the composition root, falling back to the process-level default when unregistered — test hosts do not assemble the container). The pool is a **process-level exclusive resource**, of the same nature as `ModuleApiBus.Default`, not a "replaceable implementation".

### 2.6 Sandbox-side concurrency semantics: serialization (#291)

`WasmModuleHost` previously exposed concurrency directly with `Task.Run(() => InvokeCore(...))`, while `InvokeCore` operates **per-instance shared mutable state** (the `Store`'s epoch deadline, in-flight flag, memory handle, request sequence number), and Wasmtime's `Store`/`Instance` are inherently not thread-safe — concurrent calls would corrupt each other's budget protection. Now a `SemaphoreSlim` serialization gate is added, and the semantics are written into the contract (§2.1).

Also fixed in the same batch is the other half of #291: the `Start()` failure path only resets `_started` and **does not release the local `Store`/`Linker`** — while ADR-0026 §6 mandates "rebuild is the only way to retry", so this path would be walked repeatedly. It is now finalized by `RollbackFailedStart`.

**One deliberate non-action**: the sandbox **does not auto-invalidate an instance on trap**. ADR-0026 §6 requires "discard the instance and rebuild", but that is **the caller's discipline**; auto-invalidation by the host would cut off the caller's forensics and retry path — the existing case `WasmModuleHostTests.trap_归类Trapped_且实例不因此失效` explicitly pins "boundary failures do not pollute subsequent calls: the deadline is reset, the second call proceeds as usual". This ADR keeps that semantics, only adding broadcast (`Faulted`), not a state transition.

### 2.7 Correspondence with DSec

| DSec's practice | This ADR's counterpart | Difference (recorded honestly) |
|---|---|---|
| libdsec: one SDK interface for multiple backends | `IModuleRuntime`, one contract covering Sidecar / WASM | only 2 backends, not 4 |
| Unified failure model | `ModuleRuntimeFault`, unifying axis one | axis two distributed honestly per backend, not leveled |
| Layered composable environment (base image/workspace/toolkit) | `ModuleRuntimeSpec` (identity × tier × factory × startup declarations) | no image distribution, only declaration composition |
| Resource oversubscription + shared reclaim + per-tier quota | `ModuleRuntimePool` (quota/accounting/unified release) | single-machine desktop scale: no cross-machine scheduling, no oversubscription (quota is a hard cap) |
| Observability first | `FaultObserved` + pool audit log | v1 stops at RuntimeLog and events, no standalone dashboard |

## 3. Consequences

**Benefits**
- "The three layers share one capability API" expands from the **capability surface** to the **runtime surface**: callers no longer predict the backend.
- For the first time the repo has an answer to "how many module runtimes are alive" (quota + accounting), and the resource boundary is upgraded from "within each instance" to "global".
- The two verbatim-duplicated wiring segments, handshake-period capability check and authorization seed, converge into one place.
- The sandbox's concurrency and startup leak (#291) were forced into the open and fixed during the wiring — a dividend squeezed out by "real wiring".

**Costs and boundaries**
1. **One more layer of indirection**: `pool.Acquire(spec)` replaces `new Host(...)`. Not finding the pool or being rejected by quota are runtime errors rather than compile errors; the countermeasure is to throw an exception with names on rejection (`ModuleRuntimeQuotaException` carries tier/cap/in-flight count).
2. **The pool is a process-level single point**: `ModuleRuntimePool.Current`'s fallback chain (container → `Active` → `Default`) is an exception to ADR-0025 (the same exception as `ModuleApiBus.Default`), and the rationale is written in `Current`'s comment.
3. **No idle-reclaim timer**: the card side's "retreat when the panel is not visible" already shoulders reclamation (ADR-0018 §5), and the pool only does accounting and explicit release. TTL scanning is left until there is truly a long-resident, unattended runtime — the same stance as ADR-0017 §5.
4. **The untrusted layer still has zero runtime consumers**: the meaning of quota and audit for the untrusted layer will only be tested by the first real third-party module. What this ADR can guarantee is that **the mechanism is in place** (with tests), not that **the load is verified**.

## 4. Open / Deferred

- **Idle reclaim (TTL) and warm-up**: whether a pool-level timed scan is needed → decide once there is "a runtime no card is managing".
- **`http.*` posture inside the sandbox** → issue #292 (this ADR does not touch it: sharing the Bus across the two layers is an existing decision of ADR-0026 §3.3).
- **How `contracts/<module>/v1` serves the WASM target** → ADR-0026 §5 open, wait for the first real module.
- **Externalizing pool metrics** (Prometheus / diagnostics page) → currently only RuntimeLog and the `FaultObserved` event.
