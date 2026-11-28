# docs/ — English Index

> **English edition.** The Chinese documentation is the single source of truth; English pages are translated on a best-effort basis and follow their Chinese counterparts. All topic documents and ADRs below have English versions; only CHANGELOG.md remains Chinese-only (milestone-organized release notes).

| Document | Topic | When to read |
|---|---|---|
| [architecture.md](architecture.md) | Layering, data flow, plugin pipeline, i18n pipeline | Changing architecture, clarifying module boundaries |
| [backend-framework-audit.md](backend-framework-audit.md) | Backend-framework candidates: measurable signals, a per-capability audit, suggested batches | Deciding which business code should be recruited by SideDesk's own backend framework |
| [backend-framework-audit.md](backend-framework-audit.md) | Backend-framework candidates: measurable signals, per-capability audit, suggested batches | Deciding which business capability should be recruited by SideDesk's own backend framework |
| [build.md](build.md) | Build commands, ApiRegion switch, plugin builds, vpk packaging | Build failures, releases |
| [i18n.md](i18n.md) | Full i18n flow: key naming / dictionary generation / validation / fallback chain | Touching any user-visible text |
| [plugins.md](plugins.md) | Plugin system: native DLL + HTML dual mode, project conventions | Writing plugins, changing the plugin host |
| [html-plugin-spec.md](html-plugin-spec.md) | HTML plugin spec (apiVersion 1) | Developing HTML plugins |
| [workflow.md](workflow.md) | Development loop: issue→branch→tests→CI→merge, PR self-check list, GitHub usage conventions (labels / milestones / reviews) | Before starting any work |
| [conventions.md](conventions.md) | Code style, naming, logging, commit conventions | Before writing any code |
| [issue-dedup.md](issue-dedup.md) | Issue deduplication: vector similarity, four entry points, backend/threshold calibration | Opening or editing an issue, tuning thresholds |
| [issue-triage-2026-10-10.md](issue-triage-2026-10-10.md) | Open-issue triage and implementation plan (**snapshot**, not maintained) | Batch planning, checking issue↔PR mapping |
| [issue-triage-2026-10-11.md](issue-triage-2026-10-11.md) | Open-issue triage and implementation plan (**snapshot**, not maintained; **latest round**) | Batch planning, checking issue↔PR mapping |
| [ui-componentization.md](ui-componentization.md) | UI componentization: ViewModel/XAML split, code placement, dialogs, bindings & i18n patterns | Before writing or changing any UI |
| [markdown-preview.md](markdown-preview.md) | Sticky-note Markdown rendering pipeline, bundled front-end libraries (mermaid/KaTeX/Prism) | Changing note preview / Markdown rendering |
| [wasm-sandbox.md](wasm-sandbox.md) | WASM sandbox, untrusted modules, unified `IModuleRuntime` contract and pool | Changing WASM / untrusted modules |
| [observability.md](observability.md) | Logging channels, RuntimeLog usage, instrumentation | Writing logs / investigating issues |
| [voice-wechat-gap.md](voice-wechat-gap.md) | Voice vs. WeChat pipeline gap analysis | Voice/WeChat-related changes |
| [voice-ab-wechat.md](voice-ab-wechat.md) | Voice A/B comparison against WeChat | Comparing voice quality |
| [voice-wasapi-capture-eval.md](voice-wasapi-capture-eval.md) | WASAPI capture chain evaluation | Changing voice capture |
| [wechat-voice-local-flow.md](wechat-voice-local-flow.md) | WeChat voice local flow | WeChat voice internals |
| [wechat-voice-pipeline.md](wechat-voice-pipeline.md) | WeChat voice pipeline design | Changing the WeChat voice pipeline |
| [registry.md](registry.md) + [registry.json](../registry.json) | Code object registry: how new objects get registered and become AI-visible | Adding settings / service classes / log categories / environment resources |
| [file-map.md](file-map.md) | Giant-file navigation, feature entry points | Finding where code lives |
| [../../CHANGELOG.md](../../CHANGELOG.md) **(zh)** | Changelog organized by milestone | What happened in a phase; entry before a release |
| [decisions/](decisions/) | ADR architecture decision records (English versions, 0001–0030 complete) | Understanding "why it is this way" |
| [product-and-developer-docs.md](product-and-developer-docs.md) | Product + developer reference: product shape, component data models, external APIs, plugin/backend/build conventions | Product overview, integration, secondary development |
| [user-manual.md](user-manual.md) | End-user manual: install, UI, per-module walkthrough, settings, FAQ (with screenshots) | Day-to-day usage |
