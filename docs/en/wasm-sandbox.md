# WASM Sandbox (untrusted module layer)

> **English edition.** Source of truth: [wasm-sandbox.md](../wasm-sandbox.md) (Chinese). Translated 2026-10-07. The Chinese version is authoritative; this translation follows on a best-effort basis.

> Spec source: ADR-0026. Implementation: `src/SideDesk/Services/Modules/WasmModuleHost.cs`.
> This document is **the contract agreed upon by both module authors and the host implementation** (ABI shape, limits, failure classification); changing it requires synchronously changing the implementation and the ADR.

## 1. Which layer it fills

Among the three isolation tiers (ADR-0019 §6), this layer handles **untrusted** sources:

| Tier | Isolation mechanism | What the boundary blocks |
|---|---|---|
| Trusted | Sidecar child process (ADR-0018) | Host process crashes; does not block a malicious child process from reading/writing the user directory or going online |
| **Untrusted** | **WASM sandbox (this document)** | **Everything** except declared capabilities: a module has only linear memory, no files, network, processes, or registry |
| Display-only | Schema only, no code | Everything (there is no code) |

## 2. ABI `wasm-sandbox/v1`

Both directions use **the same envelope** (isomorphic to the Sidecar's JSON-RPC 2.0 and the HTML bridge's envelope):

```json
{ "v": 1, "id": "1", "method": "log.write", "params": { } }
{ "v": 1, "id": "1", "result": { } }
{ "v": 1, "id": "1", "error": { "code": 2001, "message": "capability_not_declared: …" } }
```

### 2.1 A module must export

| Export | Signature | Description |
|---|---|---|
| `memory` | memory | Bytes in both directions live in guest linear memory |
| `sideDesk_alloc` | `(i32 size) -> i32 ptr` | Allocator; returns `0` on failure |
| `sideDesk_invoke` | `(i32 inPtr, i32 inLen, i32 outPtr, i32 outCap) -> i32` | The host → module entry point; returns the number of bytes written to the out buffer (negative = the module self-reports an ABI violation) |

Optional export `sideDesk_initialize()` (no params, no return): called once immediately after successful instantiation.

### 2.2 A module may import (the only import)

```wat
(import "sideDesk" "request" (func $req (param i32 i32 i32 i32) (result i32)))
```

The semantics are **exactly symmetric** to `sideDesk_invoke`: the module writes the request envelope into its own memory, and the host writes the response envelope back into the buffer the module provided. The return value is the number of bytes the host wrote.

A missing import is not an error — a module that does pure computation may import nothing.

### 2.3 Timeline of a single call

```
host                                   module
 │  alloc(len) ───────────────────────▶ returns ptr
 │  write request envelope to inPtr
 │  sideDesk_invoke(inPtr,inLen,outPtr,outCap)
 │                                     │ when a capability is needed:
 │  ◀── sideDesk.request(...) ─────────┤ write request envelope → host routes into ModuleApiBus
 │  write response envelope to outPtr ─▶│ parse it itself
 │                                     │ write final response envelope to outPtr
 │  ◀── return bytes written ──────────┘
 │  read outPtr..n, parse response
```

## 3. Limits (all hard caps)

See `WasmLimits`. Defaults: linear memory 64 MiB, table elements 10 000, instances 1, tables 4, memories 1, stack 512 KiB.

**Wall-clock budget**: Wasmtime 48's `Store` has no fuel API, so preemption can only go through **epoch** — every `TickMs` (25 ms by default) an epoch is advanced while a call is in flight, and `SetEpochDeadline` is set with how many ticks remain until expiry before a call. Therefore

- the resolution of the time budget is exactly `TickMs`;
- an idle sandbox does not advance the epoch (no CPU burn);
- expiry manifests as trap code `Interrupt`, classified as `BudgetExhausted`.

> ⚠️ **`SetEpochDeadline(0)` is not "cancel the deadline"** (measured on Wasmtime 48.0.2): it is synonymous with "never set", both meaning **already expired**, and the next epoch check immediately traps `Interrupt`. So for "no time limit" cases you must explicitly set a tick count far in the future (in the implementation it is `WasmModuleHost.NoDeadline`), and **it must be set as soon as the store is created** — otherwise not even instantiation will get through.

The engine feature surface is deliberately narrowed (`WasmThreads`/`Gc`/`ReferenceTypes`/`SIMD` all off, keeping only `BulkMemory`): each proposal disabled is one less area that needs a security review. If a toolchain cannot produce a module for lack of a proposal, that is **a reason to change this**, not a reason to "just turn it on".

> ⚠️ **Run an instantiation once before changing flags**: Wasmtime **panics on an illegal flag combination and directly aborts the whole process** — it is not a `WasmtimeException`, `try/catch` cannot catch it, and the test host crashes entirely.
> One known example: disabling only `SIMD` without disabling `RelaxedSIMD` (the two are coupled inside Wasmtime) panics with `cannot disable the simd proposal but enable the relaxed simd proposal`. So this set of flags is a **process-level danger surface**, and any change must be paired with a real instantiation run.

## 4. Capabilities: the same set across all three tiers

Every capability request from a module → host is routed into `ModuleApiBus`, i.e. **the same instance as the Sidecar tier, with the same three-moment criteria** (declare → authorize → enforce, ADR-0019 §2) and the same audit. The sandbox layer itself **implements no capability**, nor does it set up a separate whitelist — one more set of criteria is one more point of drift.

The discrimination rule is unchanged: the requested `method` must be covered by a capability family the module has **declared** and the module must be **authorized**, otherwise respond with an error frame `2001 capability_not_declared` / `2002 capability_not_granted` (not an exception).

## 5. Failure classification (two axes, ADR-0026 §4)

| Kind | Trigger | Recoverable |
|---|---|---|
| `ModuleInvalid` | Not valid WASM (load) / instantiation rejected (missing import, over limit) | No |
| `ExportMissing` | Missing `memory` / `sideDesk_alloc` / `sideDesk_invoke` | No |
| `Trapped` | Runtime trap: `unreachable`/out-of-bounds/divide-by-zero/stack overflow… | No |
| `BudgetExhausted` | Epoch deadline (`Interrupt`) / `OutOfFuel` | **Yes** |
| `AbiViolation` | Return value or response payload does not conform (e.g. response exceeds the buffer) | No |
| `CapabilityDenied` | Capability not declared/not authorized (for classification; in practice returned to the module as an error frame) | No |

**What hard rule 3 looks like in the sandbox**: a trap never degrades into `null`/an empty result — the caller gets an exception. In the sandbox this matters even more than in the Sidecar, because after a module traps, returning null would leave the caller unable to distinguish "the module says no" from "the module blew up".

## 6. No restart

The state of an instance after a trap is untrustworthy (it may have stopped mid-write). `WasmModuleHost` **provides no restart**: to retry, discard the instance and build a new one from the same `ModuleBytes`. This also makes `Dispose` and in-flight calls naturally mutually exclusive.

> **But the host does not thereby invalidate the instance automatically**: after a trap the instance can still be called again (a boundary failure does not contaminate subsequent calls; `deadline` has been reset). ADR-0026 §6's "discard and rebuild" is **discipline for the caller**, not a state transition of the host — the host unilaterally scrapping it would cut off the caller's forensics and retry paths. Existing cases pin down this semantics.

## 7. Wiring: unified runtime contract and runtime pool (ADR-0027)

This layer is not an isolated backend: it **shares the same runtime contract** (`IModuleRuntime`) and **the same runtime pool** (`ModuleRuntimePool`) with the trusted Sidecar layer. How the sandbox host implements it:

| Contract member | The sandbox's implementation |
|---|---|
| `Tier` | `Untrusted` — the pool accounts for it against the untrusted tier quota (4 by default) |
| `State` | `NotStarted → Starting` (instantiating) `→ Ready`; `Exited` only after `Dispose` |
| `StartAsync(budget)` | Moves the synchronous `Start()` onto the thread pool; **does not honor timeout semantics** (instantiation cannot be safely interrupted; its duration is bounded by the engine limits) |
| `InvokeAsync` | **Serialized** (`SemaphoreSlim`): an instance's mutable state is single-threaded, and Wasmtime's `Store`/`Instance` do not guarantee thread safety either (#291) |
| `EventReceived` | ABI v1 has no event channel → **never fires** (kept so that the event surfaces of the two tiers are symmetric in type) |
| `Faulted` | Load/instantiation failures, traps, budget exhaustion, and ABI violations are all projected into a `ModuleRuntimeFault` broadcast; **does not change instance state** |

Getting a sandbox runtime through the pool (`Acquire` wires up the authorization seed, capability bus, and failure audit together):

```csharp
var pool = ModuleRuntimePool.Current;
var runtime = pool.Acquire(new ModuleRuntimeSpec
{
    ModuleId = "my-untrusted-module",
    Tier = ModuleTrustTier.Untrusted,
    Create = () => WasmModuleHost.FromBytes("my-untrusted-module", wasmBytes, declaredCapabilities),
});
try { await runtime.StartAsync(); /* calls go through runtime.InvokeAsync */ }
finally { pool.Release(runtime); }
```

**Quota**: the untrusted tier defaults to 4 in-flight instances. Exceeding it throws `ModuleRuntimeQuotaException` (recoverable, carrying tier/limit/in-flight count) — of the same family as boundary failures, and **does not degrade into an empty result**.

## 8. Egress: the untrusted tier is gated by a per-host whitelist (ADR-0028)

§4 says capability requests are routed into **the same** `ModuleApiBus` as the Sidecar tier, and that Bus contains `http.fetch` (ADR-0023) — so "a module can't touch anything" requires a gate **whose value depends on the tier**, otherwise an untrusted module can make outbound calls, and an untrusted module's egress is itself **a data-exfiltration channel** (a blacklist cannot block this direction: the attacker's server is a legitimate public address). The gate is inside `ModuleApiBus.InvokeAsync`, in the position "after declaration coverage, before dispatch":

| Tier | The criterion for `http.*` |
|---|---|
| Trusted (Sidecar) | Only ADR-0023 (SSRF blacklist + limits + audit) |
| **Untrusted (sandbox)** | First pass the **per-host whitelist** (authorized at install time), **then** pass ADR-0023's guards — both layers must pass for egress |

- An empty whitelist = `http.*` always denied (fail-closed); the denial form is error frame **2009 `domain_not_authorized`**.
- Authorizations land in the `httpDomains` section of `module-authorizations.json` (machine-level, per-user, not cloud-synced).
- The wildcard `*.example.com` covers subdomains and **does not cover the parent domain or other domains** (consistent with TLS wildcards).
- **The authorization UI is not yet implemented** (the same thing as "distribution and install authorization UI" in ADR-0026 §5). Until it lands, the egress capability of untrusted modules is effectively 0 — first the gate, then the release.
