# ADR-0026: WASM sandbox — the execution boundary for untrusted modules

> **English edition.** Source of truth: [0026-wasm-sandbox-layer.md](../../decisions/0026-wasm-sandbox-layer.md) (Chinese). Translated 2026-10-07. The Chinese version is authoritative; this translation follows on a best-effort basis.

- **Status**: Shipped and **wired** (`Services/Modules/WasmModuleHost.cs` + `tests/SideDesk.Tests/Modules/WasmModuleHostTests.cs`; the ABI spec is in `docs/wasm-sandbox.md`). The wiring shape is set by ADR-0027: the sandbox and Sidecar share one runtime contract (`IModuleRuntime`) and one runtime pool (`ModuleRuntimePool`), and the two bundled modules are switched to obtain their runtime from the pool.
- **Date**: 2026-10-04
- **Related**: issue #286 (split out from #136's P6), ADR-0018 §Open, ADR-0019 §6, ADR-0020 (single source of the contract), ADR-0023 (http capability security)

## 1. Background

ADR-0019 §6 assigns the isolation measure for "untrusted sources" to the **WASM sandbox**, and writes "separate project" under "Open"; ADR-0018 §Open gives the same judgment and rationale: **heavy dependency + zero consumers**, all existing plugins are official/trusted.

#286 formally opens this gap as a project. This ADR is the delivery decision for that project: **build the layer now**, but **wire in no consumer** — the other side of the same stance as ADR-0017 §5 "wait until a card actually uses it this way before generalizing": get the **execution boundary** (the security surface) right in one pass, and leave the **distribution/authorization UI** (the product surface) for when there is a real demand.

## 2. Why do it now (overturning #286's "not yet" at project launch)

The project document's "why not do it now" says "wait for the real need of 'untrusted plugin sources' before adding this layer". This ADR **revises** that judgment, on the grounds that the word "need" has two faces here:

1. **Product need** (someone actually shipped a third-party module) — indeed none yet; this layer has **no consumer today**, and we do not pretend otherwise.
2. **Security need** (the host already has a channel to execute external code today) — **it already exists**: native plugins are, per ADR-0019 §6, "fully privileged" (can reference the host assembly), and HTML plugins go through WebView2 with the host exposing only 3 methods. In other words, **today's security posture is "trust everything installed", and this posture has no alternative**.

The landing point of the judgment is: **for the matter of the execution boundary, waiting for demand is too late** — it is not an additive feature but a breaking change "made after module authors have written against full privilege" (ADR-0019 §6 consequence 1 already records this as a "planned breaking change"). With the boundary first and consumers second, you change "things no one has written"; the reverse changes "things everyone has written".

## 3. Decisions

### 3.1 Runtime: Wasmtime (.NET binding 48.0.2)

The reasons for choosing it are checkable: single managed file + one win-x64 native library, `Store.SetLimits` providing **declarative** resource caps, epoch interruption providing **deterministic** preemption, and a publicly verifiable reflection surface (actually measured during the writing of this ADR).

**Bundling cost**: RID-specific native assets of the same kind as `foundry_local` / `sherpa-onnx`; the repo already pins `win-x64` (comments and RID declaration in the csproj), so this addition introduces no new build matrix.

### 3.2 ABI: a single symmetric envelope, one import + three exports

`wasm-sandbox/v1` (full text in `docs/wasm-sandbox.md`):

- The module exports `memory` / `sideDesk_alloc` / `sideDesk_invoke`, optionally `sideDesk_initialize`;
- The module may import **exactly one** `sideDesk.request`;
- The payload in both directions is **the same envelope** `{v:1,id,method,params}`.

The reason for choosing this over "one import per capability": **the envelope shape is the only one of the three layers that has already been verified** — the HTML bridge's envelope (`HtmlPluginHost`'s `{v:1,id,method,params}`) and Sidecar's JSON-RPC 2.0 are both it. When the capability surface expands the ABI does not change (new capability = new `method`), so **the sandbox's ABI will not drift with the capability registry**.

### 3.3 Capabilities: the sandbox layer **implements none and adds no separate whitelist**

Every capability request of a module is routed into `ModuleApiBus` (**the same instance** as the Sidecar layer), i.e. the same three-moment criteria (declare → authorize → enforce, ADR-0019 §2), the same audit, the same failure semantics.

This is the most important point of the whole ADR: **one more set of criteria = one more drift point**. The sandbox layer's only "new code" is the ABI codec and resource boundary; not a single line of capability surface — the three lines in `ModuleApiBus.InvokeAsync` (authorize / declare coverage / dispatch) are the same one in both layers.

### 3.4 Resources: all hard caps, preemption only via epoch

`WasmLimits` gives hard caps for memory/table/instances/stack. The time budget uses **epoch**: **Wasmtime 48's `Store` has no fuel API** (confirmed during the writing of this ADR by measuring its public method surface via reflection), so preemption is "a timer that advances the epoch while a call is in flight, with `SetEpochDeadline` set before the call", and expiry gives trap code `Interrupt`.

The cost is written here: **the resolution of the time budget = `TickMs`** (default 25ms), not an exact wall-clock timeout.

**A pitfall hit (recorded for evidence)**: `SetEpochDeadline(0)` in Wasmtime 48.0.2 **is not "cancel the deadline" but "already expired"** — it is synonymous with "never set". So a store must set a far-future tick count as soon as it is created (otherwise even instantiation will trap), and the "no time limit" case also uses it rather than 0. This counter-intuitive semantics was measured while writing this layer, not read in the docs.

The engine feature surface is **deliberately narrowed** (`WasmThreads`/`Gc`/`ReferenceTypes`/`SIMD` all off, only `BulkMemory` kept): each proposal turned off is one less area for security review. If a toolchain cannot produce a module for lack of a proposal, that is **a reason to change here**, not a reason to "conveniently turn it on".

### 3.5 Failures: isomorphic two-axis with ADR-0018 §6, but the distribution differs

Six kinds (`WasmFailureKind`), mapped to the same two-axis semantics as the Sidecar layer. **An honest distribution difference**:

| | Sidecar layer | Sandbox layer |
|---|---|---|
| Recoverable kinds | Exited / Timeout / SpawnFailed / HandshakeTimeout (4/6) | only `BudgetExhausted` (1/6) |

The reason is that the physical facts differ: Sidecar's failures mostly come from the **process boundary** (cold start, killed, I/O), naturally retryable; the sandbox's failures mostly come from **the module's own deterministic defects** (trap, ABI violation, missing export), and a restart would only repeat — so `Trapped` is deliberately marked non-recoverable, and circuit-breaking is cheaper than backoff (consistent with ADR-0018 §6's handling of ProtocolViolation).

**Hard rule 3 is tighter in the sandbox**: a trap never degrades into a `null`/empty result. If a module traps and returns null, the caller cannot tell "the module said no" from "the module blew up" — exactly the kind of defect ADR-0018 §6 hard rules 2/3 are meant to immunize against.

### 3.6 No restart

After a trap the instance state is untrustworthy (it may have stopped mid-write). `WasmModuleHost` **offers no restart**: to retry, discard the instance and build a new one from the same `ModuleBytes`. The side effect is that `Dispose` is naturally mutually exclusive with an in-flight call, so no extra state machine is needed.

## 4. Consequences

**Benefits**
- The three-layer isolation (ADR-0019 §6) is **now complete on all three layers**: trusted Sidecar / untrusted WASM / pure-display schema, and the **capability API is the same set** across the three (this went from "a documentation promise" to "literal reuse").
- The security posture goes from "trust everything" to "deny everything by default, allow per declared capabilities".
- Testing cost is extremely low: every behavior of the sandbox can be pinned by a dozen-line **inline WAT** (all 9 cases of this layer are written this way) — a dividend of "the execution boundary living in the host process".

**Costs and boundaries**
1. **In-process execution**: a sandbox escape = the host process is compromised. Sidecar's process boundary stops "the module crashing"; the sandbox stops "the module doing harm" — **the two are additive, not substitutes**. For truly untrusted modules it is advisable to do both "sandbox + separate process"; this ADR delivers only the former.
2. **Native library size**: Wasmtime bundles one win-x64 native library (same kind as the existing two native dependencies).
3. **Zero consumers**: this layer has no user today. This is **intentional** (§2), but it means it **has not been through real load**: the ABI's error branches and the limits' defaults are chosen by design intent, and the first consumer will very likely ask for tuning.
4. **`ModuleApiBus`'s synchronous bridge**: import callbacks execute synchronously on the guest's execution thread, so host capability implementations must not rely on "the calling thread freeing up" (`ModuleApiBus`'s http.fetch already uses `ConfigureAwait(false)` per ADR-0023 §4). If a capability that must return to the UI thread appears in the future, route it as "queue the request + reply on the next call", **do not block here**.

## 5. Open / Deferred

- **Distribution and install-authorization UI**: where modules come from, how they are installed, how capability authorization asks the user → decide together with the new engine/distribution method.
- **Contract integration**: how the neutral schema of `contracts/<module>/v1` and the `gen` drift check (ADR-0020) serve the WASM target → wait for the first real module.
- **`http.*` posture inside the sandbox** → **resolved (ADR-0028 / #292)**: on top of reusing all of ADR-0023's constraints, the untrusted layer adds one more **per-host egress whitelist** (deny-all by default / fail-closed / install-time authorization). Rationale: egress is itself a data-exfiltration channel, and an SSRF blacklist cannot stop "the module sending data to a compliant domain owned by the attacker".
- **Security review**: Wasmtime's version-tracking policy, and the tightening checklist for the `Config` proposal surface.
