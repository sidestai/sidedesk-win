# Open-issue inventory and implementation plan (2026-10-11)

**Nature: a snapshot, not a long-lived document.** This file records the state as of 2026-10-11 — **30 open issues** against **15 open PRs** — together with the cross-PR overlap rulings and the implementation batches. Live status lives on GitHub; the next round writes a new file (`issue-triage-<date>.md`) rather than treating this one as a live board.

**Produced by**: Claude Code (scheduled task `gitub-issues-open-pr`). **Model, stated honestly from both sources** — the session transcript's `message.model` records `deepseek-flash` (the desktop client's gateway label), while the harness self-identifies as Claude Sonnet 5 (`claude-sonnet-5[1m]`); the two disagree, so neither is presented as the sole answer (method and figures in the PR body). The carrying PR is a **planning-only Draft** (docs only, no code); implementation branches are opened per "Section 7".

**Relation to the previous round** (`docs/issue-triage-2026-10-10.md`, now in `dev`): this is a **re-shoot**, not a revision. That round recorded 23 issues × 12 PRs; this one records 30 × 15. The delta comes from four PRs merged since, plus the three new facts in Section 4.

---

## 1. Overview

| Dimension | Count | Note |
|---|---|---|
| open issues | 30 | **12 have no reference from any open PR** |
| open PRs | 15 | 11 Draft / 4 Ready |
| stacked PRs | 7 | four chains: #571→{#573→#578, #629}; #604→{#619→#630, #627}; #610→#628 |
| new PRs this round | 1 | carries this document only, no implementation |
| issues retired this round | 1 | #565 (its premise was disproved; the remainder was absorbed by #602) |

**Queue-depth constraint**: `docs/workflow.md` ("branch lifecycle") says that once open unmerged PRs reach **8**, no new branches for the same domain may be opened. **The queue is at 15**, so this session opens **no implementation branch**. The carrying PR for this document is an **explicit exception** to that rule (planning only, no code — the same shape as #601 last round).

**Recorded contradiction**: this PR is itself a docs-only PR, so it hits `ci.yml`'s `paths-ignore` and will have **zero CI records** — precisely the case #590 documents. That is not an oversight; it is the inevitable consequence of #590 not yet being fixed. Until it lands, the merge decision for this PR rests on human review, not on a check.

---

## 2. Carriage classification

Criterion (unchanged from last round): an issue is **committed** when the body/title of an open PR contains `fixes|closes|resolves` **adjacent to** its number; it is merely **mentioned** when the number appears only in a linkage/recital paragraph or in branch history. Neither counts as "closed" — that happens only at the moment of merge into `dev`.

### 2.1 Committed (8 issues / 6 PRs)

| Issue | PR | PR state | Note |
|---|---|---|---|
| #549 | #619 | Draft, stacked on #604 | the runner-pool half is ops, not closed by the PR |
| #567 | #573 | Ready, stacked on #571 | |
| #570 | #571 | Ready | bottom of the stack |
| #575 | #580 | Ready | |
| #576 | #578 | Ready, stacked on #573 | |
| #603 / #605 / #611 | #604 | Draft | three issues in one PR (same file surface; allowed by `workflow.md`) |
| #609 / #612 | #610 | Draft | `CONFLICTING` with dev; #628 unwedges it |
| #621 | #622 | Draft | |

### 2.2 Mentioned only (7 issues / 4 PRs)

| Issue | PR | Form | Remainder |
|---|---|---|---|
| #361 | #593 | umbrella, see Section 5 | driven by #592 |
| #501 | #593 | recital in branch history only | ops, see Section 5 |
| #592 | #593 | staged (batch 1 proposed) | host side: `AgentSessionStore` + restore UI |
| #594 | #604 | "one false positive fixed in passing" | see 4.2 — more than one, and not fixed |
| #617 | #610 / #625 / **#630** | Wine-slot reds | ruling in 3.1 |
| #620 | #625 / **#630** | Wine-slot reds | ruling in 3.1 |
| #623 | #624 / **#630** | Wine prefix collision | ruling in 3.1 |

### 2.3 No reference from any open PR (12)

| Issue | Priority | Route |
|---|---|---|
| #602 | **P1** | needs implementation, no PR (6.1) — **best value this round** |
| #618 | **P1** | needs implementation, no PR (6.2) — symptom fixed, issue carries the mechanism |
| #588 | **P1** | needs implementation, no PR (6.3) — **severity escalated this round** |
| #443 | P2 | needs an owner ruling on the route first (delete vs absorb) |
| #577 | P2 | needs implementation (reverse doc-reference gate) |
| #585 | P3 | needs implementation (skill list + C4 criterion) |
| #590 | P2 | needs implementation (always-green job for docs-only PRs) |
| #616 | P2 | needs implementation (align the close-loop script's three口径) |
| #626 | P2 | needs implementation (zero-CI detection; same family as #590) |
| #565 | P2 | **retired this round** (3.2) |
| #426 | P2 | no PR: the only remaining acceptance item is an owner secret (Section 5) |
| #613 | P2 | no PR: deleting workflow entries needs admin; nothing in-repo to change |

---

## 3. One issue, several PRs: this round's rulings

The task asks to prevent a single issue from being credited to several PRs. Checking the **commitment** layer, **no issue is `fixes`-claimed by two PRs** — every overlap is at the **work surface** (two PRs touching the same area or the same file). Two cases need a ruling.

### 3.1 #617 / #620 / #623: #630 is the authoritative carrier

Three Wine-domain issues are each pointed at by two PRs, and the two routes are **mutually exclusive**:

| PR | Route | Relation to #630 |
|---|---|---|
| #624 | **harden**: instance lock in `run-wine.sh`, default switched to nontsync | #630 **deletes** `run-wine.sh` (172 lines) — a **file-level conflict**: one edits it, the other removes it |
| #625 | **harden**: warm the thread pool at assembly load to ease stub starvation under Wine | #630 removes the Wine slot, so the thing being hardened no longer exists |
| **#630** | **root fix**: retire the Wine slot, move both .NET jobs back to real Windows, point `gates` at `linux-ci` | — |

**Ruling: record #630 as the authoritative carrier for #617 / #620 / #623.** The reason is not "newer", it is the root cause: all three issues stem from one decision — *approximating Windows with Wine*. Replace the approximation with the real node and all three disappear at once.

**But this round neither retires #624 / #625 nor the three issues** — #630 has two preconditions that no code change can satisfy (stated in its own body): ① the two Linux runners need a `linux-ci` label (requires admin); ② `windows-ci-vm`'s checkout is broken (no git on the guest PATH). While those hold, #630 will sit queued, and #624 / #625 are the only mitigations available in the meantime. **Action**: comment on #624 / #625 demoting them to "fallback if #630 does not land", **keep them Draft and unmerged**, so two hardenings do not land first and then get deleted along with Wine (one wasted CI cycle).

### 3.2 #565: retire (premise disproved)

#565's premise — "all 19 exemptions in `wiring-baseline.json` can descend, the baseline is wholly stale" — **does not hold**: #602 traced it to a **Linux-only** separator-normalisation defect in `check-registry.ps1:[9/9]`, i.e. a **false reading**. The Windows truth is "still orphaned 18 / can descend 1".

- PR #566 (clear the 19 baseline rows) was opened on that premise and **closed unmerged** on 2026-10-10 08:49; its closing note and #565's body were both corrected;
- #565's remaining action **is explicitly absorbed by #602's acceptance criteria** (#602 item 4: "after the fix, re-run and re-verify `tools/wiring-baseline.json`; only `MemoryStoreService` can genuinely descend, see #565").

**Action**: retire #565, stating "premise disproved by #602 + remainder absorbed into #602's acceptance", and note that it is **re-openable** if #602's fix still shows baseline drift.

---

## 4. New facts (true only after last round)

### 4.1 #588 escalated: 127 MB of build output is now in `dev`'s permanent history

Last round recorded: "`publish/` 194 files / 127 MB exists **only in #553's branch history** (`97d5d61`); `dev` tracks 0; it can be dropped."

**Verified this round (commands in the appendix): that premise is gone.** #553 merged into `dev` on 2026-10-10 (`ff04451`), making `97d5d61` an **ancestor of `dev`** — `git merge-base --is-ancestor 97d5d61 origin/dev` is true, and **three commits** in `dev`'s history have `publish/` in their trees (`97d5d61` had 194 files). The current `dev` tree has 0 (they were removed later), but **the objects stay in history forever**: every clone downloads those 127 MB.

**Consequence**: #588's proposed fix (`.gitignore` `publish/` + a "tracked build artifact" gate) **only prevents new ones; it cannot remove the existing 127 MB**. Removing it requires a history rewrite (`git filter-repo` + force push), invalidating every clone/fork/open-PR SHA — **an owner-level decision, not a commit**. So #588 splits in two: the **mechanism half** (ignore + gate, do now) and the **stock half** (history rewrite, owner's call).

### 4.2 #594 is partly fixed — and #604 will make it *more* stale

#594 says `audit-flywheel.ps1:327` uses `Test-Path ... issue-close-on-dev-merge.yml` to decide whether the close-loop exists, which is always false, i.e. a permanent false positive.

**Verified**: that `Test-Path` criterion **is already fixed** — on `dev` the same criterion (now `:656`) points at `pr-merge.yml`, which exists; it no longer misfires. The change landed with `0f824f7` (#582).

**But #594 is not resolved**: three stale workflow-name literals remain on `dev` — `:480` / `:505` (`issue-close-on-dev-merge.yml`, now `pr-merge.yml`) and `:721` (`maintenance.yml`, now `weekly.yml`). They appear only in comments and suggestion text, so there is no functional impact, but they **mislead whoever reads the log** (and did once already, last round).

**Ordering constraint**: #604 does **not** fix these three (its branch still has the old names), while #604 renames the whole workflow set (`dev` has 6 files today; after #604, 11 — `pr-merge.yml` splits into `close-issues.yml` + `notify.yml`). **#594's fix must land after #604 and use the post-rename names**, otherwise it is stale the moment it lands and must be redone.

### 4.3 PRs merged since last round (the base has moved)

#587 (#582), #589 (#583), #591 (#584), #599 (#597), #600 (#595/#596), #601 (last round's inventory), #607 (#606), #615 (#614) are all in `dev`. Several "carried by an in-flight PR" rows from last round are therefore closed out; the tables here are a re-shoot — do not copy the previous round's.

---

## 5. Issues that need no PR (reason and handling)

| Issue | Ruling | Handling |
|---|---|---|
| #565 | **premise disproved + remainder absorbed** | **retired this round** (3.2), with a stated re-open condition |
| #501 | **ops, not repo code**: self-hosted runner egress flapping; nothing in the repo to change; the problem is unresolved | stay open — closing loses the only tracking |
| #549 | **code half has a carrier (#619); the pool half is ops** (drop the `win-ci` label / fix node egress) | stay open; code half follows #619, ops half is the owner's |
| #613 | **the fix is not in code**: deleting leftover workflow entries needs **admin**; a push-scope token gets 404 everywhere, and no script enumerates the workflow list | stay open; the 17-item list awaits an admin token or the UI |
| #426 | **only an owner action remains**: 3 of 4 acceptance items landed with #572; item 4 ("own model generates the changelog") needs the secret `DEP_AI_API_KEY` first | stay open; comment "not a code fix" |
| #361 | **umbrella / multi-phase**: 3 of 4 items delivered, item 4 = #592 (which has its own issue and PR) | stay open, driven by #592; per `workflow.md`, no closing keyword |

**Why these stay open**: the problem exists but its fix is not in the repository's code. Closing them would substitute "closing the ticket" for "solving it" — precisely the distortion `docs/workflow.md` warns about repeatedly. **Criterion: an issue is retired only when the problem no longer exists, or all of its remaining work has been explicitly absorbed by another issue's acceptance criteria.** This round only #565 meets the second.

---

## 6. Needs implementation, no PR today (7 main items)

Each gives the landing spot, the change, and acceptance. All facts were verified in this session (commands in the appendix).

### 6.1 #602 (P1, best value) — `check-registry [9/9]` cross-platform criterion

- **Fact**: `:246` takes the separator from the filesystem (on Linux, `/`), `:255` normalises the registry `file` to `\`, `:259` compares them — on Linux they are **never equal** ⇒ the declaring file itself is miscounted as an external reference ⇒ orphan detection **is always 0** (silently green). Local positive control: replacing `:246` with `.Replace('/', '\')` gives output identical to Windows (18 / 0 / 1).
- **Change**: normalise both sides; add a `-SelfTest` fixture ("class name appears only in its own declaring file") asserting it is judged an orphan; also audit the other gates for the same "comparison rather than exclusion" separator assumption (#561's list covers **exclusion regexes** only).
- **Why first**: it is a **false green** — more dangerous than a red — and every Linux-side self-test in this repo rests on it. Only after fixing it can `wiring-baseline.json` be re-verified credibly (3.2's tail).
- **Acceptance**: Linux and Windows output agree; positive/negative fixtures pass.

### 6.2 #618 (P1) — integration host and production composition root each keep their own registration list

- **Fact**: the symptom (20 red integration cases) was fixed by #600's `89da3c96` and is in `dev`; this issue carries the **mechanism** — "the composition root is missing a registration" should be judged **at the moment of registration**, not discovered en masse when the signal recovers.
- **Change (issue offers two; the first is recommended)**: extract the `Settings` / `ProgramRegistryManager` registration out of `App.OnStartup`'s inline statements into a `AppBootstrap.RegisterRuntimeInstances(...)` both sides call — **single source**, eliminating "falling out of step" as a state; failing that, add an offline criterion asserting "the set of types `Register`ed on the production startup path ⊇ the set the integration host registers".
- **Why P1 and overdue**: it is a **recurrence** (the same shape as #285, already closed once), so "people will remember to sync both sides" has already been falsified once.

### 6.3 #588 (P1, split in two) — build artifacts

- **Mechanism half (do now)**: add `publish/`, `artifacts/` to `.gitignore`; add a criterion to `tools/check-cost.ps1` — scan **tracked files**, ERROR on `^(publish|bin|obj|artifacts)/` or any file > 5 MB, reporting path and size (merging into check-cost is recommended: a new gate would take the total from ten to eleven and drag three lists along). Add a `-SelfTest` positive control.
- **Stock half (owner)**: the 127 MB is already in `dev`'s history (4.1); removing it needs `git filter-repo` + force push. **Recommend the owner first decide whether it is worth it** — for a private repo with self-hosted runners, the main cost is replaying every open PR branch.

### 6.4 #616 (P2) — align the close-loop script's three sources

- **Fact**: `close-issues-on-dev-merge.ps1:130` concatenates only `messageHeadline`, while its own header comment, `docs/workflow.md`, and its boundary partner `check-pr.ps1` (`:211` explicitly says "the full message") all say **the full commit message**. Both failure modes are already realised: issues that should close do not (the keyword is truncated out of the title), and PRs that should pass are blocked (PR #601 was once misjudged as "would spuriously close #596").
- **Change**: concatenate the full `message` (or unify everything on headlines — but that means changing `check-pr.ps1` and the docs too; **unify on the full message**, which is backed by #212's measured truncation). Add a fixture: keyword in the body but not the headline ⇒ must match.

### 6.5 #577 (P2) — nothing checks doc references to renamed/merged workflow paths

- **Fact**: stale references remain (both language versions); `docs/en/workflow.md`'s mapping table is **entirely pre-#427**. **Note the ordering**: #604 is renaming the whole workflow set, so **#577's cleanup must land after #604**, or it is stale immediately (same shape as 4.2).
- **Change**: ① clear the stock (keeping historical narration under an explicit exemption form); ② add a **reverse** gate — scan `docs/**/*.md` for references shaped like `.github/workflows/<x>.yml` and assert the file exists; ③ provide an explicit exemption form for "deleted workflow, historical narration". Landing spot: merge into `tools/check-cost.ps1` ([5] is currently a **one-way** registration check; this is its reverse).

### 6.6 #590 (P2) and #626 (P2) — the two branches of "zero CI records"

Same family; handle in **one PR**, or each will fix half:

| Issue | Branch | Fact | Change |
|---|---|---|---|
| #590 | docs-only PRs hit `paths-ignore`, so not a single check runs | #563 measured 0 executed checks | `paths-filter` plus an always-green empty job, or move the src/tests-only jobs out of the required list |
| #626 | a PR that **did** change non-doc files can also have zero runs (stacked base / conflicting) | #571 / #573 / #578: 0 runs and 0 check-runs on the head SHA; four candidate causes already excluded | add detection: if a PR's head SHA still has zero runs N minutes after open/update, comment or file an issue — **it presents as "quiet blankness" and nothing currently sees it** |

- **Shared precondition**: mutually dependent with the owner enabling **branch protection** (land the always-green check first, then require status checks). #626's detection is best added as a new `audit-flywheel.ps1` criterion (numbering assigned by the script) rather than a new workflow (avoids `check-cost [6]/[8]`).

### 6.7 The remaining items

| Issue | Landing spot | Note |
|---|---|---|
| #585 (P3) | add the tenth gate (`check-silent-catch.ps1`) to `.claude/commands/test.md`, plus a C4 criterion asserting every gate script appears in both `AGENTS.md` and the skill | depends on #571's `rules.json` (under tools/).— **once it lands, C4 should read `rules.json`**, not parse YAML into yet another list |
| #594 (P2) | three stale workflow names in `audit-flywheel.ps1` (`:480` / `:505` / `:721`) | **must land after #604** (4.2), using the post-rename names |
| #443 (P2) | `DeskNoteService` island: **needs an owner ruling first** — ① absorb `PanelItem.DeskNotes` mutations (large, touches the note main chain); ② call it #339 refactoring residue and **delete** the service and its tables (small, and loses no data — nothing reads it) | this plan recommends ②; do not mix it with other batches into one PR |

---

## 7. Batches and ordering

**Principle: the queue is at 15 ≥ 8, so no implementation branch is opened.** The batches below start once ① the stacked lower layers merge and the queue falls, or ② the owner sets a priority. Each already carries landing spot and acceptance and can be followed directly.

| Batch | Content | Issues | Dependency | Landing spot |
|---|---|---|---|---|
| **1 (false green, top)** | `[9/9]` separator normalisation + `-SelfTest`; then re-verify `wiring-baseline.json` | #602 (+ #565 tail) | none | `tools/check-registry.ps1` |
| **2 (mechanism, P1)** | single-source composition-root assembly / reverse criterion | #618 | none | `Composition/AppBootstrap.cs`, `src/SideDesk/App.xaml.cs`, test host |
| **3 (hygiene, parallel)** | close-loop script reads the full message; `check-cost` gains a "tracked build artifacts" criterion + `.gitignore` | #616, #588 (mechanism half) | none | `tools/close-issues-on-dev-merge.ps1`, `tools/check-cost.ps1`, `.gitignore` |
| **4 (must follow #604)** | clear workflow-path references (both languages) + reverse gate; three stale names in `audit-flywheel.ps1`; skill gains the tenth gate + C4 | #577, #594, #585 | **wait for #604** (it renames the workflow set; same file surface) | `docs/workflow.md`, `docs/en/workflow.md`, `tools/audit-flywheel.ps1`, `tools/check-cost.ps1`, `.claude/commands/test.md` |
| **5 (CI flow)** | always-green job for docs-only PRs + zero-CI detection | #590, #626 | mutually dependent with the owner enabling branch protection; no new workflow | `.github/workflows/*.yml`, `tools/audit-flywheel.ps1` |
| **6 (product side, owner)** | `DeskNoteService` island (delete route recommended) | #443 | confirm no table-migration / registry / i18n references first | `Services/DeskNoteService.cs`, `Composition/AppBootstrap.cs`, `Controls/DeskNotePanel.cs`, `docs/registry.json` |
| **7 (owner actions, no PR)** | set the `DEP_AI_API_KEY` secret; clear the 17 leftover workflow entries with an admin token; decide on the 127 MB history rewrite | #426, #613, #588 (stock half) | — | repo Settings / Actions UI / git history |

**Ordering rationale**:

- Batch 1 first: it is the **false green**, and every Linux-side local self-test rests on it — unfixed, misreadings like #565 will recur.
- Batch 2 is the only P1 mechanism gap, and it has a recurrence precedent (#285).
- Batch 4 sits **behind #604**: all three issues land on files #604 is currently renaming/rewriting. Doing it earlier means doing it twice.
- Batch 5 changes everyone's floor (merge preconditions) and needs an owner decision; do not bundle it with code batches.

**Cross-batch dependency graph**:

```
#604 (workflow rename) --> batch 4 (#577/#594/#585)   | do it earlier and it is stale on arrival
#602 ([9/9] criterion) --> credible wiring-baseline re-verify --> #565 tail
#630 (retire Wine)     --> root fix for #617/#620/#623; #624/#625 become moot
                          (hard preconditions: linux-ci labels + git on windows-ci-vm)
#571 (rules.json)      --> #585's C4 should read the single source
#590 (always-green)    --> owner can enable branch protection --> #626's detection means something
```

---

## 8. GitHub actions taken this session

| Action | Target | Note |
|---|---|---|
| open Draft PR (planning only) | this document | base `dev`, no code, no closing keyword for any issue |
| retire issue | #565 | comment: premise disproved by #602 + remainder absorbed into #602 + re-open condition |
| comment on issue | #588 | severity escalation: 127 MB now in `dev`'s permanent history (4.1); the fix splits in two |
| comment on issue | #594 | functional false positive fixed with #582; three stale names remain, and must follow #604 |
| comment on issues | #617 / #620 / #623 | carriage ruling: #630 is the root-fix carrier; #624/#625 are fallbacks (3.1) |
| comment on PRs | #624 / #625 | notify demotion to "fallback if #630 does not land"; stay Draft |
| comment on issue | #618 | P1, no PR today; landing spot and acceptance already complete (6.2) |
| comment on issues | #426 / #613 | state "the fix is not in code" and the owner's to-do |
| comment on issues | #626 / #590 | mark the two as one family, one PR; #626 affects the verifiability of planning PRs like this one |

**Not done (recorded deliberately)**: editing the **body** of any in-flight PR (including adding `fixes` keywords — those belong to other sessions' PRs; comment rather than edit on their behalf); retiring #624 / #625 / #630; labelling/milestoning the 30 issues (repo configuration, outside this task's authority); **implementing any code**.

**Could not do (environment limit)**: this PR's **auto-fix monitor cannot be enabled** — `ccd_pr`'s `set_monitor` is blocked by a hook in unattended sessions (scheduled-task runs): `This tool is unavailable in unattended sessions`. That is a client capability, not a repo setting. Per `docs/workflow.md` ("after opening a PR"), this self-check item is **not satisfied** for this PR: a red CI, a conflict, or review comments will not wake this session. **Before the next scheduled round, enable the monitor manually for this PR, or start it from an attended session.** (This matches last round's note on #601 — it has still not been resolved, i.e. it is a **recurrence**, and per #576 it should be attributed to #626.)

---

## Appendix: method and reproducible commands

```bash
# inventories
gh issue list --repo gozhhu/sidedesk-win --state open --limit 200
gh pr    list --repo gozhhu/sidedesk-win --state open --limit 100 --json number,title,body,isDraft,baseRefName

# carriage: split "committed" from "mentioned" -- the commitment regex matches the close-loop script
#   (?i)(?:fixes|closes|resolves)\s+#(\d+)      <- tools/close-issues-on-dev-merge.ps1:44
#   (?i)(?:fixes|closes|resolves|关联)\s+#\d+   <- tools/check-pr.ps1:183 (includes 关联; used for self-check counts)

# 4.1 #588: is the 127 MB in dev's history?
git merge-base --is-ancestor 97d5d61 origin/dev && echo "in dev history"
git ls-tree -r --name-only 97d5d61 | grep -c '^publish/'      # 194
git ls-tree -r --name-only origin/dev | grep -c '^publish/'   # 0 (removed from the tree; objects remain in history)

# 4.2 #594: is the criterion fixed, and what stale names remain?
grep -n "Test-Path.*\.yml" tools/audit-flywheel.ps1
grep -n "issue-close-on-dev-merge\|maintenance\.yml" tools/audit-flywheel.ps1
git ls-tree --name-only origin/dev .github/workflows/ | sed 's#.*/##'                     # 6
git ls-tree --name-only origin/feat/603-gate-checks .github/workflows/ | sed 's#.*/##'    # 11 after #604

# 3.1: are #624 and #630 exclusive (same file)?
gh pr diff 624 --name-only | grep run-wine
gh pr diff 630 --name-only | grep run-wine

# 3.2: re-verify #565's premise
gh issue view 602 --json body -q .body | grep -n "wiring-baseline"
```

**Criterion**: an issue counts as "carried" when its number appears in the body or title of an open PR; "carried" is not "committed" — only `fixes/closes/resolves` adjacent to the number commits. This plan classifies in-flight PRs by their **actual declaration**, never by their stated intent.
