# ADR-0008: Environment Adaptation Layer—System Preferences (accessibility) × Size Tiers

> **English edition.** Source of truth: [0008-adaptive-environment.md](../../decisions/0008-adaptive-environment.md) (Chinese). Translated 2026-10-07. The Chinese version is authoritative; this translation follows on a best-effort basis.

- Date: 2026-09-20
- Status: Accepted
- Related: issue #48; baseline source: the real Codex responsive system collected by reCodex; builds on ADR-0007 (theme v2)

## Background

A user asked "is Codex's resolution adaptation worth borrowing". Audited both sides (full data in issue #48):

**How Codex actually does it** (Chromium 151 CSS measured): container queries ×95 (by component container width rather than viewport) >
media-query breakpoints; `forced-colors` ×16 (high contrast), `prefers-reduced-motion` ×72, `reduced-transparency`,
`hover` capability detection; the `browser:` desktop-shell variant; the `--corner-radius-scale` scaling factor.

**This repo's status quo**: DPI scaling comes free at the system level (Per-Monitor V2 + WPF DIP, no borrowing needed);
**high contrast / reduced motion / text scaling are all missing** (zero hits measured); size adaptation has zero hits (panel width is a fixed DIP).

## Decision

### L1 Accessibility Trio (`Framework/SystemPreferences` + `Framework/Motion`)

| Item | Detection | Application |
|---|---|---|
| **High contrast** | `SystemParameters.HighContrast` (`StaticPropertyChanged` in real time) | `ThemeManager.ApplyHighContrast()`: SystemColors override 20 visible color keys; **background forced opaque** (semi-transparency dilutes contrast); `RaiseThemeChanged` drives window repaint (the window background is a snapshot-style SolidColorBrush, not a DynamicResource); highest priority (applied after theme restore), restoring the user theme when turned off |
| **Reduced motion** | `SystemParameters.ClientAreaAnimation` (real time) | the `Motion.Fade(ms)` helper (reduced motion→0, 3 C# animation sites) + the `UiAnimDuration` resource key (2 XAML Storyboard sites, type Duration—DynamicResource does not do type conversion) |
| **Text scaling** | `HKCU\...\Accessibility\TextScaleFactor` (100~225 → 1.0~2.25, clamped out of range; read at startup) | merged into the font-size merge pipeline (below) |

**E2E seams** (ADR-0003 pattern): `SIDESK_FORCE_HC=1` / `SIDESK_FORCE_REDUCE_MOTION=1` / `SIDESK_TEXT_SCALE=150`—
verify without touching system settings (all three were verified on a real machine this way).

### L2 Size Tiers (the WPF equivalent of Codex container queries)

- **Font-size merge pipeline**: `base × theme factor(v2) × system text scale × size tier`
  (`ThemeManager.ApplyFontScale()`, re-invoked after any one changes; with v1 / no theme the theme factor = 1 and the pipeline still applies)
- **The tier uses the "docked resting width" rather than the floating transient** (`ComputeTierScale(restingWidth)`):
  `<90 → 0.92 compact / 90–159 → 1.0 standard (the historical default appearance, zero change) / ≥160 → 1.08 relaxed`
  —the same principle as issue #42's "width determines text volume"; avoids font-size jitter on hover-expand
- Update timing: startup + layout rebuild (`UpdateTierFromSettings`, no-op when the value is unchanged)

## Consequences

- Positive: three system-level preferences go from "zero handling" to "full adaptation"; Codex's container idea lands as sidebar width tiers;
  all color-tone / font-size modifications go through the merge pipeline (later spacing tokenization can hook the same pipeline)
- Negative (honest boundary): text scaling is read at startup (the registry has no stable change event; changing it at runtime requires a restart);
  spacing (padding) is not tokenized—tiers currently drive only font size, and full density control awaits a later sweep
- Zero regression: the default environment (no HC / no scaling adjustment / width 105) = the existing appearance is bit-for-bit unchanged (tier=1.0, scale=1.0, motion=default)
