# ADR-0007: Theme v2—Style-Layer Activation (font/corner radius follow theme switching) and Codex Style

> **English edition.** Source of truth: [0007-theme-v2-style.md](../../decisions/0007-theme-v2-style.md) (Chinese). Translated 2026-10-07. The Chinese version is authoritative; this translation follows on a best-effort basis.

- Date: 2026-09-20
- Status: Accepted
- Related: issue #46; style baseline source: `reCodex/reverse` + `reCodex/ui-harvest` (collected from the real Codex app)

## Background

Audit (issue #46) conclusions:
- **Color is already uniformly decoupled**: 31 resource keys centralized in `Themes/*.xaml`; 517 `DynamicResource` usages and 0 `StaticResource` on the consumer side;
  `ThemeManager.ApplyTheme` derives 24 keys from 12 JSON color fields; 10 built-in themes.
- **Style (font / corner radius / spacing) is not decoupled**: the JSON's `font.*` and `layout.*` are **dead fields** (defined but not applied);
  `FontFamily` is not resourced; corner radii are 172 scattered literals (XAML 86 + C# 86).
- User requirement: the current style and an **OpenAI/Codex UI style** should be switchable.

## Decision

### 1. Version Gating: v1 = color, v2 = color + style (key compatibility design)

`JsonTheme.Version` upgrade semantics: **v1 themes (the 10 historical ones) behave and look exactly as before** (dead fields stay ignored);
**v2 themes enable the style layer**: `ApplyTheme` additionally applies, when version ≥2—
- `FontFamilyMain` (font family, hooked onto all Window/ContextMenu/ToolTip via the App.xaml implicit style)
- 11 `FontSize*` keys scaled proportionally by `font.size / 13`
- four corner-radius tiers `CornerRadiusSmall/Medium/Large/XLarge`: with `layout.cornerRadius` as Medium, extending one tier up and down

We do not "activate all theme fields": the historical themes' `cornerRadius` (ranging 4~12) would, once applied, change the appearance of the existing 10, violating the zero-regression requirement.

### 2. Corner-Radius Tokenization (4 tiers, defaults = the current dominant values)

`CornerRadiusSmall/Medium/Large/XLarge` default to 4/6/8/10, exactly corresponding to the dominant historical literal values;
sweep 130 literals (XAML→`{DynamicResource}`, C#→the `Services.ThemeTokens.Radius(literal)` helper,
falling back to the literal when the resource is unavailable so unit tests / designer behavior stays unchanged). Special values (shapes like 2/14/15/32/36) remain literals.

### 3. The Codex Theme Uses Real Extracted Values (not impressions)

The style baseline comes from reCodex reverse-engineering of the real Codex app styles (Chromium 151 CSS, `ui-harvest/output/asar-src`):

| Dimension | Value | Source |
|---|---|---|
| Background / overlay | `#181818`(gray-900) / `#212121`(gray-800) | `--color-background-surface` |
| Foreground | `#DFDFDF`(gray-150, not pure white) | `--color-text-foreground` |
| Border | semi-transparent white hairline (8~16% white) | `--color-border: #ffffff14` |
| Accent | blue `#339CFF` / secondary blue-100 `#99CEFF` / green `#40C977` / orange `#FF8549` / purple `#AD7BF9` / red `#FA423E` | color-scale tokens |
| Font | `Segoe UI` + CJK fallback, base **14px** | `--font-sans-default` / `.875rem` base |
| Corner radius | 6px base (real tokens xs2/sm6/md8/lg10) | `--radius-*` |

### 4. Deliberately Not-Activated Fields

- `backgroundOpacity`: sidebar transparency is the user's **personal preference** in settings (Settings.BackgroundOpacity),
  and the theme should not seize control and override it—the field continues to be unconsumed.

## Consequences

- Positive: style-level switching (color + font + corner radius change as a whole); C# dynamic control corner radii follow the theme for the first time; the theme system becomes a complete style system
- Negative: spacing (padding/spacing literals) is not tokenized—Codex's "compact feel" is carried mainly by font + corner radius + color scheme;
  the spacing sweep is left as follow-up (an issue #46 leftover)
- Zero regression: v1 themes + the no-theme default path are visually unchanged (guaranteed both by gating + default token values)
