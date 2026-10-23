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

## Test observability channel (TestKit)

Three log-consumption pieces for E2E and in-process tests (`tests/SideDesk.TestKit`, no changes to RuntimeLog itself):

| Piece | Capability | Usage notes |
|---|---|---|
| **LogTail** | Incremental log channel: `Mark()` anchor / `Since(mark)` delta / `WaitForLine` / `WaitForEntry(category, contains)` | Wait on log milestones instead of bare sleeps; reads `Logs\app.log` under the **per-session directory** cross-process (one GUID directory per session since #707; authoritative path is `ProcessHost.LogsDir`) with `FileShare.ReadWrite`; half-written trailing lines are dropped automatically |
| **E2e** | E2E scenario entry point: `E2e.Run(testName, async s => { … })` starts the process, runs the body, auto-captures on failure, cleans up | The standard shape for "one test, one process"; for a process shared across tests or awaiting self-exit, use E2eSession directly |
| **E2eSession** | Unified real-process session: ProcessHost + LogTail + capture in one, `await using` auto-cleanup | `await using var s = await E2eSession.StartAsync(nameof(MyTest));`; `s.Logs` / `s.Http` / `s.WsPort` / `s.WaitForExitAsync()` / `s.Capture()` |
| **FailureCapture** | Failure forensics on disk: app.log tail (300 lines) + full crash.log + WindowProbe Z-order snapshot | Lands in `%TEMP%\sidedesk-testkit\artifacts-<test>-<timestamp>\` (**not** inside the session data directory: ProcessHost.Dispose reclaims that directory, so evidence would not survive the test); a failing capture step never masks the test's own exception |

Standard failure-capture pattern (already built into `E2e.Run` — no need to hand-write it):

```csharp
await using var s = await E2eSession.StartAsync(nameof(MyTest));
try { /* drive and assert */ }
catch (Exception ex) { s.Capture(ex.Message); throw; }
```

Acceptance tests: `tests/SideDesk.Tests/LogTailTests.cs` (file level) + `tests/SideDesk.IntegrationTests/E2eInfraTests.cs` (real-process chain).

### Tier ③ (real Windows): remote trigger and evidence outlet

`tools/e2e-service/` (#739) wraps the integration suite in a loopback HTTP service deployed on the
docker Windows node — this is the only execution point for `RequiresWindows` cases outside Wine, and
their evidence outlet:

| Endpoint | Evidence |
|---|---|
| `POST /run` | Waits for the terminal state and returns counts (total/passed/failed/skipped) + failed-test names and messages + TRX/log paths |
| `GET /jobs/{id}` | A single job snapshot (status, exit code, duration, failure details) |
| `GET /jobs` | All jobs, to inspect the queue |

Job artifacts land in the guest's `--work-dir` (default `C:\e2e-artifacts\<id>\`): `results.trx`
(the primary, language-independent verdict) and `stdout.log`/`stderr.log` (raw output). The suite's
own failure evidence (app.log tail + crash.log + window Z-order snapshot) is still written by
TestKit's `FailureCapture` into each session directory.

## Per-test forensics: routes already ruled out by experiment (do not retry)

#660 asks that "when a crash happens mid-test, name the specific test". Tested one by one on 2026-10-16 — **all three cheap routes fail**:

| Route | Observed | Verdict |
|---|---|---|
| `xunit.runner.json` with `diagnosticMessages: true` | **0 lines** reach test output | vstest's console logger does not forward xunit diagnostic messages — no effect |
| `--logger "console;verbosity=detailed"` | does print per-test lines | **but the summary line format changes** (`test total/passed/duration` replaces `Passed! - Failed: …, Total: …`), which breaks both `assess-test-run.ps1` and verify.yml's `min_total` guard |
| Reading the normal-verbosity log | only *failed* test lines are printed | "which test last completed before the crash" cannot be recovered |

**Also fixed a silent defect found along the way**: `tests/SideDesk.IntegrationTests/xunit.runner.json` had existed for a long time but **never reached the output directory** (the csproj had no `CopyToOutputDirectory`, and default globbing does not add one; `xunit.runner.visualstudio` only looks next to the test assembly). Its `parallelizeTestCollections: false` was dead weight — the real parallelization switch is the `CollectionBehavior` attribute in `IntegrationAssemblyInfo.cs`, so editing the config did nothing at all. Now explicitly copied, with a `XunitRunnerConfigTests` self-guard (turns red if the copy is removed, and prints the fix).

**Remaining routes**: a custom xunit `TestFramework` (requires overriding the chain `TestFramework→Executor→TestAssemblyRunner→TestCollectionRunner→TestClassRunner→TestMethodRunner→TestRunner→TestInvoker`, ~150 lines), or attaching `BeforeAfterTestAttribute` to every test class (~120 edits). **Cost/benefit is doubtful**: the known crash is in a .NET threadpool IO completion callback (`IPEndPoint.Create(SocketAddress)` receiving an illegal size) — **not inside any test body** — so per-test begin/end would most likely just yield "some BEGIN with no END", which `assess-test-run.ps1`'s `run-aborted` plus the summary counts can already infer. The real work is fixing that crash itself.

## UI-thread dispatch: a dead dispatcher silently swallows callbacks (#740)

A non-null `Application.Current` does **not** mean its Dispatcher can still run callbacks. `Application`
is process-level and bound to the thread that created it; after that thread exits the object is still there,
but `Dispatcher.Thread.IsAlive == false` and `BeginInvoke` **does not throw yet never executes** the callback
(measured on Windows 11 / .NET 10).

- **Symptom**: events/callbacks are "sent" but nobody receives them — the call site returns normally and the
  subscriber never fires; extremely hard to attribute.
- **Test**: check `Dispatcher.Thread.IsAlive` before posting, **not** `HasShutdownStarted` — the latter stays
  false after `Thread.Join`/natural exit, so it does not catch this shape.
- **Single entry point**: `Framework/UiDispatch` (#340) already has this fallback (synchronously executes when
  not alive). **New code must not write** `Application.Current.Dispatcher.BeginInvoke` directly — that bypasses
  the fallback; `GlobalHotkeyService.FireOnUI` fell into this hole because it kept its own copy (#740).
- **Why it is frequent in tests**: a dozen sibling test classes in the integration assembly each call
  `new SideDesk.App()` on a throwaway STA thread, so which thread owns `Application.Current` **depends on
  scheduling order** — green alone, red in a mixed run. Regression guard:
  `tests/SideDesk.Tests/UiDispatchTests.cs`.

## Failure forensics upload to CI (closing the observability loop)

The forensics themselves already exist (`TestKit.FailureCapture` writes an app.log tail + crash.log + WindowProbe Z-order snapshot; the input-chain probe writes three-layer traces), but they are **only written into the runner's temp directories** — CI never uploads them, so a red job yields no evidence and the forensics work is wasted. This section is the upload half.

**Collector**: `tools/tests/collect-e2e-artifacts.ps1` (purely local file operations, no network; `-SelfTest` fabricates a layout and self-checks).

Collection surface (resolved across Wine prefixes / user names):

| Source | Content |
|---|---|
| `<temp>/sidedesk-testkit/artifacts-*/` | FailureCapture forensics packages |
| `<temp>/SideDesk-test*/Logs/` | test-mode app logs (app.log / crash.log) |
| `<temp>/sidedesk-testkit/run-trace.log` | test timeline (once introduced) |

⚠️ **The landing spot is under `<temp>/sidedesk-testkit/`**, not directly under `<temp>/` (the self-check caught this before wiring).
⚠️ Under Wine, C#'s `Path.GetTempPath()` resolves to `<prefix>/drive_c/users/<user>/AppData/Local/Temp`, while the collector runs on the **Linux side** — so it guesses from "prefix + user name" and cannot just use `$env:TEMP`.

**Two output layers**:
1. **Summary in the job log** — tail of each log + the package list (with failure reasons) + window-snapshot presence. Visible **at first glance** on red, without having to wonder where the evidence is.
2. **Full package** under `-OutDir` — uploaded by `verify.yml` via `actions/upload-artifact` (`retention-days: 7`, `continue-on-error: true`: egress flakiness must not mask the original failure conclusion).

**Runs only on `if: failure()`** — forensics are for red jobs; green runs need not keep them. In the integration tier it sits **before** the cleanup step: gather evidence before tearing anything down.

Self-check: `pwsh -NoProfile -File tools/tests/collect-e2e-artifacts.ps1 -SelfTest`

## Known boundaries (tracked in GitHub Issues, async operation)

- 60+ bare SendAsync not routed through HttpLog (no log, no correlation ID)
- ~320 legacy empty catches not annotated (incremental as files are touched, see conventions)
