# ADR-0012: Wiring primitives and the wiring gate—keeping every new UI feature from re-hitting the same pitfalls

> **English edition.** Source of truth: [0012-ui-wiring-primitives.md](../../decisions/0012-ui-wiring-primitives.md) (Chinese). Translated 2026-10-07. The Chinese version is authoritative; this translation follows on a best-effort basis.

- Date: 2026-09-22
- Status: Partially implemented (the gate has landed; primitive extraction is pending, acceptance metrics at the end)
- Related: issue #88, ADR-0011 (UI componentization), `docs/markdown-preview.md`, `docs/ui-componentization.md`

## Background

A user asked: "Should the whole project's window loading / module decoupling be managed and wired uniformly, to prevent (the same kinds of) problems from recurring when building new features?"

The trigger was four consecutive failures on 2026-09-22 while building sticky-note Markdown rendering: preview initialization hanging (layered window + visual host + template composition surface), the preview background turning dark red (WPF `#AARRGGBB` used as CSS `#RRGGBB`), the toggle button arriving late (first initialization taking hundreds of milliseconds to 1.5 seconds), and `main.ico` being added to resources but missing from the csproj declaration.

Do a health check before deciding (the data is first-hand measurement):

| Seam | Evidence |
|---|---|
| **WebView2 host** | **Built once each in 5 files, 1212 lines total**; `WebResourceRequested`/`WebMessageReceived`/`AddWebResourceRequestedFilter` each repeated 4 times, `PostWebMessageAsJson` 3 times, virtual host mapping + cleanup 2 times |
| **Theme coloring** | Three accidents in three rounds: #80 popup text fell back to the system default black → #83 the hotkey row escaped the color scheme → #87 the preview background turned dark red (cross-domain color-order error) |
| **Shipped resources** | Missed once this round (main.ico undeclared); 1 pre-existing gap (`sqlite-vec/vec0.dll` lacks `-text` protection) |
| **Contrast: i18n / registry** | Both are "documentation + gate" closed loops, and hit **0** pitfalls this round |

Conclusion: the pain point is **not that "window loading is not unified"**, but is concentrated in the three seams above. The pitfall conclusions currently live only in the comments of the respective files, and the next WebView2 host will still re-hit them—because **a comment is not a mechanism**.

## Decision

### 1. Extract only the seams that have been repeatedly hit; do not do a full refactor

Do:

- **`WebViewHost` primitive** (pending): virtual host mapping, document-level CSP injection, the postMessage protocol, theme dispatch, and lifecycle (initialization timeout, layout pre-step, dispose registration) converge into one place;
  HtmlPluginHost / MarkdownPreviewHost / WebViewWindow / MarketWindow / WebViewModePanel
  degrade to configuration + a few specific hooks
- **`ThemeTokens` single color-resolution outlet** (pending): one place resolves theme Brushes into WPF colors and CSS variable strings (including color order), making cross-domain mapping errors structurally impossible

Do not:

- **Do not rewrite "window-loading unification" across 60 views**. Window loading is not the source of the pain point, a full refactor's regression surface covers the entire UI, and it overlaps with ADR-0011 (UI componentization, Stage 4 bulk migration)—that is the existing roadmap's job, and no parallel effort is started here.
- Do not introduce new DI/composition-root abstractions: ADR-0011 already rejected `AppContainer` (startup-assembly ordering dependencies unverified), and this does not revisit that

### 2. The mechanically checkable parts immediately become a gate (landed this round)

Add `tools/check-wiring.ps1` (already wired into CI / `/test` / AGENTS.md):

| Level | Rule |
|---|---|
| ERROR | Files under `src/SideDesk/resources/**` must be matched in the csproj by `<Content Include>` or `<Resource Include>`—otherwise they do not enter bin or the installer |
| ERROR | A file that instantiates a WebView2-family control (`WebView2` / `WebView2CompositionControl`) must `Dispose()` it itself, and the type must appear in the recognition list of `App.DisposeWebView2InVisualTree` |
| WARN | Directories containing binary assets (fonts/icons/DLLs) should have a `-text` declaration in `.gitattributes` |

The gate has been **verified bidirectionally**: injecting an "orphan resource" → it errors and names the file; removing the dispose branch → it errors and names the instantiation site and the consequence.

Incidentally fixes a pre-existing gap: adds `src/SideDesk/resources/.gitattributes`.

### 3. Known-pitfall checklist (the reference table for acceptance criterion ②)

The 8 pitfalls exposed in one round of sticky-note work; a later new feature "passes" if its hit count = 0:

| # | Pitfall | Mechanized countermeasure |
|---|---|---|
| P1 | Layered window with a normal WebView2 → nothing renders | The primitive defaults to a visual host |
| P2 | Visual host initialized before layout runs → hang | The primitive has a built-in "visible but transparent + UpdateLayout" pre-step |
| P3 | Self-made ControlTemplate overriding the SDK default → no composition surface | The primitive does not expose a template |
| P4 | Dispose not registered → exit hangs | `check-wiring` ERROR |
| P5 | WPF/CSS color-order error → garbled colors | `ThemeTokens` single outlet |
| P6 | Element foreground not bound to theme resources → does not follow the theme | `check-style` ERROR (existing) |
| P7 | Shipped resource missing csproj declaration → file not found at runtime | `check-wiring` ERROR |
| P8 | Binary asset lacks `-text` → corrupted on checkout | `check-wiring` WARN |

## Consequences

- **Benefits**: adding a WebView2 page/host no longer requires "copying some file and then hitting its pitfalls all over again"; the two most expensive seams have a red-light backstop; the pitfall conclusions are upgraded from comments to primitive behavior + gates
- **Cost**: one extra gate (about 1 second), plus per-host regression during primitive extraction (5 hosts, of which the plugin host and market window have custom scheme/Bearer header and other specific logic that needs hooks retained)
- **Risk**: if the primitive is over-abstracted, it will cram the plugin host's and market window's specific requirements into config items, causing complexity to rebound; so the primitive converges only the part "every host must get right" (CSP / bridge / virtual host / lifecycle), while specific capabilities are still written by each host itself

## Acceptance (quantified; both questions must be answered)

| Question | Metric | Baseline (2026-09-22) | Target |
|---|---|---|---|
| How much less do the old hosts write? | Total lines of the 5 hosts | 1212 lines | Each host net-reduced ≥ 30% after primitive extraction (total ≤ 850 lines) |
| | Duplicate call sites | CSP injection 4 / message bridge 4 / filter 4 / postMessage 3 | Each converged to 1 (within the primitive) |
| Does the next feature stop hitting them? | "Known-pitfall hit count" (P1–P8) when a new feature uses the new primitive | 6/8 hit in one round of sticky-note work | **0/8** |
| | Boilerplate lines needed to add a page-bearing WebView2 host | 378 lines for MarkdownPreviewHost this round | ≤ 120 lines |

The measurement method for acceptance criterion ②: pick a real small feature (candidate: migrate the market window or some embedded page to the primitive) and record throughout which pitfall numbers are hit.

## Revision (2026-09-29): measured P1–P8 hits for the P1 declarative-card migration

The planned P1 acceptance listed "0 hits on ADR-0012's P1–P8 pitfalls", so each was checked one by one.
**Scope note**: this round did not go through the WebView2 primitive but through declarative UI (ADR-0017); below, each pitfall is judged separately by "does it apply to this round", with the basis stated for those that do not apply, and those that do not apply are not counted as hits.

| Pitfall | Applies this round | Hit | Basis |
|---|---|---|---|
| P1 layered window with a normal WebView2 | No | — | The two cards do not contain WebView2; the `WebView` node is in `reserved.planned`, and using it would be rejected by the gate—**structurally unreachable** |
| P2 visual host initialized before layout runs | No | — | The renderer does not create a visual host and does not depend on "layout having run"; Measure/Arrange is handled by the `ModuleControl` host |
| P3 self-made ControlTemplate overriding the SDK default | No | — | The node whitelist has no concept of a template; **YAML cannot express a ControlTemplate** |
| P4 dispose not registered | Yes | 0 | The data source is disposed at the panel's Unloaded (reusing the location of the original subscription point); `check-wiring` P4 is green. Note: `UiCardView.Dispose` **is currently called by no one** (the path that unbinds `Changed` is dead); the actual disposal relies on the panel's existing handler—it will only be connected when "collapse means suspend" lands |
| P5 color-order error / single color outlet | Yes | **1 (in the acceptance tool, not on the product path)** | Product code does not touch raw pixels; `ThemeTokens`'s single outlet is fulfilled by `tokens.v1.json` (ADR-0017 §4). But the acceptance tool's first version packed **Pbgra32 as RGBA** → even though there were 18463 accent pixels, it asserted "no theme color found" |
| P6 foreground not bound to theme resources | Yes | **gate was open, now closed** | `check-style`'s criterion is `new TextBlock\s*[\{\r]`, which **matches only the object-initializer form**; the renderer uses the factory `new TextBlock()`, **which it simply cannot see** → a card omitting `color` lands exactly in this pitfall with no one to stop it. It has been closed with a default value |
| P7 shipped resource missing csproj declaration | Yes | 0 | `resources/ui/**` is declared and `check-wiring` is green; **and measured at runtime** (the acceptance tool really loaded the card)—not just a green gate |
| P8 binary asset lacks `-text` | Yes | **1 (fixed)** | The parent directory's `resources/.gitattributes` `* -text -diff` covered `resources/ui/**` → **card diffs were completely invisible in review**. Measured: changing the `size` of one card by one line made `git diff` output only "Binary files ... differ", with `--stat` showing "Bin 1085 -> 1070 bytes", **0 insertions 0 deletions**. Following ADR-0017 §Consequences 2's promise, a more specific attrs override was added under `resources/ui/` (precedent: `mdview/` overrides the parent directory the same way) |

**Total 2 hits (P8 fixed, P5 fixed on the tool side), plus 1 (P6) where the gate was open and has been closed. The 0/8 target was not reached**—the two hits differ in nature: P8 is a real cost (the contract was invisible), P5 does not land on the product path.

### A non-obvious rule found while fixing P6

When closing P6, the first version was "uniformly add a default value to every color slot", and **the acceptance tool immediately caught that it was wrong**:
the usage-statistics card's button differed by 5.33%. The reason is that default values must be **split into two classes by "whether the control has a theme implicit style"**:

- **TextBlock family** (`Text` / `Icon` / `Section` titles): no implicit style → omitting `color` means inheritance
  → **a default value must be given** (`text.main`), otherwise it is exactly the P6 pitfall.
- **Button / Toggle**: `Controls.xaml` has an **implicit style**, and that style **itself carries theme resources**
  (bound to `AppSettings`, it follows skinning) → when omitted it should be **left to the style**; setting a local value on it would instead override the style.
- **Meter**: `ProgressBar` has no implicit style → give a default of `accent` (this **fixed** a new P6 hazard).

The criterion is "whether the control has a theme implicit style", not "whether the card writes `color`".
This has been written into the comment of `UiRenderer.ApplyBrush` and is continuously guarded by the acceptance tool (`tools/ui-render-harness`).
