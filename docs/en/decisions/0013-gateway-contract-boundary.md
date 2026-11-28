# ADR-0013: TS↔C# boundary—single source of truth for the contract and sidecar lifecycle closure

> **English edition.** Source of truth: [0013-gateway-contract-boundary.md](../../decisions/0013-gateway-contract-boundary.md) (Chinese). Translated 2026-10-07. The Chinese version is authoritative; this translation follows on a best-effort basis.

- Date: 2026-09-22
- Status: Accepted (batch 2 landed)
- Related: issues #90, #65 (sidecar introduction), #78 (tuning data layer), ADR-0011/0012 (remediation roadmap)

## Background

A health check (2026-09-22) found that the host and the gateway sidecar were tangled together via HTTP+SSE+string field names, with **no IDL/schema/codegen**, 4 definitions of `AgentEvent.kind`, and 15 "must change on both sides" shotgun points; more seriously, four real bugs:

1. **The sidecar process is reclaimed by no one**: `_sidecar` is only assigned, never disposed, with no Kill/Job Object, and `App.OnExit` does not touch it—
   after the host exits, the node process stays alive (Windows child processes do not exit with the parent)
2. **Health-timeout leak**: the timeout branch neither kills the process nor sets a failure flag, and the next `Process.Start` overwrites the handle → repeated failures can pile up multiple node processes
3. **Provider table conflict**: C# `AIConfig` has 25 providers vs TS `CHAT_PROVIDERS` 9; selecting "Wenxin Yiyan" in the voice panel →
   the classification silently falls back to deepseek and answers report `unknown chat provider` (selectable but always failing)
4. **Dual-source port**: C# reads Tuning each time, but the `HttpClient` base address is frozen at static construction, so changing the config mid-session causes a mismatch; the TS side also has a second default value of 19701

There is also dead code `ClaudeCliService.cs` (158 lines; the pipeline moved to the sidecar in #65, with zero production call sites).

## Decision

### 1. Single source of truth for the contract: defined on the TS side, generated on the C# side, drift verified by CI

- `gateway/src/channels/cli.ts` exports the **runtime** constants `AGENT_EVENT_KINDS` / `SSE_DATA_PREFIX`
  (the type union references the constants, so changing one place links at compile time); `server.ts`'s sseJob consumes the same constants
- `gateway/tools/gen-contract.ts`: generates
  `src/SideDesk/Services/AgentGateway/GatewayContract.cs` from the above constants + `chat/providers.ts` (with an auto-generated header; manual edits are ineffective);
  the `--check` mode lets CI perform a drift check (red if the artifact does not match the source)
- The host's event whitelist and SSE prefix all switch to using `GatewayContract`—these string literals no longer appear in this file

**What is not done**: the `/dispatch` field names and the chat credential shape are not codegen'd for now (they are inline literals in server.ts, and extraction is highly invasive), listed as a leftover; the provider→environment-variable mapping (`BuildProviderEnv`) is **intentionally left in the host**—it is the host's knowledge
(injecting the child process environment at spawn time, which the sidecar has no way of knowing), not a duplicate implementation.

### 2. Lifecycle: double-insurance reclamation + port snapshot + required port

- `SidecarReaper` (internal, a product-side slimmed-down ProcessReaper/#54): the sidecar is attached to a kill-on-close Job Object—
  when the host crashes / is killed, the kernel reclaims the sidecar and its child processes (the CLI spawned by the agent); attachment failure does not block (availability first, a different stance from the test side)
- `App.OnExit` explicitly calls `AgentGatewayClient.Shutdown()`: the deterministic path for a normal exit
- Health timeout → kill the process to clear the field, but **do not set a permanent failure latch** (a timeout may be a slow cold start; retries are allowed)
- The port changes to a **snapshot** (fixed for life at first read): the HttpClient base address and the spawn parameters are always the same value; the TS side's `--port` becomes required, and omitting it fails fast—eliminating the second default value

### 3. Provider table: TS is authoritative and is filled out to 20 providers

`CHAT_PROVIDERS` is filled out with all of AIConfig's built-in vendors (baseUrl / default model aligned; anthropic uses its OpenAI-compatible endpoint).
Principle: **the host's selectable list ⊆ the sidecar's routable set**—anything selectable in the voice panel must be handled by the chat path.
Known leftover: in AIConfig, the baseUrl of openai/qwen is missing `/v1` (a pre-existing issue on the host's built-in AI chat path, not touched in this batch).

### 4. Single source for task prefixes: both sides read tuning.json

Add `Framework.Tuning.Strings(section, key, fallback)` (an array reader); C#'s `TaskPrefixes`
reads from `router.taskPrefixes` (previously hard-coded, so the drift point where a json change only took effect for TS is thereby eliminated).
**This is why this ADR covers a Framework/ change**: the data-layer reader is where the single-source strategy lands.

### 5. Delete the dead code `ClaudeCliService`

The pipeline is already in the sidecar (`channels/cli.ts`'s parseClaudeStreamLine); the host-side 158-line zero-call old implementation is deleted
(along with its unit test and registry entry)—keeping it would only lead people to edit the wrong place.

### Two lists explicitly not merged

`EnvScanService.ToolTable` (the health-check list: including GUI detection and non-routing tools like aider/opencode) and
`gateway/src/registry.ts` (the routing list: including aliases / channel priority) **serve different purposes and are kept as two**,
with their respective file headers noting the division of labor; forcibly merging them would bind two different evolution cadences together.

## Consequences

- Shotgun points 15 → 10 remaining (the first 5 contract-related ones drop to zero: prefix / providers / kind / SSE prefix / provider-env classified as host responsibility)
- The sidecar is reclaimed on exit (measured path: launch → dispatch a task to spawn node → exit the app → no node residue)
- CI gains a contract-drift check; changing kind/providers on the TS side without regenerating → the PR goes red directly
- Leftover: the `/dispatch` field names and the chat credential shape still rely on string alignment (low risk: both sides are in the same repo, with a high rate of same-PR changes)
