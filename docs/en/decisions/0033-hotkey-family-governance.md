# ADR-0033: Hotkey family governance and the zero-I/O callback rule (#472)

## Status

Accepted (2026-10-09). Related: issue #472, #151 (hook E2E forensics), #82 (key-edge debounce).

## Context

Four low-level hooks coexist in the repo, with two structural defects (interaction audit, 2026-10-08):

1. **Ctrl+1~9 implemented twice**: the `GlobalHotkeyService` global hook (`WH_KEYBOARD_LL`, swallows the
   key, off by default) and `MainWindow.MainWindow_PreviewKeyDown` (window-level, active when focus is in
   WPF) each parse the key mapping independently.
2. **Disk I/O inside a hook callback**: `KeyboardHookService`'s callback calls `File.AppendAllText` for
   `keyboard.log` and, on date rollover, `SaveKeyCount()` — both are disk I/O. **Slow callbacks get the hook
   unhooked**; `GlobalHotkeyService`'s #151 notes already state "no I/O in callbacks", but
   `KeyboardHookService` did not follow it.

## Decision

### 1. Hook family inventory (responsibility boundaries, not merged)

| Hook | Owner | Responsibility | Lifecycle |
|---|---|---|---|
| LL keyboard | `GlobalHotkeyService` | Global hotkeys (voice start/stop, optional window switch) | Toggled by settings |
| LL keyboard + LL mouse | `KeyboardHookService` | Key/mouse counting (sidebar status) + `keyboard.log` | Sidebar recorder switch |
| Esc hook | `AIChatDialog` (per instance) | Terminate the session on Esc (swallows while armed) | With the window instance |
| Mouse hook | `FloatingContextWindow` | Floating-context text capture trigger | With the floating window |

**Decision: keep the four hooks separate.** Their responsibilities and lifecycles differ (global hotkeys /
counting / session interaction / capture), so merging would couple unrelated concerns into one callback.
This ADR freezes that shape; any future merge requires its own ADR stating the benefit.

### 2. Zero-I/O callback rule (mandatory)

**No disk I/O inside LL hook callbacks** (including logging and counter persistence). Allowed: in-memory
reads, immediate queries such as `GetAsyncKeyState`, and dispatch to other threads.

- Applied: `KeyboardHookService`'s callback now enqueues lines in memory (`EnqueueLog`); a background timer
  flushes every 800 ms (`KeyboardHookService.Flush.cs`); the cross-day counter save only sets a dirty flag
  (`_pendingCountSave`) handled by the same flusher.
- Existing compliant example: `GlobalHotkeyService`'s `HookDiagnosticSink` has always been "in-memory
  callback, zero I/O".

### 3. Single key-mapping implementation

The Ctrl+1~9 mapping (main row `0x31-0x39` and numpad `0x61-0x69` → index) has **exactly one
implementation**: `GlobalHotkeyService.TryWindowSwitchIndex(uint vkCode, out int index)`. Both trigger
paths use it:

- the global hook path (optional switch, swallows the key);
- the window-level path (`MainWindow.PreviewKeyDown`), which normalizes via `KeyInterop.VirtualKeyFromKey`
  before calling the same mapping.

Two triggers are not two implementations: focus ownership makes two trigger points necessary (the hook
covers focus in WebView2/other apps; the window-level handler covers the common case), but the parsing
logic is single.

## Consequences

- Hook callbacks are fast again — no risk of being unhooked; log/counter persistence lags at most 800 ms and
  is flushed on exit.
- With the privacy gate off, keyboard logging neither queues nor writes (gated on both enqueue and flush).
- Any new LL hook must follow this rule; review checks "does the callback body perform I/O".
