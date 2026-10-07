# docs/ — English Index

> **English edition.** The Chinese documentation is the single source of truth; English pages are translated on a best-effort basis and follow their Chinese counterparts. Entries marked **(zh)** link to the Chinese document — translation pending.

| Document | Topic | When to read |
|---|---|---|
| [architecture.md](architecture.md) | Layering, data flow, plugin pipeline, i18n pipeline | Changing architecture, clarifying module boundaries |
| [build.md](../build.md) **(zh)** | Build commands, ApiRegion switch, plugin builds, vpk packaging | Build failures, releases |
| [i18n.md](../i18n.md) **(zh)** | Full i18n flow: key naming / dictionary generation / validation / fallback chain | Touching any user-visible text |
| [plugins.md](plugins.md) | Plugin system: native DLL + HTML dual mode, project conventions | Writing plugins, changing the plugin host |
| [html-plugin-spec.md](../html-plugin-spec.md) **(zh)** | HTML plugin spec (apiVersion 1) | Developing HTML plugins |
| [workflow.md](../workflow.md) **(zh)** | Development loop: issue→branch→tests→CI→merge, PR self-check list | Before starting any work |
| [conventions.md](../conventions.md) **(zh)** | Code style, naming, logging, commit conventions | Before writing any code |
| [ui-componentization.md](../ui-componentization.md) **(zh)** | UI componentization: ViewModel/XAML split, code placement, dialogs, bindings & i18n patterns | Before writing or changing any UI |
| [markdown-preview.md](../markdown-preview.md) **(zh)** | Sticky-note Markdown rendering pipeline, bundled front-end libraries (mermaid/KaTeX/Prism) | Changing note preview / Markdown rendering |
| [wasm-sandbox.md](../wasm-sandbox.md) **(zh)** | WASM sandbox, untrusted modules, unified `IModuleRuntime` contract and pool | Changing WASM / untrusted modules |
| [observability.md](../observability.md) **(zh)** | Logging channels, RuntimeLog usage, instrumentation | Writing logs / investigating issues |
| [registry.md](../registry.md) **(zh)** + [registry.json](../registry.json) | Code object registry: how new objects get registered and become AI-visible | Adding settings / service classes / log categories / environment resources |
| [file-map.md](../file-map.md) **(zh)** | Giant-file navigation, feature entry points | Finding where code lives |
| [../../CHANGELOG.md](../../CHANGELOG.md) | Changelog organized by milestone | What happened in a phase; entry before a release |
| [../decisions/](../decisions/) **(zh)** | ADR architecture decision records | Understanding "why it is this way" |
| [../SideDesk-产品与开发者文档.md](../SideDesk-产品与开发者文档.md) **(zh)** | Product + developer reference: product shape, component data models, external APIs, plugin/backend/build conventions | Product overview, integration, secondary development |
| [../微屏-产品使用手册.md](../微屏-产品使用手册.md) **(zh)** | End-user manual: install, UI, per-module walkthrough, settings, FAQ (with screenshots) | Day-to-day usage |
