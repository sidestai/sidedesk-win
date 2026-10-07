# Code object registry (registry.json)

> **English edition.** Source of truth: [registry.md](../registry.md) (Chinese). Translated 2026-10-07. The Chinese version is authoritative; this translation follows on a best-effort basis.

**What it is**: a machine-readable inventory of first-class objects across the repo + an AI awareness entry point. A new session reading this single file gets the object index without rescanning the whole repo; CI uses `tools/check-registry.ps1` to do **bidirectional orphan detection** — an unregistered code object cannot pass the gate, and an entry pointing at a deleted object cannot pass either.

**Why**: i18n keys (keymap↔dictionary) and plugins (plugin.json self-describing) long ago proved the paradigm "new objects are always registered"; registry extends it to Settings settings items, Services service classes, RuntimeLog categories, and environment resources.

## Registration rules

- **Register identity and pointer only**: `name` / `file` / `summary` (one sentence) / `docRef` (related doc; may be empty, but if set it must exist)
- **Do not register state**: volatile data such as size, line count, and version numbers does not go in the table (lesson: the file-map's size column went stale before it was fixed)
- New public Settings property / public Services class / **public UI type** / new log category → register in registry.json **in the same commit**
- Deleted/renamed object → clean up the entry in sync (the gate's bidirectional detection will catch it)

### Per-section scope differences (clarified 2026-10-02 when `uiTypes` was added)

`services` takes `class`, `uiTypes` takes `class` / `record` / `struct` — the different scope is **intentional**, not an oversight:

- `services` is a list of "service classes", and class is their only form;
- `uiTypes` is a list of "first-class citizens of the declarative UI layer" (ADR-0017). That layer's contract surface is **largely carried by `record`** (`NodeSpec` / `PresetSpec` / `PropSpec` / `UiNode` / `PieSliceData` / `CardEntry`); taking only class would leave registry, as an "AI awareness entry point", missing a corner of the whole layer — which is exactly why this node was added;
- Neither section takes `enum` / `interface`: they are not locatable objects, and registering them only adds maintenance burden (measured: 19 unregistered `enum`/`interface`/`record` under Services/; deliberately left untouched this time to avoid incidentally expanding the existing baseline).

## Section structure

| Section | Content | Gate |
|---|---|---|
| `settings` | public auto-properties of Settings.cs | bidirectional orphan detection |
| `services` | public classes under Services/ | bidirectional orphan detection |
| `uiTypes` | public class/record/struct under `src/SideDesk/UI/` | bidirectional orphan detection |
| `logCategories` | RuntimeLog categories actually used in code (bracket tags or the first argument of the two-argument form) | bidirectional orphan detection |
| `decisions` | ADR index under `docs/decisions/` | file path existence |
| `resources` | domains / update sources / secrets (name only) / release environments / bundled resources / cross-process contracts | source path existence |

## Validation

```powershell
powershell -ExecutionPolicy Bypass -File tools/check-registry.ps1   # one of the CI script gates (list in AGENTS.md), passes only on exit 0
```

Common causes of red: a new object is not registered; the table is not cleaned up after an object is deleted; docRef points at a deleted/renamed doc.

## Historical baseline

The initial table was bootstrapped from code by `tools/archive/gen-registry-bootstrap.py` (2026-09-20, [FLY-3]); maintained manually since then, enforced by the gate.
