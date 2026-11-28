# ADR-0004: --test-mode Startup Argument (E2E Process Test Mode)

> **English edition.** Source of truth: [0004-test-mode.md](../../decisions/0004-test-mode.md) (Chinese). Translated 2026-10-07. The Chinese version is authoritative; this translation follows on a best-effort basis.

- Date: 2026-09-20
- Status: Accepted
- Related: issue #23, ADR-0003 (path injection seams)

## Background

E2E tests need to launch the real `SideDesk.exe` to verify process-level behavior (startup time / logging / plugin loading / HTTP readiness / clean exit),
but a GUI app starts by opening the AppBar window, installing a global keyboard hook, writing the autostart registry, and checking for updates—
running tests on a dev machine produces visual intrusion and real side effects, so it cannot go into CI.

## Decision

Startup argument `--test-mode` (`RuntimeMode.IsTestMode`), parsed at the top of App.OnStartup:

**Data isolation**: the five persistence seams (ADR-0003) are uniformly redirected to `%TEMP%\SideDesk-test`,
and that directory is cleared at process startup to guarantee determinism. The real `%LocalAppData%\SideDesk` is untouched.

**Guarded call sites** (side effects skipped):

| Category | Call site |
|---|---|
| GUI | ApplyLayout (sidebar window), InitNotifyIcon (tray), ApplyRenderingModeFallback |
| System hooks | GlobalHotkeyService (keyboard), VirtualDesktopService (COM), DisplaySettingsChanged |
| Registry / destructive file ops | AutoStartService.Apply, StaleInstanceReclaimer.Reclaim (reclaims stale instances), MigrateLogs/ClearDebugLogs/PruneOldWindowLogs |
| External window operations | TaskbarOverlayManager.RestoreLocksFromRules, TitleLock auto-enable |
| Network | CloudSyncService, ValidateTokenAsync, Velopack silent update, McpToolRegistry sync, PullRemoteAsync, DeviceIdService (WMI) |

**Retained services** (E2E verification targets): Settings.Load, RuntimeLog, Lang.Init, plugin loading,
theme application, WebSocket 19191, HTTP 19195, event subscriptions.

**Exit mechanism**: after `--test-timeout <seconds>` (default 60), `Shutdown()` performs a clean exit (OnExit runs normally),
and the smoke test verifies exit code 0. TestKit ProcessHost passes a default 120-second fallback.

**Log markers**: `RuntimeMode.Name` returns `"test"`, the first startup line is `mode=test`, and boot lines carry the `test-mode` marker—
E2E assertion points.

## Rationale

- **Place the seam in the composition root**: DirOverride is written in App.OnStartup rather than inside RuntimeMode—
  Framework must not depend on Services/Settings (layering), and the test-mode semantics (isolation + guards) belong to application orchestration anyway.
- **Fixed temp directory rather than per-process random**: E2E needs to know the app.log location in advance to assert on it; parallel instances using different directories is left for evolution when needed.
- **Clear on every startup**: leftover state in the same directory across runs would invalidate "zero ERROR" style assertions; clearing buys determinism.
- **--test-timeout rather than an HTTP /shutdown**: zero new attack surface / endpoint semantics, and a process-level fallback is simplest;
  HTTP-triggered exit is deferred until there is a real need.

## Revision (2026-09-20, issue #35)

Added sub-switch `--test-with-bars`: window-level E2E needs the real AppBar registration and the Z-order yield chain—
ApplyLayout is restored, and the remaining guards (hooks/tray/network/update) are kept. Related TestKit infrastructure:
`WindowProbe` (EnumWindows Z-order / topmost assertions + dump-on-failure evidence collection),
`FakeGameWindow` (borderless fullscreen topmost simulating a game, no real game needed in CI),
`tools/diag-zorder.ps1` (evidence collection on a real environment).

## Consequences

- Positive: integration tests go from "intrusive (opening windows + hooks)" to zero visual intrusion; 5 process-lifecycle tests pass and can enter CI.
- Negative: ~15 guard points evolve with OnStartup and need to be maintained in sync (newly added side-effect call sites run by default—
  new side effects should proactively check IsTestMode; the E2E "zero ERROR + no update traces" assertion catches most omissions).
- Unchanged: without the `--test-mode` argument, behavior is exactly as before.
