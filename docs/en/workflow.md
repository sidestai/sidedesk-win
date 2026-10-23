# Development Flywheel (issue → AI implementation → docs → code → tests → CI → back to issue)

> **English edition.** Source of truth: [workflow.md](../workflow.md) (Chinese). Translated 2026-10-07. The Chinese version is authoritative; this translation follows on a best-effort basis.

1. **Create the issue** (template: problem to solve / background / acceptance criteria — asynchronous, standalone, before any code).
2. **Open a branch** `feat/#N-summary` / `fix/#N-summary` — cut **from `dev`** (see #579).
3. **Implement per the AGENTS.md red lines** (AI-assisted: Claude Code / Qoder both fine).
4. **Tests land with the code** in `tests/` (new logic must ship tests; pure functions preferred).
5. **Docs updated with the code** (behavior changes sync the corresponding `docs/` page).
6. **Commit message carries `fixes #N`** → push → open a **Draft PR** (`base=dev`, #579).
7. **CI gates** (verify.yml): full unit tests / Release / international build / the sixteen script gates.
8. Self-check + CI green → flip the Draft to **Ready for review** (auto-merge class: green is the trigger, see "Auto-merge (#638)" below) — a rejection means rework: back to step 3 on the same branch, commit again, push again.
9. **Merge = machine for the auto-merge class; the repo owner's confirmation for everything else** → issue closes automatically → next issue. (Precondition: CI has finished and is all green.)

## Auto-merge (#638): machine finishing for green PRs

For PRs **inside the criteria**, the merge step itself is executed by machine: reclaim.yml's `auto-merge`
finishing job re-checks every criterion on the run where the verification chain is fully green (skipped counts as green — after #590 a
documentation PR carries just the change-scan record; same
"green run is the decision moment" philosophy as `reclaim`), and when all pass runs
`gh pr merge --squash --delete-branch` — the merge itself triggers close-issues.yml (issue closing) + notify.yml
(notification), and branch deletion happens in the same step. **This is an explicit amendment to
"merge = the repo owner's final confirmation"**: for in-criteria PRs, CI is the review, and the human
gate moves to **post-merge review** — problems surface via revert PRs; `Request changes` is still a
hard block (it is one of the criteria), while `Approve` is no longer a precondition.

Criteria (missing even one = skip with a printed reason, exit 0 — auto-merge is a finishing act, not
a gate; it must never dirty a green PR):

| Criterion | Note |
|---|---|
| base = dev | Release lines (main/release/hotfix) never auto-merge |
| Same-repo, not Draft, OPEN, MERGEABLE | Fork / Draft / conflicting states are skipped, retried on the next green run |
| No CHANGES_REQUESTED | Rejection blocks; approval not required (review moved post-merge) |
| No pending / failing checks across the rollup | Except this job and `reclaim` (both are still running at that moment) |
| Diff does not touch CI / gate files | Any hit in `.github/workflows/`, `tools/check*`, `tools/i18n/` skips — **PRs that modify CI itself go through humans** (#638's own implementation PR is blocked by this rule, deliberately) |

Companion mechanisms:
- **Body sync up front** (`ref-sync` job in `pr-body.yml`): any `#N` mentioned in commit messageHeadlines
  but missing from the PR body is appended as "关联 #N" at push time — otherwise check-pr's
  "PR body outdated" criterion keeps the PR red forever (chicken-and-egg, observed on #634/#628, 2026-10-11).
- **Post-merge review is still review**: auto-merge does not block review — problems found after merge go
  through a revert PR; for branch protection (owner TODO in the pre-merge section), auto-merge-class PRs
  should at least keep "require conversation resolution" enabled.

## Pre-merge condition: CI must have **finished** before merging (ruled 2026-09-24)

Step 9 is not "merge once review passes" — it has a **hard precondition**:

1. **CI has finished** — `gh pr checks <N>` must show no `pending` / `queued` / `in progress`.
   A check still running at the moment of merge is equivalent to one that never ran: its red light lands on the trunk, and the trunk is the floor everyone downstream builds on.
2. **The verdict is all green** — `success` / `skipped` / `neutral` are acceptable; `failure` / `cancelled`
   (not superseded) / `timed_out` / `action_required` must be consumed first (fix / rerun /
   explain in the PR body why it is safe to proceed), then merge.
3. **There is a CI record** — merging with zero checks = bypassing the gates, equally a violation.

**How** (one local command is enough):

```powershell
gh pr checks <N> --watch     # wait for it to finish (--watch blocks until all checks end)
gh pr merge <N> --squash     # then merge (small single-issue PR)
```

**Why this rule exists**: a 2026-09-24 audit found that of the PRs merged in the previous 7 days, **6 merged with a red light,
8 merged before CI finished, and 7 had no CI record at all** (listed one by one by the `audit-flywheel.ps1` merge-order check).
The gates themselves were fine; what was broken was "the ordering between gate results and the merge action": CI runs on the PR,
but the merge didn't wait for it.

**Hard gate (owner TODO — more reliable than discipline)**: repo Settings → Branches → add protection rules for `main` and
`dev`, enable **Require status checks to pass before merging**, and make `build` / `build-test` / `gates` required.
Rules written in docs rely on self-discipline; branch protection is GitHub refusing the merge — use both together
(like "Automatically delete head branches", this is a one-time, set-and-forget owner action).

✅ **The thing to fix before enabling branch protection is done (#590, 2026-10-12)**: `verify.yml`'s `pull_request` trigger no longer
carries `paths-ignore` — a new `change-scan` job (change scan, self-hosted Linux, seconds) serves as the **always-green record job**
for pure-documentation PRs, and the three heavy jobs (build-test / build-test-integration / gates) are gated by its `has_code`
output (true when any non-`.md` / non-`docs/**` file changes — semantically equivalent to the old paths-ignore). Documentation PRs
now "have a CI record", so the precondition has no exception on the verification side; the owner can now enable **Require status
checks** for `main` / `dev` (making `change-scan` required suffices — the heavy jobs are skipped on documentation PRs, and skipped
counts as passing for required checks). The other zero-record branch (stacked base / conflict state) is made visible by the zero-check-run judgement (#626).

**Audit**: the merge-order check reconstructs the timeline from `mergedAt` versus each check's `startedAt/completedAt`
(same-named checks count only the last run, avoiding false positives from runs superseded by `cancel-in-progress`).

## Branch placement & PR lifecycle (cut from dev, start as a Draft, #579)

The boundary "dev is the integration branch, main is the release line" cannot live in principles alone — it must land on **every PR's actions**:

| Step | Action | Who enforces it |
|---|---|---|
| 1 | `git checkout dev && git pull && git checkout -b feat/#N-summary` — **cut from dev** | CI ERROR (branch naming) + WARN (behind-base signal) |
| 2 | Push, open a **Draft PR**: `base=dev`, body links the issue and the acceptance criteria | CI ERROR (placement + body linkage, `check-pr` [1]/[5]); **"started as a Draft" itself is not machine-checkable** |
| 3 | Push as you go; CI runs against "merge into dev" | Normal CI |
| 4 | Periodically `git fetch origin && git rebase origin/dev` to limit late conflicts | CI WARN (>100 commits behind base) |
| 5 | Self-check passes + CI green → flip Draft to **Ready for review**, request a reviewer | **Discipline** (a client-side action; CI cannot check *when*) |
| 6 | Review → merge into dev → delete the feature branch | Pre-merge condition section + periodic audit branch-lifecycle check (merged-but-undeleted branches) |
| 7 | Release only: open a PR from dev into `main` / `release/*` | CI ERROR (base=main accepts only `dev` / `release/*` / `hotfix/*`) |

**Why start as a Draft**: collaborators see the direction and the split early (no waiting for "everything done" before exposing it), yet it **does not enter formal review** — Draft ≠ Ready, so no reviewer is pulled in. It complements "keep PRs small and short-lived": a half-finished idea can surface early instead of arriving as one huge PR at the end. **Mind the exemption boundary**: a Draft exempts only the review and body-structure checks; **classification does not look at Draft status** (the PR-classification check includes Drafts — see "What a PR carries") — **a draft is not licence to run an IOU on queue assignment**.

**The honest boundary of mechanical enforcement**: CI here can check "**where it landed**" (base placement, branch naming, how far behind base) and "**does the body link an issue**"; it cannot check **when** the Draft was flipped to Ready, whether a reviewer was requested, or whether it started as a Draft — those are client-side behaviours and therefore discipline clauses (same as #562's auto-fix monitor: a client capability, not repo configuration).

**CI criteria** (`tools/check-pr.ps1` [5]/[6], `-SelfTest` positive controls, run in the gates job):

| Criterion | Level | Why it is defined this way |
|---|---|---|
| When `base=main`, head must be `dev` / `release/*` / `hotfix/*` | ERROR | The mechanical form of step 7: main is the release line; routine work based on main aligns unaccepted branches with the release line |
| base must be a long-lived branch (`dev`/`main`/`release/*`) or a work branch | ERROR | Blocks "base landed on some temporary/wild branch"; **a work branch as base = a stacked PR and is explicitly allowed** (see "stacked PR discipline"; #573/#578 are exactly that shape — a blanket "base must be dev" would misfire) |
| Work-branch names must carry a type prefix (`feat`/`fix`/`chore`/`docs`/`refactor`/`perf`/`test`/`ci`) | ERROR | Blocks session-generated names (`claude/*` and friends — actually observed in this repo on 2026-10-10) and ad-hoc names |
| WARN | Complements body linkage; a soft convention, so it does not fail the build |
| More than **100** commits behind base | WARN | "Cut from main" measured `behind=381`, while normal dev drift is ~100/week (ten-plus merges/day) — the threshold separates the two. It **cannot tell where the branch was cut from** (the API does not expose the creation baseline), only signals "probably not cut from base / long out of sync" |

**Existing deviation**: when this criterion first landed (2026-10-10), open PR #553 (`base=main`, head=`ci/self-hosted-wine-split`) has the "based on the release line" shape and will be flagged red — per the flow it should be `gh pr edit 553 --base dev` and rebased onto dev (the branch name only triggers the WARN, no rename needed). See #579.

## After opening a PR: enable auto-fix monitoring (ruled 2026-10-10)

Once a PR is created, **the AI session that opened it must immediately turn on auto-fix monitoring for that PR** — when CI turns red, a merge conflict appears, or a review comment lands, the app wakes that session to keep fixing, instead of waiting for the repo owner to chase it.

**Why this rule**: nearly all commits in this repo come from AI sessions, and the window between "CI goes red" and "someone notices" is dead air. Real incident (2026-10-09 → 10): after #500 merged into dev, three gates went red — the dev baseline and **all seven dev-based PRs** stayed red overnight until someone manually pored over CI the next day to find the root cause (#559). auto-fix turns the "red → fix" feedback loop from human-triggered into self-triggered; it is the counterpart of the "pre-merge condition" above under AI collaboration.

**How** (inside the Claude Code desktop app, the step right after `gh pr create`):

Use the `ccd_pr` tool's `set_monitor`, passing the PR's URL with `auto_fix: true`
(on this machine `address_comments` shares the same switch and must be set to true as well).

**Boundaries (stated honestly)**:

- It is a **client-side capability**, not a repo or GitHub-side configuration. PRs opened with other tools (CLI, Qoder, etc.) have no such switch — if the session does not turn it on, it is not on.
- So it is **discipline, not a gate**: CI cannot mechanically verify "did this PR's session enable monitoring". As with the other discipline clauses here, effect depends on the AI session complying — human review covers it via the PR self-check list.

## Fix methodology: fix the mechanism, not the symptom

Applies to **any problem** found in the flywheel — bugs, doc inconsistencies, broken process links, missing template rules, CI misconfiguration:

```
Find a problem → stop, ask first: "what missing mechanism let this happen?"
              ↓
         Fix the mechanism (so this class of problem can't recur)
              ↓
         Only then patch the content / symptom (the current instance)
```

**Why**: manually patching a symptom = right this time, missed next time — nothing changed about the conditions that let it happen.
Only fixing the mechanism (adding a rule / a check item / a mapping / a gate) systematically eliminates the whole class.

**Landed mechanism fixes** (lessons on record):

| Problem | Symptom treatment (insufficient) | Mechanism fix (root cause) |
|---|---|---|
| docs/issues.md flowed with code | File abolished | GitHub Issues async model + AGENTS red line #7 |
| release.yml changed, build.md went stale | Manually patch content | Capability↔doc mapping table + PR checklist item #4 |
| 8 issues didn't auto-close on merge | Manually patch PR-body keywords | PR template line-by-line + deferred mis-close guard + milestone grouping rules |
| Docs referenced moved files | Manually fix paths | check-registry item 5, docPaths gate |
| Stale PR body (14 new commits after creation not reflected) | Patch the body once | workflow rule "update the PR body after each push" + template reminder + small-short-lived PR constraint |
| PR-splitting guidance existed only in conversation | Correct practice in chat can't reach the next session | workflow.md PR-splitting section added (self-referential — recording this rule was itself a mechanism fix) |
| Merges didn't wait for CI (7 days: 6 red / 8 unfinished / 7 no record) | Verbal emphasis "green before merge" | Flywheel diagram makes CI completion a precondition arrow + "Pre-merge condition" section + audit the merge-order check's mergedAt cross-check + owner branch protection |
| Issues don't state model / AI tool (gaps can't be attributed to a tool; raised 2026-10-09) | Verbal reminder | New "AI collaboration disclosure" section in `docs/conventions.md` + issue templates carry it + the AI-collaboration-disclosure check |
| Session token consumption passed off as `get_usage`'s context usage (#621) | Verbal reminder | New "Session consumption disclosure" subsection in `docs/conventions.md` + audit the session-consumption-disclosure field-completeness check |

## Capability ↔ documentation mapping (reverse-lookup table)

When you change a capability in the left column, you **must** sync the doc on the right — use this table when doing PR self-checks. When docs don't match reality, the fix is not just to patch content: **first reverse-lookup via this table why the update was missed** (missing mapping? missing check item?), fix the mechanism, then patch the content.

| Capability (change trigger) | Owning document |
|---|---|
| `.github/workflows/audit.yml` / `tools/audit-flywheel.ps1` | This document (flywheel auto-upgrade section) |
| `.github/workflows/verify.yml` / `tools/run-gates.ps1` / `tools/check-pr.ps1` | This document (CI ring: verification chain / gate list / PR-linked audit) + `AGENTS.md` common commands — responsibility is **verification only** (build-test + gates); split out of ci.yml since #611; `run-gates.ps1` is the single source of the sixteen-gate list since #603 and reports each gate as an independent PR check; `check-pr` gains [5]/[6] (branch placement / naming / baseline) since #579 |

| `.github/workflows/verify.yml` / `tools/run-gates.ps1` / `tools/check-pr.ps1` | This document (CI ring: verification chain / gate list / PR-linked audit) + `AGENTS.md` common commands — responsibility is **verification only** (build-test + gates); split out of ci.yml since #611; `run-gates.ps1` is the single source of the fifteen-gate list since #603 and reports each gate as an independent PR check; `check-pr` gains [5]/[6] (branch placement / naming / baseline) since #579; **failure-forensics upload** (both .NET jobs collect forensics on `if: failure()` and upload an artifact — criteria and collection surface in `docs/en/observability.md` "Failure forensics upload to CI") |
| `tools/rules.json` / `tools/check-rules.ps1` | The capability↔doc mapping section of this document (the same reverse-lookup, for rules↔gates) — register when a rule or a gate is added; `check-rules.ps1` enforces bidirectionality (#570) |
| `.github/workflows/build.yml` | `docs/build.md` (build section) + this document (CI ring — dev/main build & PR build check; the artifact the notification ring links to) |
| `.github/workflows/release.yml` | `docs/build.md` release section + this document (release ring) |
| `.github/workflows/maintenance.yml` | This document (recycling rules section) — cache / run-history / artifact periodic reclamation |
| `.github/workflows/dep-upgrade.yml` / `tools/dep-upgrade.ps1` (dependency detection & rolling upgrade PR) | This document (dependency upgrade ring) + `.github/dependabot.yml` — sole responsibility **dependency detection & rolling PR** (#426; merged into weekly.yml before the #611 split) |
| `tools/check-cost.ps1` / `tools/cost-baseline.json` | This document (CI ring + workflow lifecycle section) — single source of billing-surface criteria (artifact retention / Git LFS / hosted-job ratchet / workflow registration / **single-responsibility surface [6]: total-count ratchet / unique `name` / `workflow_run` reference validity (#611)** / **step decoupling [7], #605** / **file integrity [8]: conflict markers (#611, found the hard way)** / `-Api` actual usage) |
| `.github/workflows/notify-pr-clear.yml` | This table (notification ring) — pushes a WeCom acceptance notification when dev PRs hit zero; credentials in secret `WECOM_WEBHOOK` |
| `.github/workflows/issue-close-on-dev-merge.yml` / `tools/close-issues-on-dev-merge.ps1` | This document (issue close-loop & recycling section) — merging into dev closes the loop; closes the #109 gap |
| `.github/dependabot.yml` | This document (dependencies ring) |
| `.github/workflows/pr-body.yml` | This document (PR-body machine-maintenance ring, #638) — `ref-sync`: auto-registers `#N` refs mentioned in commits into the PR body (prevents the "PR body outdated" chicken-and-egg red); `anchor`: machine-writes a "relates to #N" body anchor for Dependabot PRs (#201), preventing spurious gates failures || `.github/CODEOWNERS` / PR template / `.github/ISSUE_TEMPLATE/` (+ `tools/check-issue-template.ps1`) / `.github/labels.json` (+ `tools/sync-labels.ps1`) / milestones | This document (the "Issue templates & label system" and "GitHub usage conventions" sections) |
| Favicon fetching/rendering (incl. anti-scraping fallback) | `docs/decisions/0009-favicon-cdp-fallback.md` (degradation chain & CDP forensics) |
| `Framework/RuntimeLog` / `RuntimeMode` | `docs/observability.md` |
| `tests/` test infrastructure behavior (TestKit: TempEnv/ProcessHost/ProcessReaper/LogTail/E2eSession/FailureCapture/E2eScheduler E2E execution entry points (`tools/e2e-service/` service / `tools/invoke-e2e-service.ps1` trigger / `tools/provision-e2e-service.ps1` provisioning) | This document (testing ring) |
| `tools/i18n/*` script behavior | `docs/i18n.md` |
| `Framework/RuntimeConfig` (runtime config: ports etc.; env var > file > default) | `docs/decisions/0005-runtime-config.md` |
| `Services/OnboardingService` (first-use guided multi-step notifications) | This document + a `docs/registry.json` entry |
| `Themes/*.xaml` tokens (font/radius) & `ThemeManager` v2 style layer | `docs/decisions/0007-theme-v2-style.md` |
| Environment adaptation layer (`Framework/SystemPreferences`, `Motion`, font-size merge pipeline, size tiers) | `docs/decisions/0008-adaptive-environment.md` |
| `Services/Voice/*` (speech recognition: Whisper engine / engine factory / segmenter / SAPI fallback) | `docs/decisions/0006-whisper-asr.md` |
| `Services/Voice/*` streaming pipeline (watermark / sliding window / decode scheduling / injection / text cleanup) | `docs/decisions/0014-voice-streaming-typing.md` + `docs/voice-wechat-gap.md` |
| Voice model bundling & packaging chain (tools/whisper-downloader, tools/sensevoice-downloader, release.yml model steps) | `docs/build.md` packaging section + ADR-0006 / ADR-0014 |
| `docs/registry.json` / `tools/check-registry.ps1` | `docs/registry.md` |
| csproj / ApiRegion / global.json / SDK | `docs/build.md` |
| Directory structure / new modules | `AGENTS.md` directory overview + `docs/architecture.md` + `docs/file-map.md` |
| Plugin system | `docs/plugins.md` + `docs/html-plugin-spec.md` |
| AppBar/window behavior (fullscreen yield / docking / hotkeys) | `docs/architecture.md` (layering) + `docs/observability.md` if logging is touched |
| Logging observability / instrumentation changes | `docs/observability.md` |
| UI-layer patterns (ViewModel / bindings / dialogs / componentization migration) | `docs/ui-componentization.md` |

> Linked lesson (2026-09-20): PR #11's body carried the template placeholder `fixes #N` instead of the real numbers, and follow-up issues weren't grouped into the milestone —
> so 8 issues wouldn't auto-close on merge. Root cause: the per-ring tables didn't require "PR body must list close keywords" + "assign the milestone at creation". Fixing the rules fixed the mechanism.

> Historical lesson (2026-09-20): after release.yml moved from "manual vpk" to "tag-triggered CI release", `docs/build.md`'s release section stayed in the manual era — the mapping table didn't exist then, so capability changes had no entry pointing at the owning doc. Patching the content and patching this table had to go together.

## Workflow lifecycle (opening & recycling, #418)

The #372 incident (billing interdiction froze every hosted job as "not started" + storage overshot quota 7×) exposed more than missing recycling — it exposed **no workflow lifecycle management at all**: opening had no gate (hosted runners used casually), active workflows weren't registered (the mapping table was missing build.yml / dependabot-pr-body.yml), and deprecated workflows had no determination criteria (repo-to-public.yml sat at 0 runs until a manual audit found it). #427's direction was **merging by trigger** (three groups merged, 8→5) plus a total-count ratchet and same-trigger detection; the enforcement points live in `tools/check-cost.ps1` (criteria [4]–[6], plus [7] step decoupling since #605).

⚠️ **#611 revoked #427's "same trigger = ERROR" in favour of single responsibility.** Rationale: identical triggers are the **norm** — verification and packaging both belong on PRs and on the trunk — whereas putting several responsibilities in one file costs more in practice (changing one thing means touching a 500-line file, failure attribution is guesswork by job name, and one concurrency lock welds unrelated jobs together). Criterion [6] now covers three things: the total-count ratchet, **`name:` must be unique**, and **every entry of `workflow_run.workflows` must match some `name:`** (renaming silently breaks the reference — the referenced workflow never triggers and nothing turns red). **Boundary**: "single responsibility" itself cannot be checked mechanically — the granularity that one `name:` can express is a review judgement, not a regex; the gate only catches broken references and count inflation.

### Files and responsibilities (after the #611 split, 10 workflows)

| File | Single responsibility | Jobs |
|---|---|---|
| `verify.yml` | Verify mergeability | `build-test` / `gates` |
| `package.yml` | Produce the package (publishability check + trunk artifact) | `build` |
| `reclaim.yml` | Reclaim superseded failed runs | `reclaim` |
| `audit.yml` | Periodic audit (files issues) | `audit` |
| `prune.yml` | Periodic resource reclamation (caches/artifacts/history) | `prune` |
| `close-issues.yml` | Issue/PR lifecycle closure: close issues on dev merge + template validation on open/edit | `close-issues` / `issue-guard` (Linux pool since #651) |
| `notify.yml` | dev PRs hit zero → WeCom acceptance notice | `notify` |
| `release.yml` | Release (tag → three environments) | `pack` |
| `issue-dedup.yml` | Issue dedup | `dedup` |
| `pr-body.yml` | Dependency-PR body anchor | `anchor` |

Job names are unchanged (`build` / `build-test` / `gates`) — the doc's "required checks" name contract depends on them: the split moves **file boundaries**, not check names.

### Checklist for opening a new workflow

1. **Self-hosted by default, placed by the three-tier ladder (#635)**: use Linux wherever it works; prefer Wine when it must run Windows binaries; fall back to docker Windows only as a last resort. Concretely:
   - Tier ① **native Linux** `[self-hosted, Linux]` — zero Windows-runtime dependency (scripts / cross-compilation / pure API calls); spreads across the two local boxes + the VPS;
   - Tier ② **Wine** `[self-hosted, Linux, wine-ci]` — jobs that must run `net10.0-windows` **programs** (`Microsoft.WindowsDesktop.App` has no Linux build; entry point `.github/scripts/run-wine.sh`); two local boxes (the second with its own `WINEPREFIX`), so the two test jobs can run in parallel;
   - Tier ③ **docker Windows fallback** `[self-hosted, Windows, win-ci]` — what Wine cannot run (`RequiresWindows`-trait cases); currently **zero** jobs reference it (see the trigger entry point below). Node provisioning goes through `tools/provision-win-node.ps1` (#631: MinGit into the machine-level PATH + stripping the malformed leading-backslash PATH entry + restarting the runner service, with an idempotent self-check) — when git is missing, checkout degrades to the REST-archive extraction path, which exits 1 on the `.claude` entry; with git installed that path is never triggered.
     **Trigger entry point (#739)**: the on-node E2E test service — `tools/e2e-service/` (loopback HTTP, default `127.0.0.1:19295`) plus `tools/provision-e2e-service.ps1` (in-guest provisioning: install the SDK pinned by `global.json`, land the source (fall back to an `api.github.com` tarball when git is unreachable), `dotnet publish`, register an **interactive-session** scheduled task — desktop-tier cases need a real window station, which a session-0 service cannot provide). Host-side triggering is wrapped in `tools/invoke-e2e-service.ps1` (open the SSH tunnel, `POST /run`, print the result; `-Suite` picks the tier, `-Health`/`-Jobs` are read-only, `-Attended` forces the foreground-activation cases to run) — it pins down "tunnel + REST" so nobody has to type it by hand; the service endpoints can also be called directly, and results include TRX + raw logs + failure details.
   Hosted labels (`windows*` / `ubuntu*` / `macos*`) are the **exception**: hosted job count exceeding the baseline (`tools/cost-baseline.json`) is a hard ERROR; genuinely needing one requires an explicit baseline bump justified by an issue in the PR — visible in the diff, so review can catch it.
2. **Register in the mapping table**: the full path `.github/workflows/<name>.yml` must appear in the "Capability ↔ documentation mapping" table above (check-cost [5] enforces; unregistered = red). No registration = no recycling entry point.
3. **Single responsibility** (#611 replaces the old "check for same triggers first"): a new file must be describable in **one `name:` line**; if it cannot be, it should be split rather than opened. Same triggers are **no longer** a merge reason, but the total count has a ratchet (`maxWorkflows`) — raising it requires an explicit baseline edit justified by an issue.
4. **`name:` unique**, and matched **verbatim** wherever `workflow_run` references it (check-cost [6] enforces both; `workflow_run.workflows` matches the *name*, not the file name).
5. **Artifacts must set `retention-days` ≤ 7** (check-cost [1]/[2]; omitting it inherits the repo default of 90 days).
6. **Low-frequency and off-peak**: cron jobs avoid the top of the hour and stay offset from other periodic workflows (audit Mon 02:23, prune Mon 03:23 — #611 deliberately staggered them by an hour so two run records do not crowd the self-hosted pool together).
7. **Fallback-tier (③ win-ci) scripts use Windows PowerShell 5.1**: the Windows node has no pwsh; the shell wrapper template (UTF8 read-in + Invoke-Expression, bypassing both policy and encoding pitfalls at once, #372) currently has no host file in the repo — when opening a new Windows job, take it from git history (dev's `ci.yml` `defaults.run.shell`); inline scripts stay ASCII. **Linux-tier nodes do have pwsh 7** — their jobs declare `shell: pwsh` (or bash) themselves and must not inherit the 5.1 template.
8. **Probe / one-shot workflows are deleted after use**: these are the likeliest to become 0-run zombies — probe branches are also cleaned up as you go.

### Running E2E tests (#744, decided 2026-10-16)

**Rule: all E2E must run through the E2E service; running them directly on a developer machine/session
is forbidden.** The red-line entry is AGENTS.md red line 12.

**Why**: E2E launches a **real** `SideDesk.exe` — a resident AppBar window, a global LL keyboard hook,
and window Z-order interaction. Running it on a developer's live desktop pollutes that desktop
(`FullscreenYieldTests` already notes "must have no fullscreen game occupying the screen"), failure
forensics stay local with no archive and no path back to CI, and concurrent sessions kill each other's
processes / wipe each other's data (the four interference classes recorded in #707).

**How (the only path)**:

| Step | Command |
|---|---|
| ① Deploy/update the service (in-guest, admin) | `tools/provision-e2e-service.ps1` (also installs the .NET SDK and Node — the `e2e-named` tier's DeskPet skin-table cases need node to really execute the in-package script; without it they fail falsely) |
| ② Trigger (host side, tunnel + REST) | `pwsh tools/invoke-e2e-service.ps1 -Suite RequiresWindows` |
| ③ Retrieve results and forensics | The service returns JSON (counts + failure details + TRX/log paths); `GET /jobs/{id}` for late retrieval |

`-Suite` values: `All` (the whole integration tier, including `RequiresWindows`), `Service`
(zero-window tier), `Desktop` (desktop-exclusive tier), `RequiresWindows` (the 6 Wine cannot run).
The service defaults to `--repo` pointing at the guest checkout and `ci=true` (same convention as
GitHub Actions, so cases carrying their own CI guard skip explicitly instead of failing).

**Target assemblies** (request body `target`): `integration` (default,
`tests/SideDesk.IntegrationTests`) and `e2e-named` (the `*E2ETests`-named real-process cases in
`tests/SideDesk.Tests` — `ModuleApiBusE2ETests` / `DeskPetPluginE2ETests` /
`TavernAiPluginE2ETests`). For "all E2E go through the service" to be truthful it must cover both
places, not just the integration assembly.

**Boundaries (stated honestly)**:

- **CI is not bound by this rule**: `verify.yml`'s `build-test-integration` runs on a **non-desktop**
  self-hosted runner (ladder tier ②, governed by #635) and cannot pollute anyone's desktop; switching it
  to call the service would overturn tier ② and is a separate matter.
- **`tools/run-e2e.ps1` is retired along with it** (#707's local scheduling entry): E2E no longer runs
  locally, so it has no remaining execution purpose; the file stays only because `-Status` can still
  inspect scheduling-lock state. Whether to recycle it or turn it into a service client is for a later issue.
- **Unit tests are unaffected**: the non-`*E2ETests` cases in `tests/SideDesk.Tests` (pure unit tests)
  still run locally as usual via `dotnet test --filter "Category!=Integration"`.
- **The Service tier also goes through the service, at the cost of local parallelism**: the service's job
  queue is a **serial single lane** (desktop-exclusive semantics, #739), whereas #707 originally let the
  Service tier (zero-window cases) run **in parallel** across local sessions. After adopting "all E2E
  through the service", the Service tier is serialized too — a **deliberate trade-off** (a unified entry
  point and archived forensics over local parallelism), not an oversight; if parallelism becomes a
  bottleneck later, add a concurrency quota **on the service side** (splitting Service/Desktop tiers),
  rather than reopening local runs.

### Recycling (deleting) a workflow

Evidence for "no longer needed" (periodic audit + manual cross-check — either is sufficient):

- 0 runs in the last 90 days (`total_count` from `gh api repos/<repo>/actions/workflows/<id>/runs`);
- Function explicitly superseded (e.g. after #416's self-hosted migration, the old hosted chain is superseded).

Four-part cleanup: delete `.github/workflows/<name>.yml` + delete the mapping-table row + **lower** `tools/cost-baseline.json` if it ran hosted jobs (the ratchet only tightens, never rebounds) + grep the whole repo for dangling path references (check both Chinese and English `docs/`, plus audit scripts).

⚠️ **The fifth part (added after the #613 audit): deleting the file does not delete GitHub's workflow entry.** A workflow with run history never disappears just because its file is gone — `gh api /actions/workflows` (same source as `gh workflow list`) keeps listing it. Measured 2026-10-10: 22 entries listed while dev held only 11 files and main only 9 (the difference = one-shot probes + superseded old workflows).

- **Deleting an entry needs admin**: `DELETE /repos/{owner}/{repo}/actions/workflows/{id}` returns **404 for a push-permission token** — by id *and* by file name — while `GET` on the same id works fine (so it is not "not found"; the permission failure is masked as a 404). That is, **an AI session cannot do this step**; the owner must delete it in the Actions UI or supply an admin token.
- **The residue is harmless** (measured): no script in the repo enumerates the workflow list (the only two by-file-name calls are `reclaim-stale-runs.ps1`'s allowlist resolution and `dep-upgrade.ps1`'s dispatch), so leftover entries affect no audit or reclamation criterion. **Conclusion: "delete after use" for one-shot probes means deleting the file only** — chasing the entry is neither required nor possible.
- The outstanding list is recorded in #613 (three classes, each with its run-history weight) — deleting an entry **also deletes its run history**, so which history to keep is the owner's call.

**First case**: `repo-to-public.yml` (dev→public open-source mirror). A run-history check on 2026-10-07 showed 0 executions — the 09-24 push to the public branch was manual; the workflow never ran. Deleted in this batch; the `public` branch is retained (historical open-source snapshot; disposal is the owner's call).

### One step, one job (#605)

**Problem**: GitHub decides a **step's** conclusion from the exit code of the **last** action in it. When a
`run:` block bundles several independent things, a failure of any non-final one is silently masked by a
later green — the same family as `run: ./foo.ps1` having its exit code eaten by the custom shell
(#595/#596). Audit of the whole repo (every `run:` block of all six workflows, 2026-10-10):

| workflow | verdict |
|---|---|
| **verify.yml** (in ci.yml before the split) | **one real silent-green (fixed)**: `gates`'s "TS sidecar type check + unit tests + contract drift" was four commands in one step — failures of `npm ci` / `npm run check` / `npm test` were all masked by the final contract-drift green. Now four steps |
| the rest (package / reclaim / audit / prune / close-issues / notify …) | one job per step (Restore / Publish / Package / upload×3 / verdict / SDK assert / integration tests / contract drift×2 / cleanup…); `build-test`'s "build + unit tests" promised two things in its own name — now "build (Debug)" + "unit tests (--no-build)", so compile failures and test failures are attributable |
| close-issues / notify / release / issue-dedup / pr-body | **already compliant** (one concern per step) — do not "remediate" them again from memory |

**Norm**: one `run:` block = one job; a homogeneous *set* of checks (the gate scripts, the sidecar's three)
is owned by a catalog and executed + reported item by item by a script (see the previous section).
**Deliberately discarding a step's conclusion must be declared** — write `# 结论丢弃: <reason>`
(`audit.yml`'s "flywheel health audit" is that shape: the audit script's `exit 1` means "there are
findings", which is a normal state, and it is indistinguishable from a crash by exit code alone).

**Mechanism**: criterion [7] lives in `tools/check-cost.ps1` — the only gate whose scan surface covers
`.github/workflows/**`, sharing the same lexical scan as [1]/[5]/[6] ([7a] a non-final command with no
exit-code check → ERROR; [7b] a trailing `exit 0` discarding the conclusion without an exemption marker →
ERROR). **Boundary**: "which line is a command" is decided by a first-token whitelist plus exclusions for
assignments / control flow / cmdlets — not a PowerShell parser; measured **zero false positives** on the
current tree (better narrow than wide: false positives force people to write exemptions, and once
exemptions pile up the criterion is dead).
## Dependency upgrade ring (#426)

Dependabot does three jobs whose substitutability differs; the conclusion is to **complement, not replace**:

| Duty | Owner | Why |
|---|---|---|
| Security alerts / automatic security fixes | **Dependabot alerts** (repo Settings → Code security) | parser and vulnerability DB are maintained by GitHub and free for private repos; a self-built chain would have to wire OSV to be equivalent |
| GitHub Actions version-update PRs | **Dependabot** (the `github-actions` entry in `.github/dependabot.yml`) | the self-built chain covers only nuget/npm — zero overlap |
| nuget / npm version-update PRs | **self-built chain** (`dep-upgrade.yml`'s `deps` job → `tools/dep-upgrade.ps1`) | Dependabot's weakest spot: it only bumps the version number and leaves breaking changes to the reader |

Mechanism notes:

- **One rolling PR, not a weekly batch of PRs**: the branch is fixed at `chore/dep-upgrade`; every run re-detects from the latest dev and overwrites with `--force-with-lease` only when the content changed. Branch count and review queue therefore do not grow week over week.
- **Coverage matches the previous config entry by entry**: nuget still covers `src/SideDesk` / `plugins/SystemCleaner` / `tests/SideDesk.Tests`; the npm side (`gateway`) is newly added here (Dependabot never covered it). The three nuget entries in `dependabot.yml` now set `open-pull-requests-limit: 0` so the same job never opens two PRs.
- **Incomplete detection produces no PR** (not "best effort"): `dotnet list package --outdated` **returns valid JSON with exit code 0 even when restore fails**, carrying `problems[].level=error`. Reading `topLevelPackages` directly turns "detection failed" into "nothing to update". The script reads `problems` explicitly and aborts naming the affected projects — a partial list is more dangerous than no list, because it reads as "that's all there was".
- **Two external prerequisites** (neither self-evident to the script, hence documented):
  - `DEP_PR_TOKEN` (optional; fine-grained PAT with contents + pull-requests write). Without it the PR is created with `GITHUB_TOKEN`, and **events caused by `GITHUB_TOKEN` do not start new workflow runs** — the PR would carry no checks at all, which the pre-merge condition forbids. The fallback is to immediately dispatch the **verification chain** (`verify.yml` + `package.yml`) (`workflow_dispatch` is exempt from that limitation) so checks land on the same commit; the PR body states this. With the token, CI triggers normally.
  - `DEP_AI_API_KEY` (optional; with the `DEP_AI_BASE_URL` / `DEP_AI_MODEL` vars). Missing it **is not a failure**: the body degrades to a version-delta table plus per-package changelog links, and says so explicitly — "not generated" is never disguised as "no breaking changes".
- **Effective from**: `schedule` only runs the workflow file on the default branch, so this job starts running periodically only after dev→main promotion. Until then run it manually: `gh workflow run dep-upgrade.yml --ref dev`.
- **Criteria self-check**: version comparison (the `1.9 < 1.10` trap that string comparison gets backwards), category classification, `dotnet`/`npm` output parsing, csproj rewriting and the model-degradation path are each falsified by `tools/dep-upgrade.ps1 -SelfTest`, which runs in verify.yml's `gates` job (same practice as `check-cost.ps1` / `close-issues-on-dev-merge.ps1`).

## GitHub resource lifecycle (audit-flywheel.ps1 group B, completed 2026-09-20)

| What is checked | What it finds | Threshold |
|---|---|
| open issue without milestone/label | immediate |
| milestone completed without a retrospective issue | immediate |
| stale PR (review-queue backlog signal) | open >14 days without updates |
| merged-but-not-deleted branches / orphan branches with no attached PR | immediate |
| broken flywheel: open issue with no PR referencing it (zombie candidate) | >7 days |
| label usage: has labels but not exactly one priority (zero or several) | immediate |
| milestone usage: more than one batch / more than one pool / a name matching neither form | immediate |
| review usage: non-Draft PR open >3 days with zero reviews / rejected without rework on the original branch | immediate |
| PR body structure: a non-Draft PR missing a template section (linked issue / change note / self-check list) | immediate |
| incomplete PR classification: type not exactly one / priority not exactly one / no milestone (mirrors the issue-side milestone and label criteria, #612); **includes Drafts** — a draft does not exempt classification | immediate |
| an open **non-Draft** PR with zero check-runs on its head SHA — the "silent blank" of merge precondition ③ (the paths-ignore branch was ended by change-scan #590; stacked-base / conflict-state zero records are made visible by this check, #626) | immediate |

⚠️ **This table deliberately carries no check-item numbers**: the `# B<N>` markers inside the script are
implementation identifiers of `tools/audit-flywheel.ps1` and are not restated in the docs — restating them
creates a second copy that drifts as checks are added or removed (#702 measured 6 drifted groups; same
illness as #683). To locate a check by number, the script's comments are authoritative; the docs only
answer "what is checked, at what threshold". A `tools/check-rules.ps1` criterion pins this convention.

⚠️ Precondition: scheduled workflows only run on the **default branch** — while dev hasn't been merged into main, the cron doesn't fire
(measured in #697: zero automatic audit runs during that phase; the branch-lifecycle check never flagged the closed-unmerged orphan branches). Two remedies:
audit.yml now also triggers on `push: branches: [dev]` (every merge into dev runs one audit, since #697); and while dev stays unpromoted you can still
trigger it manually: `gh workflow run audit.yml --ref dev` (or locally `powershell -File tools/audit-flywheel.ps1`).

**And the "trigger it manually" remedy is dead for some files (#714, measured):** `workflow_run` likewise requires the file on the default branch;
worse, **a workflow that has never existed on the default branch never gets registered by GitHub** — it is absent from `gh workflow list`, and
`gh workflow run <file> --ref dev` returns 404. `prune.yml`/`reclaim.yml` are exactly in that state: zero runs, unreachable (they landed only on dev
after the #611 split, while main still holds the pre-split workflow set).
The audit tool itself must be injection-tested (two past silent failures: a wrong gh field name; inverted jq parentheses swallowing stderr).

## Green-light reclamation: immediate recycling of a PR's failed runs (#574)

Periodic reclamation (prune.yml) clears by "created > 14 days ago, always keeping the last 30 runs",
which is far too slow for **failed** runs: once a PR turns green, its earlier failed runs have no
consumer left — their conclusion is superseded by the green run and their logs have lost their
diagnostic value — yet they keep occupying the 500 MB shared storage quota of a private GitHub Free
repo. Measured 2026-10-10: **735 `failure` runs** and 140 `cancelled` runs, most of them on branches
that later went green.

**Mechanism**: the `reclaim` job in `.github/workflows/reclaim.yml` → `tools/reclaim-stale-runs.ps1`.
No extra trigger is needed — **"the whole verification chain is green" is itself the moment at which the
earlier failures became worthless** (a PR's green run maps one-to-one onto its old failed runs; neither a
file-based nor a timer-based trigger can be that precise).

Triggering (changed by the #611 file split): it used to be `needs: [build, build-test, gates]` all
success, but `needs` **cannot cross workflows** — so it now listens with `workflow_run` on both
verification-chain workflows (`workflows: [验证, 打包]`, matched by **name**) and wakes on **either**
completion; the job then checks whether both workflows' latest runs for that `head_sha` are `success` —
**whichever triggered last** sees both green and acts, the earlier one skips. Order does not matter.
⚠️ Hence reclaim.yml's `workflows:` must match the referenced workflows' `name:` verbatim; renaming them
fails **silently** (criterion [6] in check-cost exists precisely to catch that).

Criteria (**all** must hold before anything is deleted; they live in the script, each one asserted by
`-SelfTest`):

| Criterion | Excluded by it | Why |
|---|---|---|
| run id ≠ this run | the green run itself | it is what makes the mechanism valid |
| `workflow_id` ∈ the **verification-chain allowlist** (`-WorkflowFile verify.yml,package.yml`) | runs of workflows outside the allowlist | stay inside the verification chain (e.g. weekly's recycling run, a release run). Before #611 this was "= this run's workflow" — after the split reclaim **itself** lives in reclaim.yml, so without an explicit allowlist it would degrade into "delete only my own runs" (i.e. do nothing) or "trespass into others" |
| conclusion is a failure kind (`failure` / `cancelled` / `timed_out` / `startup_failure`) | `success` / `neutral` / `skipped` / unfinished | **green runs are the basis for merging and auditing; this mechanism must never launder anything** — the evidence chain behind a red-then-merged PR must not be erased (`cancelled` comes from `cancel-in-progress` supersession and is equally worthless for diagnosis) |
| `created_at` earlier than this run | newer runs | they may be under re-run or manual investigation |
| `pull_requests` contains this PR number | another PR's runs when a branch name is reused | deleting a run is irreversible — when in doubt, do not delete |

**Boundaries (stated honestly)**: only failed runs are deleted, `success` runs are always kept;
events other than `pull_request` (push to dev/main, schedule) do not trigger it; a failed reclamation
never turns the PR red — job-level `continue-on-error`, since reclamation is a supporting actor, and
losing one reclamation to a node's egress flakiness is fine (the next green run will come), but it must
never dirty the fact that "the PR is green"; after a PR closes, GitHub may clear a run's PR association
field — such runs are **skipped**, leaving them to periodic reclamation. In this repo artifacts are
produced only on dev/main (package.yml's upload step is ref-gated), so PR runs carry no artifacts and what
this mechanism reclaims is mostly **logs**.

**Local usage** (read this before touching the criteria):

```powershell
powershell -ExecutionPolicy Bypass -File tools/reclaim-stale-runs.ps1 -SelfTest   # criteria self-test (one case per exclusion reason)
powershell -ExecutionPolicy Bypass -File tools/reclaim-stale-runs.ps1 -PullNumber <N> -CurrentRunId <run id> -DryRun   # dry run, deletes nothing
```

## Per-gate check reporting on the PR (#603)

**Problem**: the ten script gates used to run serially inside **a single step** of the `gates` job in
the gate job, so a PR's Checks list held just one entry — `gates`. When a gate went red you could not tell
**which one** from the list; you had to open the job log and read the `::group::` sections. The atomic
information of ten gates was swallowed by one step's aggregate conclusion, and the gate count only ever
grows (eight → ten → …). Three costs: (1) humans dig through logs; (2) auto-fix / audits get the same
coarse granularity and cannot attribute per gate; (3) historical reds cannot be trended by gate.

**Mechanism**: `tools/run-gates.ps1` owns all three concerns — catalog, execution, reporting:

- **Catalog**: `$GateCatalog` inside the script is the **single source** for the gate list (counts live with it; prose no longer repeats them — #683 lesson; the workflow no
  longer hardcodes script paths). Adding a gate = one line in the catalog; `-SelfTest` asserts every
  listed script actually exists, so a rename that misses the catalog turns red.
- **Execution**: serial, `::group::` sections, exit code explicitly zeroed before each gate — identical
  semantics to the inline step it replaced, only moved from the workflow into a script.
- **Reporting**: each gate's conclusion is published through the Checks API
  (`POST /repos/{owner}/{repo}/check-runs`) as its own check run named `门禁/<short name>`, attached to
  `github.sha` (on `pull_request` events that is the merge commit — the same commit native job checks
  attach to, so they sit side by side in one PR Checks list), with the gate's output tail in
  `output.summary`. `gh pr checks` can therefore attribute per gate, and a red one is visible at a glance.

**Three boundaries** (stated honestly, not exaggerated):

1. **Reporting is a supporting actor**: a failed report only emits `::warning::` — it never turns a green
   gate red, nor masks a red gate. The script's exit code is decided **solely** by the gates themselves.
   The first failed report trips a circuit breaker (the remaining gates are not attempted, avoiding
   9×6s of dead waiting and 9 identical warnings). `-SelfTest` covers the conclusion mapping, the
   reporting precondition and the output-capture surface.
2. **The summary is a digest, not evidence**: it collects the tail of what the gate wrote through
   PowerShell's information stream 6 (`Write-Host`) and truncates it. Output written straight to
   `[Console]::WriteLine` bypasses the PowerShell streams and does **not** reach the summary (it is still
   in the log). The job log is the authority; its retention is governed by `check-cost`.
3. **Least privilege + token shape**: `checks: write` is granted only at the `gates` job level (job-level
   `permissions` **replaces** rather than adds, so `contents: read` / `pull-requests: read` must be
   restated). Check runs can only be created by a GitHub App token — a user PAT gets
   `403 You must authenticate via a GitHub App.` — hence reporting uses `${{ github.token }}`; a bare
   local run (no `GH_TOKEN`) skips reporting, so it can never post stray checks.

**Local usage**:

```powershell
powershell -ExecutionPolicy Bypass -File tools/run-gates.ps1           # run all gates (no token = no reporting)
powershell -ExecutionPolicy Bypass -File tools/run-gates.ps1 -SelfTest # criteria self-test
```

> Side note (same root cause as #596): under CI's custom shell template, `run: ./foo.ps1` does **not**
> propagate the script's exit code — measured `rc=0`, the same shape as #596's `dotnet` case — so the
> steps that call this script are written as `& ./tools/run-gates.ps1` followed by
> `exit $LASTEXITCODE`. The template-level fix belongs to #596; this PR simply does not step on the trap.

## Issue close-loop & recycling (`fixes #N` under the dev flow, #109)

**The problem**: GitHub's `fixes/closes/resolves #N` only closes the issue when the commit lands on the **default branch (main)**,
while this repo's day-to-day merges go to `dev` — the keywords were all no-ops. Measured (2026-09-22): one round merged 16 PRs
referencing 12 issues; automatic closes: **0**. The cost was "close everything by hand every time", and manual closes leave no trace,
so an **invisible backlog** accumulated: work long since in dev while issues stayed open (#185/#187/#188/#189 found on 2026-10-01 were of this kind).

**The mechanism**: `.github/workflows/issue-close-on-dev-merge.yml` → `tools/close-issues-on-dev-merge.ps1`.
The moment a PR merges into dev, the close keywords from the PR body + all commit messages are extracted; any still-open issue
gets a comment (naming the PR and merge commit) and is closed.

- **Same criteria as `check-pr.ps1` [3]/[4]**: the set the gate lets through is the set that auto-closes — it honors
  `fixes/closes/resolves #N`, not 「关联 #N」 ("related to" is a reference, not a fix promise).
- **Single exception**: a PR that closes without merging (abandoned) closes no issues — **closing ≠ merging**.
- **The criteria live in exactly one place**: the script's `-SelfTest` (10 fixed cases, offline) runs on every gates job in verify.yml.
  This regex is of the "silently broken" kind — a missing character looks exactly like "nothing to close today".

### Four states: where does the backlog actually live

| State | Meaning | Where to look |
|---|---|---|
| Issue open, work merged into dev | **Backlog state**: auto close-loop didn't fire (or a historical miss) | The issue close-loop reconciliation check lists them; verify then close |
| Issue closed, work only in dev | Normal: the fix is accepted in dev, rides the dev→main promotion to release | Milestone + dev→main promotion PR body |
| Issue closed, in main/released | Fully closed | Release records |
| Issue open, nowhere in code | True TODO: unimplemented, or deferred (unlock condition must be stated) | Milestone |

"Merged into dev, not yet released" is the **normal** state in this repo, not backlog — it only becomes a risk
when dev lingers without promotion to main (users don't get the fix). That measure is dev-lag-behind-main, not issue open/closed.

### Recycling rules (the other half of the same thing: branches & worktrees)

- **Branches**: delete on merge (remote `git push origin --delete` + local `git branch -d`). Deleting merged branches is zero-risk — the commits are already in dev. The merge path now has **two** automatic deletions (reclaim.yml's auto-merge passes `--delete-branch`, manual merges use the same command); if merged-but-not-deleted branches still appear, something bypassed auto-deletion and the audit will name them. ⚠️ **Repo-level `delete_branch_on_merge` was turned off on 2026-10-23** (it was `true`): it cannot tell a work branch from a long-lived one, so merging a promotion PR (`base=main / head=dev`) would **delete dev** and silently re-target every open PR onto main (the #757 hazard chain, which fired once on 2026-10-18 and had to be recovered by hand). The two remaining paths both act only on the head branch of the merge at hand, so turning the repo-level switch off does not affect routine recycling.
- **Branches of "closed but unmerged" PRs** (stacked carrier served its purpose / approach abandoned): none of the three above cover these (#697). The branch-lifecycle check lists them as "no open PR attached"; verify each branch's PR and issue state one by one — superseded or abandoned means delete, still pending means re-attach a PR. The criterion is **PR state + whether the content landed elsewhere**, not "is it merged locally".
- **Worktrees**: entries in `git worktree list` pointing at merged branches get `git worktree remove` (prune registrations first); confirm no uncommitted content before deleting the directory.
- **Orphan branches** (no PR records at all): same branch-lifecycle treatment; delete only after confirming abandonment.
- **Exception — `origin/public` is kept for now**: it was the mirror target of the now-recycled `repo-to-public.yml` (0 runs, deleted in #418) and holds a historical open-source snapshot; disposal is the owner's call (see the workflow lifecycle section).

### Audit backstop

The auto close-loop can **fail silently** — token permissions, a disabled workflow, a script error. The issue close-loop reconciliation check runs weekly: the last 30 PRs
merged into dev × their close keywords × current issue state; "declared closed but still open" is a finding.
(Lesson: a close-loop is an asynchronous action, and asynchronous actions need reconciliation — otherwise failure is indistinguishable from "nothing happened".)

### When you should **not** write a close keyword

The auto close-loop honors keywords, not completeness — writing `fixes #N` in the body equals promising to close that issue. So:

- **Roadmap / multi-phase issues**: when only one phase is done, write 「关联 #N」 ("related to #N"), not `fixes #N`. Otherwise the mechanism closes
  an unfinished issue, replacing one distortion with another.
- **「关联 #N」 means "reference, no promise to close"** — this repo follows the GitHub convention: only `fixes/closes/resolves` count as promises
  (`check-pr.ps1` [3]/[4] and the auto close-loop share this rule).
- **When quoting someone else's close keyword, never let the keyword sit next to the number** (#609): retrospective and planning bodies
  naturally cite historical commits or other PRs ("that commit says it closed #X, but it never did"), while the close-loop regex
  `(?i)(?:fixes|closes|resolves)\s+#(\d+)` scans the **whole body and every commit message** and **cannot tell a promise from a quotation**
  — one line like "`abc1234` (fixes #439)" is enough to close #439 the moment this PR lands. Two safe forms: **drop the keyword**
  ("its commit message says it closed #439 and #440") or **separate the keyword from the number**.
  **This is discipline, not a gate**: promise-versus-quotation is a semantic judgement no machine check can make; the mechanism's only
  option is to surface the list of issues about to be closed before the merge (#609's optional follow-up). **The more conscientious the
  body, the likelier it trips** — retrospectives and plans are exactly what love citing historical keywords.

Measured (2026-10-01): among dev-merged PRs, #136 was declared closed by PR #137 and #163 by PR #171,
both with unfinished acceptance items — that is the cost of "using a keyword as a reference". Note the issue close-loop reconciliation check only reports "declared but still open";
it does **not** report "declared but incomplete": the latter can only be caught at review against acceptance criteria — no mechanism covers it.

Measured (2026-10-10, while back-filling PR bodies per #606): PR #599's original body contained two quotations (the commit messages of
`da7a452` and of `7b78595` each declaring issues closed), which under the current regex would have **closed three issues it never fixed**
the moment it landed — it has been rewritten into the non-adjacent form; #601 (a planning PR) had tripped the same shape earlier and
worked around it by hand. Both were found **by a human reading** — the conventions said nothing about it. That gap is what this rule (#609) fills.

## Milestone-completion retrospective (flywheel auto-upgrade — batch level)

When all issues in a milestone are closed (`open_issues == 0`), a **retrospective issue must be created**:

```markdown
### Retrospective: <milestone name>

1. Which operations in this batch relied on human memory? (should be promoted to CI gates)
2. Which rules were written down but not followed? (need a CI check or a process change)
3. What new classes of problem appeared? (need a new mapping rule?)
4. What should the next batch improve? (create improvement issues)
```

Automation: the periodic audit (audit.yml) detects completed milestones without a retrospective issue → creates one automatically.

### Periodic audit coverage (audit.yml → audit-flywheel.ps1, Mondays 02:23 UTC; gaps auto-filed as P2 issues)

- Disk consistency (reusing the registry / i18n gates) + GitHub content health (issue milestones & labels, milestone retrospectives, PR age, Environments)
- **PR red-light detection**: an open PR with failed/incomplete checks → finding ([FLY-6] lesson: #53/#55 red for 9 hours unnoticed — all gates were fine; what broke was the "red light → attention" signal chain)
- **Test-command consistency**: AGENTS.md ↔ `/test` skill dotnet test filter parameters (drift once let integration tests run on the desktop undeclared)
- **Issue close-loop reconciliation check**: `fixes #N` declared by the last 30 dev-merged PRs whose issues are still open → finding (silent close-loop failure or historical miss)
- **AI-collaboration-disclosure check**: open issues created on or after the rule's effective date (2026-10-09) that miss the model / AI-tool fields → finding (without them a gap cannot be attributed to a tool)
- **session-consumption-disclosure check**: a PR body that carries a session consumption disclosure but misses the cached / uncached / output fields → finding (field face only; the numbers themselves cannot be checked — CI has no session transcript, and the check does not pretend otherwise, see conventions.md)
- **E2E smoke (CI environments only)**: explicitly runs `Category=Integration` against suite rot — "explicit run" rots without a periodic execution point; after #32 (test-mode + CI hookup) landed, regular CI took over

## Issue templates & label system (#582, 2026-10-10)

The issue is the flywheel's entry point, and that entry had no mechanism guarding it: templates merely
"sat there" (however the body was written, nothing went red), labels had no source of truth (changing
them meant clicking the UI), and "`deferred` must state the unlock condition" was just a sentence in a doc.

### Templates and "you must pick a template"

| Template | Type label | Required sections (frontmatter `required`) |
|---|---|---|
| `bug` | 要解决的问题 / 复现步骤 / 期望行为 / 实际行为 / 环境 / AI 协作声明 |
| Feature request `feature.md` | `enhancement` | 要解决的问题 / 方案设想 / 验收标准 / AI 协作声明 |
| Refactor & structural improvement `refactor.md` | `refactor` | 要解决的问题 / 重构范围 / 行为不变的证据 / AI 协作声明 |
| Doc & rule gap `doc-gap.md` | `documentation` | 缺口在哪 / 影响 / 修正方案 / AI 协作声明 |

Two creation paths, two enforcement mechanisms — without the second one there is no enforcement at all:

| Path | Mechanism | Force |
|---|---|---|
| Web (new issue page) | `blank_issues_enabled: false` in `.github/ISSUE_TEMPLATE/config.yml` | Only templates are offered; no template, no issue |
| API/CLI (`gh issue create --body` — **the main path for AI sessions**) | `issue-guard` job in `close-issues.yml` → `tools/check-issue-template.ps1` | Body matches no template → `needs-template` label + a comment naming the missing sections + **red run**; label removed automatically once fixed |

Why the second mechanism is mandatory: gh's `--template` and `--body`/`--body-file` are **mutually
exclusive** (create.go: `--template is not supported when using --body or --body-file`), and nearly
every issue here is created by an AI session via `--body` — the template picker was never reached.
Issue forms were deliberately **not** used either: their required-field validation exists only at Web
submit time, equally unreachable from the CLI, while the guard's "all sections present + substantive"
check can be stricter than a form.

Three criteria:

1. The body contains **all required sections of one template** (heading text containment, any level:
   `## 复现步骤` equals `### 复现步骤`);
2. every required section has **substantive content** — a full-line placeholder `（…）`, an empty
   checkbox `- [ ]`, an empty ordinal `1.`, a line ending in a colon with no value (`- 版本：`), and
   template-shipped HTML comments all count as unfilled ("heading still there, everything under it
   hollow" is the most common bypass);
3. once a template matches, type labels should be complete (auto-added when none exists — the
   `gh --body` path carries no labels; a conflicting type label triggers a comment).

- **One source of judgement**: the required sections live in template frontmatter and the guard reads
  the templates themselves — add a section to a template and the criteria follow.
- **Self-test in CI**: `tools/check-issue-template.ps1 -SelfTest` (7 body cases + template inventory +
  best-match selection) runs in verify.yml's gates job. A broken criterion looks exactly like "no
  non-compliant issue today", identical to genuine compliance.
- **Exemptions**: bot authors (`*[bot]` — automation-created issues have their own structure); issues
  created before the rule's effective date (2026-10-10) are not retroactively judged (same discipline
  as the AI-collaboration-disclosure check ("AI 协作声明"), so one backfill run doesn't flag every historical issue).
- **Check before creating**: `pwsh tools/check-issue-template.ps1 -BodyFile <draft.md>` (judges only,
  writes nothing, no network).
- **Don't count on `gh issue create --template`**: it is mutually exclusive with `--body` (see above).
- ⚠️ **When it takes effect**: GitHub reads the workflow file for `issues` events from the **default
  branch (main)** (`schedule` events too; only `push`/`pull_request` use the branch's own file). So
  this check — and the weekly label sync — only start running automatically once the change is
  promoted dev→main. Until then, run it by hand:
  `gh workflow run close-issues.yml --ref dev -f issue_number=<N>` (or directly
  `pwsh tools/check-issue-template.ps1 -IssueNumber <N>`), `pwsh tools/sync-labels.ps1 -Apply`.

### Label system

**The single source of truth is `.github/labels.json`** (groups / names / colors / descriptions /
origins). Change a label by **editing the file**, never by clicking the UI — a label created in the UI
is an orphan nothing recognizes.

| Group | Labels | Rule |
|---|---|---|
| Type | `bug` / `enhancement` / `refactor` / `documentation` | **Exactly one** per issue; carried by the template, auto-added by the guard when missing |
| Priority | `P0` critical / `P1` important / `P2` improvement / `P3` low | **Exactly one** per issue, set at creation; the guard comments when missing |
| State | `deferred` (must state the unlock condition) / `needs-template` (machine-added) | `deferred` without an unlock condition → guard comments; `needs-template` is removed once the template is filled |
| Origin | `dependencies` | Dependency-update PRs from Dependabot and its replacement flow |
| GitHub defaults | `duplicate` / `invalid` / `wontfix` / `question` / `good first issue` / `help wanted` | **Not used** by this repo's flow; kept as registered placeholders (so drift reports don't call them "extra" every time) |

Mechanisms:

- **Sync & reconcile**: `tools/sync-labels.ps1 -Check` (drift — in the manifest but not in the repo /
  color or description drift / in the repo but not the manifest — all three are ERRORs) and `-Apply`
  (idempotent convergence via `gh label create --force`). **Labels absent from the manifest are never
  deleted automatically** — deleting a label removes it from every issue/PR and is irreversible, so
  that decision is a human's.
- **Two consumers**: the `labels` job in `weekly.yml` runs `-Check` → `-Apply` weekly; **the label-drift check** in
  `audit-flywheel.ps1` reports only the "label outside the manifest" class (the one auto-convergence
  cannot fix). That check asks sync-labels for `-Json` instead of re-implementing the comparison — **criteria
  drift always starts with a second implementation**.
- **Cross-check against dependabot.yml**: every label referenced by `labels: [...]` there must be
  registered in the manifest. This targets the real drift present when the system was built: the
  `dependencies` label referenced in three places **did not exist** (15 labels in the repo, 2026-10-10),
  so dependency PRs carried no label at all — and "no label" checks only looked at issues, **never at PRs**.
- **Self-test in CI**: `tools/sync-labels.ps1 -SelfTest` (manifest invariants + 6 bad-manifest cases +
  comparison function + dependabot cross-check, offline) runs in verify.yml's gates job.

## Issue reply & checklist conventions (reply-side checklist, #682, 2026-10-14)

The intake side has the template guard (#582); the reply side had nothing: what to check and how to
write when replying to or triaging an issue lived only in session habits. Handling #680/#681 hit four
pitfalls — replies with conclusions but no evidence chain (hard for the requester to act on), quoting
the docs after reading only half a section and mis-reporting an **already-documented interim state**
as a fresh gap (a grep truncation skipped the ⚠️ "effective timing" note), skipping the duplication
check (overlap with #657 went unmentioned), and skipping the label and single-responsibility checks.
This section writes the checklist down. Same discipline as "GitHub usage conventions": **separate
what is machine-judgeable from what is not** — never pretend a semantic judgement is enforced.

### Five checks before replying (③④⑤ apply to filing issues too)

| # | What to check | Source of criteria | Machine-judgeable? |
|---|---|---|---|
| ① | **Template & substance**: which sections are missing; does each have real content | `tools/check-issue-template.ps1` (offline `-BodyFile` judge-only; before the guard goes live, backfill with `-IssueNumber`, see the ⚠️ "effective timing" note above) | ✅ yes |
| ② | **Labels**: exactly one type + one priority; if missing, **remind the requester to add** (priority is their call — repliers do not set it); `needs-template` is machine-owned, **humans must not touch it** | "Label system" / "Label usage conventions" above; issue-guard nits remind about missing priority | ✅ partial (type & `needs-template` are machine-handled; priority via reminder) |
| ③ | **Duplication**: compare against open/closed issues, PRs, and ADRs; tabulate the nearest matches with an explicit **done / not-yet-done** boundary; when the same disease recurs, cite the earlier issue before filing a new one | `docs/issue-dedup.md` (vector-similarity hints) + manual search | ⚠️ semantics no — dedup only gives similarity; "duplicate vs. related" is a review judgement |
| ④ | **Single responsibility**: one issue = one concern; when acceptance criteria or change surfaces differ, **split the issue or stage it** (the #657 batch 1/2/3 pattern) | "PR splitting guidance" below (one PR = one issue or a small batch of closely related ones) | ⚠️ no (same boundary check-cost [6] states for "single responsibility": granularity is a review judgement) |
| ⑤ | **Quote the docs without drift**: before concluding from a rule, **read the whole section** (including ⚠️ notes / effective-timing / fallback notes) — a truncated grep is not a reading; when docs and reality disagree, follow "Fix methodology": first ask why no mechanism caught it, fix the mechanism, then fix the content | "Fix methodology" above | ⚠️ no |

### How to write the reply (evidence-chain format)

- **Conclusion first, evidence attached**: verbatim machine output (command + raw output block),
  criteria-by-criteria mapping (which file, which section), clickable file links (full blob URLs —
  a bare path for the reader to hunt down is no evidence);
- **Give an action path**: what is missing, what to fill in, how to re-verify (copy-pasteable commands);
- **When a mechanism is not firing, state the root cause and the fallback command**: never leave just
  a conclusion or "contact the maintainer";
- **List open questions separately**: ambiguous referents, dead attachments, internal tension in the
  proposal ("upgrade / merge / keep the old way" mixed together) go in a distinct "to clarify" list,
  not mixed into the check results.

### Landing surface

- `tools/rules.json` entry `issue-reply-checklist`: empty enforcement + humanReason (reply semantic
  quality is not machine-judgeable; the mechanized parts are covered by `check-issue-template` /
  issue-guard nits / `issue-dedup.yml` respectively); the same change also registers
  `check-issue-template.ps1`, which was missing from the registry (visible via check-rules [4/5]).

## GitHub usage conventions (labels / milestones / reviews / merge methods, #606, 2026-10-10)

Every judgement about an issue or a PR rides on some GitHub mechanism, yet these were only sparsely
recorded: labels were a 4-row table, milestones a single sentence ("group by acceptance batch"), and
reviews had no convention at all beyond the word "request a reviewer" in the flywheel diagram. This
section settles all four, and separates **what is machine-checkable from what is not** — a convention
that looks enforced but isn't is worse than no convention.

### Label usage

**Issues *and* PRs are classified**: every issue and every PR carries **exactly one type label + exactly one
priority label** (#612). A PR normally **inherits the type and priority of the issue it serves** — it is that
issue's vehicle, so the two classifications should agree; a pure planning/inventory PR with no single linked
issue is judged on its own content.

**The only thing the PR side does not introduce is a "review label"**: review state is expressed by GitHub's
native review states (Approve / Request changes / Comment); stacking a `needs-review`-style label on top would
create a second source of truth for the same fact.

| Group | Labels | Who applies, when | Scope & usage |
|---|---|---|---|
| Type | `bug` / `enhancement` / `refactor` / `documentation` | templates carry it (Web) — issue-guard (the template-guard job landing with #582) adds it if missing; on PRs a human/session applies it from the linked issue | **Exactly one** each on issues **and PRs**; it answers "which kind of gap is this" and picks the acceptance shape of that template |
| Priority | `P0` / `P1` / `P2` / `P3` | set when the issue is created / the PR is opened | **Exactly one** each on issues **and PRs**: P0 immediate (blocks use / loses data), P1 must-fix this batch, P2 schedulable, P3 when idle; when unsure pick P2 |
| State | `deferred` | a human | **Issues only.** Explicitly deferred; the body **must state the unlock condition**; remove the label once unlocked. It **coexists** with a priority — deferred does not mean "no priority" |
| State | `needs-template` | issue-guard (machine) | **Issues only.** Auto-applied when the body matches no template, auto-removed once filled in. **Do not touch it by hand** — removing it manually hides a real template gap |
| Source | `dependencies` | Dependabot / dependency-upgrade flow | **PRs only** (dependency-upgrade PRs). It is a *source*, not a *classification* — it does **not** replace type and priority |
| GitHub defaults | `duplicate` / `invalid` / `wontfix` / `question` / `good first issue` / `help wanted` | — | **Unused** in this repo, kept as placeholders (registered in the manifest so reconciliation doesn't report them as "extra"). `good first issue` / `help wanted` are deliberate: this repo does not recruit outside contributors |

Five usage rules:

1. **Manifest and usage are separate concerns**: the **existence** of labels (name/colour/description/source)
   has a single source of truth in `.github/labels.json` (landed by #582, with the sync & reconciliation
   script in the gates) — **change labels by editing the file, not by clicking in the UI**. This section
   governs **usage**: when a given label should and should not be applied.
2. **Priority: not one too many, not one too few**: two priorities is not "more important", it is a state
   nobody can resolve; no priority means scheduling treats the issue as non-existent — **the PR queue feels
   this most**: with no priority, a dozen in-flight PRs cannot be ordered.
3. **Changing a label must be justifiable**: labels are the second classification signal next to the diff —
   they pre-filter for the reviewer, so changing one changes a judgement.
4. **A missing PR classification is as bad as a wrong one**: a PR is classified the moment it is opened
   (`gh pr create` does not label it for you) — don't defer it to "later"; unclassified, it is a black box in
   the queue and on the batch board (#612).
5. **Draft does not exempt classification**: **"start as a Draft" exempts review and body structure, not
   classification** — Draft means "not finished yet, not in formal review", which is a different question
   from "where does this work sit in the queue". Classification (type + priority + assignment) is due at the
   moment of `gh pr create`; one opened with `--draft` is no different. **Where it actually recurred**: after
   #612 backfilled classification onto 13 open PRs, a newly opened PR slipped through again
   (measured 2026-10-10: #619 opened with zero labels and no milestone — and it was a Draft). The gap was not
   "not knowing classification is required" but "assuming a draft may run an IOU on it".

**How to pick the type label** (`documentation`'s description includes "a missing CI check", which overlaps
`bug` — the rule comes first, the judgement second): **a reproducible wrong behaviour → `bug`** (even when
the root cause is exactly a missing gate); **only a missing check / missing registration / missing doc with
no wrong behaviour today → `documentation`**; structural improvement with unchanged external behaviour →
`refactor`; new capability or experience improvement → `enhancement`. **Existing type labels are not
retro-changed by this clarification** — changing a label changes a judgement and needs a reason (rule 3).

**Effective date and back-filling**: this section's criteria take effect 2026-10-10; on that day every open
issue was **back-filled in one pass** (type + priority + batch assignment judged one by one — 25 issues on
2026-10-10), and on the same day the 13 open PRs were back-filled the same way (type + priority + assignment,
each judged by "inherit the linked issue's classification", see #612). Everything created afterwards follows
the conventions. This does not contradict the AI-collaboration-disclosure check's "no retroactive enforcement" for the AI collaboration
disclosure: that one cannot be back-filled (the producing model is not recoverable, and inventing it would
trade a red light for distortion), while this one can (classification is a judgement you can make right now).

**Machine-checkable**: audit's label-completeness check reports "issue with no labels at all", **the label-usage check** reports "**issue has labels but
not exactly one priority**", **the PR-classification check** reports "**incomplete PR classification**" (type not exactly one /
priority not exactly one / no milestone) — symmetric across issues and PRs; type-label/template consistency is
handled at the event layer by issue-guard.
**Not checkable**: whether a priority is right, whether a `deferred` unlock condition is substantive,
whether the type label was chosen well — those are judgements, covered by review.

### Milestone usage

**One milestone = one acceptance batch = one owner acceptance** (this repo's semantics — not a
"version-number container"). Milestones come in two kinds, distinguished by name prefix — a batch is
scheduling, a pool is classification:

| Kind | Naming | Open count | What it holds |
|---|---|---|---|
| `v<version> <topic>` (e.g. `v1.2 飞轮加固`) | **exactly one** |
| Pool | `backlog <description>` (e.g. `backlog 待排期`) | **at most one** | Real backlog items outside the batch — multi-phase umbrellas, legacy awaiting a decision. It means "**classified but not scheduled**", not a dumping ground; several pools just hide "unclassified" somewhere else |

| Stage | Rule |
|---|---|
| Creation | Created when the batch starts; **an issue / a PR is classified at that moment** (into the current batch, or into the pool) — deciding later means nobody knows the batch boundary. **PRs are grouped into milestones too** (#612): grouping issues only hides "which ones are still in flight" from the batch board |
| Completion | When every issue in a **batch** is closed (`open_issues == 0`) it is complete → create a **retrospective issue** (see "Milestone-completion retrospective") → close the milestone. **A pool has no "completion" event**, hence no retrospective (the milestone-completion retrospective check already excludes that prefix) |
| Relation to releases | A milestone is not a release batch: its issues close in `dev` first and only reach users via the `dev→main` promotion — a completed milestone ≠ users have it (see the four states in "Issue close-loop & recycling") |
| Stalling | A completed batch milestone whose work lingers in dev = accepted fix users cannot get; push the promotion instead of opening a new batch |

**Why the pool exists** (ruled in #608, 2026-10-10): the milestone-assignment check demands that every open issue be classified, while
"exactly one batch" leaves real work outside the batch with only two places to go — into the current batch
(distorting "one owner acceptance", batches ever growing) or nowhere (the milestone-assignment check reports it forever and the finding
becomes noise). The pool separates the two concerns: **every issue is classified (the milestone-assignment check is satisfied), but only
the current batch is an acceptance target**. This is also where the back-fill landed (on 2026-10-10, #361 and
#443 went into the pool).

**Machine-checkable**: audit's milestone-assignment check (open issue without a milestone — the pool counts as classified), the milestone-completion retrospective check
(batch milestone completed without a retrospective; pools excluded), **the milestone-usage check** (more than one batch / more than
one pool / a name matching neither form).
**Not checkable**: whether an issue belongs in the current batch or the pool — that is a scheduling judgement.

### Review conventions

Merging is "one click"; **reviewing is not**: it is the only human-issued signal in the flywheel, and the
only step CI cannot replace.

| Action | Semantics | What follows |
|---|---|---|
| Comment | A question or suggestion, non-blocking | Handle each one: **either it maps to a change or it maps to a stated reason** — both count as handled |
| Approve | Agrees to merge, **not** that CI is green (merging has its own hard precondition, see "Pre-merge condition") | Wait for CI, then merge |
| Request changes | A rejection: **keep committing on the original branch of the same PR**, no branch switch, no issue switch | Push the rework; the rejection record stays in that PR — switching branches loses the "what was asked for" context |

- **Who reviews**: `.github/CODEOWNERS` auto-requests the repo owner (`* @gozhhu`); merge = the owner's final confirmation.
- **When to request**: only flipping Draft → Ready enters formal review (Draft pulls in no reviewer) — timing is discipline, CI cannot check it.
- **What review is measured against**: the issue's acceptance criteria **line by line** + the PR template's
  self-check list + the "capability ↔ doc mapping table". Line-by-line is the point: the issue close-loop reconciliation check can only report
  "declared closed but still open", never "declared closed but unfinished".
- **Interaction with the auto-fix monitor**: a review comment automatically wakes the AI session that opened
  the PR (`address_comments`), which then keeps fixing — comments are not a to-do list left lying around,
  they are the input that triggers rework.
- **Reviews use no labels**: the three states are natively queryable
  (`gh pr view --json reviews,reviewDecision`); adding a `needs-review`-style label would create a second
  source of truth. (This says "reviews carry no labels" — it does **not** mean "PRs are unclassified": a PR's
  type/priority/assignment live in "What a PR carries", and that is classification, not review state.)

**Machine-checkable**: audit's **review-usage check** (a non-Draft PR open past the threshold with zero reviews / rejected
without rework on the original branch).
**Not checkable**: whether to approve, whether a review was thorough — those are human judgements; the
mechanism only guarantees that an unreviewed PR gets seen.

### What a PR carries (and deliberately does not)

The 2026-10-10 inventory (#606) produced one lasting lesson: **a convention must not be read off the status
quo**. The text at the time said "PRs carry no labels", justified only by "0 of the last 100 PRs carried
one" — but that was a **gap**, not a convention. All 13 open PRs thus had neither type, priority nor
assignment: the queue could not be ordered and the batch board could not show work in flight.
**#612 reversed it**: PRs are classified exactly like issues. The table below is the current rule.

| Attribute | Rule | Why | Check |
|---|---|---|---|
| Labels | **Same classification as issues**: one type label + exactly one priority label. `dependencies` is a *source*, not a classification, and does **not** replace them. **Applies to Drafts too** | The queue must be orderable and the batch board must show what is still in flight — an unclassified PR is a black box | **the PR-classification check** (includes Drafts) |
| Milestone | **Same assignment as issues**: into the current batch or the backlog pool (see "Milestone usage"); normally inherited from the linked issue. **Applies to Drafts too** | A PR missing from the board leaves the batch showing only half the truth | **the PR-classification check** (includes Drafts) |
| Review | **Required** (the three states above) | It is the one ring CI cannot replace | the review-usage check (zero reviews / rejected without rework) |
| **All three template sections**: `## 关联 issue` (with `fixes/closes #N`) · `## 变更说明` · `## 自查清单` | The body is the acceptance basis; a missing section means the owner cannot see the whole picture |
| State | **Start as a Draft**; flip to Ready only once self-check passes and CI is fully green | Draft does not enter formal review; flipping to Ready while red drags unverified work into the review queue | red/incomplete checks are reported by the red-CI-no-consumer check (for all open PRs); "when it flipped" is not checkable (client-side) |
| auto-fix monitor | The session that opened it must enable it | see "After opening a PR" | not checkable (client capability) |

**The Draft exemption boundary (spelled out per item, so "draft" does not become a blanket pass)**: a Draft
exempts only **review** (the review-usage check) and **body structure** (the PR-body-structure check) — both presuppose "already in acceptance", which is
exactly the step a Draft has not reached. **Classification and assignment (the PR-classification check) are not on that list**: a Draft
PR still occupies a slot in the queue and still belongs to a batch, so if its type and priority are invisible,
the owner still cannot tell which to look at first. The boundary is written here rather than left for readers
to infer from each check — **which checks include Drafts is itself part of the spec** (the slip that #619
measured was precisely "assuming a draft is exempt wholesale").

**The only "deliberately unused" item is the review label**: review state is expressed by native review state
(the three states above); a `needs-review`-style label on top would create a second source of truth. **That is
a different thing from "PRs are unclassified"** — the former avoids a second source of truth, the latter was
simply missing data.

**Why body structure deserves its own criterion**: it is the only item in this table that is
**mechanically checkable yet was previously unobserved** — `check-pr.ps1` only looks at keywords in the body
(`[1]` linkage, `[3]`/`[4]` reconciliation with commits), never at structure; so **PRs missing the
"linked issue" section and the self-check list stayed open unnoticed** (measured 2026-10-10: #553, non-Draft,
now reported by the PR-body-structure check; #599 has the same missing structure but is still a Draft, so it is not judged by
definition). Keywords and structure are two different things: the former prevents a broken link, the latter
prevents "the owner having no acceptance basis". **The criterion is "is the section there", not "is the
heading copied exactly"** — text containment suffices, heading level is free, and synonyms like `变更记录`
count too (same stance as the template guard; measured once as a false positive on #601, which used
`变更记录`).

**Not checkable, but stated so ownership is clear**: when to flip to Ready, whether a reviewer is requested
(CODEOWNERS does it automatically), whether monitoring is on — all client-side actions; listed here for
clarity, not as a pretend gate.

### Merge-method guidance

- Large batch PRs (containing rework-absorbed merge commits, multiple issues): **merge commit** — keeps the full narrative and commit boundaries
- Small single-issue PRs: **squash** — linear history, one commit per issue
- Either way: keep `fixes #N` / `Closes #N` in the message (for squash, inside the squash message)

## PR splitting guidance

**Principle**: one PR = one issue or a small batch of tightly related issues. The shorter the life, the less stale the body, the sharper the review.

| Work type | PR size | Branch naming |
|---|---|---|
| Single bug fix | 1-3 commits | `fix/#N-desc` |
| Single feature / single improvement | 3-10 commits | `feat/#N-desc` |
| A batch of related refactors | ≤10 commits, milestone-grouped | `refactor/#N-desc` |
| Flywheel cold start (first time only) | unlimited (one-off exception) | — |

**Rejection vs. splitting**: a rejection means rework on the original PR branch (don't switch branches); only if the rejection reason is "this PR is too big, split it" do you open new branches to split.

**Stacked-PR discipline** ([FLY-6] and #34 lessons merged):
- **The base PR must be CI-green** before stacking — a red light means the audit/gates have something to say; consume the signal before continuing. Stacking on a red chain buries the break deeper.
- **Base on `dev`** (day-to-day development), not `main` (unless it is deliberately a dev→main promotion PR, whose body must list every `fixes #N` it carries).
- **Every layer's body must mention every `fixes #N` in the lower layers' history** (check-pr.ps1 [3] compares mechanically against commit history).
- **When branching a new independent topic off a stack, never cut from the stack top** — it inherits the whole chain's fixes history and corrupts the body; instead `git rebase --onto origin/dev <stack-top-commit> <new-branch>` to transplant onto the dev baseline (example: #34 fixed its base after a red light from exactly this).

**Branch lifecycle (queue-depth control)**:
- A branch's end state is delete-after-merge. **Repo-level auto-delete is now off** (2026-10-23, `delete_branch_on_merge=false`) — it would delete dev along with a promotion PR merge. The work is carried by reclaim.yml's auto-merge and the `--delete-branch` in manual merge commands; both act only on the head branch of the merge at hand. Branches of closed-but-unmerged PRs are outside this mechanism's coverage, see the recycling-rules section.
- **Queue-depth threshold**: with ≥ **8** open unmerged PRs, further same-domain work stops opening new branches/PRs and instead **appends commits** to the nearest same-topic PR (body updated accordingly) — branch count and review queue are controlled together.
- Stack-chain exception: dependency stacking (downstream needs upstream code) is exempt from the threshold, but every layer's PR body must mention all `fixes #N` in the lower layers' commit history.
- Local hygiene: after the remote branch is deleted, `git branch -D` the local copy; deleting merged branches is zero-risk.
- Example (2026-09-20): branches once hit 14 = 11 open PRs (AI output rate >> merge rate, one branch per stack layer amplifying it) + merged old branches not deleted + local copies piling up.
- Divergence cost (same-day example): stack-discipline text landed on the unmerged #34 chain, leaving #37 (dev baseline) with no anchor — multiple chains editing the same doc, merge-order-sensitive and drift-prone. Rule: **process-doc changes go through small independent PRs off the dev baseline** (they change the floor everyone shares).

## Merge = the repo owner's final confirmation (core semantics)

- **Everything before merge is a proposal**: code, tests and docs on a branch are "proposals", never "done" — the issue stays open; `fixes #N` closes when landing **in dev** via `issue-close-on-dev-merge.yml` (landing in main is promotion; it honors close keywords too — see the "Issue close-loop & recycling" section)
- **Merge presupposes CI finished and green** (see "Pre-merge condition"): review passed ≠ mergeable; merging while checks still run nails unverified work into the floor
- **Rework is normal, not exceptional**: the repo owner may demand rework of any PR; rework = keep committing on the **original branch** and push again — no branch switch, no issue switch
- Collaborators (the side not merging) should position themselves as delivering "proposals pending acceptance"; receiving rework feedback is a normal part of the workflow

## Per-ring standards

| Ring | Standard | Location |
|---|---|---|
| Issue | Asynchronous standalone action, never bundled with code commits; **must follow a template** (see "Issue templates & label system": all required sections present + substantive + the template's own acceptance criteria, otherwise issue-guard applies `needs-template` and comments on the missing sections); **classified at creation** (current batch or the backlog pool — see "Milestone usage") + **one type label + exactly one priority label** ("Label usage"); **state the model and AI coding tool that produced it** (the "AI 协作声明" section, carried by the templates; missing = non-compliant) | `.github/ISSUE_TEMPLATE/` (+ config.yml blocks blanks) + `tools/check-issue-template.ps1` || Branch | `feat/#N-xxx` / `fix/#N-xxx` (type-prefix whitelist in the branch placement & PR lifecycle section), cut **from dev** (daily work merges into dev; once stable, a dev→main PR is final acceptance); **base placement and naming are machine-checked by `check-pr.ps1` [5]/[6]** | This document (branch placement section) + `tools/check-pr.ps1` |
| Implementation | AGENTS.md red lines (i18n/logging/namespaces/split giant files into partials) | `AGENTS.md` |
| Test | Layered: **unit** (tests/SideDesk.Tests, runs by default) / **TestKit** (tests/SideDesk.TestKit, shared infra: TempEnv/WaitFor/ProcessHost (`--test-mode` session-isolated data dir via `--test-dir` + `--test-with-bars` window-level, see ADR-0004; since #707 dynamic ports + process ownership marking — no longer indiscriminately kills SideDesk) / WindowProbe (Z-order/topmost assertions + forensic dump) / FakeGameWindow (simulates a fullscreen game, issue #35 fullscreen-yield E2E) / E2e.Run+E2eSession+LogTail+FailureCapture (E2E scenario entry, unified real-process session, log-wait channel, failure forensics on disk — see docs/en/observability.md "Test observability channel") / E2eScheduler (multi-session scheduling lock, #707)) / **integration** (tests/SideDesk.IntegrationTests, Trait=Integration; **all integration/E2E tests go through the E2E service** (red line 12: #744 — `tools/e2e-service/` + `tools/invoke-e2e-service.ps1`, see the "Running E2E tests" section; running locally is forbidden; CI's `build-test-integration` on a non-desktop runner is the exception)); path seams: five `internal DirOverride` classes (ADR-0003); InternalsVisibleTo configured; **run verdict** — see "Test-run verdict" below | `tests/`, ADR-0003/0004 |
| Docs | One file one topic; behavior changes sync the corresponding page | `docs/INDEX.md` |
| Commit | Chinese conventional commits + `fixes #N` (dev flow: closing happens via issue-close-on-dev-merge.yml when landing in dev; landing in main auto-closes too); **the PR body must also list every issue to close with `fixes/closes #N`** (the body is the closing basis at merge time); **update the PR body after every push to an open PR's branch** (a stale body hides the true picture from the owner) | `.github/PULL_REQUEST_TEMPLATE.md` |
| PR | The acceptance vehicle: template carries the self-check list; CODEOWNERS auto-requests the repo owner (**works only once CODEOWNERS is on the default branch** — before that, manually `gh pr edit N --add-reviewer gozhhu`); **start as a Draft** (direction visible early, no formal review yet), flip to Ready and request a reviewer once self-check + CI are green (timing is discipline, CI cannot check it); **the three review states and how to handle comments are in "Review conventions"**; **classified exactly like issues** (one type + exactly one priority + a batch/pool milestone — **Drafts are not exempt**, see "What a PR carries"); **all three body sections present (linked issue / change note / self-check list, judged by the PR-body-structure check)**; **keep them small and short-lived** — split big batches; the shorter the merge cycle, the less stale the body | `.github/PULL_REQUEST_TEMPLATE.md` / `CODEOWNERS` |
| CI | Verification and packaging are two workflows (#611, single responsibility): `verify.yml` runs the following, `package.yml` produces the package; sixteen script gates (check-i18n / check-registry / check-style / check-wiring / check-ui-decoupling / check-theme-coupling / check-ui-yaml / check-module-manifest / check-silent-catch / check-cost / check-rules / check-naming / check-complexity / check-domain-direction / check-antipattern / check-ps1-encoding) — run by `tools/run-gates.ps1`, which also **reports each gate as its own PR check** (`门禁/<short name>`, #603, see the per-gate check reporting section) + unit tests / Release / international build / TS sidecar (tsc + node --test) / **PR-linked audit** (check-pr, PR events only) | `.github/workflows/verify.yml` (README badge) |
| Merge | **The repo owner's final confirmation**; rework allowed (keep committing on the original branch); **precondition: CI finished and green** (see "Pre-merge condition") | — |
| Release | Three environments: `v*-beta*`→staging (unsigned/prerelease); `v*`→production (signed/official entries); production approval gate = Environments (pending admin enablement) | `.github/workflows/release.yml` |
| Dependencies | nuget/npm version upgrades go through the self-built chain (`dep-upgrade.yml`'s `deps` job → `tools/dep-upgrade.ps1`: rolling PR + change notes, criteria covered by `-SelfTest`); security alerts and Actions updates stay with Dependabot. See the "Dependency upgrade ring (#426)" section | `tools/dep-upgrade.ps1` + `.github/dependabot.yml` |
| Contributing | The PR UI auto-shows contribution guidance | `CONTRIBUTING.md` |

### Test-run verdict (#660): a host crash after an all-passing summary is not a test failure

`run-wine.sh`'s exit code is the sole source of truth for both .NET job tiers, but **a non-zero exit code ≠ test failure**. Under Wine we have observed "all tests pass, then the test host crashes in a socket IO completion callback" (#660: the summary explicitly says `Passed! - Failed: 0, Passed: 900`, immediately followed by `wine: Unhandled exception 0xe0434352` → the on-disk exit code becomes 1 → the PR turns red for no reason).

**The judgment lives in exactly one place**: `tools/tests/assess-test-run.ps1` (pure function; `-SelfTest` self-checks 18 built-in samples without network). It mechanically maps "vstest summary line + process exit code + abort marker" to one of seven verdicts:

| Verdict | Condition | Exit-code semantics |
|---|---|---|
| `clean-pass` | summary all-passing (0 failed, books balance, no abort marker) + exit code 0 | as-is |
| `test-failed` | summary has failed > 0 | **still red** (even when exit code is 0) |
| `all-passed-then-host-crash` | all-passing (0 failed, > 0 passed, books balance, **no abort marker**) + non-zero exit code | **forced to 0**, with a `::warning::` — the full run finished; the crash came during teardown |
| `run-aborted` | **abort marker present** (test host crashed / vstest aborted the run) | forced non-zero |
| `incomplete-run` | books do not balance (failed+passed+skipped ≠ total) | forced non-zero |
| `empty-run` | summary total is 0 | forced non-zero (not a single test ran; do not pass) |
| `no-summary` | no summary line found | keep the original exit code (build invocation / real hang / killed by timeout) |

⚠️ **Why the abort marker must be checked first** (observed in run `38816542227` / PR #712): the summary's "total" is the **completed count, not the discovered count**. The unit suite is ~1875 tests; that run completed only **1123** before crashing, yet the summary read `Failed: 0, Passed: 1123, Total: 1123` — self-consistent enough that **book balancing always passes and cannot catch it**. Without the abort marker this would be judged `all-passed-then-host-crash` and forced green, silently swallowing the coverage of 750 tests that never ran. What caught it that time was verify.yml's `min_total=1500` guard, **not the judgment itself** — the judgment must block this class on its own.

**Book balancing** (failed+passed+skipped == total) catches a *self-inconsistent* summary; it cannot catch a run that was truncated while the summary stayed consistent — that is the abort marker's job. Both defenses are required.

`run-wine.sh` only consumes its verdict (detail 9); when **pwsh is missing or the self-check fails it fails closed** — no verdict, original exit code kept. It will never let a rotted judgment silently emit a false green (this repo is sensitive to false greens, see #596/#597).

Local self-check: `pwsh -NoProfile -File tools/tests/assess-test-run.ps1 -SelfTest`

## Handling CI failures: attribute and file, don't just rerun (ruled 2026-10-10, #576)

When CI goes red the default move is "rerun and see". This rule exists to counter exactly that default — **if an attribution never lands anywhere traceable, the same root cause gets rediscovered over and over**.

**Real incident**: on 2026-10-10, a single root cause — "node DKY lacks `gh`" — was hit independently by PRs #560, #566 and #571 on the same day. Each time it took re-reading the logs and re-locating `check-pr.ps1:29`, because the first discovery only lived in one session's context. `audit-flywheel.ps1` sees "PR merged with red checks" but cannot see *what* the red was or whether it was already known.

### Three steps, none optional

**① Attribute** — read the failure log and classify:

| Class | How to tell | What to do |
|---|---|---|
| Introduced by this PR | The failing step touches files or logic this PR changed | Fix it on the spot; this protocol does not apply |
| Known cause recurring | Same cause as an open issue | Go to ② "same cause" branch |
| New cause | Neither of the above | Go to ② "new cause" branch |

**② Deduplicate** — **before** filing anything, search (`gh issue list --search "<keywords>"`) and decide whether it shares a cause with an existing issue:

- **Same cause → reply on the existing issue**, with this instance's evidence (PR number, node name, raw error, timestamp). **Do not open a new issue** — duplicates distort the "instance count per cause" and dilute search results.
- **New cause → open a new issue**, linking nearby issues in the body.

**③ Reply on the PR** — either way, leave a comment **on that PR** stating the attribution and naming the issue. Why:

- Later readers can tell whether a red light is a known problem or this PR's own, without re-reading CI logs;
- Once the cause is fixed, the links on those PRs identify everything waiting to be unblocked.

**But do not spam.** When the **same cause** recurs on the **same PR**, do not post another identical comment — the first already covers it, and repetition only drowns the useful signal. Comment again only when the **cause changes** (or a new one is added). The test is "does this comment tell the reader something the first one did not?", not "did it go red again".

(This clause was added from practice: within one day a single PR can go red three or four times on the same infrastructure cause, and mechanically commenting every time fills the PR thread with indistinguishable copies — hurting the very traceability this protocol exists to provide.)

### Why this is not a gate

The verdict is about an **action** ("did the session do the attribution?"), which lives outside the repository — CI cannot check it mechanically. Hence it is registered in `tools/rules.json` as **human-backed** (see that entry's `humanReason`).

Relation to auto-fix: auto-fix handles "wake the session when CI goes red"; this protocol handles "what the session must leave behind once awake" — the trigger end and the archival end of the same ring.

## PR self-check list

- [ ] New logic has tests (`dotnet test` all green)
- [ ] User-visible text went through the i18n flow (keymap → gen-dicts → fill translations)
- [ ] Logging uses RuntimeLog (no new bare Debug.WriteLine)
- [ ] **Which row of the "capability ↔ doc mapping table" did this change trigger? The corresponding doc is synced**
- [ ] **If this PR ever showed red CI**: attributed per "Handling CI failures" and replied on the PR (same cause → appended to the existing issue; new cause → filed; both named)
- [ ] **auto-fix monitoring enabled for this PR** (`ccd_pr`'s `set_monitor`, `auto_fix: true` + `address_comments: true`) — see "After opening a PR" above
- [ ] The commit message carries `fixes #N` (or explains why no issue is attached)

## Local equivalents (pre-commit self-check = the same gates as CI)

```powershell
dotnet test SideDesk.slnx -c Debug
dotnet build SideDesk.slnx -c Release
dotnet build src/SideDesk/SideDesk.csproj -c Debug -p:ApiRegion=en
powershell -ExecutionPolicy Bypass -File tools/run-gates.ps1           # all ten gates in one shot (single source of the catalog; no GH_TOKEN locally = no PR check reporting)
powershell -ExecutionPolicy Bypass -File tools/i18n/check-i18n.ps1   # exit 0 to pass (zero tolerance for ERROR/WARN)
powershell -ExecutionPolicy Bypass -File tools/check-registry.ps1     # exit 0 to pass (eight-segment bidirectional orphan detection; UI layer & ADR index included since 2026-10-02)
powershell -ExecutionPolicy Bypass -File tools/check-style.ps1        # exit 0 to pass (UI visuals: theme-key symmetry + resource-key existence)
powershell -ExecutionPolicy Bypass -File tools/check-wiring.ps1       # exit 0 to pass (wiring: bundled resources in package + WebView2 host release registry)
powershell -ExecutionPolicy Bypass -File tools/check-ui-decoupling.ps1  # exit 0 to pass (UI decoupling: giant-class freeze + counts only decrease)
powershell -ExecutionPolicy Bypass -File tools/check-theme-coupling.ps1  # exit 0 to pass (skin coupling: skeleton↔skin hardcoded visual values only decrease)
powershell -ExecutionPolicy Bypass -File tools/check-ui-yaml.ps1      # exit 0 to pass (YAML declaration: node/token/preset whitelists + style aggregation lint G7)
powershell -ExecutionPolicy Bypass -File tools/check-module-manifest.ps1  # exit 0 to pass (module manifest: plugin.json capability & icon declaration consistency)
powershell -ExecutionPolicy Bypass -File tools/check-silent-catch.ps1    # exit 0 to pass (silent catch: catch without diagnostics only decreases; baseline tools/catch-baseline.json)
powershell -ExecutionPolicy Bypass -File tools/check-cost.ps1           # exit 0 to pass (cost audit: artifact retention / Git LFS / hosted-job ratchet tools/cost-baseline.json / workflow registration; -Api for actual usage)
powershell -ExecutionPolicy Bypass -File tools/check-rules.ps1          # exit 0 to pass (rules↔gates consistency; registry tools/rules.json)
powershell -ExecutionPolicy Bypass -File tools/check-naming.ps1         # exit 0 to pass (naming↔directory consistency: *Service→Services/ etc.)
powershell -ExecutionPolicy Bypass -File tools/check-complexity.ps1     # exit 0 to pass (method cyclomatic complexity; baseline tools/complexity-baseline.json)
powershell -ExecutionPolicy Bypass -File tools/check-domain-direction.ps1  # exit 0 to pass (domain dependency direction: no reverse UI deps from lower layers / services)
powershell -ExecutionPolicy Bypass -File tools/check-antipattern.ps1    # exit 0 to pass (antipatterns; baseline tools/antipattern-baseline.json)
powershell -ExecutionPolicy Bypass -File tools/check-issue-template.ps1 -BodyFile <draft.md>  # pre-create check: does the body follow a template? (-SelfTest = offline criteria self-test)
powershell -ExecutionPolicy Bypass -File tools/sync-labels.ps1 -Check    # label-manifest reconciliation (-Apply to sync, -SelfTest for offline invariants)
powershell -ExecutionPolicy Bypass -File tools/tests/cleanup-test-processes.ps1  # optional: reap leftover processes after tests (MSBuild nodes / built-artifact instances)
```

## Recommendations (require repo-admin action)

- Branch protection: forbid force-push on main, require CI to pass before merge
- Configure secret `VPK_SIGN_PARAMS` to enable release signing (without it, unsigned internal-beta packages are produced)
