# ADR-0003: Path Injection Seams (Test Data Directory Isolation)

> **English edition.** Source of truth: [0003-test-path-seams.md](../../decisions/0003-test-path-seams.md) (Chinese). Translated 2026-10-07. The Chinese version is authoritative; this translation follows on a best-effort basis.

- Date: 2026-09-20
- Status: Accepted
- Related: issue #23 (test coverage push), ADR-0002 (runtime log and dual mode)

## Background

Integration tests (Phase 4) need to genuinely exercise the SQLite/JSON persistence chain, but five persistence classes hardcoded
`%LocalAppData%\SideDesk` in field initializers. Running tests directly pollutes real user data,
and prevents parallelism (multiple tests contend for the same directory/file).

## Decision

Unify the pattern: each class gets an `internal static string? DirOverride`, path resolution becomes expression-bodied properties,
`DirOverride ?? real path`. `SideDesk.Tests` already accesses internals via `InternalsVisibleTo`.

| Class | Original implementation | After change |
|---|---|---|
| `LocalDbService` | `Dir` expression-bodied property | Prefix `DirOverride ??` |
| `Settings` | `SettingsDir` readonly field | expression-bodied property |
| `ProgramCategoryManager` | readonly field + static constructor | expression-bodied property (static constructor removed) |
| `RuntimeLog` | three readonly fields `_dir/_filePath/_crashPath` | three expression-bodied properties |
| `RuntimeMode` | private `Detect()` reads the environment entirely | split into a pure function `DetectCore(env, debugger, baseDir)` internal + `ResetCache()` |

## Rationale

- **internal rather than public**: the seam is only for the test assembly, does not enter the public API surface, and makes no compatibility promise.
- **The performance cost of turning static fields into properties is negligible**: `Path.Combine` takes ~hundreds of nanoseconds each time, and the call frequency is
  low-frequency path operations (save/load/rotation checks), not a hot path.
- **Split RuntimeMode into a pure function** rather than only adding a Reset: the priority logic (env > debugger > bin heuristic)
  is itself worth unit-testing directly against input combinations, without indirect testing through global environment-variable state.
- **Unify the pattern rather than each doing its own thing**: one pattern for five classes, later classes just copy it, lowest cognitive cost.

## Consequences

- Positive: Phase 4 integration tests can fully isolate via a `TempEnv` temporary directory; the RuntimeMode decision logic can be exhaustively tested as a pure function.
- Negative: every path access gains an extra null check (negligible); forgetting to clear `DirOverride` cross-contaminates directories—
  covered by the test infrastructure (TempEnv uniformly sets it to null on release).
- Unchanged semantics: when `DirOverride == null`, behavior is exactly as before.
