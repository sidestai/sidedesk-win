# ADR-0022: Style Aggregation and Minimal Declaration for Declarative UI — Single-Source Defaults, Semantic Style Classes, Layout Presets

> **English edition.** Source of truth: [0022-declarative-ui-style-aggregation.md](../../decisions/0022-declarative-ui-style-aggregation.md) (Chinese). Translated 2026-10-07. The Chinese version is authoritative; this translation follows on a best-effort basis.

- Date: 2026-09-30
- Status: **Landed** (`presets.v1.json` + the G7 style-aggregation lint are in effect; #143 closed)
- Related: issue #136; ADR-0017 (declarative UI, whose §2/§4 this ADR **expands**); ADR-0020 (single source of truth for contracts, whose "data as source, both sides as artifacts" form this ADR **follows**); ADR-0021 (gate table, whose G7 segment this ADR **expands**)
- No superseding relationship

## Background

When plugin developers write card UIs, the measured declaration profile (2026-09-30, 13 existing cards: 74 nodes / 239 props):

| Redundancy source | Measurement | Nature |
|---|---|---|
| Restating defaults | `Text.color` ×25 of which `text.main` ×4 (the renderer already has this default); `Text.alignV: center` ×10 | Pure noise |
| Declarations forced by missing defaults | `Text.size` ×25 (**25/25 all declared** — the renderer's size has no default = falls to inheritance, untrustworthy); MetricCard `fg`+`size` identical every time | Design gap |
| No aggregation for high-frequency combinations | Of Text's color+size+weight pairings, **only 2 of 14 occur ≥3 times** (muted+smallPlus ×7, muted+tiny ×3), a very heavy long tail; the "label + value row" structure repeats in screen-time ×2 etc. | Aggregation gap |

The proposal once estimated "props -43%," **but the actual pairing statistics refuted it**: the real coverage of the style layer is only 20/239. This ADR adopts the corrected honest figure (about **-20%**, see §5), and states clearly: **slimming existing cards is a secondary benefit; the primary benefit is the marginal declaration cost of plugin cards** — with trustworthy defaults + one preset + one style word, a plugin list card goes from ~20 declarations to ~6.

## Decision

### 1. Defaults go into the registry as **data**, not code (following ADR-0020's form)

`presets.v1.json` gains a `defaults` section as the **single source of truth for defaults**:

```json
"defaults": {
  "Text.size": "body",
  "MetricCard.fg": "text.main",
  "MetricCard.size": "smallPlus"
}
```

- **The renderer reads the registry** for defaults (the `fallback` parameter of `ApplyTokenSlot` is fed by the registry) — default-value literals no longer appear in C#;
- **The G7 lint (§4) reads the same** to check "restating the default" — one criteria in two places (the same as ADR-0019 §5's division);
- `Button`/`Toggle` **are deliberately not in the table**: they use Controls.xaml implicit styles (a gap intentionally left at UiValueSlots.cs:173); setting local values instead overrides the theme. This table includes only slots where "the renderer should have had a default but didn't"; v1 is frozen to the three above.

### 2. `style:`: semantic style classes (Text only, vocabulary frozen)

Text gains a `style` prop (choice): only combinations measured ≥3 times qualify; **v1 freezes two**:

| style | Expansion | Measured count |
|---|---|---|
| `hint` | color=text.muted, size=smallPlus | 7 |
| `micro` | color=text.muted, size=tiny | 3 |

- **No leniency**: giving a `style` and then also `color`/`size` = ERROR (two sources fighting is more dangerous than redundancy, same philosophy as ADR-0017 §2). `weight` does not conflict and may coexist;
- **Vocabulary-freeze discipline**: adding a style requires meeting "measured pairings ≥3 times" and providing the statistics in an ADR revision — better to omit than to over-include; the pairing long tail (11 kinds, one each) is never adopted;
- Bound values (user runtime data like `{item.labelColor}`) **do not belong** to the aggregation surface — the gate governs declarations, not user configuration (the existing boundary of ADR-0017 §4).

### 3. `preset:`: layout presets (presets section, v1 includes only one)

The "label + value row" is the only measured structure reused across cards:

```json
"presets": {
  "listRow": { … Grid("*,auto") + alignV center + row spacing + inline text styles … }
}
```

- A node-level `preset: listRow` is expanded by the renderer into a **property bundle with a child skeleton** — the user provides only the binding paths;
- **A preset is data, not code**: host-defined, distributed with the package, validated by the gate against the same whitelist as `nodes.v1`; plugins **may use but not define** it (no plugin logic runs on the render path; ADR-0017 §5's capability minimization unchanged);
- **Rejecting `statTile`**: MetricCard's triple use is eliminated by §1's defaults (-6 props); a second mechanism is not needed. v1 preset count = 1, likewise under the freeze discipline (a new one requires measured reuse across ≥2 cards).

### 4. G7 lint: **no new script**, one check segment of `check-ui-yaml.ps1`

- Criteria: declared value == `defaults` table value = **WARN** (counted into the existing WARN accounting; zero baseline — after the write-back migration the existing count should be 0, and new occurrences are directly visible);
- Location and gate-table accounting go into ADR-0021's table (the G series is followed, no separate script file — the gates themselves carry maintenance cost too);
- Both paths aligned (ADR-0021 §2 rule): the fast path by property name, the authoritative path by node type, both reading `presets.v1.json`.

### 5. Quantitative acceptance (corrected)

| Item | Before | After |
|---|---|---|
| Total props of the 13 existing cards | 239 | ≈190 (**-20%**) |
| usage-stats (already minimal) | 2 | 2 (does not harm the minimal card) |
| system-monitor | 15 | 9 |
| screen-time-list | 19 | ~9 |
| Plugin list card (newly written) | ~20 | ~6 |

## Consequences

**Benefits**
- The minimal declaration path for plugin developers holds: binding + preset + style, without needing to know color/size token names.
- Defaults go from "invisible knowledge in the renderer" to registry data, gate-checkable and document-generatable.
- Restating the default now has a red light (G7), and the declaration surface has a mechanism for only decreasing.

**Costs and boundaries**
1. `style`/`preset` are new contract surfaces, **expensive to change once frozen** — the vocabulary-freeze discipline is the main line of defense;
2. The renderer gains a "default/preset expansion" layer, whose failure mode is expansion errors — preset expansion must have positive tests (render-artifact type assertions, same as the drift lock);
3. The 13 existing cards need a one-time write-back migration (props decrease-only as the acceptance criteria); after this, G7 stays at zero tolerance;
4. `presets.v1.json` joins the scan surfaces of two gates — the alignment rule (ADR-0021 §2) is annotated in both sides' code.

## Open / Deferred

- **Plugin envelope** (the PluginHost container: background/padding/title slot/empty state provided by the host) → with the PluginHost landing batch; this ADR only records the interface direction;
- Whether `preset` may carry **parameterized slots** (e.g. overridable row spacing) → not in v1 (YAML cannot express it; wait for real demand);
- Semantic style classes for Button/Toggle → wait until measured pairings appear (the current ×3 `text.onDark` is a red-card special case — card-container semantics, not button semantics).

## Revision (2026-09-30, when listRow landed): admission evidence for the first preset

§3's preset-admission rule "a new one requires measured reuse across ≥2 cards" **was blocked on the very first preset**: measured across the whole codebase, only screen-time's **list view** row structure matched completely (the category view is three columns with color blocks; data-dashboard is vertically stacked double text with color/size as user-bound values, uncollapsible into a static skeleton).

Executing the rule literally = v1 has zero presets, and §3's reason for existing (plugin list card ≤6 declarations, #143 acceptance criterion 5) comes to nothing. Revised to a two-stage admission evidence:

- **The first preset** (listRow): admission with a motive (#143 acceptance criterion 5: plugin list card declarations ≤6) + at least one existing card measured (screen-time-list: inline 12 props → 4);
- **From the second onward**: still requires measured reuse across ≥2 cards; the discipline is unchanged.

The style vocabulary's "measured pairings ≥3" discipline is unaffected by this revision.
