# ADR-0010: Win+D show-desktop resident topmost—multi-layer guards instead of single-point interception

> **English edition.** Source of truth: [0010-wind-topmost-resident.md](../../decisions/0010-wind-topmost-resident.md) (Chinese). Translated 2026-10-07. The Chinese version is authoritative; this translation follows on a best-effort basis.

- Date: 2026-09-21
- Status: Implemented (fixes #52)
- Related: `src/SideDesk/AppBarWindow.cs`; docs/architecture.md (layering)

## Background

After the user presses `Win+D` (show desktop), the sidebar "disappears". The complete mechanism reconstructed from on-device evidence (a user32 probe logging every message):

1. **Primary symptom**: the window is neither minimized (iconic=False) nor hidden; the only change is that the `WS_EX_TOPMOST` bit is lost—the sidebar drops from the topmost layer into the normal window layer, is then covered by any window opened afterward, and visually "disappears". Pressing Win+D again does not restore it.
2. **Hypotheses ruled out by the evidence**:
   - Not `WM_SYSCOMMAND/SC_MINIMIZE` (already intercepted, and show-desktop does not go through it at all);
   - Not `SetWindowLong` (`WM_STYLECHANGED` has identical old and new values; it is the shell "touching" the style that triggers a recomputation);
   - Not `SetWindowPos` removing topmost (all changes in `WM_WINDOWPOSCHANGING` carry `SWP_NOZORDER`)—the removal happens on an asynchronous path with **zero window messages**, which no message-level interception can catch.
3. **Secondary symptom**: the second Win+D, when restoring the window, is accompanied by `ABN_FULLSCREENAPP(entering)` (show-desktop's fullscreen shell window, "task switching", is treated as a fullscreen app), which mistakenly triggers the fullscreen-yield logic and **sends the sidebar to the bottom for about 6 seconds**, not recovering until the exit notification arrives.

## Decision

**Multi-layer guards + self-healing, without seeking a single-point cure** (the removal path has no messages, so single-point interception is in principle infeasible):

| Layer | Trigger point | Behavior |
|---|---|---|
| Intercept | `WM_WINDOWPOSCHANGING` + `IsTopmostRemoval` (a pure function) | Append `SWP_NOZORDER` to any Z-order change in the topmost-removing direction (`HWND_NOTOPMOST`/`HWND_BOTTOM`) |
| Event self-heal | `WM_WINDOWPOSCHANGED` / `ABN_POSCHANGED` (arrives reliably about 100ms after Win+D) / end of `RegisterAppBar` | `EnsureTopmost`: if the topmost bit is lost and not currently yielding → re-apply `HWND_TOPMOST` |
| Watchdog | `DispatcherTimer` 250ms (resident during registration, stopped on unregister) | Same as above, as a catch-all for all message-free paths, worst case 250ms to recover |
| Yield misjudgment fix | `IsFullscreenAppOnMyMonitor` | A foreground that belongs to the explorer process (the shell fullscreen host) is not treated as a fullscreen app, eliminating the secondary symptom |

`EnsureTopmost` returns directly when already topmost (zero logging, zero overhead), and does not intervene during a fullscreen yield (`_fullscreenYielded`), so it does not conflict with the yield mechanism of #14/#35.

## Rationale

1. **Evidence first**: act only after ruling out layer by layer with three probes (window messages / AppBar callbacks / STYLESTRUCT expansion), avoiding the "it looks like SC_MINIMIZE so intercept it" style of treating the symptom
2. **Watchdog at 250ms**: the removal has no message and the event trigger points may never arrive, so periodic self-check is the only means of guaranteeing convergence; the cost is one `GetWindowLong` every 250ms, which is negligible
3. **Do not reinvent WorkerW attachment**: reparenting the window to the desktop layer (the wallpaper-engine approach) is highly invasive and conflicts with AppBar registration semantics, so it is rejected

## Consequences

- Throughout Win+D show-desktop / restore, the sidebar stays resident topmost (on-device verification: three probe snapshots + manual user trigger all show `topmost=True`)
- Any third-party tool removing topmost (`SetWindowPos NOTOPMOST/BOTTOM`) is likewise intercepted by the first layer
- If a new removal path appears in the future, the watchdog guarantees self-healing within ≤250ms, without patching each path
