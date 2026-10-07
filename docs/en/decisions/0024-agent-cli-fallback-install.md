# ADR-0024: Origin, permissions, and confirmation for the noAgent fallback installation of the agent CLI

> **English edition.** Source of truth: [0024-agent-cli-fallback-install.md](../../decisions/0024-agent-cli-fallback-install.md) (Chinese). Translated 2026-10-07. The Chinese version is authoritative; this translation follows on a best-effort basis.

- Date: 2026-10-02
- Status: **Decided and shipped v1** (#164)
- Related: issue #164, #149, #80; ADR-0013 (gateway contract boundary), ADR-0018 (failure taxonomy)

## Background

#149's runtime verification passed: the gateway runs persistently, and claude / qoder / trae can all be discovered. When `mode == "agent" && decision == null`, `DispatchAsync` takes the noAgent branch — **notify + text fallback paste, text not lost**.

This is a **safe but roundabout** fallback: the user wants the AI to do the work, but gets "paste it yourself". "Fall back to installing one" was a pending direction in the discussion; this ADR settles it.

## Conclusions on the four discussion points

| Discussion point | Conclusion | Rationale |
|---|---|---|
| **What to install** | **claude only** (npm global package `@anthropic-ai/claude-code`) | It is the only target in the repo whose "source is self-provable and uninstall is rollback-able": an official npm package, one command to install/uninstall. qoder / trae are separate installers from their respective vendors with no scriptable official entry point — **we do not invent an install protocol for them** (inventing one means maintaining it, and a wrong install is even harder to unwind) |
| **Permissions** | **Never execute silently.** The entry point is an explicit button on the notification/page; the button label carries the package name and method (`npm -g`), the notification body states the **exact command to be run**, and clicking it is treated as confirmation | `npm install -g` is a system-level change (writes into the user's global directory, mutates executables visible on PATH). The user must see what will run **before** clicking — not click first and then get an "are you sure?" dialog |
| **Timing** | **Two entry points**: a button on the noAgent notification (one-shot) + a persistent button in the AI environment checkup window (notifications disappear; if the user wants to install later, they still can) | The notification is the "needed right now" moment; the checkup window is the "later/proactive" scenario. Both share the same installer; there is no second set of logic |
| **Failure surface** | On failure → the notification reports **the command and the exit code**, and **does not change the existing fallback** (text remains in the clipboard/fallback paste, not lost) | The fallback install is positioned as "experience enhancement, not defect repair" (#164's original text) — when it fails it must fall back to that already-safe old path |

## Decision

1. **No silent install, no automatic install at boot/startup.** Whether the machine has an agent is the user's environment decision, not one the app should make on their behalf — the app offers this button only **after the user has already expressed "I want to use the AI to do work"** (a dispatched task judged to be agent mode).
2. **No mirrors/proxies/custom registry**: use the default npm configuration on the user's machine. Tampering with the registry is equivalent to swapping the user's software source for them — neither visible nor controllable.
3. **No package integrity verification**: npm's own integrity verification (lockfile/integrity) is the source guarantee; wrapping another "verification" layer only moves trust from one place to another we maintain ourselves, and is actually weaker.
4. **The install process has a timeout** (10 minutes) and **output capture**: the install log goes into `RuntimeLog`, and the failure message carries the exit code, so the user can paste it into a search engine/customer service themselves.
5. **No automatic task resend after install**: the newly installed CLI needs the gateway side to re-detect it; this version only notifies "it's installed, just send once more". Automatic resend would turn "I clicked install" into "I clicked install and agreed to immediately run the task again" — two things merged into one, which is wrong.

## Consequences

**Benefits**
- noAgent goes from "dead end + one notification" to "dead end + a way to fix the road".
- The permission surface is narrowed: only claude, only explicit clicks, only the user's own npm config.

**Costs and boundaries**
1. **Incomplete coverage**: qoder / trae cannot be installed (conclusions in the table above). An honest statement: what this ADR solves is "the one that is easiest to fix and most useful once fixed", not "all cases".
2. **Depends on npm being on PATH**: when npm is not found the button is disabled and states why (a hint to install Node.js first) — we do not "conveniently install Node too" (that is a larger system-level change, to be discussed separately).
3. **On Windows npm is `npm.cmd`**: it cannot be run directly with `Process.Start("npm")`; you must explicitly find `npm.cmd` (see `AgentCliInstaller.FindNpm`).

## Open / Deferred

- **Automatic task resend after install** (item 5 above): requires a re-detection interface on the gateway side, pending #149 follow-up.
- **Install entry points for qoder / trae**: wait for the vendors to provide a scriptable official install method, or change to "open the official download page" (that is not installing, it is pointing the way).
- **Uninstall**: not done for now. `npm uninstall -g` is symmetric, but no user has expressed this need, and uninstall is more prone to collateral damage than install (the user may have installed another version themselves).
