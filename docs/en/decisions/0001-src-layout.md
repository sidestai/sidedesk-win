# ADR-0001: src/ Layout and AI Coding Scaffolding

> **English edition.** Source of truth: [0001-src-layout.md](../../decisions/0001-src-layout.md) (Chinese). Translated 2026-10-07. The Chinese version is authoritative; this translation follows on a best-effort basis.

- Date: 2026-09-19
- Status: Implemented (branch `restructure/ai-coding-layout`)

## Background

The main project's 79 source files were flattened in the repository root; there was no AGENTS.md/CLAUDE.md/.claude/.qoder, and AI tools (Claude Code CLI, Qoder IDE) had to re-familiarize themselves with the project structure every session. Documentation was scattered (the README was release notes).

## Decision

1. Move the entire main project into `src/SideDesk/` (csproj + all source + runtime resources), leaving only docs/config/plugins/tools at the repository root.
2. Establish standard AI Coding scaffolding:
   - `AGENTS.md` (natively recognized by Qoder, a cross-tool standard) + `CLAUDE.md` (`@AGENTS.md` import, single source of truth)
   - `.claude/` (settings + commands), `.qoder/rules/` (progressively loaded by activation type)
   - Reorganize `docs/` by "one file, one topic"; the entry document holds only the documentation map, read on demand by AI (progressive loading, high cohesion, low coupling)
3. Remove `.qoder` from .gitignore; rules are shared with the repository.

## Key Invariants (must be preserved during the refactor)

- The csproj uses **pure glob** references: moving the entire tree leaves pack URIs / relative Source / Content paths unchanged—do **not** move the csproj and source separately
- All runtime paths are based on `AppContext.BaseDirectory`, independent of the source tree layout
- `PluginBuildService` uses Roslyn in-memory compilation and does not reference the csproj; changing the plugin project path affects only 3 plugin csproj files + slnx
- The i18n scripts locate the repository root via `$PSScriptRoot\..\..`; the source directory prefix is hardcoded in script variables

## Consequences

- The root directory drops from 80 files to 7 items; the AI context entry point (AGENTS.md, ~60 lines) is far smaller than a full-directory scan under the old layout
- Build output paths change: SystemCleaner outputs to `src/SideDesk/bin/.../plugins/` (csproj already synced)
- The scan exclusion regex in `tools/i18n/gen-keymap.ps1` must include `src\SideDesk\(obj|bin|langs)`, otherwise build artifacts get scanned into the key table
