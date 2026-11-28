# ADR-0034: Third-party module install pipeline and declarative module UI channel

- Date: 2026-10-12
- Status: **Batches 1 and 2 landed** — batch 1: local zip import/uninstall for third-party modules plus
  manifest scanning and authorization cleanup; batch 2: the module UI declaration channel is wired through to
  rendering — `ui.declare` → whitelist validation (`UiCardHost.LoadFromText`) → module card host
  (`ModuleUiRuntime` + `ModuleUiCardBuilder`/`ModuleUiSource` + `PanelType.ModuleUi`).
  The Vcode (Rust module) integration is batch 3.
- Related: issue #657; ADR-0018 (module sidecar runtime), ADR-0019 (capability whitelist and install-time
  authorization — this ADR **closes its §6 gap "the install path for third-party modules is not established"**),
  ADR-0017 (declarative UI: node/token whitelist + validate-before-render), ADR-0020 (single source of truth
  for contracts), ADR-0027 (runtime pool)
- No superseding relationship

## Background

Pluggable modules (ADR-0018/0026/0027) could previously only ship **with the app**: the host only recognises
bundled artifacts under `bin/modules/<id>/`, and `ModuleAuthorizationWindow` itself notes that
"the install path for third-party modules is not established (ADR-0019 §6)". Two things were blocked:

1. Modules delivered from an **independent repository** (e.g. Vcode, a Rust-written DSH module) had no
   install/uninstall/inventory path — the exe had to be copied by hand, and the authorization window's data
   source is hard-wired to generated contract constants, so it could not see them.
2. Even with a module running, its **UI had nowhere to live** — the module protocol (ADR-0018) carries only
   data (invoke/event), no UI channel. Every new module forced a hand-written card in `NativeModePanel`
   (`DshModuleService` / `DshSource` / `dsh.yaml`), which is the opposite of pluggable.

## Decision

### 1. Package and install location: manifest + safe extraction + fixed directory

- The package is a zip whose root (or single nested folder) contains `module.json`: `id`/`name`/`nameI18n`/
  `version`/`description`/`author`/`entry` (relative executable path)/`capabilities`/`provides`/`supersedes`/
  `icon`/`minHostVersion`/`apiVersion`.
- It installs to `%LocalAppData%\SideDesk\modules\<id>\`. **No second safety implementation**: extraction goes
  through `PluginInstallPipeline.SafeExtractZip` (zip slip / zip bomb protection) and `PeekManifestText`
  (shallowest manifest), shared with the plugin installer — criterion drift starts with a second implementation
  (ADR-0019 §5).
- **Import validates shape only** (manifest parses, id is legal, entry exists); **capability authorization is not
  done at import** (see §2).

### 2. Authorization keeps ADR-0019's "install-time, first moment"

Landing files ≠ authorization. A third-party module starts `undecided` in `ModuleAuthorizationStore`
= denied at runtime (fail-closed); the grant is still made by the install-time authorization UI.
**Uninstall wipes the record** (`ModuleAuthorizationStore.Remove`: grant + supersede consents + HTTP domain grants),
otherwise reinstalling the same id would inherit the previous grant and "install-time authorization" would be
decorative. (Deliberately different from plugins, where uninstall keeps data: data belongs to the user,
authorization belongs to one specific piece of code.)

### 3. UI travels as a **declaration**, not over the data bus

A module sends a notification frame `ui.declare` (`params.yaml` = a `sideui/v1` declaration) carrying its layout:

- The same protocol and the same node/token whitelist as in-repo cards; the host's UI layer validates via
  `UiCardHost.LoadFromText` and renders via `BuildDocument`. External declarations are **untrusted input** and
  get no whitelist exemption; a non-compliant one is **rejected and named in the log**, never silently dropped.
- **Data keeps flowing through the existing `state` event projection**, fed to `{path}` bindings by a generic
  state bag. The UI channel carries declarations (cacheable, validatable), not per-frame data — turning
  ADR-0018's data bus into a UI bus would turn one-time declaration validation into per-frame validation plus
  caching plus re-validation on theme/language changes.

**Why not "plugin package + static card file"**: that path makes the host grow yet another declaration source,
and static YAML cannot express state-dependent UI (ADR-0017 deliberately allows only boolean paths, no
comparisons). Modules already live behind a process boundary, so "declaration delivered over the protocol"
is the shape consistent with the existing architecture.

### 4. The service layer passes text through only (direction discipline)

The `ui.declare` handling in `ModuleSidecarHost` **only hands the declaration text to subscribers**; it neither
validates nor touches `UI/Yaml` — a service layer depending on the UI layer is rejected by the direction gate
(`check-domain-direction`). Validation and rendering live in the UI layer, keeping the module protocol a pure
data layer.

## Consequences

**Benefits**
- Closes ADR-0019 §6: third-party modules get an install/uninstall/inventory path isomorphic to plugins, with
  **no fork in the criteria**.
- The host no longer hand-writes a card per module — `ui.declare` plus whitelist validation reuses ADR-0017's
  existing renderer.
- Wiping authorization on uninstall closes the "reinstall inherits the old grant" hole.

**Costs and boundaries**
1. `ui.declare` moves declarations from "static, bundled" to "delivered at runtime": validation must be possible
   at runtime (it is), but declarations are treated as untrusted input with no whitelist exemption.
2. What gets installed is an **executable**: the pre-import user confirmation is the only trust gate in v1
   (no signature check); the declared capabilities are **presentation only**, and real denial happens in
   runtime authorization.
3. Until batch 2, "installed" and "visible in the UI" are still separate — a module can run with no card hosting it.

## Open / deferred

- ~~Batch 2~~: module card host (`PanelType.ModuleUi` + generic state bag + module selection + host-side
  aggregation of declaration/events/lifecycle) — delivered.
- ~~Batch 3~~: Vcode (Rust module) integration — delivered: the real zip is cross-checked at three points
  (manifest / artifact / declaration payload) and this repo's `ModuleUiChainTests` walks
  "install → declaration → render → action round-trip → uninstall"; the author-facing delivery and
  self-test checklist lives in `docs/plugins.md`.
- **Module market**: backend (`sidedesk-admin-backend`, isomorphic to the existing `plugin-market`) and admin UI
  (`sidedesk-admin-frontend`) to be decided separately; v1 is local zip import only.
- **Signatures / integrity**: no signature check in v1; `sha256` is reserved for the market channel (as plugins
  already have).
- **Module SDK shape**: the long-standing ADR-0018/0019 open item, still to be defined.
