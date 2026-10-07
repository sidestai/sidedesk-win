# ADR-0005: Runtime Configuration Layer (Decoupling Configuration from Code)

> **English edition.** Source of truth: [0005-runtime-config.md](../../decisions/0005-runtime-config.md) (Chinese). Translated 2026-10-07. The Chinese version is authoritative; this translation follows on a best-effort basis.

- Date: 2026-09-20
- Status: Accepted
- Related: issue #39, ADR-0003 (same DirOverride pattern as the path seams)

## Background

Runtime parameters were scattered across three places: Constants.cs (compile-time URLs, partitioned by ApiRegion—an intentional design, retained),
Settings.cs's 66 items (user-level UI configuration), and **hardcoded values inside services** (WebSocketServerService.Port=19191,
McpServerService.Port=19192 as public consts). When a port conflicts, users have no recourse at all; magic default values are scattered.

## Decision

Add `Framework/RuntimeConfig` (a static configuration layer):

**Read priority**: `environment variable SIDESK_<KEY>` (. → _) > `runtime-config.json` (next to the exe) > code default value.

- **Write a template on first launch**: when there is no file next to the exe, write out the current full set of default key/values (self-documenting, user edits directly); an existing file is not overwritten
- **Fall back on missing keys**: upgrade-added keys need no migration of old files, automatically using code defaults
- **Corruption tolerance**: on JSON parse failure, fall back to defaults entirely, without blocking startup
- **Single source of truth for defaults**: `AllDefaults()` + constants (WebSocketPortDefault/McpPortDefault); services no longer hold port constants
- **Test seam**: DirOverride + ResetCacheForTests (ADR-0003 pattern)

**Layering with Settings**: RuntimeConfig targets advanced users / operators (self-rescue from port conflicts, deployment tuning), no UI;
Settings targets ordinary users (UI-editable). HttpServerPort (19195) is already in Settings with a UI, and is not migrated.

## Rationale

- Environment variables have the highest priority: CI / containers / temporary overrides don't touch files (same family as the existing SIDESK_DEV/SIDESK_LOG_LEVEL conventions)
- Self-documenting template vs pure documentation: the user opens the file and sees every tunable item, no need to consult docs
- No hot reload: reading runtime parameters once at startup is enough; the complexity of hot reload isn't worth it

## Consequences

- Positive: port conflicts self-resolved via `SIDESK_WS_PORT=xxx` or editing the file; adding a runtime parameter only touches AllDefaults + the consumption point
- Negative: one extra layer of configuration sources (environment variables can covertly override file values, so troubleshooting must check environment variables first)
- Follow-up: as more runtime parameters (timeouts/thresholds) are migrated in, register them in AllDefaults
