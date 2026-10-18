# Code Conventions

> **English edition.** Source of truth: [conventions.md](../conventions.md) (Chinese). Translated 2026-10-07. The Chinese version is authoritative; this translation follows on a best-effort basis.

## C#

- Namespace `SideDesk.*` (plugin projects use their own root namespace, e.g. `SystemCleaner`)
- **New code always uses a file-scoped namespace**: `namespace SideDesk.Services;`
- Comments in Chinese (`///` XML docs and inline comments); public APIs must have a `///` summary
- `Nullable` + `ImplicitUsings` are enabled globally; new code writes no redundant usings
- 4-space indent; UTF-8 (see `.editorconfig`)
- **A `.ps1` containing non-ASCII must carry a UTF-8 BOM**: Windows PowerShell 5.1 decides a
  script encoding by its BOM; without one it decodes as ANSI (the local code page), so Chinese
  literals and comments turn into mojibake - at best garbled output, at worst a **syntax error**
  (eaten string quotes, broken block structure) and the process dies on startup. Gate:
  `tools/check-ps1-encoding.ps1`, zero tolerance. Measured 2026-10-18: `FakeVcodeAcpAgent.ps1`
  broke inside `session/prompt` and surfaced on the Vcode side as "`acpState=failed` /
  `initialize` timeout" - **it looked like the module ACP client was broken**, but the stand-in
  simply never started. The same day, 9 gate scripts (including `tools/run-gates.ps1`) and
  `tools/provision-win-node.ps1` had the same defect: the documented
  `powershell -File tools/run-gates.ps1` failed to parse outright under 5.1.
- TODO format is uniformly `// TODO(context): description` (context = date or related feature domain); bare TODOs are forbidden; delete on fix, do not use TODO to track requirements

## XAML

- 2-space indent
- User-visible text uses `{l:T key}` (`xmlns:l="clr-namespace:SideDesk.Framework"`); hardcoding is forbidden
- Theme resources are referenced through the `Themes/` dictionaries (DarkTheme/LightTheme/Styles/Typography); do not hardcode colors inside controls

## Logging

- Always `Framework.RuntimeLog` (available in Release); **adding a bare `Debug.WriteLine` as the only log is forbidden** (stripped under Release = silent in production)
- For level semantics and category naming see `docs/observability.md`; new code uses the two-argument form `RuntimeLog.Info("category", "message")`
- Empty `catch { }` must not be added; when touching a file that has them, add `catch (Exception ex) { RuntimeLog.Warn(...); }` while you are there
- User-visible errors go through the UI (ThemedMessageBox); logs are the diagnostic surface, not the error surface

## Fix discipline: fix the mechanism, not the symptom

Applies to any problem (bug / doc inconsistency / broken process chain / missing rule in a template / wrong CI config):

- **Manually fixing only the current instance is forbidden** — first trace back "what mechanism is missing that let this happen" (missing rule? missing check? missing mapping? missing gate?), **fix the mechanism, and only after the mechanism is fixed patch the current instance**
- Doc scenario: trace back using the "capability ↔ doc mapping table" in `docs/workflow.md`
- General methodology and examples: see the "fix methodology" section of `docs/workflow.md`

## Gate scripts must carry self-tests (established 2026-10-18: #769)

**Every gate script must implement `-SelfTest`, and it must contain both a positive and a negative control.**

| Control | Requirement | What breaks without it |
|---|---|---|
| **Positive** | valid input must produce **zero errors** | "the judge always returns an error" also looks green — the gate appears to work while it false-positives everywhere |
| **Negative** | each kind of invalid input gets a case that must **be caught** | "the judge always returns nothing" also looks green — the gate appears to work while checking nothing |

**Both are required.** A gate with only negative controls passes even when the judge is broken-but-always-erroring; a gate with only positive controls passes even when the judge always returns empty.

### Why this rule exists (the same shape, three rounds in a row)

| Instance | Shape |
|---|---|
| #760 | the first version used `return ,$list`, so PowerShell returned the whole List as one element — "1 ADR in Chinese" (actually 36) |
| #760 | error text came out as the List type name |
| #763 | an `if/continue` short-circuit meant the second judge never saw a sample; only the first was reported |
| #602 | the orphan detector did not normalize path separators on Linux — **permanently "zero orphans", silently green** |

The common thread: **the judge was wrong but could not turn itself red.** #602 is the clearest case — it sat silently green for a long time because nobody had ever written a positive control.

### Enforcement

- Gate: `tools/check-selftest.ps1` (the 17th gate; its own `-SelfTest` has 1 positive + 3 negative + 1 boundary case)
- Registry: `gate-must-have-selftest` in `tools/rules.json`
- Reference implementation: `tools/check-registry.ps1 -SelfTest`

### Boundaries (what this cannot judge)

- **It cannot judge whether a control is correct** — an assertion existing in the source does not make it a real positive control. That layer is review's job
- **It cannot judge coverage** — 10 judges with a control on only 1 of them still passes
- **It reads shape, not semantics**: a positive assertion written as a tautology passes (catching that would require executing the gate and injecting mutations, which introduces a gate-that-runs-gates recursion)

## Giant file strategy

App.xaml.cs (~160KB), SettingsWindow.xaml.cs (~330KB), MainWindow.xaml.cs (~110KB) have already been split into partials by feature (e.g. `SettingsWindow.MyData.cs`); for "whole page"-level changes such as a settings page, instead create `Views/XxxSettingsPage.xaml` + `ViewModels/XxxSettingsViewModel.cs` ([UI-2] #72). **When adding features to these classes, create a new partial file** rather than writing back into the main file; partial naming: `<Class>.<feature-domain>.cs`.

## Commit

- Chinese conventional commits: `feat:` `fix:` `docs:` `refactor:` `chore:` `perf:` `test:`
- One thing per commit; a commit that changes text must first pass `check-i18n.ps1`

## Line-ending discipline (established 2026-09-20: after the triple autocrlf trap)

The repo's baseline blobs for C# / dictionary JSON etc. are **CRLF**, while the local `core.autocrlf=true` converts working-tree CRLF to **LF on `git add`** → a whole-file diff against the baseline (PR #41/#43 each tripped once, 22k/7.6k lines of false diff).

- **Programmatic file edits** (python/scripts) must read and write at the byte level, preserving the original line endings and BOM — a "read text → rewrite" that loses line endings is forbidden
- **Bypass conversion on add**: `git -c core.autocrlf=false add <files>` (working-tree CRLF committed as-is == baseline)
- Self-check before committing: if `git show --stat` shows whole-file-level +/- (hundreds to thousands of lines), that is a line-ending accident; stop and fix rather than push

## Branches

- Main development branch `dev`; once stable, dev→main is promoted for release; large changes go through feature branches (e.g. `restructure/ai-coding-layout`)

## Language conventions (established 2026-09-20: lesson from the #38 English title)

**Human-facing repo collaboration content must be in Chinese** — whether written by a human or auto-generated by scripts/CI:

| Scenario | Requirement | Notes |
|---|---|---|
| commit message | Chinese (see the Commit section) | existing convention |
| issue title/body | **Chinese** | including auto-created ones (e.g. [AUDIT]—the prefix may be English, the description must be Chinese) |
| PR title/body | **Chinese** | |
| docs (docs/, README, ADR) | Chinese | |
| code comments | Chinese (red line #4) | |
| workflow/step names | Chinese | |

**Not required to be Chinese** (technical identifiers, where English is the convention): branch names, code identifiers (class/method/variable), file names, log messages (RuntimeLog output; a mixed state is acceptable—logs face diagnostics, not collaboration review).

Audit enforcement: the audit-flywheel.ps1 title-language check detects recent issue/PR titles that are not Chinese (including auto-generated content) and lists them in the [AUDIT] report when found. AI collaborators note: default output is often English; self-check before generating any of the above content.

### Coverage policy for English docs (established 2026-10-18: #392 decision made permanent)

`docs/en/` is **filled in on demand, not mirrored wholesale** — it deliberately does **not** track every
document one-to-one (#392, point 4). The gate therefore only requires a **subset relation**:

| Rule | Meaning |
|---|---|
| `docs/en/` ⊆ `docs/` | An English version may only translate a document that actually exists in Chinese. **The reverse is not required**: Chinese present / English absent is a normal state (not yet translated) |
| The `NNNN` number matches across both sides | When an ADR is renumbered, the English file must be renamed too, otherwise you get "English 0035 / Chinese 0036" |

**Why not full reconciliation**: Chinese is the single source of truth and English follows it. Turning
"which files are missing" into a red gate would force every content change to also ship a translation,
and translation quality does not improve through automation — the result is machine-translated filler,
which is worse than an honest gap.

**This policy previously existed only in the body of issue #392, in no standing document** — so the
question "should the English directory be reconciled?" had no answer to point at. It lives here now,
so the gate and the document share one source.

## AI collaboration disclosure (established 2026-10-09)

**Every issue body must state the model and the AI coding tool that produced it** — write 无 (none) for purely manual work. Canonical format (the issue templates carry this section; the audit matches the field names mechanically):

    ## AI 协作声明

    - 模型：
    - AI 工具：

| Field | What to write | Examples |
|---|---|---|
| 模型 (model) | The large model that produced/edited the content; name the primary one when several were involved | `Claude Fable 5.1`, `GPT-5`, `Qwen3-Coder` |
| AI 工具 (AI tool) | The coding agent / IDE plugin that hosted it | `Claude Code`, `Qoder`, `Cursor`, `Copilot`, `无（人工编写）` |

**Why**: the issue is the attribution entry point for gaps. Without model/tool, questions like "is this class of miss specific to one tool?" or "did those misses drop after switching models?" can never be asked — attribution would rely on memory, and memory is not auditable.

**Scope**:

- New issues; auto-created ones (scripts/CI) are equally in scope — they state the generating script and model (e.g. "模型：无（脚本生成）／AI 工具：audit-flywheel.ps1")
- Existing issues are not retroactively enforced; add the section when you next edit one or link it from a PR
- Issues only; the PR side is covered by the `Co-Authored-By` trailer at the end of commits. **Exception**: a "session consumption disclosure" in a PR body/comment is equally in scope — see the subsection below

**Audit**: the "AI 协作声明" check in `tools/audit-flywheel.ps1` flags open issues created on or after the rule's effective date (2026-10-09) that lack the fields.

### Session consumption disclosure (established 2026-10-10; lesson in #621)

When a scheduled task or AI session states "how many tokens this session consumed" in a PR body/comment (required by the `gitub-*` scheduled-task skills), the figure **must be the real consumption**, split into input/output:

| Figure | How to compute |
|---|---|
| Cached input | Σ `message.usage.cache_read_input_tokens` |
| Uncached input | Σ `message.usage.input_tokens` + `message.usage.cache_creation_input_tokens` |
| Output | Σ `message.usage.output_tokens` |

- Source: this session's transcript (`~/.claude/projects/<project-dir>/<sessionId>.jsonl`) — for every assistant message take `message.usage`, **dedupe by `message.id`** (one API response is written as several lines), then sum.
- **Never** pass off `get_usage`'s "context usage" as consumption: that is the window fill at the moment of writing, 1–2 orders of magnitude away from cumulative consumption (measured in #621: the round-five body said 98,031 while real consumption was 3,039,402). Window usage may be stated, but only when **labelled as window usage** and listed separately — never called "token consumption".
- A hit count far exceeding the context window is normal: every request resends the whole context; cached portions are billed at a discount but still count as tokens. That is the dimensional gap between "consumption" and "window usage".
- Format (the literal Chinese shape, since PR bodies are written in Chinese per the language conventions): `本会话 token 消耗：缓存命中输入 X／未命中输入 Y／输出 Z，合计 N（会话内 M 次请求）`

**Audit**: the machine can only check **field completeness** — if a PR body carries a session consumption disclosure, it must contain all three fields (cached / uncached / output; the `tools/audit-flywheel.ps1` session-consumption-disclosure check). It cannot verify the numbers themselves (CI has no session transcript) — the check does not pretend otherwise.
