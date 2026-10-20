# ADR-0031: Unified command bus (cross-language lateral calls + sd CLI)

- Date: 2026-10-07
- Status: **Landed (P1 #384: bus core + native side; P2 #389: HTML bridge + sidecar onboarding; P3 #399: HTTP endpoint + sd.exe CLI)**
- Related: issues #384, #389, #399; ADR-0018 (module sidecar runtime), ADR-0019 (capability whitelist — this ADR lands the `provides` half of its §3), ADR-0025 (composition root), ADR-0027 (module runtime contract and pool)

> Chinese version is the single source of truth: [`docs/decisions/0031-command-bus.md`](../../decisions/0031-command-bus.md).

## Background

Three extension systems, each an island: every one of them is an "X → host" star topology, and plugins/modules cannot call each other laterally:

| System | Registration surface | Gap |
|---|---|---|
| Native plugins | `ISideDeskPlugin` lifecycle only | No host action channel, let alone mutual calls |
| HTML plugins | Bridge method set hardcoded to 5 (getConfig/setConfig/openUrl/aiChat/aiInfo) | Closed method set, one-way |
| Sidecar modules | `ModuleApiBus` host-side registration only (ADR-0019 §3 forbids module registration) | Modules can only consume, not provide |

Cross-language (C#/JS/TS) calls required host glue code — every new interop point meant touching the host, which contradicts the goal of "the plugin ecosystem growing laterally".

## Decision

### 1. Unified command bus CommandBus (new, coexists with ModuleApiBus with zero migration)

`ModuleApiBus`'s thread-safety premise is "the handler table is read-only after startup registration", and its routing criterion (capability authorization) has different semantics from command routing — so we do **not** extend it. The new bus `Services/Commands/CommandBus.cs` registers via the composition root (ADR-0025); its semantics are "any provider registers, any caller calls laterally".

Reconciling with ADR-0019 §3: this ADR **lands the `provides` half of §3 rather than overturning it** — registration ≠ capability consumption; registrants remain under trust-tier constraints (native in-process full permissions / HTML per manifest permissions / sidecar per manifest `provides`). §4's "method names prefixed by provider id" carries over as the command full-name rule.

### 2. Communication tiers (user decision 2026-10-07, adopted here as a repo principle)

| Tier | Applies to | Mechanism | Phase |
|---|---|---|---|
| In-process API | Same-language trusted plugins (native C#) | `ICommandProvider` + `ICommandRegistry` (locked prefix) | P1 ✅ |
| IPC/HTTP + sidecar | Cross-language or isolated (HTML/JS, TS sidecar) | Bridge method round-trip / `IModuleRuntime.InvokeAsync` dispatch | P2 |
| CLI | Compile/scan/export-type tooling tasks | `sd.exe` (src/sd, zero project references) → host `CommandBusHttpService` (HttpListener binds 127.0.0.1 only, same zero-dependency approach as HttpServerService; port from `RuntimeConfig` key `bus.port`, default 19193) | P3 ✅ |

### 3. Command model and protections

- Full name `provider.command` (each segment `^[a-z][a-z0-9-]{0,63}$`, kebab, per ADR-0019 §4); reserved prefix `host.` registerable by the host only
- `Declare` is idempotent whole-set replacement; bad declarations don't throw (audit log only) — one plugin's bad declaration doesn't block the rest
- Protections: hop depth >4 rejected (interop loops, AsyncLocal bookkeeping) + per-provider in-flight ≤16 + timeout 10s (CancellationToken + WhenAny double insurance) + full audit (RuntimeLog category `Commands`)
- **Terminal-state hard rule** (same source as the ModuleSidecarHost pending table): when a provider unregisters, in-flight calls complete terminally as `provider_gone` (4104) — "everything that starts reaches a terminal state"
- Error code segments: 3001 name_invalid / 3002 not_authorized (P2 auth hook point) / 4101 timeout / 4102 hop_limit / 4103 busy / 4104 provider_gone / -32601 command_not_found / -32603 handler_error

### 4. CLI i18n exemption

`sd.exe` is a developer debug surface (zero project references, standalone console project); its output is short English phrases + error codes and does not go through `Lang.T` — **exempt from red line #1** (that red line governs end-user-visible UI copy). The CLI is not distributed with the app package and stays out of the UI layer.

### 5. Terminal evolution: front/back-end split (directional record, out of scope here)

`sd.exe`'s long-term positioning can evolve into a **back-end host** (a headless process carrying the command bus + headless services), with sidedesk.exe becoming a pure front-end consumer. The prerequisite is that Services-layer UI decoupling (the `WireUiCallbacks` family) has progressed far enough. This ADR's contract design already reserves for it: the HTTP endpoint faces the **contract**, not a process — swap the listener then, contract unchanged. Back-endization is a separate initiative, not part of #384.

### 6. Module external invocation bridge (#742): the single mapping point for the external lexicon `module::`

§1–§5 cover how **providers** hook commands onto the bus. When a module is *called*, until now the only path was card actions (`ModuleUiRuntime` dispatching module methods directly). #742 adds the external invocation surface: normalizing the **external lexicon** `module::<moduleId>::<method>` into a module method call.

- **Why the bus lexicon is not reused**: external callers (buttons, scripts, a future custom scheme) should not need to know the bus's dotted segmentation, and the bus should not know about `::` separation — with two lexicons, one side always fails to parse, so the mapping **lives in exactly one place** (`Services/Modules/ModuleInvocationRouter.cs`). A second implementation would inevitably drift (same stance as ADR-0019 §5).
- **Reuses the existing chain**: after normalization it still goes through `ModuleUiRuntime` (start the sidecar → get a terminal reply); this bridge only adds a **read-only three-state check** before it. The command-bus `command.invoke` (which requires the module to have declared `commands.declare`) is an extra declaration for module authors; this bridge targets "calling the module's own methods", sharing the card-action path with no fork in criteria.
- **Four terminal states**: `not_installed` / `artifact_missing` / `spawn_failed` / `module_error` never impersonate each other; call sites use them to route guidance (not installed → plugins page module section, artifact missing → prompt reinstall, module error → show the module's own message verbatim). "Unauthorized" is **not** one of the four — ADR-0019 authorizes "which host capability families a module may use", not "whether a module can be called"; unauthorized surfaces as 2002 from `ModuleApiBus` when the module actually requests a capability.
- **Host command**: `ModuleInvocationHostCommand` registers `host.module-invoke` (provider fixed to host), parameters `{ invocation, value? }`, with the four states and results passed through verbatim — `sd.exe invoke` and 127.0.0.1:19193, the two existing external surfaces, can immediately call `module::vcode::open`.
- **Session one-shot semantics**: external calls do not reuse the card-level shared ByCard runner; each call creates a temporary `ModuleUiRuntime` and returns it to the pool via `Dispose` on completion (no quota leaks per ADR-0027).

## Consequences

- Adds 4 public Services classes (CommandBus / CommandDescriptor / ICommandProvider / ICommandRegistry) + logCategories `Commands`, all registered in registry.json
- `PluginLoaderService` constructor signature changed (internal, injecting CommandBus) — the test host degrades to skipping registration when no container is assembled
- Native plugins implementing `ICommandProvider` get wired automatically (optional interface; the `ISideDeskPlugin` contract is unbroken)
- WASM untrusted tier rejects registration in phase one (ABI v1 has no upstream request channel — gap on record, not an oversight)
