# Plugin System

> **English edition.** Source of truth: [plugins.md](../plugins.md) (Chinese). Translated 2026-10-07. The Chinese version is authoritative; this translation follows on a best-effort basis.

SideDesk supports two plugin modes; the host implementation lives in `src/SideDesk/Services/Plugins/`.

## Mode 1: native DLL plugins (C#)

- Contract: implement `ISideDeskPlugin` (shipped with the host assembly)
- Loading: `PluginLoaderService` scans the `plugins\` directory next to the exe and `%LocalAppData%\SideDesk\plugins`; hot load/unload supported
- In-app development: `PluginBuildService` compiles plugin sources with Roslyn directly to `exe\plugin_dev` (no csproj/MSBuild involved)

**Plugin project conventions** (use `plugins/SystemCleaner` as the template):

```xml
<ProjectReference Include="..\..\..\src\SideDesk\SideDesk.csproj">
  <Private>false</Private>
  <ExcludeAssets>runtime</ExcludeAssets>   <!-- dependencies resolve from the host at runtime; host not copied -->
</ProjectReference>
```

- `EnableDynamicLoading=true`, `CopyLocalLockFileAssemblies=false`
- `plugin.json` copied with the output (`<None Update="plugin.json"><CopyToOutputDirectory>Always`)
- Output location conventions:
  - `plugins/SystemCleaner` → host `src/SideDesk/bin/$(Configuration)/.../plugins/` (ready for development use)
  - `plugins/DeskClock`, `plugins/HelloWorld` → `_PACK/market-samples/` (market sample packages)

### Host configuration query (PluginHostInfo)

DLL plugins query current host configuration through the static facade `SideDesk.Services.Plugins.PluginHostInfo` (plugins resolve dependencies from the host; static access needs zero wiring):

| Member | Description |
|---|---|
| `Language` | Current UI language (e.g. `zh-CN`, `en`), i.e. `Lang.Current` |
| `SupportedLanguages` | List of languages the host supports |
| `Theme` | Front-end theme parameter: `"dark"` / `"light"` |
| `IsLightTheme` | Whether the light theme is active |
| `HostVersion` | Host product version (the `+` build-number suffix stripped) |
| `Changed` | Raised on language or theme change (**may fire off the UI thread**; subscribers do their own Dispatcher marshaling) |

There is also the optional contract callback `ISideDeskPlugin.OnHostSettingsChanged()` (default no-op, binary-compatible): the host broadcasts it after language/theme changes, already marshaled to the UI thread, so plugins can rebuild their UI directly.

### plugin.json localized name/description

`nameI18n` / `descriptionI18n` are "language key → text" dictionaries (e.g. `{ "en": "System Cleaner" }`). At display time the host resolves by `Lang.Current`: exact match → regional-prefix match (`zh` matches `zh-CN`/`zh-TW`) → fall back to the default `name`/`description` fields. Existing plugins without i18n fields behave unchanged. Corresponding model: `PluginConfig.DisplayName` / `DisplayDescription`.

## Mode 2: HTML plugins (WebView2 sandbox)

- Full spec: [html-plugin-spec.md](../html-plugin-spec.md) (apiVersion 1, Chinese)
- Host: `HtmlPluginHost` (WebView2 + JS bridge) + `HtmlPluginAdapter`
- Examples: `plugins/HelloWorldHtml` (pure static, no csproj), `plugins/TavernAI` (tavern AI game, `aiChat` bridge reference implementation)
- `plugin.json`'s `entry`/`xaml`/`moduleHtml` are all paths relative to the plugin directory
- Bridge methods: `getConfig` / `setConfig` / `openUrl` / `aiChat` (AI proxy — the host sends requests using its configured chat model; keys are never handed to plugins, spec §6.3) / `aiInfo` (identity metadata of the currently selected model, for "avatar follows the model" style plugins, spec §6.4); both `aiChat` and `aiInfo` require the manifest to declare `permissions:["ai"]` (deny by default)
- Manifest icon: `icon` should be a relative path to an in-package `.svg`; host menus/lists render it as a vector that recolors with the theme (issue #200); legacy emoji render as text for compatibility — do not add new ones (red line #10)

## plugin.json capability fields: applicability boundary (#437, noted 2026-10-09)

The five capability declaration fields — `capabilities` / `provides` / `methods` / `events` / `i18nDomain` — **apply to sidecar modules only** (the subjects of the ADR-0019 capability gate):

- **Native DLL plugins (mode 1) and HTML plugins (mode 2) do not consume these five fields** — the host's `PluginConfig` never reads them (declaring them changes nothing), and neither the authorization window nor plugin cards render them. "Looks declarable, actually inert" refers exactly to this: do not add these fields expecting behavior.
- **The exception is `permissions`**: the install-time permission confirmation reads it (shown by the market install flow; the local zip import confirmation is tracked in #438). It is a *user authorization* concern, distinct from the capability gate (the host↔sidecar call surface).
- The gate `check-module-manifest.ps1` **still validates** these five fields on in-repo manifests (anything declared must be legal: capabilities ∈ registry, method/event prefixes, i18n domain compliance). Existing plugins declare none, so the check is currently a no-op — it activates naturally when the first sidecar plugin lands.

## Plugin Market

`PluginMarketBridge` handles market-plugin downloads and zip installation into the plugin directory; market plugins may still call `Lang.T("中文")` with legacy Chinese keys — therefore the `langs/_legacy.json` legacy-key normalization layer is **kept permanently**.

## Publishing & Distribution (pure-static HTML plugins)

> Issue #196. Plugins with a csproj are produced by their own projects (host `plugins/` or `_PACK/market-samples`),
> while **pure-static HTML plugins (no csproj) previously had no distribution path at all** — a finished plugin could not be installed.
> This section is that missing path: `plugins/market/manifest.json` (the manifest) + `tools/pack-plugins.ps1` (the packer).

### Two channels

| Channel | Who uses it | Artifact destination | Network needed |
|---|---|---|---|
| **Bundled samples** `sample` | Built-in examples and reference implementations | `market-samples/` inside the installer (copied in at build time by the pack script) | No, **works offline** |
| **Remote market** `market` | Third-party plugins | Plugin zips and `market-index.json` under `dist/plugins/`, uploaded by the publisher to a CDN and the backend market API | Yes |

**The offline answer**: `sample`-channel plugins ship inside the installer and can be installed from the settings-page plugin market even with no network;
the `market` channel's index `url` points at a CDN, so the market list is unavailable offline, but **installed plugins keep working** —
the bytes are all local; at runtime only bridge calls like `aiChat`/`aiInfo` need the network (and those already depend on a host-configured model anyway).

### Everything starts from the manifest

`plugins/market/manifest.json` **only declares "what to publish, on which channel"**; plugin `id` / `version` / `permissions` /
entry files are always read from each plugin directory's `plugin.json`. Single source of truth, avoiding drift between
"the version in the manifest" and "the plugin's actual version".

```jsonc
{
  "schemaVersion": 1,
  "staticPlugins": [
    { "directory": "DeskPet", "channels": ["sample"], "note": "AI desk pet: aiChat/aiInfo bridge reference implementation" }
  ]
}
```

### Steps to publish a pure-static plugin

1. Put the plugin directory at `plugins/<Name>/` with a `plugin.json` (`mode: "html"` + `moduleHtml`, optional `settingsHtml`/`icon`);
2. Add an entry under `staticPlugins` in `plugins/market/manifest.json`: `directory` + `channels` (`sample` / `market`);
3. Validate first: `powershell -ExecutionPolicy Bypass -File tools/pack-plugins.ps1 -Verify` (validate only, no artifacts);
4. Produce artifacts: drop `-Verify` to get `dist/plugins/<id>-<version>.zip` and `market-index.json`;
5. For the `market` channel: upload the zip to a CDN, regenerate the index with `-BaseUrl https://cdn.example.com/plugins`
   (`url` becomes absolute), and hand `market-index.json` to the backend market API;
6. Gate: `tools/check-wiring.ps1` [5/5] cross-validates "manifest ↔ plugin directory" — missing registrations or references to nonexistent files both go red.

**Example (TavernAI / DeskPet)**: both are registered in the manifest under the `sample` channel; one command produces installable artifacts:

```powershell
powershell -ExecutionPolicy Bypass -File tools/pack-plugins.ps1
```

The zip layout is **flat** (no plugin directory name inside), so the host's `PluginMarketBridge` finds `plugin.json` right at the root after unpacking.

### Market index contract (`market-index.json`)

| Field | Description |
|---|---|
| `schemaVersion` | Contract version, currently 1 |
| `generatedAt` | Generation time (ISO 8601 with timezone) |
| `baseUrl` | CDN base passed in at generation; when empty, `plugins[].url` is a relative file name |
| `plugins[]` | `id` / `name` / `nameI18n` / `version` / `description` / `author` / `mode` / `apiVersion` / `minHostVersion` / `permissions` / `file` / `url` / `sha256` / `sizeBytes` |

`sha256` lets publishers and the backend verify integrity; `permissions` is the raw capability declaration shown to the user at install time (see #214).

### Client-side market REST contract (`/api/plugin-market/list`)

The native market page (`PluginMarketPage`) pulls the catalog from the backend; the response body is **isomorphic** to `market-index.json` (fields above):

```
GET {ServerBaseUrl}/api/plugin-market/list
```

- Success: `200` + `PluginMarketCatalog` JSON (`schemaVersion` / `generatedAt` / `baseUrl` / `plugins[]`);
- Failure/timeout: the client falls back to the local cache `%LocalAppData%\SideDesk\plugin-market-cache.json` (TTL 30 minutes, see `PluginMarketService`);
- `plugins[].url` is either absolute (`baseUrl` already joined) or a relative file name (the client joins it itself when `baseUrl` is empty);
- Downloads enforce `sha256` verification — mismatch refuses install; unmet `minHostVersion` disables the install button at the UI layer.

## Distribution-path decision (which way a new plugin goes, #391)

Three identities coexist under `plugins/`; decide with this table:

| Identity | Condition | Build output destination | Registry |
|---|---|---|---|
| Bundled plugin (native) | usable right after install, deep host dependency | host `src/SideDesk/bin/.../plugins/` | csproj output-path convention (template: SystemCleaner) |
| Market sample (native) | teaching example, demonstrates plugin capability | `_PACK/market-samples/` | csproj output-path convention (DeskClock / HelloWorld) |
| Market plugin (pure-static HTML) | third-party plugin, no csproj | `dist/plugins/*.zip` | `staticPlugins` in `plugins/market/manifest.json` |

Decision order: if pure-static (HTML) works, go static via the manifest; write a native DLL only when host API/performance genuinely demands it; within native, "ready on install" goes to the host bin, "opt-in install" goes through the market-sample channel.

Reference implementations: bundled = SystemCleaner; market samples = DeskClock / HelloWorld; HTML = HelloWorldHtml (minimal), TavernAI (`aiChat` bridge), DeskPet (`aiInfo` bridge).

## Third-party modules (module sidecar, ADR-0034 / #657)

**Plugins and modules are not the same thing**: plugins (the earlier sections of this page) are UI extensions
running **inside the host process** (a native DLL, or HTML in WebView2); modules are **separate processes**
providing a service (`Services/Modules/`, ADR-0018's stdio NDJSON / JSON-RPC sidecar) and are managed in
Settings → Plugins page → "Third-party modules".

### Key differences from plugins

| | Plugin | Third-party module |
|---|---|---|
| Runtime form | In the host process (DLL / WebView2) | A separate process (sidecar; any language) |
| Manifest | `plugin.json` | `module.json` (`id`/`name`/`version`/`entry`/`capabilities`/`provides`/`supersedes`/…) |
| Location | `plugins/` next to the exe, or `%LocalAppData%\SideDesk\plugins` | `%LocalAppData%\SideDesk\modules\<id>\` |
| UI | `CreateUI()` returns a control, or an HTML page | Sends a `sideui/v1` **declaration** via `ui.declare`; the host renderer draws it (same whitelist as in-repo cards) |
| Authorization | `permissions` declared (shown at install) | Capability families checked **per call at runtime** (ADR-0019); `undecided` by default = always denied |
| Uninstall | Removes the directory, **keeps data** (ADR-0032) | Removes the directory **and wipes the authorization record** (a reinstall inherits nothing) |

### Installing (v1: local zip import)

The zip root (or a single nested folder) contains `module.json` and the executable it points to at `entry`.
Settings → Plugins page → "Third-party modules" → "Import module". Import validates **shape only** (manifest
parses, id is legal, entry exists); **authorization is not granted at import** — it is decided before first run.

### Module UI: a declaration, not data

A module sends its layout as a notification frame `ui.declare` (`params.yaml` = `sideui/v1` text); the host's UI
layer validates it against **ADR-0017's node/token whitelist** via `UiCardHost.LoadFromText` and then renders.
A non-compliant declaration is **rejected and named in the log**, never silently dropped. Binding slots `{path}`
read data from the module's `state` event projection (the UI channel carries declarations, not per-frame data).
The service layer passes declaration text through only; validation and rendering live in the UI layer
(direction gate).

### Module external-invocation bridge (ADR-0031 §6 / #742)

Besides card actions, an external caller (host button, `sd.exe invoke`, the 127.0.0.1:19193 HTTP endpoint)
can call a module's own methods directly with the **external lexeme** `module::<moduleId>::<method>` — via
`ModuleInvocationRouter` (`Services/Modules/`), the single normalization point, down the same chain as card actions.

Before the call a **read-only three-state check** yields one of four terminal states, which tells the caller where to guide:

| Terminal state | When | Guide |
|---|---|---|
| `not_installed` | manifest absent from the modules dir | third-party module area of the settings page |
| `artifact_missing` | manifest present but `entry` artifact gone | prompt reinstall |
| `spawn_failed` | process fails to start / handshake fails | prompt and retry by cause |
| `module_error` | the module returned a business error | surface the code and message as-is |

Not authorized is not one of these four — ADR-0019 authorizes capability families, not whether a module can be
called; when a module actually asks for a capability, `ModuleApiBus` returns 2002.

The host exposes command `host.module-invoke` (`sd.exe invoke host.module-invoke` or HTTP POST to the bus
endpoint), with the argument `{ "invocation": "module::vcode::open", "value": "..." }`.

**AI-assistant button takeover**: write the AI-assistant mode value in Settings directly as an external lexeme
(e.g. `module::vcode::open`); the sidebar Ask-AI button then routes through the module external-invocation bridge
(`ModuleAiChatEntry`). If the module is not installed it guides and falls back to built-in logic — no interface
to implement, it is callable once installed (#742).

### Delivery & integration (the checklist a module author self-tests against)

**Package shape**: a zip whose root (or a single wrapping directory) holds `module.json` and the executable
`entry` points at — two files are enough. No SDK, no compile-time dependency (a module can be written in any
language that speaks the protocol over stdio).

**Manifest fields** (`module.json`; everything except `id`/`entry` is optional):

| Field | Purpose | Default |
|---|---|---|
| `id` | directory name / vhost name / authorization ledger key (lowercase alphanumerics and hyphens) | **required** |
| `entry` | entry executable name, relative to the module directory | **required** |
| `name` / `nameI18n` | display name; `nameI18n` is `{language code: text}` | falls back to `id` |
| `version` | version | `1.0.0` |
| `description` / `descriptionI18n` / `author` | shown on the module list page | empty |
| `capabilities` | capability families **consumed** (authorization is per family, ADR-0019) | `[]` |
| `provides` / `supersedes` | capability families **provided** / old providers superseded | `[]` |
| `mounts` | **mount-kind declaration** (#708, install-time, multi-select): how this module surfaces in the host; whitelist `card` / `background` / `tool` / `overlay` (see table below). Splits duties with the runtime declaration `ui.declare` — mounts decide the mounting point and activation policy, `ui.declare` decides what the UI looks like | `[]` (no UI surface) |
| `icon` | `.svg` path inside the module directory (vector, tinted by the theme) | no icon |
| `minHostVersion` / `apiVersion` | minimum host version / required host module API version | not checked / `1` |

**Mount kinds (`mounts` values, #708)** — one `sideui/v1` declaration, different host containers:

| Value | Kind | Host mount point | Activation policy |
|---|---|---|---|
| `card` | card | module card in the left card stream (right-click the card to pick a module) | lazy: spawned on first card render (ADR-0018); when `card` is declared, `card.sideui.json` must exist (static gate cross-check) |
| `background` | headless background | no UI — capabilities serve the host/other modules only | spawned at host startup (`ModuleBackgroundStarter`) |
| `tool` | tool | Settings → Tools page, "Module tools & overlays" section | on first open of the tool panel |
| `overlay` | overlay window | floating desktop window (mirrors the AI assistant / voice floating form) | on first open of the overlay window |

The default (absent/empty array) means no UI surface at all: the module lives only when invoked
(capability provision / command routing) — the difference from `background` is that the latter is
spawned at host startup. The whitelist has two synchronized sources: the static gate
`check-module-manifest.ps1` and the runtime `Models/ModuleMounts.cs` (per ADR-0019 §5) — changing
the enum requires updating both.

**How a module declares its UI and state** (this is the whole of "drawing the interface"):

1. After a successful handshake (`initialize`), send the notification frame `ui.declare` with `params.json` set
   to a `sideui/v1` **JSON text** (JSON is a YAML 1.2 subset, so the host's validation pipeline takes it as-is and
   the module needs no YAML library).
2. Data goes out as `event` frames with `topic = "state"`; **the payload's top-level keys** are exactly the
   vocabulary `{path}` can read in the declaration (the host invents no keys and does not parse nested objects).
3. Action names on the card are sent straight back to the module (`invoke`); what changes next is up to the
   module, by sending another `state` event.

**Self-test checklist** (every item here is a trap we have hit):

- [ ] every node, token and text slot in the declaration is whitelisted — **bare literals are always rejected**;
      text is either `@key` (dictionary) or `{path}`
- [ ] boolean slots carry the **string** `"true"`/`"false"` (the host's condition nodes compare strings by
      ordinal, and some languages stringify booleans as a capitalised `True`)
- [ ] on stdio, stdout carries **frames only**; diagnostics go to stderr (pollution is detected and named)
- [ ] none of the three degradations is a silent blank: no module picked / module not installed **or its files
      missing** / no (or invalid) declaration — each renders one explicit line
- [ ] an invalid declaration can be reproduced by changing one line, showing "rejected + named in the log"
      rather than guesswork
- [ ] uninstall really retreats: the directory is deleted, the card falls back to a hint, and the authorization
      ledger is wiped too (a reinstall inherits no old grant)

**Reference implementation**: [Vcode](https://github.com/MrKop-git/Vcode) (Rust, the SideDesk module for
DeepSeek DSH) — `ui.rs` is the declaration payload, `protocol.rs` the frame channel, and `e2e-protocol.py`
(under that repo's `tools/`) a protocol driver playing the host.

**Where these guarantees are pinned** (what goes red first when the protocol or the whitelist changes): this
repo's `ModuleUiChainTests` (install → declaration → render → action round-trip → uninstall, through the
production entry point), `JsonDeclarationTests` (the declaration payload **a real module sends**), and Vcode's
own protocol driver script (the real process speaking the protocol).

### What the host's declarative UI can express (for module authors)

What a module can declare is exactly the whitelist in `nodes.v1.json` — anything outside it is **rejected
by the host** (the validator and CI read the same criteria). Current boundary and why:

| You want | Host today | Note |
|---|---|---|
| Layout (row/column/grid/repeat/group) | ✅ `Stack` `Grid` `Repeat` `Box` `Section` | enough |
| Plain text / icon / badge / progress | ✅ `Text` `Icon` `Badge` `Meter` `RatioBar` `PieChart` `MetricCard` | enough |
| Button / toggle / file drop | ✅ `Button` `Toggle` `FileDrop` | interaction events also include `submit` / `input` (below) |
| **Typing input** | ✅ `TextBox` (batch 2) | `submit` (Enter, immediate) / `input` (text changed, **300 ms debounce**); the value reaches the host via the element's `Tag` and a value-carrying action |
| **Markdown rich text** | ✅ `Markdown` (batch 1) | reuses the bundled native renderer (headings/lists/tables/code/images/math) |
| **Collapsible block** | ✅ `Collapsible` (batch 1) | conclusion first, details on demand |
| **Code block / highlighting / copy** | ✅ `CodeBlock` (batch 2) | monospace + light highlighting (C#/JS/TS/Python/JSON/Bash) + one-click copy; `language` is a choice whitelist |
| **Terminal ANSI / diff** | ✅ `AnsiText` / `Diff` (batch 2) | ANSI's 16 colours are **collapsed onto semantics** (red→danger, green→success, the rest→accent); diff colours line by line |
| **Select / hierarchical list / image** | ✅ `Select` / `Tree` / `Image` (batch 2) | `Select` fires `change` **carrying the value**; `Tree` is a flat list with `depth` (no collapsing in v1 — wrapping a `Repeat` in `Collapsible` inside the template covers that); `Image` takes **local file paths only** (no URLs; `decodeWidth` bounds decoding) |
| **Inline confirm bar** | ✅ `ConfirmBar` (batch 2) | one sentence plus confirm/cancel buttons, inline in the content; a modal dialog is too heavy for continuous in-card interaction |
| **Incremental append for long lists** | ✅ (batch 2) | when a `Repeat` collection source hands back the *same item instances* and only appends, only the tail is rendered (existing items are not rebuilt); a source that mints new instances falls back to a full rebuild — **correct either way, the fast path just doesn't kick in** |
| **Long-list virtualization** | ⚠️ opt-in (batch 2, `virtualize: true` + a bounded `height`) | swaps in an `ItemsControl` + `VirtualizingStackPanel`: **only items inside the viewport are measured/arranged and get containers** (off-screen items have none). **It saves layout, not construction** — the `Repeat` element tree is fully built when the declaration is evaluated, so no memory is reclaimed. Real savings need DataTemplate lazy generation, a separate piece of work. `virtualize` is mutually exclusive with `columns` / `squareCells` (column layouts do not virtualize); giving both falls back to plain layout and logs |

**Interaction events (the complete set today)**: `click` / `change` / `drop` / `submit` / `input`.
The last two hang off `TextBox` only; values travel via `IUiActionHost.TryInvoke(action, value)`
(**default implementation**, so existing hosts are unaffected).

**Parameter shape a value-carrying action sends to the module** (#667): value-carrying actions on a
module card (`TextBox`'s `submit`/`input`, `Select`'s `change`) pass the value straight to the module
through `invoke`, in a deliberately **neutral** shape:

```json
{"jsonrpc":"2.0","id":"…","method":"<the action name from the declaration>","params":{"value":"the text the user typed"}}
```

The host does not prescribe business field names — the module reads it as it sees fit (Vcode's
`dsh.ask` uses it as the prompt). **Actions without a value send no `params`** (zero change for
existing modules).

**Structured data in state** (#667): a top-level `state` key **may be an array or an object**, so a
declaration can lay it out with `Repeat` / `{path.field}` instead of squeezing progress into one line:

```json
{"messages":[{"role":"user","text":"alpha"},{"role":"assistant","text":"beta"}]}
```

```yaml
- type: Repeat
  repeat: { source: messages, as: m }
  children: [ { type: Text, props: { text: "{m.text}" } } ]
```

**One level only**: each array element must be an **object** (fields → scalars), and child nodes read
them as `{as.field}`; a scalar element yields no fields (renders empty) — a deliberate degradation, so
give it fields when you need them. Anything deeper (an object's field being another object/array) is
not flattened: the binding vocabulary is one level, so flattening would be unusable anyway.

**Hard rule for text slots**: every text slot accepts only `@key` (dictionary) or `{path}` (data binding);
**bare literals are rejected** (ADR-0017 §3) — so markdown and labels must come through a data source.

**Adding a node touches three places** (missing any one fails the gates): the whitelist in
`resources/ui/nodes.v1.json`, `UiRenderer.RenderableTypes`, and the builder (now collected in the dispatch
table in `UiHostNodeRegistry.cs`, one file per node holding its construction).

### Boundaries (v1, stated honestly)

- What is installed is an **executable**: the pre-import user confirmation is the only trust gate; there is no
  signature check, and the declared capabilities are presentation only.
- The **module card** (#657 batch 2) has landed: add a "Module card" and right-click it to pick an installed
  module; the card then renders the layout that module declares. No module picked / not installed / no or
  invalid declaration each get an explicit message, never a silent blank.
- **Authorization**: third-party modules are listed alongside bundled ones in the authorization window
  (Settings → Plugins → "Module authorization"); `undecided` by default = capability calls are always denied
  at runtime (fail-closed), and a user's change there takes effect immediately.
- A module market (backend/admin UI) is decided separately — see ADR-0034 "Open / deferred".

## Existing Plugins

| Plugin | Mode | Distribution | Purpose |
|---|---|---|---|
| SystemCleaner | native | csproj → host `plugins/` | System cleaner (for development; lands in the host run directory) |
| DeskClock | native | csproj → `_PACK/market-samples` | Clock (market sample) |
| HelloWorld | native | csproj → `_PACK/market-samples` | Minimal example (market sample) |
| HelloWorldHtml | html | `manifest.json` → sample | Minimal HTML plugin example |
| TavernAI | html | `manifest.json` → sample | Tavern AI game: scripted role-play + world-state tracking + autosave (`aiChat` bridge reference implementation) |
| DeskPet | html | `manifest.json` → sample | AI desk pet: outfit changes with the selected LLM, chat companion (issue #188; `aiChat`/`aiInfo` bridge reference implementation) |
