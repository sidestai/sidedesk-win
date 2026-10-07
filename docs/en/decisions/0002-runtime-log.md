# ADR-0002: Build RuntimeLog In-House Rather Than Introducing a Logging Framework

> **English edition.** Source of truth: [0002-runtime-log.md](../../decisions/0002-runtime-log.md) (Chinese). Translated 2026-10-07. The Chinese version is authoritative; this translation follows on a best-effort basis.

- Date: 2026-09-19
- Status: Implemented (commits 4103dae / 6ca8b02 / 3790e21)
- Related: docs/observability.md; issue tracking lives in GitHub Issues (asynchronous, not within the code flow)

## Background

689 `Debug.WriteLine` calls were all removed in Release by `[Conditional("DEBUG")]`, leaving production with virtually no logs; crash.log was deleted by startup cleanup.

## Decision

**Build our own static class `Framework/RuntimeLog`**, cloning the already-proven HttpLog skeleton in the codebase (lock + AppendAllText + size rotation + swallowed exceptions), rather than introducing Serilog/NLog/Microsoft.Extensions.Logging.

## Rationale

1. **Matches the idiomatic form within the codebase**: HttpLog is already proven in production, with consistent style and zero new dependencies; this codebase has no DI container, so an ILogger injection-style framework would be the odd one out
2. **Adequate for a single-machine desktop scenario**: no need for multiple sinks / structured JSON / network forwarding; file + level + rotation already covers it
3. **Lowest migration cost**: the static call form matches Debug.WriteLine, so 691 sites can be replaced mechanically

## Key Design Trade-offs

- **Double-write to Debug.WriteLine**: debugger visibility is not downgraded
- **Debug level not persisted by default** (threshold Info): existing pure-debug output, once migrated, behaves equivalently, avoiding the log file being blown up by high-frequency debug output; a one-line config turns it on when needed
- **crash.log has its own rotation retaining 5 copies** and is exempt from startup cleanup: crash evidence has the highest priority
- **app.log is not cleared at startup but rotation keeps only one old copy**: a compromise with the old philosophy of "debug logs cleared on reopen"—the runtime log keeps the previous round for comparison against crashes

## Consequences

- All log calls across the codebase are unified onto a single API; new code is forbidden by the red-line rule from using bare Debug.WriteLine
- If structured logging / OTel is ever needed, RuntimeLog is the single point of change (the benefit of a converged interface)
