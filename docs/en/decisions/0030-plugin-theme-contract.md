# ADR-0030: Plugin Theme Contract — native via PluginTheme binding, HTML via `--sd-*` variable injection

> **English edition.** Source of truth: [0030-plugin-theme-contract.md](../../decisions/0030-plugin-theme-contract.md) (Chinese). Translated 2026-10-07. The Chinese version is authoritative; this translation follows on a best-effort basis.

- Date: 2026-10-07
- Status: Accepted (native side landed with #362; HTML side with #364)
- Related: issues #362 (native plugin contract), #364 (HTML plugin variable injection); ADR-0017 (tokens.v1.json single source of truth), ADR-0007 (theme v2 style layer), ADR-0022 (default values / semantic style aggregation)
- Supersedes: nothing

## Background

An audit (2026-10-07) found that plugin-facing visual values had **no contract at all**:

- **native DLL plugins**: the host exposed only the two strings `PluginHostInfo.Theme/Language`; plugin UI relied on directly `new`-ing WPF controls or hand-written XAML. Even SystemCleaner, the most careful case, only reverse-looked up 4 keys via `TryFindResource("BrushTextMain")` as a snapshot, with no change subscription, and still hardcoded 6 colors in progress bars/buttons; DeskClock/HelloWorld were fully hardcoded.
- **HTML plugins**: the host sent only a `?theme=dark|light` flag; the three plugins each invented their own `--bg/--accent` variables under `:root[data-theme]`, with mutually different values and no mapping to the host palette.

The root cause was not careless plugin authors but that **the host offered no contract to follow** — while the vocabulary already existed: `tokens.v1.json` (ADR-0017 §2), the single source of truth for "semantic name → theme resource key", shipped with the package and shared by CI and runtime.

## Decision

### 1. Two channels, one vocabulary

| Channel | Mechanism | Liveness |
|---|---|---|
| native DLL | `PluginTheme.Bind(el, prop, token)` (`Services/Plugins/PluginTheme.cs`), backed by `SetResourceReference` | **live** (the dynamic reference resolves up the visual tree to Application resources; theme switches refresh automatically) |
| HTML | the host injects `--sd-*` CSS variables into `:root` (`--sd-text-muted` etc., semantic name `.` → `-`); the `themeChanged` event carries the full updated map | **live** (setProperty applies immediately) |

Token names are verbatim identical on both sides (`text.muted` ↔ `--sd-text-muted`), both read `tokens.v1.json`; a token added for either side is automatically available to the other.

### 2. Bind first, snapshot as fallback

- `Bind` is the first choice: plugins subscribe to no events and never worry about theme-switch timing.
- For non-dependency-property scenarios (custom drawing, DrawingContext, ProgressBar alert-state switching) use the `GetBrush`/`FontSize`/`Radius` snapshot accessors — the docs state plainly they must be re-fetched on `PluginHostInfo.Changed`.
- **Unknown tokens silently fall back** (Bind skips; snapshots return the fallback), never throwing — this is the mechanism for plugins to stay compatible with older hosts, a different philosophy from ADR-0017 §1's "no leniency": that one governs declarations on the host's rendering path; this one governs out-of-process binary compatibility for plugins.

### 3. Styles over templates

`PluginTheme.Style("button.primary")` lets plugins attach host-packaged styles (with hover/pressed/disabled states and radius tokens) — plugins **no longer write their own ControlTemplate**. The SystemCleaner conversion proved it: a custom button template (3 hardcoded greens + radius literals) deleted wholesale.

### 4. Vocabulary growth goes through the constant section

The "healthy / over-limit alert" semantic colors plugins need are collected into tokens.v1.json's constant section (`status.success`/`status.danger`, values from ADR-0007's Codex color-scale tokens); plugins cannot define custom tokens (consistent with ADR-0017 §5's capability minimization).

### 5. HTML backward compatibility

The `data-theme` attribute keeps being sent; plugins reference with fallback, e.g. `var(--sd-bg, var(--bg))` — older hosts (no injection) and unconverted plugins behave exactly as before.

## Consequences

- Positive: plugin visuals can follow host theme switches uniformly for the first time; native/HTML share one vocabulary, and contract docs (plugins.md / html-plugin-spec.md §7) can machine-generate the token list; SystemCleaner becomes the reference implementation
- Negative / boundaries:
  - the `--sd-*` injection list is a new contract surface — renaming variables after it settles is expensive — hence full injection of tokens.v1.json rather than cherry-picking
  - market samples like DeskClock/HelloWorld still use the old hardcoded style; they are teaching-sample legacy, migrating opportunistically (not blocking this ADR)
  - the host's own WebView2 pages (MarketWindow/LoginWindow etc.) could benefit from the same mechanism — not done this time, waiting for real demand
