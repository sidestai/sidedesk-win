# Issue deduplication (vector similarity)

> **English edition.** Source of truth: [issue-dedup.md](../issue-dedup.md) (Chinese). Translated 2026-10-10. The Chinese version is authoritative; this translation follows on a best-effort basis.

**What it is**: when an issue is created or edited, it is compared against every open issue in this repository by vector similarity, yielding "likely duplicate / related" candidates ([#583](https://github.com/gozhhu/sidedesk-win/issues/583)).

**Why it exists**: `docs/workflow.md` and #576 both require "check for duplicates before opening an issue; if one exists, append to it" — but that step had **a rule and no tool**, so it relied on a human scrolling the open list and remembering. GitHub's own search is lexical: rephrase a symptom and it finds nothing, while real duplicates are precisely the "same root cause, different words" case. The cost shows up as one root cause split across several issues, the fix landing in only one of them, and the other lingering until it ends as a "merged while red" or leftover state (#564, #565).

The engine lives in the gateway sidecar at `gateway/src/dedup/`. All four entry points share one set of judgments — shared judgment matters, because "local says duplicate, CI says no" is worse than having no tool.

## Four entry points

| Entry point | Command / mechanism | When |
|---|---|---|
| CLI | `node gateway/src/dedup/cli.ts check --title … --body …` | Before opening an issue; `--number N` checks an existing one |
| Full scan | `node gateway/src/dedup/cli.ts scan` | Periodic review: cluster open issues that match each other |
| MCP tool | `node gateway/src/mcp-server.ts` (stdio MCP server) | Coding agents call `check_issue_duplicate` themselves |
| Issue event | `.github/workflows/issue-dedup.yml` | On issue open/edit, comment the similar issues in place |
| PR gate | the "查重门禁" step in `verify.yml` | Blocks when an issue the PR closes duplicates another open issue |

MCP client configuration (Claude Code shown; the token needs repo read access):

```json
{
  "mcpServers": {
    "issue-dedup": {
      "command": "node",
      "args": ["<repo path>/gateway/src/mcp-server.ts"],
      "env": { "GITHUB_REPOSITORY": "gozhhu/sidedesk-win", "GH_TOKEN": "<token>" }
    }
  }
}
```

Two tools are exposed: `check_issue_duplicate` (`title` / `body` / `number` / `repo`) and `scan_open_issues`.

## Three embedding backends

| Backend | Implementation | Cost | Capability |
|---|---|---|---|
| `local` (default) | built-in zero-dependency encoder: characters n-gram feature hashing + sublinear TF | no dependencies, no network, no key | **lexical** overlap (including Chinese bigrams) |
| `ollama` | local ollama `POST /api/embed` | needs a local model (default `bge-m3`) | semantic |
| `api` | OpenAI-compatible `POST /embeddings` | needs a key (`SD_DEDUP_API_KEY`) | semantic |

**Why the default is not a real model**: every entry point must work out of the box, and the environment here is a sidecar with zero npm runtime dependencies, a 500 MB Actions storage quota, and no vector API key in CI. Any default that needs a model download or a key would make "check before opening" unworkable.

**Downgrade happens before the batch, never inside it** (`resolveEmbedder` in `embed.ts` probes once): switching backends mid-batch puts vectors from two spaces into one comparison — which does not error, it just reports silently wrong similarities. The reason for any downgrade is carried along with the result, never silent.

## Capability boundary (measured, not guessed)

Cosine scores for synthetic positives/negatives on the `local` backend (measured 2026-10-10):

| Case | Similarity |
|---|---|
| Near-verbatim restatement of the whole issue | 0.99 |
| Slightly reworded title, same body | 0.90 |
| Same title, rewritten body | 0.81 |
| Same title, short and unrelated body | 0.58 |
| Different bug, shared terminology (noise ceiling) | 0.43 |
| Highest pair in the real corpus (same topic, not a duplicate) | 0.37 |
| Same topic, different problem | 0.11 |
| **Same problem, paraphrased** | **0.04** |

That last row is the important one: **`local` scores a paraphrased duplicate at nearly zero — below unrelated pairs.** It catches "the same sentence, re-punctuated or slightly reworded"; it cannot catch "same root cause, different words". That is the boundary of a lexical encoder, and no threshold tuning moves it. Catching semantic duplicates requires `ollama` / `api`.

Thresholds are therefore **per backend** (`BACKEND_THRESHOLDS` in `gateway/src/dedup/check.ts`, annotated with the calibration). `local` uses `duplicate 0.52 / related 0.44`: above the 0.43 noise ceiling, below the weakest positive at 0.58, deliberately conservative — a false positive (telling someone to merge two different issues, or blocking a PR) costs far more than a miss. The semantic-backend defaults are empirical and **not measured on this machine** (no ollama, no key): re-check the distribution with `scan` and override in `tuning.json` before relying on them.

## Text assembly (title weighting)

The embedded text is **title × 2 + first 300 characters of the body**, not "title + full body". This came out of measurement:

- With the title appearing once, a genuine duplicate (same title, rewritten body) scores only 0.49 overall — **indistinguishable from shared-terminology noise (0.43–0.53)**, so no threshold works;
- Title weighting plus a short body raises it above 0.58 while noise stays below 0.43, which is what makes a threshold possible.

The body is truncated not to save tokens but to keep it from outweighing the title: body length varies per issue, and letting it dominate means verbosity dilutes what the issue is about. **The text being checked must go through the same assembly** (`composeIssueText`) — weighting only the corpus is a silent regression: scores are still produced, just too low to catch anything.

## Configuration

Precedence: **explicit arguments > environment variables > `tuning.json` > built-in defaults**.

| Where | What goes there | Why that layer |
|---|---|---|
| CLI flags | the experiment at hand (threshold, backend, K) | one-off, never committed |
| Environment | machine/CI-specific: `SD_DEDUP_API_KEY`, `SD_DEDUP_API_URL`, `SD_DEDUP_API_MODEL`, `SD_DEDUP_OLLAMA_URL`, `SD_DEDUP_OLLAMA_MODEL`, `SD_DEDUP_BACKEND`, `SD_DEDUP_CACHE` | credentials and endpoints do not belong in the repository |
| the `dedup` section of `src/SideDesk/resources/tuning.json` | team-level calibration: `backend` / `topK` / `maxBodyChars` | parameters live in data (#78), edits take effect immediately |
| `BACKEND_THRESHOLDS` in code | per-backend default thresholds | tied to the backend; in the data layer one edit would affect every backend |

`apiKey` **deliberately stays out of `tuning.json`**: that file ships with the app and is committed.

Repo and credentials: `--repo` (or `GITHUB_REPOSITORY`), `GH_TOKEN` / `GITHUB_TOKEN`. The corpus is fetched over GitHub REST (`fetchOpenIssues`), **not via the gh CLI** — a gate has already gone red repository-wide because a node lacked that binary (#568).

## Cache

Vectors are cached in `gateway/.cache/issue-dedup-embeddings.json` (gitignored; `SD_DEDUP_CACHE=none` disables it). An entry hits only when **both the number and `updatedAt` are unchanged** — editing an issue changes its body, so keying on the number alone would keep feeding stale vectors into comparisons.

The cache is **keyed by the embedding backend fingerprint** (`Embedder.id` includes backend, endpoint, and model): a different backend is a different vector space. On fingerprint mismatch the whole file is discarded rather than compared entry by entry — comparing across spaces produces confidently wrong results, the hardest kind to notice.

## Output and wording

- The report states its criteria (backend, thresholds, corpus size, the similarity numbers). A high similarity without its criteria cannot be argued with, and an unarguable conclusion is noise.
- The wording always says "**this is a hint, not a verdict**" and suggests the action (same problem → append to the earlier issue; merely shared terminology → ignore).
- `scan` reports each cluster's **weakest edge** (the lowest pairwise similarity inside it): a low value means the cluster is chained together and may mix different problems.
- Comments are **idempotent** (marker anchor + in-place edit; no write request when nothing changed), and **no new comment is posted when there are no matches** — "no duplicates found" under every new issue is pure noise — though a previously posted one is rewritten so a stale conclusion does not linger.

## The PR gate is fail-open

The gate fails (exit 1) only on a **real duplicate finding**. Infrastructure failures — corpus or backend unavailable, `gh` unable to read the PR — pass through with the reason printed. The precedent here (#568, #501) is a network-dependent gate turning CI red repository-wide, which stalls everyone to prevent a missed reminder. Skips are never silent.

## What it does not do

- **It never closes or merges issues**: similar is not the same, and that call belongs to a human.
- **It does not judge whether an issue should exist**: it only answers "is there an existing issue that looks like this".
- **The MCP tool never writes issues**: it reads the corpus and returns a conclusion; writes stay in human hands.

## Related

- Engine: `gateway/src/dedup/` (`embed` / `similarity` / `corpus` / `check` / `report` / `notify` / `cli`)
- MCP server: `gateway/src/mcp-server.ts`; HTTP endpoint: `POST /dedup/check`
- Process: `docs/workflow.md` (issue → branch → CI → merge), `docs/conventions.md` (AI collaboration declaration)
- Neighbouring mechanisms: `tools/check-pr.ps1` (PR linkage audit), `tools/close-issues-on-dev-merge.ps1` (close keywords; the dedup gate consumes the same text)
