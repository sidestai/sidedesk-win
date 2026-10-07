# Architecture

> **English edition.** Source of truth: [architecture.md](../architecture.md) (Chinese). Translated 2026-10-07. The Chinese version is authoritative; this translation follows on a best-effort basis.

## Layering

```
Program.cs            Velopack bootstrap → single instance → App startup (no StartupUri, OnExplicitShutdown)
  └─ App.xaml.cs      Startup composition / theme switching / global hotkeys / tray (160KB giant file; split into partials when touching it)
      └─ MainWindow   Sidebar main shell (AppBar docking, module layout, drag & drop)
          ├─ Controls/   Panel controls (NativeModePanel, SidebarPanel, StickyNotePanel…)
          ├─ Windows/    25 files (window helpers: market, WindowFinder…; dialogs/main window live in Views/)
          ├─ Services/   76 services: AI chat, cloud drives (S3/WebDAV/Baidu), voice, screenshots, updates…
          ├─ Models/     19 data models (WindowConfig, StickyNote, S3Source…)
          ├─ Framework/  Lang (i18n), AppSettings, RuntimeLog/RuntimeMode (logging & run mode), TripleClickSelect
          └─ Composition/ Composition root (ADR-0025): startup-time service registration and lookup (depends on all services, hence not in Framework/)
```

Dependencies point strictly downward: Controls/Windows → Services → Models/Framework. Reverse cross-layer references are forbidden.

## Data & Resources

- **SQLite** (Microsoft.Data.Sqlite): user data / session persistence
- **langs/*.json**: 13 language dictionaries, loaded at runtime by `Framework/Lang.cs` from the exe directory — translation edits need no recompile
- **resources/themes/*.json**: skins (loaded by ThemeManager)
- **data-templates/builtin-templates.json**: built-in dashboard templates
- All runtime paths are based on `AppContext.BaseDirectory`, independent of the source tree

### Resource-loading tiers (lazy-load discipline)

The criterion is **cost × hit rate**. Three tiers, each with its own home — don't mix them:

| Tier | What goes here | Owner | Measured reference |
|---|---|---|---|
| **Tier 0 startup-critical** | No UI without it: settings, language dictionaries, window configs, app registry | Loaded synchronously in `App.OnStartup` | Startup 3.0–4.2s — be frugal here; anything added slows every launch |
| **Tier 1 scenario warm-up** | Almost certainly used once the scenario appears, expensive on first use: sticky-note preview host (WebView2) | `Services/UiWarmup.cs` (registration and triggering decoupled, idempotent, Background priority, failures only logged) | Sticky-note preview init 629–1046ms; hit condition = sticky-note list already rendered |
| **Tier 2 on-demand** | Possibly never used, or huge: mermaid bundle 8.4MB, voice models 240MB (SenseVoice/Whisper) | Loaded only when actually used, **never warmed up** | mermaid 1.5s / voice model first-load on the order of seconds |

Two disciplines:

- **Warm-up must be "doing it early in passing", never "doing it at startup"**: Tier 1 always runs at idle priority after the first frame, and only triggers when the scenario actually occurs (users without sticky-note cards pay nothing)
- **Warm-up actions must be idempotent and fail-safe**: a failure just means paying the first-use cost again later; it must not affect functionality (`UiWarmup` guarantees run-once, exceptions only logged)

Anti-patterns to remember: putting voice models in Tier 0/1 makes non-voice users pay 240MB for nothing; prewarming mermaid makes nine out of ten sticky notes pay 8.4MB for nothing.

## Plugin Pipeline (Services/Plugins/)

```
PluginLoaderService    native DLL discovery/load/unload (plugins\ next to the exe; fallback %LocalAppData%\SideDesk\plugins)
ISideDeskPlugin        native plugin contract (interface ships with the host assembly)
PluginBuildService     in-app Roslyn compilation of plugin sources → exe\plugin_dev (no csproj involved)
HtmlPluginHost/Adapter HTML plugin host: WebView2 sandbox + JS bridge (spec in html-plugin-spec.md)
PluginMarketBridge     plugin market: download / zip install / staging
```

## i18n Pipeline

```
tools/i18n/keymap.json (Chinese key → semantic key, master table)
  → gen-dicts.ps1 rebuilds langs/*.json (translations-override.json fills missing translations)
  → check-i18n.ps1 validates consistency
Runtime: Lang.T("semantic-key") + langs/_legacy.json legacy-key normalization (plugin-market compatibility, kept forever)
```

## Update Chain

Velopack (vpk pack produces delta update packages) → in-app update check (ApiRegion selects the backend domain).
