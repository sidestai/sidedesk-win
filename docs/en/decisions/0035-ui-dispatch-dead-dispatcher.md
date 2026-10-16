# ADR-0035: Dead-dispatcher fallback and a single entry point for UI-thread dispatch (#740)

## Status

Accepted (2026-10-16). Related: issue #740 (order-dependent failure exposed by tier ③),
#340 (Dispatcher write-point consolidation), ADR-0003 (test path seams).

## Context

The integration test `VoiceHotkeyHookE2ETests` failed **order-dependently**: green alone, red in the
full suite. The cause was neither product logic nor matching, but a **silent dispatch loss**:

- `Application` is **process-level** and bound to the thread that created it.
- After that thread exits, `Application.Current` still returns non-null, but
  `Dispatcher.Thread.IsAlive == false`.
- `Dispatcher.BeginInvoke(...)` then **does not throw, and the callback never runs** — the work is
  silently swallowed (measured on Windows 11 / .NET 10: `BeginInvoke` returns normally, zero callbacks).

In the integration test assembly, 19 sibling test classes each call `new SideDesk.App()` on a
**throwaway STA thread** (to build the theme dictionary). Whoever runs first binds
`Application.Current` to its own short-lived thread. So `GlobalHotkeyService.FireOnUI` posted events
to a **dead dispatcher**: the hook diagnostics clearly showed `start=True first=True`, yet the
subscriber never fired. **Scheduling order decided pass/fail** — hence "green alone, red in a mixed run".

The existing `Framework/UiDispatch` (#340's single dispatch entry) already had a
"`Application.Current` is null → run synchronously" fallback, but it **did not cover "non-null yet the
thread is dead"**. And `GlobalHotkeyService` kept its own dispatch implementation (writing
`Application.Current.Dispatcher.BeginInvoke` directly), so it did not even have that half-fallback.

## Decision

### 1. Liveness fallback (`UiDispatch`)

Check `Dispatcher.Thread.IsAlive` before posting; when not alive, **degrade to synchronous execution**
rather than silently dropping the callback.

- **Use thread liveness, not `HasShutdownStarted`**: the latter stays `false` after `Thread.Join`／
  natural exit (measured), so it does not catch this shape.
- The criterion is extracted as the pure function `UiDispatch.ResolveLiveDispatcher(Dispatcher?)`, which
  does not touch `Application.Current` and can therefore be covered in the **unit-test process** (whose hard
  premise is "no WPF Application in-process", see the `DeveloperSettingsPageSmokeTests` class comment).

### 2. Single dispatch entry point

**All UI-thread dispatch must go through `Framework/UiDispatch`** (Post / Send / RunAsync);
**writing** `Application.Current.Dispatcher.BeginInvoke/Invoke` **directly is forbidden** — that bypasses
the fallback.

`GlobalHotkeyService.FireOnUI` now delegates to `UiDispatch.Post` (its own dispatch implementation is deleted).

## Consequences

- Events are no longer silently lost because "`Application` belongs to an exited thread"; in the test host
  this degrades to synchronous execution, and production behaviour (UI thread alive) is unchanged.
- Order dependence is gone: after the fix the full integration suite is 147/147 green, and the targeted
  reproduction (smoke classes + voice-hotkey class) is 6/6 green.
- **A deeper test-infrastructure problem remains**: a dozen sibling classes each create `Application` on a
  throwaway STA thread, so which thread owns `Application.Current` depends on scheduling order (already noted
  in the `StickyNotePreviewE2ETests` class comment). This ADR only guarantees "dispatch is not silently
  dropped"; it does **not** make that arrangement sound. A real fix would require the whole assembly to share
  one STA pump thread (a test-infrastructure refactor — to be filed separately).
- Any new UI dispatch point must go through `UiDispatch`; review checks for "direct `Dispatcher.BeginInvoke`".
