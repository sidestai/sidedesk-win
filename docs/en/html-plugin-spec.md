# SideDesk HTML Component Mode Plugin Specification (apiVersion 1)

> **English edition.** Source of truth: [html-plugin-spec.md](../html-plugin-spec.md) (Chinese). Translated 2026-10-07. The Chinese version is authoritative; this translation follows on a best-effort basis.

> Applicable host: SideDesk Windows client (WPF / .NET, embedded WebView2)
> Corresponding implementation: `src/SideDesk/Services/Plugins/` (PluginConfig / HtmlPluginHost / HtmlPluginAdapter / PluginLoaderService / PluginMarketBridge), `src/SideDesk/Windows/PluginSettingsWindow`, sample `plugins/HelloWorldHtml/`

---

## 1. Overview and Design Principles

The SideDesk plugin system supports two loading modes, distinguished by the `mode` field in `plugin.json`:

| Mode | `mode` | Form | Runtime environment |
|---|---|---|---|
| Native mode | `"native"` (default) | .NET DLL (implements `ISideDeskPlugin`) | In-process (hot loading via a collectible AssemblyLoadContext) |
| HTML component mode | `"html"` | Pure static HTML/CSS/JS | WebView2 sandbox (each plugin gets its own virtual host origin) |

Design principles (modeled on the Chrome extension model):

1. **Manifest declaration**: `plugin.json` ↔ `manifest.json`. Installation, enabling, version, and entry point are all declared in the manifest; the host loads according to the declaration.
2. **Controlled runtime environment**: plugin pages do not run on an arbitrary `file://` or public origin, but on a dedicated virtual host `https://sd-plugin-<id>.local/` allocated by the host, isolated from other plugins on the same machine and from the host's own pages (separate origin, separate storage).
3. **Minimal capability exposure**: plugins can only call methods within the host whitelist through the `window.sideDesk` bridge (currently `getConfig` / `setConfig` / `openUrl` / `aiChat` / `aiInfo`). Unregistered methods are rejected with a structured error; `aiChat` / `aiInfo` additionally require the manifest to declare `permissions:["ai"]` (deny by default).
4. **Message bridge rather than direct access**: plugins and the host communicate only through versioned JSON message envelopes (an in-process postMessage channel, analogous to `chrome.runtime.sendMessage`); host internal state (account, credentials, other plugins' data) is completely invisible to plugins.
5. **Reuse existing lifecycle**: HTML plugins are adapted to `ISideDeskPlugin` via `HtmlPluginAdapter`; installation / market / mounting / enable-disable / uninstall all reuse the existing DLL plugin pipeline, introducing no parallel system.

## 2. Package Structure

Plugins are distributed as zip packages (local import or market download). Once unpacked:

```
<plugin root>/
├── plugin.json        # Required: manifest
├── module.html        # Required (html mode): module display page
├── settings.html      # Optional: settings page (when present, a "Settings" entry appears in the Settings → Plugins list)
└── assets/            # Optional: images / styles / scripts and other static assets
```

- The zip may be flat (`plugin.json` at the archive root) or contain a single root folder; the installer locates it automatically by the `FindPluginRoot` rule (same as existing DLL plugins).
- **Pure static constraint**: html mode must not contain any executable / DLL; all assets in the package are loaded by WebView2 through a read-only virtual host mapping.

## 3. Manifest Field Table (plugin.json)

| Field | Type | Required | Description |
|---|---|---|---|
| `id` | string | Yes | Unique plugin identifier; used for the directory name, virtual host name, and private storage file name. Lowercase letters/digits/hyphens recommended |
| `name` | string | Yes | Display name |
| `version` | string | Yes | Plugin version |
| `description` | string | No | Description |
| `author` | string | No | Author |
| `icon` | string | No | **Relative path to a `.svg` inside the plugin directory is recommended** (e.g. `assets/icon.svg`) — the host renders it as a vector and tints it with the theme in menus/lists (issue #200); existing plugins may use emoji (rendered as text only, **no new ones**, red line #10); when empty or the file is missing, the host renders a built-in vector puzzle icon and never shows the path text. Bitmap paths (.png etc.) are not supported this cycle and always fall back to the default graphic |
| `minHostVersion` | string | No | Minimum host version |
| `enabled` | bool | No | Default `true` |
| `mode` | string | No | **New**: `"native"` (default) or `"html"` |
| `moduleHtml` | string | Required in html mode | **New**: module page HTML file (relative to the plugin directory). Its existence is enforced at install and load time |
| `settingsHtml` | string | No | **New**: settings page HTML file. When the file exists, a "Plugin Settings" button appears on the settings page |
| `permissions` | string[] | No | Declarative permission list. **`aiChat` / `aiInfo` are already enforced**: must include `"ai"` to be callable (issue #187 / #188); other values are currently declarative only, reserved for future capabilities |
| `apiVersion` | int | No | **New**: the host API version depended upon, default `1`. Loading is rejected when greater than the version the host supports |

Native-mode fields (`entry` / `pluginClass` / `xaml`) are unused in html mode.

Example:

```json
{
  "id": "hello-world-html",
  "name": "Hello World (HTML mode)",
  "version": "0.1.0",
  "mode": "html",
  "moduleHtml": "module.html",
  "settingsHtml": "settings.html",
  "permissions": [],
  "apiVersion": 1,
  "icon": "🌐",
  "minHostVersion": "1.0.0",
  "enabled": true
}
```

## 4. Runtime Environment and Sandbox

The implementation lives in `Services/Plugins/HtmlPluginHost.cs` (the single WebView2 wrapper shared by the module page and the settings page):

1. **Virtual host mapping**: after `EnsureCoreWebView2Async` (shared default Environment), call
   `SetVirtualHostNameToFolderMapping("sd-plugin-<id>.local", plugin directory, Allow)`,
   so plugin static assets can only be resolved from their own origin; on uninstall, `ClearVirtualHostNameToFolderMapping` clears it.
2. **CSP injected by the host**: document responses are not served directly through the mapping; instead the host serves them itself via `WebResourceRequested` and attaches a
   `Content-Security-Policy` **response header** (the plugin's own `<meta>` is not trusted):

   ```
   default-src 'self';
   script-src 'self' 'unsafe-inline';
   style-src 'self' 'unsafe-inline';
   img-src 'self' data:; font-src 'self' data:;
   connect-src 'self'; frame-src 'none'; object-src 'none'; base-uri 'self'
   ```

   Effect: external scripts / external resources / iframe embedding are blocked; only assets within the plugin origin and inline scripts/styles are allowed.
3. **Navigation whitelist**: `NavigationStarting` intercepts navigation to any host other than this virtual host — always cancelled; `http/https` external links are opened in the system default browser (following `NotificationActionService.OpenUrl`).
4. **Window and debugging restrictions**: `AreDevToolsEnabled = false`, `IsStatusBarEnabled = false`, `AreDefaultContextMenusEnabled = false`; `NewWindowRequested` is fully taken over (`window.open` / `target=_blank` are not allowed through; external links go to the system browser).
5. **Path traversal protection**: when servicing documents itself, the host prefix-checks relative paths with `GetFullPath`, rejecting requests that escape the plugin directory (returns 404).

> Note: Web storage such as `localStorage` is isolated by the virtual host origin and usable by plugins, but **always use `getConfig`/`setConfig` for state persistence** (see §8); when the host uninstalls a plugin, the private storage semantics are clear and shared across instances.

## 5. Message Protocol (Versioned)

All host ↔ plugin messages are JSON envelopes carrying the protocol version `v` (currently `1`). The host silently ignores messages with `v != 1`.

**Request (plugin → host)**

```json
{ "v": 1, "id": 3, "method": "setConfig", "params": { "userName": "Xiao Wang" } }
```

**Response (host → plugin)**

```json
{ "v": 1, "id": 3, "ok": true, "data": null }
```

```json
{ "v": 1, "id": 3, "ok": false, "error": { "code": "unknownMethod", "message": "unknown method: foo" } }
```

**Event (host → plugin; no id, no response expected)**

```json
{ "v": 1, "event": "themeChanged", "data": { "theme": "dark" } }
```

```json
{ "v": 1, "event": "languageChanged", "data": { "lang": "en" } }
```

**Error codes**

| code | Meaning |
|---|---|
| `unknownMethod` | Unregistered method name (anything outside the whitelist is rejected) |
| `invalidParams` | Missing or wrong-typed parameters (e.g. `setConfig` passed a non-object, `openUrl` not http/https, illegal `messages` shape for `aiChat`) |
| `permissionDenied` | The manifest does not declare the permission the method requires (currently `aiChat` / `aiInfo` require `permissions:["ai"]`) |
| `aiNotConfigured` | `aiChat`: the host has no AI model or API key configured (the user should be directed to Settings → LLM) |
| `aiChatFailed` | `aiChat`: the upstream request the host sent on the plugin's behalf failed (network error / HTTP error / unexpected response shape) |
| `aiInfoFailed` | `aiInfo`: reading the host AI configuration failed (rare; usually corrupted local storage) |

### Injected SDK: window.sideDesk

The host injects a bridge script on every document creation via `AddScriptToExecuteOnDocumentCreated`; plugins use `window.sideDesk` directly (Promise-based):

| Member | Signature | Description |
|---|---|---|
| `apiVersion` | `number` | Bridge protocol version (currently `1`) |
| `call` | `call(method, params) => Promise` | Generic call; unregistered methods reject with a structured error |
| `getConfig` | `() => Promise<object>` | Read the plugin's private configuration |
| `setConfig` | `(data: object) => Promise` | Overwrite the plugin's private configuration |
| `openUrl` | `(url: string) => Promise` | Open a link in the system default browser (http/https only) |
| `aiChat` | `(params: object) => Promise<{content}>` | AI-proxied chat completion (see §6.3; requires `permissions:["ai"]`) |
| `aiInfo` | `() => Promise<{providerId, providerName, modelId, region, hasKey}>` | Identity metadata of the currently selected model, without base URL or key (see §6.4; requires `permissions:["ai"]`) |
| `onEvent` | `(cb) => unsubscribe` | Subscribe to host events; callback signature `cb(data, eventName)` |

## 6. Host API Reference

### 6.1 getConfig / setConfig (plugin private storage)

- Storage location: `%LocalAppData%\SideDesk\plugin-data\<pluginId>.json` (namespaced per plugin; the file name is sanitized).
- All reads and writes go through the bridge (`HtmlPluginDataStore`); plugins cannot touch other plugins' or the host's data.
- `setConfig` has **whole-overwrite** semantics: first `getConfig`, merge, then write back (the sample plugin uses this pattern).
- Values must be JSON-serializable objects; keep them small (preference/state data).

### 6.2 openUrl

`window.sideDesk.openUrl('https://example.com')`: the host opens it in the system default browser. Only `http://` / `https://` are accepted; other protocols are rejected with `invalidParams`. **There is no variant where the host logs in or makes the request on the plugin's behalf.**

### 6.3 aiChat (AI proxy, issue #187)

`window.sideDesk.aiChat({ messages, temperature?, maxTokens? })`: the host uses the **configured chat model** (Settings → LLM, `AIConfigManager`, the same provider and key as AI Chat) to send chat completions on the plugin's behalf, returning `Promise<{ content: string }>` on success.

- **Why the host proxies**: the sandbox CSP `connect-src 'self'` blocks plugins from connecting directly to external APIs; and the security red line requires that keys never be handed down to plugins. The plugin only submits a message list; the host only returns the content.
- **Authorization gate**: the manifest `permissions` must include `"ai"`, otherwise `permissionDenied` (the first enforcement of the deny-by-default principle).
- **Parameters**: `messages` is a non-empty `{role, content}` array (≤64 entries, each ≤32000 characters); `temperature` defaults to 0.8 (0~2); `maxTokens` defaults to 2048 (16~8192). Any illegal shape yields `invalidParams`.
- **Failure semantics**: no model/key configured on the host → `aiNotConfigured` (the plugin should show guidance text, not an error dialog); any other failure → `aiChatFailed`. No failure on the host side ever surfaces as an exception; the bridge always returns a structured error.
- **Request shape**: OpenAI-compatible `{ model, messages, temperature, max_tokens }`, on the same call chain as AI Chat / voice text cleanup (`HtmlPluginAiBridge`).

### 6.4 aiInfo (model identity query, issue #188)

`window.sideDesk.aiInfo()`: returns the identity metadata of the **currently selected model** as `Promise<{ providerId, providerName, modelId, region, hasKey }>`, so "appearance follows model" plugins (desktop pets) can perceive the host's current LLM.

- **Authorization gate**: same permission family as `aiChat` — the manifest `permissions` must include `"ai"`, otherwise `permissionDenied`.
- **Return-body red line**: never includes `ApiBaseUrl` or any key material — a relay/proxy base URL may be related to internal network topology and is treated the same as a key. A plugin knows at most "which provider's which model is in use, and whether a key is configured".
- **No push event**: the host does not broadcast model switches; plugins poll on demand (the desktop pet polls on a 12-second heartbeat and, on detecting a change in `providerId|modelId`, plays a transform animation and changes skin).
- **Failure semantics**: read failure (corrupted local storage and similar rare cases) → `aiInfoFailed`; on an older host without this method the call rejects with `unknownMethod`, and the plugin should degrade to "model-agnostic" rather than error out.

### 6.5 Events

| Event | data | Trigger |
|---|---|---|
| `themeChanged` | `{ "theme": "dark" \| "light" }` | On host theme switch (hooked to the global `App.ThemeChanged`); the value is `App.FrontendThemeParam` |
| `languageChanged` | `{ "lang": "zh-CN" \| "en" \| ... }` | On host UI language switch (hooked to `Lang.Changed`); the value is the full language code `Lang.Current` |

### 6.6 Security Red Lines

- **The bridge never passes through `AccountToken` or any credentials**. Navigation URLs, message envelopes, and injected scripts contain no host login state; the plugin page's virtual host origin is not same-origin with the host frontend, so it cannot read host cookies / storage either. `aiChat` likewise does not pass through API keys — keys exist only in request headers inside the host process; `aiInfo` does not return ApiBaseUrl — a relay address may be related to internal network topology and is treated the same as a key.
- Unregistered message types / unknown `method`s always return a structured error with no side effects.
- Adding to the method whitelist must go through host code review; deny by default.

## 7. Theme and Language

- **Initial theme/language**: the module page / settings page navigation URL carries `?theme=dark|light&lang=<language code>` (theme follows the host's `App.FrontendThemeParam` convention; `lang` is `Lang.Current`, e.g. `zh-CN` / `en`). The plugin reads it from `location.search`.
- **Runtime switching**: when the host switches theme/language it broadcasts `themeChanged` / `languageChanged` events respectively; plugins subscribe via `onEvent` and adapt immediately (the sample plugin switches CSS variables via a `data-theme` attribute).
- **Multilingual**: the host provides no string service; plugins embed their own multilingual dictionaries and select strings by `?lang=` / `languageChanged` (prefix matching with fallback is possible, e.g. `zh` matches `zh-CN`/`zh-TW`); they can also persist the user's language preference via `getConfig`.

## 8. Lifecycle

| Stage | Behavior (same as existing DLL plugins) |
|---|---|
| Install | Local zip import or market download → safe extraction to a staging directory → validate `plugin.json` (html mode additionally validates the presence of `moduleHtml`) → move to `plugins/<id>` → hot load |
| Enable / disable | The settings page toggle writes to `Settings.DisabledPlugins` and reloads; `mode` has no special branch |
| Update | Overwrite-install by the same ID: first uninstall the old instance (`OnUnloaded` releases all host controls), then deploy and load |
| Uninstall | Settings page "Delete": uninstall the instance + delete the plugin directory. The private storage file `%LocalAppData%\SideDesk\plugin-data\<id>.json` is currently retained (can be cleaned up manually) |
| Module page display | After choosing "Add component → Plugin", `CreatePluginUI()` returns an `HtmlPluginHost` control; the same plugin can have multiple instances, each independent |
| State persistence | **The module page is a display state**: it is not guaranteed to be persistent. Any state that must survive across instances / restarts is always persisted via `getConfig`/`setConfig` |
| App exit | The existing `App.DisposeAllWebView2` mechanism + the adapter's `OnUnloaded` explicit `Dispose` (clear mapping, unsubscribe, release controls) |

> After the settings page saves, an already-displayed module instance does not refresh automatically; the module reads the new configuration the next time it is created (add / re-render / restart). Plugins needing immediate linkage can poll `getConfig` themselves or agree on rebuilding the module after the user acts.

## 9. Distribution and Security

### Distribution

- **Local import**: Settings → Plugins → Import plugin (select a zip).
- **Plugin market**: the market backend (`sidedesk_plugin` table / download endpoint) is independent of plugin form; html plugins list with zero changes.
- **Hash / signature**: a reserved item in the spec, not implemented this cycle. Future versions will add sha256 verification and publisher signing to the install pipeline.

### Install hardening (implemented)

| Protection | Mechanism |
|---|---|
| zip slip | Prefix-check extraction entry paths, rejecting escapes (existing) |
| zip bomb | Entry-count cap **5000**, cumulative extracted-byte cap **200MB** (counting both declared length and actual bytes written) |
| Illegal package | Missing `plugin.json` / missing `id` / html mode missing `moduleHtml` → show a dialog and discard the staging directory |

### Developer security checklist

- ✅ All scripts / styles / images are bundled inside the package (CSP blocks external scripts, `connect-src 'self'` restricts network requests).
- ✅ Use `getConfig/setConfig` for state, do not rely on `localStorage`.
- ❌ Do not attempt to load external scripts / fonts / remote frameworks (they will be blocked by CSP).
- ❌ Do not collect or store any user credentials in the page; the bridge and host neither provide nor should be asked to provide login state.
- ❌ Do not rely on DevTools / context menus / `window.open` (disabled by the sandbox).

## 10. Compatibility Strategy

- **`mode` default = `"native"`**: existing DLL plugin manifests (DeskClock / HelloWorld / SystemCleaner, etc.) need no modification; the loading path is unchanged line for line.
- **`apiVersion`**: the host currently supports `1`; a package with `apiVersion > 1` is logged and rejected (installation may complete, but on load failure the host shows a dialog prompting a restart and retry).
- **WebView2 Runtime missing**: reuse the existing `common.webview2InitializationFailed` text to show the error in the module area.
- **Old client installing a new package**: an old host that does not recognize the `mode:"html"` field treats it as native and fails to load for lack of `entry` (without crashing); it is recommended to note the minimum host version (`minHostVersion`) in the market.

## 11. Full Sample Plugin (Appendix)

`plugins/HelloWorldHtml/`: a greeting + a counter that reads/writes configuration through the bridge (module page); the settings page edits the form of address; adapts to light/dark themes.

### plugin.json

```json
{
  "id": "hello-world-html",
  "name": "Hello World (HTML mode)",
  "version": "0.1.0",
  "description": "HTML component mode sample plugin: a greeting + a counter that reads/writes configuration through the window.sideDesk bridge, with light/dark theme support",
  "author": "SideDesk community",
  "mode": "html",
  "moduleHtml": "module.html",
  "settingsHtml": "settings.html",
  "permissions": [],
  "apiVersion": 1,
  "icon": "🌐",
  "minHostVersion": "1.0.0",
  "enabled": true
}
```

### module.html

```html
<!DOCTYPE html>
<html lang="zh-CN" data-theme="dark">
<head>
<meta charset="UTF-8">
<meta name="viewport" content="width=device-width, initial-scale=1.0">
<title>Hello World (HTML mode)</title>
<style>
  /* Theme tokens: the host delivers them via ?theme= and the themeChanged event; the page toggles dark/light accordingly */
  :root, [data-theme="dark"] {
    --bg: #16181d;
    --panel: #1e2128;
    --ink: #e8e4d8;
    --muted: #8a8fa0;
    --accent: #e8b04b;
    --accent-ink: #16181d;
    --line: rgba(232, 228, 216, 0.14);
  }
  [data-theme="light"] {
    --bg: #f4f1e8;
    --panel: #fffdf6;
    --ink: #23252b;
    --muted: #84806f;
    --accent: #b96a2a;
    --accent-ink: #fffdf6;
    --line: rgba(35, 37, 43, 0.14);
  }

  * { margin: 0; padding: 0; box-sizing: border-box; }
  html, body { height: 100%; }
  body {
    background: var(--bg);
    color: var(--ink);
    font-family: Georgia, "Palatino Linotype", "Songti SC", "SimSun", serif;
    display: flex; align-items: stretch; justify-content: stretch;
    overflow: hidden;
    transition: background .35s ease, color .35s ease;
  }

  .ticket {
    flex: 1;
    display: flex; flex-direction: column; justify-content: space-between;
    background: var(--panel);
    border: 1px dashed var(--line);
    border-radius: 14px;
    padding: 18px 20px;
    margin: 8px;
    transition: background .35s ease, border-color .35s ease;
  }

  .kicker {
    font-family: Consolas, "Courier New", monospace;
    font-size: 10px; letter-spacing: .32em; text-transform: uppercase;
    color: var(--muted);
  }

  .greeting {
    font-size: 21px; line-height: 1.45; font-weight: 600;
    margin-top: 8px;
  }
  .greeting em { font-style: normal; color: var(--accent); }

  .counter-row {
    display: flex; align-items: flex-end; justify-content: space-between;
    gap: 12px;
    border-top: 1px solid var(--line);
    padding-top: 12px;
  }
  .count-label {
    font-family: Consolas, "Courier New", monospace;
    font-size: 10px; letter-spacing: .24em; color: var(--muted);
    text-transform: uppercase; margin-bottom: 2px;
  }
  .count {
    font-family: Consolas, "Courier New", monospace;
    font-size: 34px; font-weight: 700; line-height: 1;
    font-variant-numeric: tabular-nums;
  }
  .count.bump { animation: bump .28s ease; }
  @keyframes bump { 40% { transform: scale(1.14); color: var(--accent); } }

  button.punch {
    font-family: inherit; font-size: 14px;
    background: var(--accent); color: var(--accent-ink);
    border: none; border-radius: 10px;
    padding: 10px 18px;
    cursor: pointer;
    box-shadow: 0 3px 0 rgba(0,0,0,.22);
    transition: transform .12s ease, box-shadow .12s ease, background .35s ease;
  }
  button.punch:hover { transform: translateY(-1px); box-shadow: 0 4px 0 rgba(0,0,0,.26); }
  button.punch:active { transform: translateY(2px); box-shadow: 0 1px 0 rgba(0,0,0,.22); }

  .stub {
    display: flex; justify-content: space-between;
    font-family: Consolas, "Courier New", monospace;
    font-size: 9px; letter-spacing: .18em; color: var(--muted);
    margin-top: 10px;
  }
</style>
</head>
<body>
  <div class="ticket">
    <div>
      <div class="kicker">SideDesk · Html Plugin</div>
      <div class="greeting" id="greeting">你好，朋友。</div>
    </div>
    <div>
      <div class="counter-row">
        <div>
          <div class="count-label">Punch Count</div>
          <div class="count" id="count">0</div>
        </div>
        <button class="punch" id="addBtn">+1</button>
      </div>
      <div class="stub">
        <span>HELLO-WORLD-HTML</span>
        <span id="stamp">API v1</span>
      </div>
    </div>
  </div>

<script>
(function () {
  var countEl = document.getElementById('count');
  var greetingEl = document.getElementById('greeting');
  var cfg = { count: 0, userName: '' };
  var saving = false;

  // Theme: initially from ?theme= in the URL, then follow the host themeChanged event
  var theme = new URLSearchParams(location.search).get('theme') || 'dark';
  applyTheme(theme);
  window.sideDesk.onEvent(function (data, event) {
    if (event === 'themeChanged' && data && data.theme) applyTheme(data.theme);
  });

  function applyTheme(t) {
    document.documentElement.setAttribute('data-theme', t === 'light' ? 'light' : 'dark');
  }

  function render() {
    var name = (cfg.userName || '').trim() || '朋友';
    greetingEl.innerHTML = '';
    greetingEl.appendChild(document.createTextNode('你好，'));
    var em = document.createElement('em');
    em.textContent = name;
    greetingEl.appendChild(em);
    greetingEl.appendChild(document.createTextNode('。'));
    countEl.textContent = String(cfg.count | 0);
  }

  async function persist() {
    if (saving) return;
    saving = true;
    try { await window.sideDesk.setConfig(cfg); } catch (e) { /* the host returns a structured error */ }
    saving = false;
  }

  document.getElementById('addBtn').addEventListener('click', function () {
    cfg.count = (cfg.count | 0) + 1;
    render();
    countEl.classList.remove('bump');
    void countEl.offsetWidth; // restart the animation
    countEl.classList.add('bump');
    persist();
  });

  // Read the plugin private configuration initially (after the user name is changed on the Settings page, it takes effect the next time the module is created)
  window.sideDesk.getConfig()
    .then(function (data) { if (data) { cfg = Object.assign(cfg, data); } render(); })
    .catch(render);
})();
</script>
</body>
</html>
```

### settings.html

```html
<!DOCTYPE html>
<html lang="zh-CN" data-theme="dark">
<head>
<meta charset="UTF-8">
<meta name="viewport" content="width=device-width, initial-scale=1.0">
<title>Hello World (HTML mode) · Settings</title>
<style>
  :root, [data-theme="dark"] {
    --bg: #16181d;
    --panel: #1e2128;
    --ink: #e8e4d8;
    --muted: #8a8fa0;
    --accent: #e8b04b;
    --accent-ink: #16181d;
    --line: rgba(232, 228, 216, 0.14);
    --input: #121418;
  }
  [data-theme="light"] {
    --bg: #f4f1e8;
    --panel: #fffdf6;
    --ink: #23252b;
    --muted: #84806f;
    --accent: #b96a2a;
    --accent-ink: #fffdf6;
    --line: rgba(35, 37, 43, 0.14);
    --input: #f4f1e8;
  }

  * { margin: 0; padding: 0; box-sizing: border-box; }
  html, body { height: 100%; }
  body {
    background: var(--bg);
    color: var(--ink);
    font-family: Georgia, "Palatino Linotype", "Songti SC", "SimSun", serif;
    display: flex; align-items: center; justify-content: center;
    transition: background .35s ease, color .35s ease;
  }

  .card {
    width: min(440px, calc(100% - 48px));
    background: var(--panel);
    border: 1px dashed var(--line);
    border-radius: 14px;
    padding: 28px 30px 24px;
    transition: background .35s ease, border-color .35s ease;
  }

  .kicker {
    font-family: Consolas, "Courier New", monospace;
    font-size: 10px; letter-spacing: .32em; text-transform: uppercase;
    color: var(--muted);
  }
  h1 { font-size: 20px; margin: 10px 0 4px; }
  .hint { font-size: 12px; color: var(--muted); line-height: 1.6; margin-bottom: 18px; }

  label {
    display: block;
    font-family: Consolas, "Courier New", monospace;
    font-size: 10px; letter-spacing: .24em; text-transform: uppercase;
    color: var(--muted);
    margin-bottom: 6px;
  }
  input[type="text"] {
    width: 100%;
    font-family: inherit; font-size: 15px;
    color: var(--ink);
    background: var(--input);
    border: 1px solid var(--line);
    border-radius: 10px;
    padding: 11px 14px;
    outline: none;
    transition: border-color .2s ease, background .35s ease;
  }
  input[type="text"]:focus { border-color: var(--accent); }

  .row { display: flex; align-items: center; gap: 14px; margin-top: 18px; }
  button.save {
    font-family: inherit; font-size: 14px;
    background: var(--accent); color: var(--accent-ink);
    border: none; border-radius: 10px;
    padding: 10px 22px;
    cursor: pointer;
    box-shadow: 0 3px 0 rgba(0,0,0,.22);
    transition: transform .12s ease, box-shadow .12s ease, background .35s ease;
  }
  button.save:hover { transform: translateY(-1px); box-shadow: 0 4px 0 rgba(0,0,0,.26); }
  button.save:active { transform: translateY(2px); box-shadow: 0 1px 0 rgba(0,0,0,.22); }
  button.save:disabled { opacity: .55; cursor: default; transform: none; }

  .status { font-size: 12px; color: var(--muted); min-height: 16px; }
  .status.ok { color: var(--accent); }
</style>
</head>
<body>
  <div class="card">
    <div class="kicker">SideDesk · Html Plugin · Settings</div>
    <h1>Hello World Settings</h1>
    <p class="hint">The configuration is saved to the plugin private storage via window.sideDesk.setConfig and takes effect the next time the module page is created.</p>

    <label for="userName">Your name</label>
    <input type="text" id="userName" maxlength="24" placeholder="朋友" autocomplete="off">

    <div class="row">
      <button class="save" id="saveBtn">Save</button>
      <span class="status" id="status"></span>
    </div>
  </div>

<script>
(function () {
  var input = document.getElementById('userName');
  var saveBtn = document.getElementById('saveBtn');
  var status = document.getElementById('status');
  var cfg = {};
  var statusTimer = 0;

  var theme = new URLSearchParams(location.search).get('theme') || 'dark';
  applyTheme(theme);
  window.sideDesk.onEvent(function (data, event) {
    if (event === 'themeChanged' && data && data.theme) applyTheme(data.theme);
  });

  function applyTheme(t) {
    document.documentElement.setAttribute('data-theme', t === 'light' ? 'light' : 'dark');
  }

  function flash(text, ok) {
    status.textContent = text;
    status.className = 'status' + (ok ? ' ok' : '');
    clearTimeout(statusTimer);
    statusTimer = setTimeout(function () { status.textContent = ''; }, 2500);
  }

  saveBtn.addEventListener('click', async function () {
    cfg.userName = input.value.trim();
    saveBtn.disabled = true;
    try {
      await window.sideDesk.setConfig(cfg);
      flash('Saved ✓', true);
    } catch (err) {
      flash('Save failed: ' + ((err && err.message) || 'unknown error'), false);
    }
    saveBtn.disabled = false;
  });

  input.addEventListener('keydown', function (e) {
    if (e.key === 'Enter') saveBtn.click();
  });

  window.sideDesk.getConfig()
    .then(function (data) {
      if (data) { cfg = data; input.value = data.userName || ''; }
    })
    .catch(function () { flash('Failed to read configuration', false); });
})();
</script>
</body>
</html>
```

---

## Appendix: Implementation File Index

| File | Role |
|---|---|
| `Services/Plugins/PluginConfig.cs` | manifest model (adds Mode / ModuleHtml / SettingsHtml / Permissions / ApiVersion) |
| `Services/Plugins/HtmlPluginHost.cs` | the single WebView2 sandbox wrapper + message bridge + plugin private storage (HtmlPluginDataStore) |
| `Services/Plugins/HtmlPluginAiBridge.cs` | `aiChat`/`aiInfo` AI proxy bridge (permission gate / parameter validation / request construction / response parsing, issue #187 / #188) |
| `Services/Plugins/HtmlPluginAdapter.cs` | ISideDeskPlugin adapter |
| `Services/Plugins/PluginLoaderService.cs` | the `mode == "html"` branch preceding `LoadPluginFromDirectory` |
| `Services/Plugins/PluginMarketBridge.cs` | install validation (moduleHtml) + zip bomb caps |
| `Views/PluginsSettingsPage.xaml(.cs)` | settings page plugin list; the per-row "Plugin Settings" button opens the settings window (migrated out of `SettingsWindow` as a whole page starting from [UI-2] #72 Stage 4d batch 2) |
| `Windows/PluginSettingsWindow.xaml(.cs)` | settings window (loads settings.html) |
| `plugins/HelloWorldHtml/` | the reference implementation for this spec |
| `plugins/TavernAI/` | Tavern AI game — reference implementation of the `aiChat` bridge + `permissions:["ai"]` (issue #187) |
| `plugins/DeskPet/` | AI desktop pet — its appearance changes automatically with the selected model; reference implementation of the `aiInfo` bridge (issue #188) |
