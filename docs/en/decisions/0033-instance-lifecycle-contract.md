# ADR-0033: Instance Lifecycle Contract — Render-Recovery Relaunch Handshake + Graceful Reclaim of Stale Instances

- **Status**: Implemented (#532)
- **Date**: 2026-10-09
- **Related**: ADR-0004 (test mode skips this reclaim path), ADR-0011 (giant classes shrink only, hence the split into an App partial)

## 1. Background

On `dev`, the sidebar would appear and vanish again, and within about five minutes the process ended with
exit code `4294967295 (0xffffffff)`. That value is `TerminateProcess(-1)` — the product of `Process.Kill()`,
not a crash code (.NET unhandled exceptions report `0xE0434352`; access violations report `0xC0000005`).
The only path in the codebase that kills `SideDesk.exe` itself is startup reclaim in
`src/SideDesk/StaleInstanceReclaimer.cs`: every launch reclaims other processes with the same name.

The race needs two individually reasonable mechanisms to collide:

1. **Startup reclaim kills unconditionally and immediately** (`42ca81d`, 2026-06-07): it enumerates other
   `SideDesk` processes and calls `p.Kill()`, without distinguishing a leftover zombie instance from a live
   instance that is already exiting.
2. **Render recovery starts the new instance first and exits the old one afterwards** (`ce5fb23`,
   2026-10-03): on render-thread death (`UCEERR_RENDERTHREADFAILURE` and the rest of the `0x8898xxxx`
   range) `src/SideDesk/App.RenderRecovery.cs` calls `Process.Start` and then `Environment.Exit(0)`. With
   the render thread dead, `Environment.Exit` can block for a long time, so the new instance kills the old
   one before it has exited — turning the old exit code from 0 into `0xffffffff`.
3. **The loop guard does not converge** (the amplifier): the only criterion used to be "3 restarts within
   60s". Once failures are more than 60s apart (say one every 90s), the counter resets each time, the guard
   never fires, and the restart chain continues indefinitely — the observed flicker.

## 2. Decisions

### D1 Relaunch handshake: distinguish "upstream" from "stale" by PID

When render recovery launches a new instance it passes the old instance's PID:
`--render-recovery-pid=<pid>` (`src/SideDesk/App.RenderRecovery.cs`). Startup reclaim branches on it
(`src/SideDesk/StaleInstanceReclaimer.cs`):

- handshake PID matches → wait for it to exit on its own (up to 5s), and on success **keep its exit code 0**;
- any other instance → grant a 2s graceful-exit window, and only terminate after that.

The wait windows come from a pure function in `src/SideDesk/StaleInstancePolicy.cs`; the cap is a safety
valve (with a dead render thread the old instance may never exit), not the expected path.

### D2 The loop guard becomes two-tiered

`src/SideDesk/RenderRecoveryPolicy.cs` owns the convergence rule:

- **burst window**: 3 restarts within 60s → suppress (the original rule, kept);
- **absolute window**: 6 restarts within 600s → suppress, **regardless of spacing** (new; fixes item 3 above).

The marker file format is now `windowStart|windowCount|lastUnix|burstCount`, still accepting the old
two-field form `lastUnix|count`. Dirty or truncated content counts as fresh, so a corrupt marker can never
suppress recovery forever. When suppressing, the marker is **not** rewritten — evidence is preserved, and
the silence of a suppressed period cannot make the burst window expire early and let a restart through.

### D3 Decision logic moves into testable pure functions

Both policy classes are root-level `internal static` (the pattern set by `AppBarFullscreenPolicy`) and are
exposed to unit tests through `InternalsVisibleTo`, which enumerate them exhaustively in
`tests/SideDesk.Tests/RenderRecoveryPolicyTests.cs` and
`tests/SideDesk.Tests/StaleInstancePolicyTests.cs`. "How long to wait" and "whether to restart" no longer
live inside untestable IO procedures.

## 3. Rationale

- **The exit code is evidence**: it turns "who killed whom" into a readable signal — in a render-recovery
  chain the old instance must exit with 0. "Start first, kill later" flattened that signal into
  `0xffffffff` and actively hampered diagnosis.
- **The original intent is kept**: startup reclaim exists to clean up AppBar residue left by a crash, not to
  seize an instance that is still running. A zombie instance is already dead, so waiting returns immediately;
  only a live instance needs grace. The semantics narrow rather than being overturned.
- **Convergence first**: the point of a loop guard is to stop deterministically. A restart chain must be
  bounded at every time scale, and a single-window criterion inherently fails when spacing exceeds the
  window, so an absolute window is required.

## 4. Consequences and acceptance

- In a render-recovery chain the old instance exits with code 0; a manual or autostart relaunch no longer
  instantly kills a running instance.
- When render failures persist, the chain converges within 600s/6 restarts and leaves ERROR-level evidence
  instead of looping forever.
- Giant-class budget: splitting this block out of `src/SideDesk/App.xaml.cs` reduces the main file's line
  count, but keeping this block as an `App` partial still counts toward the class-aggregate ratchet (#382: a partial is not a split) — so the reclaim duty lives outside the `App` class in `StaleInstanceReclaimer`, which is why it is not an `App.*.cs` shard (ADR-0011, shrink-only).
