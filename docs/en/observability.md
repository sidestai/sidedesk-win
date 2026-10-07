# Observability

> **English edition.** Source of truth: [observability.md](../observability.md) (Chinese). Translated 2026-10-07. The Chinese version is authoritative; this translation follows on a best-effort basis.

## Log channel overview

| Channel | File | Level/rotation | Purpose |
|---|---|---|---|
| **RuntimeLog** (primary) | `%LocalAppData%\SideDesk\Logs\app.log` | Debug~Error; 8MB→app.old.log | Full app lifecycle log, available in Release |
| Crash | `...\Logs\crash.log` | keeps 5 rotated files, exempt from startup cleanup | Crash evidence from the three fallback handlers (AppDomain/Dispatcher/TaskScheduler) |
| HttpLog | `...\Logs\http.log` | 8MB rotation; Authorization redacted; **8-char correlation ID** pairs `-->`/`<--` | Full backend request/response |
| Specialized files | window/rendering/keyboard/lang-missing.log | fixed names, cleared at startup | Independent diagnostics per subsystem |

## RuntimeLog usage

```csharp
Framework.RuntimeLog.Info("update", "new version found: 1.0.9");   // two args: category + message
Framework.RuntimeLog.Warn("CloudSync", $"retry: {ex.Message}");
Framework.RuntimeLog.Error("startup", ex);                        // exception overload, includes stack
Framework.RuntimeLog.Debug($"[LegacyTag] ...");                   // single arg (migration-compat form)
```

- **Level semantics**: Debug = visible to the debugger only (not written to disk by default); Info = key milestones; Warn = recoverable exception/retry; Error = feature failure
- **category naming**: short lowercase words (update/ws/PluginLoader/CloudSync/LocalDb/startup); those migrated from the old `[Tag]` prefix may keep the original text in the single-argument form
- **Level threshold**: `Settings.LogLevel` (default Info), with the `SIDESK_LOG_LEVEL` environment variable taking precedence
- **Red line**: new code must not use a bare `Debug.WriteLine` as the only log (stripped under Release = silent in production)

## Dev/Prod dual mode (Framework/RuntimeMode)

Determination (short-circuit order, once per process): `SIDESK_DEV=1` environment variable → `Debugger.IsAttached` → exe in a `...\bin\...` build output directory → Prod.

| Behavior | Dev | Prod |
|---|---|---|
| RuntimeLog level | forced Debug (full write to disk) | Settings.LogLevel (default Info) |
| HttpLog | forced on | follows settings |
| Velopack update check | skipped (to avoid a restart during debugging) | normal |

- An explicit `SIDESK_LOG_LEVEL` still takes precedence over Dev's forced Debug
- Independent of `_updateManager.IsInstalled`: the portable build is Prod but not updatable, and IsInstalled remains the authoritative determination of update capability
- The log's first line carries `mode=dev|prod`

## Instrumentation

- Startup duration: first line of `app.log` `boot done in {N}ms (first bar shown)`
- Plugin loading: `[PluginLoader] loaded N plugins in Xms` + per-plugin duration

## Known boundaries (tracked in GitHub Issues, async operation)

- 60+ bare SendAsync not routed through HttpLog (no log, no correlation ID)
- ~320 legacy empty catches not annotated (incremental as files are touched, see conventions)
