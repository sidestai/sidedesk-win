# Backend-framework candidates (an audit)

**Framing**: SideDesk's business logic **stays in SideDesk's own backend**, but gets encapsulated by
**SideDesk's own backend framework** — this is *not* about moving it into external modules. The test is
not "can it technically be moved" but **"should it be organised under the backend framework's contract"**:
high cohesion / low coupling, single responsibility, data-program separation, shared infrastructure.

This document is the product of a **static audit**: measurable signals, a per-capability reading, and a
suggested batch order. It is **not a commitment** — each candidate needs an issue and the normal flow
(`docs/workflow.md`) before any work starts.

## Audit signals (measurable, not impressions)

| Signal | Meaning | Measured (`src/SideDesk/Services/`, 2026-10-13) |
|---|---|---|
| **UI coupling** | `using System.Windows` in a service — **the inverse of data/program separation** | **45 / 116** files |
| **External deps** | network / embedded browser / system listener / local DB | `HttpClient` 31 · `WebView2` 16 · `HttpListener` 8 · `Sqlite` 6 · `WebSocket` 2 |
| **Size** | services over 600 lines (likely more than one responsibility) | 12, led by `LocalDbService` at 1539 |
| **Replaceability** | will the vendor/engine behind it change? | judged per row, see the table |

## Anti-list: what must **not** be recruited into the backend framework

A good part of those 45 "UI-coupled" files **are** parts of the frontend framework — moving them into the
backend points the wrong way:

`ThemeManager` · `DialogService` · `ScreenGeometry` · `UiWarmup` · `MarkdownFlowRenderer` (incl.
Images/Tables) · `MathFlowRenderer` · `MermaidRenderEngine` · `FlowDocumentMarkdownWriter` ·
`HtmlThemeTokens` · `PluginTheme` · `PluginIcons` · `WindowLogger` · `DetailsBlock` · `TodoCheckBox` ·
`GlobalHotkeyService`

They *are* the rendering / theming / window layer. The point of the audit is exactly to split the two:
**UI infrastructure stays in the frontend; the business part gets recruited.**

## Candidates

Batches are ordered by "is the boundary clear × how heavy are the external deps × how costly is a crash",
**not** by size.

| # | Capability | State & signals | Why it is a candidate | Batch |
|---|---|---|---|---|
| 1 | **Built-in HTTP surface / browser-extension bridge** | `HttpServerService`(611) · `BrowserExtensionService` · `WsProtocol` · `WsConnection`; **8 `HttpListener` sites** | Clearest boundary (one protocol surface). **It is also the fix direction for known issue #662** (Wine's `httpapi` is a stub, which reddens a whole CI job) — frameworking it and curing it are the same job | **first** |
| 2 | **Data collection** | `DataPollingService` (5 partials, 689+726+…) · `CdpPageFetcher` · `CdpBrowserService`(893) · `CdpSvgRasterizer`; the partials **do carry UI coupling** | Heaviest external deps (embedded browser + network) and the strongest "a crash takes the host with it" case. The existing **data-source abstraction** (`IUiDataSource`) is a ready contract start | **first** |
| 3 | **Cloud sync / cloud drive** | `CloudSyncService` (5 partials, 652+569+562+…) · `CloudDriveService` · `CloudSpaceService`; network + local DB | payload/rows/structure are already partialled — the **contract surface exists naturally**, a good sample of "collapse onto a contract" | second |
| 4 | **AI assistant / tools** | `AIToolService`(747) · `AIConfigService` · `McpToolRegistryService`; `IAiAssistantModeProvider` already exists | The *engine* layer is **already seam-ified** (Vcode is the external engine built on it). What remains is pulling tools/config under the same contract | second |
| 5 | **Voice** | `Voice/*` · `MobileVoiceService`; engine factory (Whisper/SAPI) exists | Heavy external engine + device deps, with a factory abstraction already in place | third |
| 6 | **Market** | `Market/*` · `DataTemplateMarketBridge` | Clear network boundary, but it is an optional extra — lower priority than the above | third |
| 7 | **Local database** | `LocalDbService`, **1539 lines** (largest service in the repo) | **Not a frameworking candidate but a split candidate**: divide by "schema / transactions / migration / queries" first, then talk about the contract | split first |
| — | **Product core**: clipboard / sticky notes / todos / check-in / pomodoro | `ClipboardService` · `StickyDesktopService` · `FocusWatchService` · `DailyActivityService` …; card comments state the business "all stay host-side" | They are the **product itself** (not optional parts) with no replaceability demand. Recommendation: **no frameworking**; only pull the UI out of the business internals (make data/program separation true *inside* the service) | do not |

## What "recruited" means (acceptance)

Whether a capability has been recruited should be **measurable**, not a feeling:

1. **Its services no longer `using System.Windows`** (business code does not know UI types)
2. **Inputs and outputs have an explicit contract** (data in, data out — not through UI elements or globals)
3. **No gate regressions**: no new giant classes, long methods or reversed domain dependencies
   (`check-ui-decoupling` / `check-complexity` / `check-domain-direction` already guard these; recruitment
   must not force their baselines up)
4. **The failure boundary is written down**: when it dies, does that capability go quiet or does it take the
   host with it?

## Known limits (stated honestly)

- This is a **static signal audit** (grep + line counts), **not** a per-service reading of the
  implementation — "can this one be extracted cleanly?" must be checked case by case in an issue
- The "business vs UI infrastructure" split among the 45 UI-coupled files is my judgement from names and
  roles; **borderline cases are arguable** — where they are, `docs/domains.md`'s domain split is authoritative
- The batches are a suggested order, not a schedule
