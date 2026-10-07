# SideDesk Product and Developer Documentation

> **English edition.** Source of truth: [product-and-developer-docs.md](../product-and-developer-docs.md) (Chinese). Translated 2026-10-07. The Chinese version is authoritative; this translation follows on a best-effort basis.

> A complete guide for "end users / component authors / secondary developers / operators."
> Covers the product form, all components, the variable system, the external APIs (local HTTP / MCP / WebSocket / backend REST / plugin bridge), and development conventions.
> Based on hands-on inspection of the current four codebases: `sidedesk-win-exe` (Windows client), `sidedesk-admin-backend` (backend), `sidedesk-admin-frontend` (admin console), `chrome-extension-selector` (browser extension).

---

## Document Scope (Division of Labor with the "SideDesk User Manual")

This document is a **product and developer reference**. It explains "what it is and how to integrate": the product form, component data models, external APIs, and plugin / backend / build conventions. Step-by-step instructions aimed at end users (installation, the UI, how to use each module, settings, FAQ, with screenshots) are out of scope here — see the [SideDesk User Manual](user-manual.md).

| Document | Audience | Questions it answers |
|---|---|---|
| This document (`product-and-developer-docs.md`) | Product / component authors / secondary developers / operators | What it is, how to integrate (API / data models / build) |
| [SideDesk User Manual](user-manual.md) | End users | How to use it (installation, operations, settings, FAQ) |

In one line: **integration, extension, and secondary development follow this document; day-to-day operations follow the user manual above.**
When describing a component, this document gives only "what it is / how its data is stored / how it is invoked", and does not repeat click-by-click steps.

---

## Table of Contents

1. [Product Overview](#1-product-overview)
2. [Core Concepts](#2-core-concepts)
3. [Complete Component Catalog (26 Types)](#3-complete-component-catalog-26-types)
4. [Cross-Cutting Features](#4-cross-cutting-features)
5. [Data Dashboard and Variable System](#5-data-dashboard-and-variable-system)
6. [Developer Integration APIs](#6-developer-integration-apis)
7. [Plugin System](#7-plugin-system)
8. [Backend Architecture](#8-backend-architecture)
9. [Admin Frontend (Console)](#9-admin-frontend-console)
10. [Chrome Extension](#10-chrome-extension)
11. [Build, Version and Release](#11-build-version-and-release)
12. [Secondary Development Conventions](#12-secondary-development-conventions)
13. [Port and Address Quick Reference](#13-port-and-address-quick-reference)
14. [Appendix A: Product Experience Overview](#appendix-a-product-experience-overview)

---

## 1. Product Overview

**SideDesk** is a productivity panel tool that stays resident at the edge of the desktop: it docks scrollable "micro-screen windows" to both sides of the main display, presenting high-frequency information, todos, data dashboards, shortcuts, and more as "components" in one place, and supports team collaboration, cloud sync, and external programs / AI writing data.

> For an experience-oriented feature overview, design rationale, and comparison with similar tools, see [Appendix A: Product Experience Overview](#appendix-a-product-experience-overview).

The product consists of four independently deployable parts:

| Deliverable | Codename directory | Tech stack | Responsibility |
|---|---|---|---|
| **Windows client** | `sidedesk-win-exe` | WPF / .NET 10 (`net10.0-windows10.0.19041`) | The main desktop sidebar; renders components, local storage, cloud sync, built-in HTTP/WS/MCP services |
| **Backend service** | `sidedesk-admin-backend` | NestJS + TypeORM + MySQL + Redis | Server-side capabilities: account / team / share / sync / variable / digital employee / plugin market, etc. |
| **Admin frontend** | `sidedesk-admin-frontend` | Vue 3 + Vite + TypeScript | Operations / enterprise console, deployed under the `/console` subpath |
| **Browser extension** | `chrome-extension-selector` | Chrome MV3 | A CSS Selector picker for web page elements, working with the data dashboard to scrape web data |

### 1.1 Key Addresses (switch with build parameters)

- China-region site: `https://sidedesk.bigjing.com`, API base `https://api.sidedesk.bigjing.com/console`
- International site: `https://sidedesk.desktxp.com`, API base `https://api.sidedesk.desktxp.com/console`
- The domain is selected at compile time by the `ApiRegion` build symbol (`API_REGION_EN`) in `SideDesk.csproj`, and at runtime it is read uniformly from `Constants.URLs.ServerBaseUrl`.

### 1.2 In-Process Network Services (Client)

The client starts three local listening services within the main process (see [§6](#6-developer-integration-apis)):

| Port | Protocol | Purpose |
|---|---|---|
| `19191` | WebSocket | Communicate with the browser extension (CDP scraping coordination, message broadcast) |
| `19192` | HTTP / SSE | MCP (Model Context Protocol) service, called by the AI assistant |
| `19195` | HTTP | Local business API: variable read/write, notification push, AI Chat proxy, status query |

---

## 2. Core Concepts

Understanding the following terms will help you read the later sections:

- **Micro-screen window (Window)**: a docking area (left / right / both sides); inside is a vertically scrollable list of panels, and some panels can be pinned. The configuration is persisted in `windows.json` and local SQLite.
- **Panel / component (PanelItem / PanelType)**: a functional unit within a window (todo, sticky note, data dashboard…). The `PanelType` enum has 26 values in total; see [§3](#3-complete-component-catalog-26-types).
- **Group (Group)**: a container-type component that can nest sub-panels (`ChildPanels`), used for collapsing and categorization.
- **Scope (Scope)**: the boundary that data and configuration belong to. A `corpId` value = **team** scope (shared within the team, across members); empty = **personal** scope (isolated by `userId`). Variables, data items, and shares all follow this model.
- **Server ID (ServerId)**: a stable ID written back by the backend after a local panel is first synced, used for idempotent cloud updates; `null` means not yet synced.
- **Data variable (Variable)**: a key-value unit shared between the data dashboard and external programs; `varKey` is unique within a scope, and it can be produced by web page polling or written manually by an external API (a manual value takes priority over a polled value).
- **Variable set (VariableSet)**: aggregates several variables via `SUM/AVG/MAX/MIN/COUNT` into one locally derived variable; supports wildcard matching (e.g. `qoder.count*`).

---

## 3. Complete Component Catalog (26 Types)

`PanelType` defines all component types. The table below groups them by function, listing the purpose, right-click configurable items, and whether they appear in the "Add module" menu.

> Legend: ★ = the user can add it directly via the "Add module" menu; — = generated by the system / another entry point, or the add entry is not yet open.
> This section is the component **catalog** (what it is / data model / capability boundary). The **step-by-step instructions** for each component (where to click, what to fill in, common pitfalls) are in chapters 4–5 of the [SideDesk User Manual](user-manual.md); they are not repeated here.

### 3.1 Information and Productivity

| Component | Enum value | Description | Main capabilities |
|---|---|---|---|
| Shortcut ★ | `QuickGroup` | Group of file / program / URL / cloud drive shortcuts | Can associate `GroupId`; supports drag-and-drop add and icon fetching (Favicon) |
| Sticky note ★ | `StickyNotes` | Lightweight text sticky note, per-panel storage | Create / edit / delete; supports global sticky notes and in-module sticky notes; Markdown preview, paste images, pin to desktop; MCP supports add/delete/query |
| Note ★ | `Notes` | Note card panel (`DeskNoteBoard`) | Multiple note cards (`DeskNoteCard`), Markdown rendering, independent floating-window editing |
| Today's todo ★ | `TodoList` | Today's task list (`TodoItem`) | Check off, sort; archive across days |
| Clipboard favorites ★ | `Clipboard` | Manually favorited clipboard entries (`ClipboardSavedItem`) | Permanently save frequently used text / images / files |
| Clipboard history | `ClipboardHistory` | Automatically recorded clipboard history (about 100 entries max) | Text / image / file; MCP can search |
| Signal light ★ | `SignalLight` | Multi-color status light indicator | Configurable vertical / horizontal layout, spacing, alignment (`SignalLightVertical/Spacing/Alignment`) |

### 3.2 Time and Focus

| Component | Enum value | Description | Main capabilities |
|---|---|---|---|
| Timer ★ | `Timer` | Stopwatch / multiple timers (`TimerItem`) | Start-stop, reset |
| Countdown ★ | `Countdown` | Countdown to expiry (`CountdownItem`) | Target-time reminder |
| Pomodoro ★ | `Pomodoro` | Pomodoro Technique | Focus / short break / long break; MCP can query status, start/stop, and count rounds |
| Check-in ★ | `CheckIn` | Multiple check-in buttons; one click = +1, also mirrored into "daily activity" | 6 presets + custom (text / icon / color); right-click "Columns" 1–4 and "Style" 4 kinds (see below) |

**Check-in right-click menu**:
- **Columns**: 1 / 2 / 3 / 4 columns (`CheckInColumns`, default 2); reflows the UniformGrid in real time.
- **Style** (`CheckInStyle`, default `IconTextVertical`):
  | Option | Value | Effect |
  |---|---|---|
  | Text only | `TextOnly` | Shows only text + count badge |
  | Icon only | `IconOnly` | Shows only emoji icon + count badge |
  | Icon over text | `IconTextVertical` | Icon on top, text below (default) |
  | Icon beside text | `IconTextHorizontal` | Icon on left, text on right |
  > The count badge (number in the top-right corner) is retained under all styles, satisfying the core need of "one click = +1, button shows the number".

### 3.3 Data and Visualization

| Component | Enum value | Description | Main capabilities |
|---|---|---|---|
| Data dashboard ★ | `DataDashboard` | Core component for web data scraping + variable display (`DataDashboardItem`) | Selector scraping, scheduled polling, manual variables, columns (`DashboardColumns` 1–4); see [§5](#5-data-dashboard-and-variable-system) |
| System info ★ | `SystemMonitor` | CPU / memory / network system monitoring | Real-time metrics (mouse/keyboard counts are shown only in the bottom status bar, not on the card) |
| Usage stats | `UsageStats` | App / window usage statistics (add entry currently hidden) | Data provided by `WindowUsageService` |
| Screen time ★ | `ScreenTime` | Today's screen usage time statistics | Right-click style menu; `ScreenTimeHourlyService` records hourly |
| Daily activity ★ | `DailyActivity` | Activity count aggregated by day (check-ins and other operations mirrored in) | `DailyActivityService.AddAsync(corpId, type, date, delta)` |
| Calendar ★ | `Calendar` | Monthly calendar / date display | — |

### 3.4 Content and Media

| Component | Enum value | Description | Main capabilities |
|---|---|---|---|
| File area ★ | `FileArea` | Folder / file shortcut area (`FileAreaItem`) | Layout `LargeIcons/SmallIcons/List` (`FileAreaLayout`), columns 1–4 (`FileAreaColumns`), drag-and-drop |
| Image carousel ★ | `ImageCarousel` | Image carousel display | Auto-switching |
| AI chat | `AIChat` | Embedded AI chat panel | Uses the local `/ai-chat` proxy; the key never leaves the machine |
| DeepSeek assistant | `Dsh` | DeepSeek side-mounted assistant panel | Quick AI Q&A; uses the local proxy chain |
| Baidu search | `WebBaidu` | Embedded web component (WebView2) | Hosted by `WebViewModePanel` |
| External plugin ★ | `Plugin` | Custom component mounted by a third-party plugin | See [§7](#7-plugin-system) |

### 3.5 Collaboration and Organization

| Component | Enum value | Description | Main capabilities |
|---|---|---|---|
| Group ★ | `Group` | Container component; collapses and categorizes other panels | `ChildPanels`, `IsExpanded`, custom background color |
| Digital employee | `DigitalEmployee` | Displays digital employees (`DigitalEmployeeIds` references the global employee library) | Per-row count 1–5 (`DigitalEmployeeColumns`); `DigitalEmployeeApiService` |
| Friend | `Friend` | Friend relationship display (`FriendName`/`FriendAvatarPath`) | `FriendService` |

### 3.6 Common Appearance Capabilities for All Components

All components support the following common configuration (provided by `ModuleControl` / `WrapWidget`):

- **Custom background color** (`BGColor`, null = follow theme).
- **Hide frame** (`HideFrame`: removes border / title / background / padding, blending into the desktop).
- **Content area height** (`PanelHeight`, null = auto).
- **Pin** (`IsPinned`: rendered in the pinned area above the scroll region).
- **Right-click menu / title bar ▾ menu**: each component can inject custom menu items (e.g. "Columns", "Style").
- **Add to team library / share**: share a component with others or a team (see [§4.3](#43-team-library-and-sharing)).

---

## 4. Cross-Cutting Features

### 4.1 Login and Account

- **OAuth login** (`OAuthLoginService`): the client `LoginWindow` goes through browser authorization, obtains a JWT (`AppSettings.AccountToken`), then calls the backend.
- The account system is managed by the backend `oauth` / `system` / `team` modules; personal keys and team keys share the account identity.

### 4.2 Local Storage and Cloud Sync

- **Local database** (`LocalDbService`, SQLite): window config, row-level data (`local_item_row`), etc. are stored locally, ensuring offline availability and instant open.
  - Row types `row_type` (e.g. `check_in` check-in rows) are organized by the component dimension.
- **Cloud sync** (`CloudSyncService` + `RowChangeTracker`):
  - `RowChangeTracker.GetRowType / IsRowSyncable` determines syncable rows;
  - Sync follows a "snapshot → push → write back ServerId" closed loop; the backend `sidebar/sync` and `sidebar/item-row` modules handle it.
  - Module-level settings are stored in `item_data` (the check-in `CheckInColumns`, `CheckInStyle`, etc. are written here); list data (`CheckInItems`) does not go into `item_data`.

### 4.3 Team Library and Sharing

- **Team** (`TeamService`): one person can belong to multiple teams without switching teams — any desktop can mix shared modules from different teams.
- **Share** (backend `sidebar/share` and `team` modules + frontend `share` view):
  - Select several elements and share them with others or a team;
  - The other party adds them using a **share code**;
  - Controls can be set to be operable by everyone or **read-only**;
  - Supports window-level sharing (`window_share`), share import (`share_import`), and share permissions (`share_permissions`).

### 4.4 Theme and Appearance

- **Theme management** (`ThemeManager` + `Themes/`, `resources/themes/`): Dark / Light / System three states, with a customizable theme color; MCP provides `set_theme`.
- The theme dictionary is coupled to the plugin page colors (see the plugin spec's `getConfig`).

### 4.5 Internationalization (i18n)

- **13 languages**: `zh-CN / en / de / es / fr / it / ja / ko / pl / pt-BR / ru / tr / zh-TW`, loaded at runtime by `Framework/Lang.cs`; changing translations requires no recompile.
- Call conventions, key naming, the add-key flow, and the fallback chain are detailed in [§12.1](#121-internationalization-i18n-development-conventions).

### 4.6 Hotkeys and Automation

- **Global hotkeys** (`GlobalHotkeyService`) + **keyboard hook** (`KeyboardHookService`): summon, show/hide, voice (`MainWindow.VoiceHotkey.cs`), etc.
- **Virtual desktop** (`VirtualDesktopService`), **focus watch** (`FocusWatchService`).

### 4.7 Notifications

- **Notification service** (`NotificationService`): in-app notification bar rendering;
- **Local HTTP** `POST /notify` lets an external script push a notification (see [§6.1](#61-local-http-api-port-19195));
- **Team notification** (`TeamNotificationService`), **notification sync** (`NotificationSyncService`), **mobile voice** (`MobileVoiceService`).

#### Team Member Operation Notifications

When a member changes a team card / micro-screen, the server persists and pushes `team_item_notice` to the **remaining members** (excluding the actor itself); on the client, `App.HandleTeamNotice` → `NotificationSyncService.BuildTeamNoticeText` generates text by `reason`, entering both the bubble and the notification center.

| `reason` | Meaning | Attached fields |
|---|---|---|
| `created` | Team card added / team micro-screen created | — |
| `renamed` | Card or micro-screen renamed | `oldTitle` |
| `updated` | Card content (`itemData` / `itemType`) modified | — |
| `relocated` | Card moved to another micro-screen or group | `barTitle` |
| `restored` | Deleted card / micro-screen restored | — |
| `joined` | Personal card joined to a team | — |
| `rows_changed` | Row data within a card added/updated/deleted | `added` / `updated` / `deleted` |
| `deleted` / `moved` | Content removed (author deleted it, or reassigned to another team) | — |

Key conventions:

- **Judge by "real change", not "every sync".** `sync()` reports the full structure, so unchanged cards are rewritten each time; `SyncService` compares each item against the old value in the DB (`stableStringify` eliminates client object key-order differences) and only sends a notification when something truly changed — otherwise one sync would flood the whole team with as many notifications as there are cards.
- **The two kinds of text have different semantics.** `deleted` / `moved` have accompanying immediate-cleanup instructions (`team_item_removed` / `team_bar_removed`), so the text can promise "removed from your micro-screen"; member-operation types only state objectively "who did what", and local data is refreshed by `share_item_meta_updated` / `bar_meta_updated` or waits for the next reconciliation, so the text does not promise the local state has changed.
- **Renaming must also broadcast the meta update.** Otherwise other members receive a "renamed" notification yet still see the old name; more importantly, when a member client holds the old name, its next full report will change the title back, and two members fight over the title back and forth.
- **Data dashboard cards report only add/delete, not pure modification.** `DataDashboardItem.Value` is the value periodically scraped by the client's `DataPollingService` (default 60-second cycle) and is reported along with row data; a change in scrape result is not "a member performed an operation", and sending it would keep spamming other members. Therefore `ItemRowService`, for `itemType === 'DataDashboard'`, notifies only when `added`/`deleted` is nonzero, and the count does not include `updated`, avoiding text that attributes a polling-induced change to that member. Other card types (todo, clipboard, check-in, shortcut, etc.) still send every time.
- **Do not overwrite the ordering of cards within a micro-screen.** `sidedesk_item` has no order column and `pull()` does not sort either, so the order of cards within a micro-screen is purely client-local state, invisible to the server; the order between micro-screens is stored in `user_bar`, which is a per-person layout rather than a team-shared operation.

### 4.8 Cloud Drive and Files

- **Baidu Netdisk** (`BaiduPanService` + `BaiduPanWindow`), **generic cloud drive** (`CloudDriveService`),
- **Object storage**: `S3StorageService`, `WebDavStorageService`;
- Upload encryption (`SyncEncryption`).

### 4.9 Digital Employees / MCP Tool Market

- **Digital employee** (`DigitalEmployeeApiService` + backend `digital-employee` module + frontend view).
- **MCP tool registration** (`McpToolRegistryService` + backend `mcp-tool` module + frontend `mcp-tools` view + `db/mcp-tool-preset.json` presets).
- **Plugin market** (backend `market`, `plugin-market` migration + frontend `plugin-market`/`app-market`/`web-market` views).

### 4.10 Auto Update

- **Velopack** (`VelopackUpdateService`): pulls update packages from `VelopackUpdateUrl` (signature + timestamp); version number rules in [§11](#11-build-version-and-release).
- **Auto-start on boot** (`AutoStartService`).

---

## 5. Data Dashboard and Variable System

The data dashboard (`DataDashboard`) is SideDesk's "data hub": it unifies **web data scraping**, **variable storage**, **external writes**, and **multi-device real-time sync** into a single model.

### 5.1 Data Flow Overview

```
Web data source ──(CDP scraping / selector)──► DataPollingService ──► variable(varKey=value)
                                                        │
External program ──(local HTTP /variable/set)──┐        ├─► DataDashboard component render
AI assistant ──(MCP tool)──────────────────────┤──► SetVariableValue (manual value takes priority)
Other devices ──(backend REST value/set)───────┘        │
                                                        └─► WebSocket push data_variable_value_changed
```

### 5.2 Data Item (DataItem / DataDashboardItem)

A data item describes "from where, by what means, how often to scrape":

| Field | Description |
|---|---|
| `label` | Data item name |
| `targetUrl` | Target URL |
| `selector` | Selector content (CSS / XPath / regex / JS script) |
| `selectorType` | `xpath` / `css` / `regex` / `js` (empty = legacy auto-detection) |
| `refreshInterval` | Refresh interval (seconds) |
| `browserId` / `profileId` | Target browser and Profile (CDP connection targeting) |
| `templateId` | Associated data template ID (see the data template market) |
| `itemLocalId` | Client-local ID |

### 5.3 Scraping Engine (DataPollingService)

`Services/DataPollingService.cs` (about 1900 lines) is the central data source:

- Uniformly manages **scheduled scraping** of all dashboard items; panel components are only responsible for display and do not issue requests themselves.
- Connects to a real browser or a self-launched hidden browser via **CDP (Chrome DevTools Protocol)** (ports auto-allocated starting from `9300`).
- The **connection pool** is grouped and reused by `{browserId}_{profileId}`, avoiding repeated connections that trigger the "allow remote debugging?" prompt.
- **Identity deduplication**: when the same data source is spread across multiple windows, it polls only once, and after a value updates it broadcasts to all duplicate instances, each refreshing by its own Id.
- **Overlap prevention**: if the previous scrape has not finished, this round is skipped.
- Supports **app mode** (a standalone window with no address bar) and hidden browsers; on exit it uniformly cleans up self-launched processes and open targets.

### 5.4 Variable (Variable)

- `varKey` is unique within a scope (personal or team); `varValue` is the current value.
- **Manual value takes priority**: after an external API write it is marked `Manual`, and polling no longer overwrites it until `/variable/clear` releases it.
- Client services: `DataVariableService` (connects to the backend) + `VariableSetService` (aggregation).

### 5.5 Variable Set (VariableSet)

Aggregates several variables into one derived variable (computed locally):

| Field | Description |
|---|---|
| `varKey` | Variable set name (i.e. the derived variable name) |
| `op` | Aggregation logic: `SUM` / `AVG` / `MAX` / `MIN` / `COUNT` |
| `sourceKeys` | Explicitly selected list of source variable names |
| `pattern` | Wildcard match (e.g. `qoder.count*`; empty = disabled) |

> Variables and variable sets **share a namespace**: `/sidebar/data-variable/check` validates both tables at once; a name is available only if neither has it.

### 5.6 Data Template (DataTemplate) Reference and Sync Spec

A data template is a "reusable configuration source" for data dashboard data points. The relationship between templates and dashboards follows this spec:

1. **A template must have a server ID (forced upload)**
   - After a data template is created it must be published to the server and obtain a server-side ID; when others use it they always reference it by server ID, keeping only a cached copy locally.
   - Team templates are published via `TeamService.SaveTeamTemplateAsync`; market templates are delivered by the backend (the Id is an encrypt2 ciphertext).
   - Purpose: the referencing party always gets the server-authoritative version; only then can template updates be perceived by all referencing parties.
2. **A dashboard copies the template's data-point JSON (self-sufficient at runtime)**
   - When creating a dashboard from a template, the client **copies** the template's "data point settings JSON" (`Selectors`: each point's URL / selector / type / variable name / interval / extraction) into the dashboard's data items (each point materialized as a `DataDashboardItem`, sharing `DashboardGroupId` within a group).
   - During polling / data fetch, only the locally copied point config is read — there is **no need to pull the template JSON again**; offline-capable, with no template dependency at runtime.
3. **Template update → forcibly overwrites the points of referencing dashboards**
   - After a template is modified on the server, dashboards referencing it (`TemplateId` matching) have their point settings JSON **forcibly overwritten** by the new template: data items within the group are regenerated by the template's `EffectiveSelectors`.
   - The overwrite only touches "base settings" (point structure / selector / interval, etc., which follow the template); it preserves the group ID, display card, browser / Profile, and team affiliation, and preserves the already-scraped current value by varKey.
   - Trigger timing: takes effect as soon as possible when the template is saved / synced down.
4. **Dashboard points from a template are not editable and not displayed**
   - If a dashboard data item's source is a template (`TemplateId` non-empty), the template and market tabs of the new/edit dialog **do not display data points** and only show the selected template; points follow the template, so edit the template at the template editing entry; to edit freely you must first "disconnect the template reference" and convert to a custom dashboard.
   - User-created dashboard points (no `TemplateId`) can be freely added/deleted/edited in the right column of the dialog (whole-group editing).
5. **Browser / Profile do not belong to the template**
   - Template creation / editing does not provide browser and Profile selection; the two are chosen by the user only when "creating a data item with a template", and are stored in the data item (`browserId` / `profileId`).
   - The template update, when overwriting points, does not change the browser / Profile.

> **Implementation status**: items 1, 2, and 5 are done; item 4 is done (the dialog has left/right columns, with the right column being the point list; the template and market tabs do not show points and only show the selected template, the custom tab allows add/delete/edit, and editing is whole-group reconciliation). Item 3 (template update forced overwrite) and the "disconnect reference to convert to custom" escape button of item 4 are yet to be implemented.

---

## 6. Developer Integration APIs

SideDesk provides **4 kinds** of integration surface: local HTTP, MCP, WebSocket (extension), and backend REST. External programs / AI / web pages / other devices can all read and write variables or drive components in a suitable way.

### 6.1 Local HTTP API (Port 19195)

- Implementation: `Services/HttpServerService.cs` (`System.Net.HttpListener`, no extra dependencies).
- Listen: `http://127.0.0.1:19195/`, **enabled by default**; the port can be changed in "Settings → Tools".
- Aimed at **local scripts / tools**; CORS is enabled (for the web version of the AI Chat frontend to make cross-origin requests).

| Method | Path | Description |
|---|---|---|
| GET | `/` or `/status` | Service status (name / port / running / time) |
| POST | `/notify` | Push a notification to the notification bar. Body: `{"title":"..","body":".."}` (when not JSON, the whole body is used as the text) |
| GET | `/variable/list` | Snapshot of all variables' current values: `[{key,value,label,manual}]` (includes polling items / variable sets / manual values) |
| GET | `/variable/teams` | List of teams the currently logged-in user can write to `[{corpId,name}]` (returns 401 if not logged in; used externally to get corpId) |
| GET | `/variable/set?key=NAME&value=VAL[&corpId=ZZ]` | Set a single variable (manual value takes priority) |
| POST | `/variable/set` | A single `{key,value}` or a batch `{items:[{key,value}]}` (compatible with `varKey`/`varValue`); `corpId` may be at the top level or on each item |
| GET | `/variable/clear?key=NAME[&corpId=ZZ]` | Clear the manual value and restore the polling / aggregated auto value |
| GET | `/ai-chat/config` | Local AI config (API Key masked) + list of supported models |
| * | `/ai-chat/**` | Local proxy for the web version of AI chat (the key never leaves the machine) |

**Write semantics and scope** (`/variable/set`):
- **Logged in**: with or without `corpId`, it syncs to the server. Without → personal scope (backend WS pushes to this person's other devices); with `corpId` (team encrypted ID, queryable first via `GET /variable/teams`) → validates that it belongs to the person's team, then submits; WS delivers the update to the team's other devices.
- **Not logged in**: writes only the local manual value; responds `forwarded=false`.
- Response `results[].found` (whether a variable of the same name already exists locally), `forwarded` (whether syncing to the backend succeeded), and on failure an accompanying `forwardError`.

**Example**:

```bash
# Set a personal variable
curl -X POST http://127.0.0.1:19195/variable/set \
     -H "Content-Type: application/json" \
     -d '{"key":"qcoder.count","value":42}'

# Batch-write a team variable (query corpId first)
curl http://127.0.0.1:19195/variable/teams
curl -X POST http://127.0.0.1:19195/variable/set \
     -H "Content-Type: application/json" \
     -d '{"corpId":"<team encrypted ID>","items":[{"key":"build.pass","value":"1"},{"key":"build.fail","value":"0"}]}'

# Push a notification
curl -X POST http://127.0.0.1:19195/notify \
     -H "Content-Type: application/json" \
     -d '{"title":"Build complete","body":"SideDesk v1.0.x has been packaged"}'
```

### 6.2 MCP Service (Port 19192)

- Implementation: `Services/McpServerService.cs`, which exposes SideDesk core functionality over **HTTP / SSE** transport for AI assistants (Claude / MCP-compatible clients) to call.
- Endpoint: `http://127.0.0.1:19192/` (`_mcpApp.RunHttpAsync(port: 19192)`).

**Registered tools (21)**:

| Category | Tool | Description |
|---|---|---|
| Settings / status | `get_settings` | Current settings overview (theme, layout, width…) |
| | `set_theme` | Switch theme (Dark/Light/System) |
| | `get_status` | Running status (MCP / WS / window count…) |
| | `set_layout` | Main-display docking layout (Left/Right/Both/None) |
| Window | `list_windows` | List all micro-screen window configs |
| WebSocket | `list_ws_clients` | List connected browser-extension clients |
| | `broadcast_ws` | Broadcast a message to all WS clients |
| Sticky notes | `list_notes` / `search_notes` / `create_note` / `delete_note` | Sticky note add/delete/query (`delete_note` is two-step: preview → `confirm=true`) |
| Clipboard | `list_clipboard_history` / `search_clipboard_history` | History (about 100 entries max, incl. text/image/file) |
| | `list_clipboard_favorites` / `search_clipboard_favorites` | Favorites |
| Pomodoro | `get_pomodoro_status` / `start_pomodoro` / `stop_pomodoro` / `start_short_break` / `start_long_break` / `get_pomodoro_count` | Pomodoro Technique control and statistics |

> The AI assistant can drive these tools via natural language, e.g. "create a sticky note in SideDesk: buy milk", "switch to dark theme", "list all windows". Tool implementations are centralized in `Services/AIToolService.cs`.

### 6.3 Browser Extension WebSocket (Port 19191)

- Implementation: `Services/WebSocketServerService.cs`, default `127.0.0.1:19191`; local debug WS falls back to a direct connection at `127.0.0.1:19190`.
- Purpose: communicate with the browser extension in [§10](#10-chrome-extension), working with data dashboard scraping; can also be driven by MCP's `broadcast_ws` / `list_ws_clients`.
- Data dashboard task loop (plugin mode): the host broadcasts `syncTasks` (a list of selector-type data items) on config sync / the extension's first register / receiving `getTasks` / switching to plugin mode, and broadcasts `fetch` at the refresh interval for scheduled pulls; the extension, when any tab finishes loading/refreshing, matches the list by URL to fetch data and returns it via `fetchResult` (with requestId = fetch reply; without requestId = active push, and the host stores the value by varKey). On a pull, if the page is already open the extension refreshes that page directly (replies `reloading`); if not open it replies `tab_not_open`, and the host launches the target browser in a standalone new window via `--new-window` + profile and hides it with SW_HIDE (**multiple data points of the same data dashboard v2 multi-selector share the same `DashboardGroupId` and one window**: when the first data point is not open, `--new-window url1 url2 …` opens all URLs of this dashboard at once as multiple tabs; different dashboards each get their own window; the recorded handle is keyed by group key + the URLs in the group, and is auto-closed when the program exits / the whole dashboard group is deleted, while a partial deletion within the group keeps the window; auto window-opening is budgeted per group, at most 3 times per group). The window-reuse order when clicking a data item: (1) restore the data-fetch window previously launched (including hidden) by `--new-window` → (2) send `showTab` asking the extension to bring the matching already-open tab in the browser (including a page the user opened themselves) to the foreground → (3) only if neither exists, open a new visible window with `--new-window`, so you can directly view the data-fetch page to troubleshoot. On failure/timeout the current value is kept and not zeroed. The full message contract is in the extension repo's `docs/websocket-protocol.md`.

### 6.4 Backend REST API + API Key

Aimed at **server-side / third-party machine calls** (does not depend on a local SideDesk running). The core is the data dashboard variable interface, with API Key authentication. Implementation locations: `src/module/sidebar/data-variable/`, `src/common/guards/auth.guard.ts`, `src/module/sidebar/api-key/`.

#### 6.4.1 API Key Authentication

- **Get a key** (the following interfaces go through JWT login state and **cannot** be called with an API Key):

  | Interface | Method | Description |
  |---|---|---|
  | `/sidebar/api-key/create` | POST | Create a key. The full Key is returned only once at creation; it can be bound to a person or a team, and an expiry can be set |
  | `/sidebar/api-key/list` | GET | List my keys (only the prefix `skd_xxxx` is shown, with team name and corpCode) |
  | `/sidebar/api-key/delete` | POST | Delete a key; it takes effect immediately |

  Key format: `skd_` prefix + 32 random characters (base58-style).

- **How to carry it** (priority high to low):
  1. Request header (recommended): `X-API-Key: skd_xxxxxxxx...`
  2. GET query parameter (fallback, when you can't customize the Header): `?apiKey=skd_xxxxxxxx...`
  > The query method goes into the gateway / access log / browser history, so it is less secure than the header; recommended only for server-side machine calls; for public networks prefer `X-API-Key`.

- **Authentication and authorization rules**:
  - Flow: format check (`skd_`) → DB lookup matching the hash → check status and expiry → validate the scope path; any failure returns `401 API Key invalid, expired, or not authorized for this interface`.
  - **Scope restriction**: v1 is fixed to `data-variable`, allowing only `/sidebar/data-variable/**`; the Key is not equivalent to a full login identity.
  - On success it attaches `req.user = { userId, apiKeyCorpId }`: `apiKeyCorpId` is the team the key is bound to (null for a personal key), and business logic defaults to acting on the team scope accordingly.
  - Only the SHA256 hash is stored in the DB; `last_used_at` is updated with a 60-second throttle per key.

#### 6.4.2 Variable Interface List (`/sidebar/data-variable`)

| Endpoint | Method | Auth | Description |
|---|---|---|---|
| `/items?corpId=` | GET | JWT / API Key | List all **data item** configs within the scope (whitelisted output; corpId is returned as an encrypted string) |
| `/list?corpId=` | GET | JWT / API Key | List all **variables** within the scope (`varKey/varValue/label/itemLocalId/corpId`) |
| `/sets?corpId=` | GET | JWT / API Key | List all **variable sets** (`varKey/op/sourceKeys/pattern/corpId`) |
| `/set/delete` | POST | JWT / API Key | Soft-delete a variable set by "scope + variable set name" |
| `/value/set` | POST | JWT / API Key | **Set a variable value** (the main entry for external programs; creates it if absent and attributes it to that scope; WS pushes it to online clients to take effect immediately) |
| `/check?varKey=&corpId=` | GET | JWT / API Key | Whether the variable name is available within the scope (validates both the variable table and the variable set table) |

`/value/set` request body (`VariableValueSetDto`):

| Field | Type | Required | Description |
|---|---|---|---|
| `key` | string | Yes | Variable name |
| `value` | string \| number | No | Variable value; empty / omitted = clear (server sets null) |
| `corpId` | string \| number | No | Team encrypted ID (empty = personal) |

Server logic (`setValue`):
- When `corpId` has a value, validate that the caller is a member of that team, otherwise `400 You are not a member of this team, cannot write team variables`;
- If it exists, update `varValue`; if not, **create** it with "caller + scope" and attribute it to that scope (an API Key with a team creates the variable under the team on first write);
- **The team bound to the API Key takes priority** (`req.user.apiKeyCorpId ?? dto.corpId`);
- After updating, push `{event:'data_variable_value_changed', data:{key,value}}` via WS to **online users** within the scope (personal → the person, team → all members), and return `{key,value,pushed}` (`pushed` = the number of online users actually pushed to).

**Example**:

```bash
# Write a team variable with an API Key (auto-created under the team if absent, and pushed to all members' devices)
curl -X POST https://api.sidedesk.bigjing.com/console/api/sidebar/data-variable/value/set \
     -H "Content-Type: application/json" \
     -H "X-API-Key: skd_xxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxx" \
     -d '{"key":"deploy.status","value":"success"}'

# List variables within the scope
curl -H "X-API-Key: skd_xxx..." \
     "https://api.sidedesk.bigjing.com/console/api/sidebar/data-variable/list"
```

> The relationship between the local HTTP `/variable/set` and the backend `/value/set`: when **logged in**, the local interface forwards to `/value/set` with the current JWT (`ForwardVariableToBackendAsync`), thereby syncing across devices; when not logged in it writes only locally. The two have different field names (local `key/value`, backend `key/value/corpId`) but the same semantics.

---

## 7. Plugin System

The full spec is in [`docs/html-plugin-spec.md`](html-plugin-spec.md). SideDesk supports two plugin modes, distinguished by `plugin.json`'s `mode`:

| Mode | `mode` | Form | Runtime |
|---|---|---|---|
| Native mode | `"native"` (default) | .NET DLL (implements `ISideDeskPlugin`) | In the host process (hot-reloadable via a collectible `AssemblyLoadContext`) |
| HTML component mode | `"html"` | Pure static HTML/CSS/JS | WebView2 sandbox (a separate virtual host domain per plugin) |

### 7.1 Design Principles (against the Chrome Extension Model)

1. **Manifest declaration**: `plugin.json` ↔ `manifest.json`; install / enable / version / entry are all declarative.
2. **Controlled runtime**: HTML plugins run on a dedicated virtual host `https://sd-plugin-<id>.local/`, **isolated** from other plugins and the host page (separate origin / storage).
3. **Minimal capability exposure**: plugins can only call host whitelisted methods through the `window.sideDesk` bridge (currently: `getConfig` / `setConfig` / `openUrl` / `aiChat` / `aiInfo`); unregistered methods are rejected structurally. `aiChat`/`aiInfo` are exposed only when `permissions: ["ai"]`.
4. **Message bridge communication**: versioned JSON envelope (postMessage); the host's internal state (account, credentials, other plugins' data) is invisible to plugins.
5. **Reused lifecycle**: HTML plugins are adapted into `ISideDeskPlugin` via `HtmlPluginAdapter`; install / market / mount / start-stop / uninstall reuse the DLL pipeline.

### 7.2 Package Structure

```
<plugin root>/
├── plugin.json        # Required: manifest
├── module.html        # Required (html mode): module display page
├── settings.html      # Optional: settings page (if present, a "Settings" entry appears in "Settings - Plugins")
└── assets/            # Optional: static assets
```

- The zip may be single-layer or have one root folder; the installer `FindPluginRoot` locates it automatically.
- **Pure static constraint**: html mode forbids including any executable / DLL.

### 7.3 Manifest Key Fields (`plugin.json`)

| Field | Type | Required | Description |
|---|---|---|---|
| `id` | string | Yes | Unique identifier (directory name / virtual host name / private storage file name); lowercase letters / digits / hyphens recommended |
| `name` | string | Yes | Display name |
| `version` | string | Yes | Plugin version |
| `mode` | string | No | `"native"` (default) or `"html"` |
| `moduleHtml` | string | Required for html | Module page HTML (relative to the plugin directory); its existence is forcibly validated on load |
| `settingsHtml` | string | No | Settings page HTML; a "Plugin settings" button appears when present |
| `permissions` | string[] | No | Declarative permissions (currently declared only, reserved for future compatibility) |
| `apiVersion` | int | No | Depends on the host API version, default `1`; refuses to load if greater than the host's supported version |
| `icon` / `description` / `author` / `minHostVersion` / `enabled` | — | No | General metadata |

> Native mode additionally has `entry` / `pluginClass` / `xaml` fields (not used by html mode). Related implementations in `Services/Plugins/` (`PluginConfig` / `HtmlPluginHost` / `HtmlPluginAdapter` / `PluginLoaderService` / `PluginMarketBridge`), `Windows/PluginSettingsWindow`, example `plugins/HelloWorldHtml/`.

---

## 8. Backend Architecture

Stack: **NestJS + TypeORM + MySQL + Redis**, managed with pnpm, Dockerized deployment (`Dockerfile` / `docker-compose-stg.yaml` / `-prod.yaml`). Entry `src/main.ts`, aggregating `src/app.module.ts`.

### 8.1 Top-Level Modules (`src/module/`)

| Module | Responsibility |
|---|---|
| `main` | Global / root assembly |
| `axios` | HTTP client wrapper |
| `redis` | Cache / session |
| `oauth` | Third-party login authorization |
| `system` | System / user / permission basics |
| `team` | Team and members (corp) |
| `friend` | Friend relationships |
| `corp` (within team) | Enterprise / team scope |
| `sidebar` | **SideDesk client core backend** (see below) |
| `digital-employee` | Digital employee |
| `mcp-tool` | MCP tool registry |
| `market` | Plugin / app market |
| `plugin-editor` | Online plugin editing |
| `cloud-drive` | Cloud drive integration |
| `notification` | Notification |
| `websocket` | Server-side WS (pushes events such as `data_variable_value_changed` to clients) |
| `upload` | File upload |
| `monitor` | Monitoring |
| `operation` | Operations / tracking |
| `client-install` | Client install / system install info |
| `acctree` | Account tree / org structure |

### 8.2 sidebar Sub-Modules (`src/module/sidebar/`)

| Sub-module | Responsibility |
|---|---|
| `desktop` | Desktop / window config |
| `bar` | Sidebar bar slots |
| `web-bar` | Web page bar slots |
| `group` | Group |
| `item` | Component item (panel) main table |
| `item-row` | Row-level data (`check_in` and other sync rows; `ITEM_TYPE_ROW_TYPE` maps component → row type) |
| `row-data` | Row data sub-table |
| `data-variable` | **Variable system** (variable / data item / variable set), see [§6.4](#64-backend-rest-api--api-key) |
| `data-template` | Data dashboard templates (market) |
| `daily-activity` | Daily activity |
| `screen-time` | Screen time (hourly) |
| `share` | Share (element / window / import / permission) |
| `sync` | Cloud sync main channel (snapshot / pull / write-back) |
| `api-key` | API Key management |
| `ai-token` | AI Token / LLM Key |
| `resource-pos` | Resource slot |
| `setting` | User settings |

### 8.3 Data Migration

Under `db/`, organized as `migration_*.sql` + `run-migration-*.cjs` (e.g. `migration_data_variable`, `migration_variable_set`, `migration_item_row`, `migration_daily_activity`, `migration_screen_time_hourly`, `migration_api_key`, `migration_share_*`, etc.), plus cleanup scripts (`cleanup-*.cjs`) and a backup directory.

### 8.4 Unified Response and Utilities

- Response wrapper: `ResultData.ok(...)` / `ResultData.fail(code,msg)` (`src/common/utils/result`).
- Scope resolution: `parseCorpId(corpId)` is compatible with the **team encrypted string** passed by the client; `encrypt2(id, true)` outputs an encrypted corpId.
- Auth: global `JwtAuthGuard`, containing an API Key branch (`const apiKey = req.get('X-API-Key') || req.query.apiKey;`).

---

## 9. Admin Frontend (Console)

Stack: **Vue 3 + Vite + TypeScript** (incl. Pinia, Vue Router, vue-i18n, Element Plus, etc.), deployed under the `/console` subpath.

Main views (`src/views/`):

| View | Function |
|---|---|
| `auth` | Login / register / authorization |
| `dashboard` | Overview dashboard |
| `system` | System management (user / role / permission) |
| `corp` | Enterprise / team management |
| `acctree` | Account tree |
| `resource` | Resource slot management |
| `share` | Share management |
| `data-template-market` | Data template market |
| `plugin-market` / `plugin-editor` | Plugin market / online editing |
| `app-market` / `web-market` | App / web market |
| `digital-employee` | Digital employee management |
| `mcp-tools` | MCP tool management |
| `ai-chat` | AI chat management |
| `web-bar` | Web page bar management |
| `monitor` | Monitoring |
| `phone-voice` | Mobile voice |
| `privacy-policy` | Privacy policy |
| `index` / `outside` / `result` / `exception` | Framework pages / fallback pages |

API wrappers are in `src/api/` (`auth`, `corp`, `share`, `system-manage`, `data-template`, `digital-employee`, `mcp`, `monitor`, `profile`, `web-bar`, etc.). The build toolchain includes husky / commitlint / eslint / prettier / stylelint.

---

## 10. Chrome Extension

**CSS Selector Picker** (`chrome-extension-selector`, Manifest V3).

- **Core features**: click a page element to automatically get its CSS Selector, real-time highlight of the hovered element, one-click copy, configurable generation strategy.
- **Options**: prefer ID / use Class / show tag name / auto-handle duplicate elements with `:nth-child`.
- **Hotkey**: `ESC` exits selection mode.
- **Permissions**: only `activeTab`, `tabs`.
- **Coordination with SideDesk**: a data dashboard item (`selector` + `selectorType`) can use this extension to pick a CSS selector on the target web page, then fill it into the data item, where `DataPollingService` (CDP) periodically scrapes the corresponding element's text → updates the variable → the panel refreshes in real time. A typical use: scrape "online users / pending count / build status" from some admin page and keep it resident in the sidebar.

File structure: `manifest.json` / `popup.html` / `popup.js` (popup logic) / `content.js` / `content.css` (page script and highlight styles) / `icons/`.

---

## 11. Build, Version and Release

### 11.1 Version Number Rules

- The client version is **auto-generated from the build time** by `SideDesk.csproj`:
  - `FileVersion = 1.0.<days since 2025-01-01>.<HHmm>`
  - The package `packVersion` takes the first three segments (SemVer, granularity to the day).
- How to read it:
  ```powershell
  $exe = "...\bin\Release\net10.0-windows10.0.19041\SideDesk.exe"
  $vi = [System.Diagnostics.FileVersionInfo]::GetVersionInfo($exe)
  $packVer = "$($vi.FileMajorPart).$($vi.FileMinorPart).$($vi.FileBuildPart)"
  ```

### 11.2 Compile

```powershell
# In the sidedesk-win-exe directory
dotnet build SideDesk.csproj -c Debug -v minimal -nologo
# Publish
dotnet publish SideDesk.csproj -c Release
```

### 11.3 Packaging and Release (Velopack)

```powershell
vpk pack --packId com.desktxp.sidedesk `
  --packDir ...\bin\Release\net10.0-windows10.0.19041 `
  --mainExe SideDesk.exe `
  --outputDir ...\bin\updates `
  --signParams "/sha1 <thumbprint> /tr http://timestamp.sectigo.com?td=sha256 /td sha256 /fd sha256" `
  --shortcuts None `
  --exclude ".*\.pdb$|.*/logs/.*|.*\.xml$" `
  --packVersion 1.0.8
```

- Products are uploaded to `VelopackUpdateUrl` (China region `cdn.bigjing.com/updates/sidedesk-cn`; international `sidedesk.desktxp.com/updates`).
- The client `VelopackUpdateService` checks and applies updates (signature + timestamp verification).

---

## 12. Secondary Development Conventions

### 12.1 Internationalization (i18n) Development Conventions

> The full spec is in [`docs/html-plugin-spec.md`](html-plugin-spec.md).

**Basic principles**:
- All newly added **user-visible text** must go through i18n; hardcoding is forbidden:
  - C#: `Lang.T("key")` / `Lang.TF("key", args)` (placeholders `{0}` `{1}`…)
  - XAML: `{l:T key}` (requires `xmlns:l="clr-namespace:SideDesk.Framework"`); switching language refreshes in real time.
- Logs and fixed protocol-layer text (HTTP header, error code constants) are **not wired in**.
- **User data default values and data value text are not translated** (model default names, category names, match identifier fixed names, brand names, etc.) — they participate in persistence and matching; for multilingual display, convert with `Lang.T` at the presentation layer.

**Key naming**: `{domain}.{area}.{semantic}`, lower camelCase, dot-separated, at most 4 levels (e.g. `settings.apiKey.deleteConfirm`, `common.checkIn`, `nativePanel.columnCountValue`).

**Key files**:
- `tools/i18n/keymap.json`: the master mapping from Chinese keys → semantic keys.
- `langs/{language code}.json`: 13 language dictionaries (loaded at runtime).
- `langs/_legacy.json`: a **permanent compatibility layer** from Chinese legacy keys → semantic keys (external plugins may still call `Lang.T("Chinese")`).
- `tools/i18n/translations-override.json`: supplemental translation overrides for non-English languages, applied by `gen-dicts.ps1`, guaranteeing idempotency.

**Add-key flow**:
1. Add `Chinese key → semantic key` to `tools/i18n/keymap.json`;
2. `powershell -ExecutionPolicy Bypass -File tools\i18n\gen-dicts.ps1` (idempotently rebuilds `langs/`; new keys are placeholder-filled with English for non-English languages and registered in the pending-translation list);
3. Write the supplemental translations into `translations-override.json` and rerun;
4. **Before committing**, run `tools\i18n\check-i18n.ps1` (key set consistency, placeholder consistency, bidirectional orphan check, hardcoded-Chinese scan).
   - You can also use `tools/i18n/add-new-keys.ps1 -Data <utf8-json>` to land semantic keys in bulk.

**Fallback chain**: current language dictionary → en (lazy-loaded cache) → the key itself; Chinese legacy keys are normalized via `_legacy.json` and then queried on the same track. When a key is missing at exit, it is written to `%LocalAppData%\SideDesk\Logs\lang-missing.log`.

**Known limitations**: imperative one-time assignments (`textBlock.Text = Lang.T(...)`) and text bound by Setters in Style/Template cannot refresh in real time when the language switches, and require reopening the window / rebuilding the control; `{l:T}` direct bindings and targets registered with `Lang.Register` refresh in real time.

### 12.2 New Component Checklist

When adding a new `PanelType` component, at least the following are involved:

1. **Model** (`Models/WindowConfig.cs`): add the enum to `PanelType` + add data fields to `PanelItem` (e.g. `CheckInItems` / `CheckInColumns` / `CheckInStyle`).
2. **Storage** (`Services/LocalDbService.cs`): row read/write (if row-level data is needed).
3. **Sync** (`Services/RowChangeTracker.cs` + `CloudSyncService.cs` + the backend `item-row`'s `ITEM_TYPE_ROW_TYPE`): if the data needs cloud sync.
4. **UI** (`Controls/NativeModePanel.<Name>.cs` partial): `Build<Name>Widget` + interaction; add a case to the `CreatePanelWidget` switch.
5. **Registration** (`Controls/NativeModePanel.xaml.cs` + `.xaml` + `Windows/TeamLibraryWindow.xaml.cs`): add the handler, the group menu array, `PopulateAddModuleMenu`, and the team library icon / display name.
6. **i18n**: go through the toolchain per [§12.1](#121-internationalization-i18n-development-conventions); do not hardcode.
7. **Build**: `dotnet build` with zero errors, then smoke-test.

> Watch out for implementation pitfalls: `UniformGrid` lives in `System.Windows.Controls.Primitives`; a local variable captured by a local function must be assigned before the call site (otherwise CS0165); the `actionMenu` parameter of `WrapWidget` only copies top-level menu items and **does not copy submenus** — to attach submenus like "Columns / Style", you must use `ModuleControl.AddCustomMenuItem` returned by `CreateModuleControl`.

---

## 13. Port and Address Quick Reference

| Item | Address / Port | Description |
|---|---|---|
| Local HTTP API | `http://127.0.0.1:19195/` | Variable read/write / notification / AI Chat proxy / status (port changeable) |
| MCP service | `http://127.0.0.1:19192/` | Called by the AI assistant (21 tools) |
| Extension WebSocket | `127.0.0.1:19191` | Communicate with the browser extension (debug fallback 19190) |
| CDP auto ports | from `9300+` | Data dashboard scraping connects to the browser |
| Backend API base (CN) | `https://api.sidedesk.bigjing.com/console` | Production |
| Backend API base (EN) | `https://api.sidedesk.desktxp.com/console` | Production |
| Site homepage | `https://sidedesk.bigjing.com` / `https://sidedesk.desktxp.com` | China region / international |
| Update source | `cdn.bigjing.com/updates/sidedesk-cn` / `…desktxp.com/updates` | Velopack |
| Local dev | Vite `http://localhost:3007` (`/api` proxies backend 8082) | Frontend integration |

---

## Appendix A: Product Experience Overview

> This section was merged from the former "元桌微屏-产品介绍.md" (an experience-oriented product introduction) (issue #17, option A);
> it retains its scenario-based narrative and comparison with similar solutions; the complete feature list and interface definitions are governed by the preceding sections.

### A.1 A Heavy User's Scenario List

- 📌 **Sidebar always resident, zero switching cost** — docks to the left/right/both sides of the monitor like a "screen frame", always on top, always visible. Glance at the API Key on the right while coding, no Alt+Tab. Core experience: **information comes to you, not the other way around.**
- 📝 **Sticky notes + today's todo** — jot down inspiration, paste code snippets, list today's todos; supports AI voice input ("help me note that I'll hand in the report tomorrow" auto-creates a sticky note), saving when input stops.
- 📊 **Data dashboard (killer feature)** — displays any data on a web page in real time: DeepSeek balance, Qoder usage, server status, stock quotes… It scrapes the specified element via the Chrome extension or a direct CDP connection and auto-refreshes, without opening the original page (it can be scraped by a hidden browser in the background, see §5.3).
- 🤖 **Built-in AI assistant** — voice/text "create a sticky note for me", "delete the third note", "switch theme" directly operate the micro-screen via Tool Calling; integrating the MCP protocol extends arbitrary capabilities (see §6.2).
- ☁️ **SideDesk cloud drive + cross-device sync** — files are uploaded directly to OSS with automatic version management; sticky notes and dashboards configured on the company computer auto-sync when you get home, and data does not pass through third-party servers (see §4.8).
- 📋 **Clipboard history + favorites** — copied content is recorded automatically and can be traced back anytime; frequently used phrases/code snippets can be favorited with one click.
- ⏱️ **Timer + Pomodoro** — a countdown in the sidebar, visible at a glance.
- 🖥️ **System monitor + usage stats** — CPU/memory/network speed displayed in real time; daily app/website usage duration tracked automatically.
- 🧩 **Plugin system** — C# hot-reloaded plugins, real-time compilation via Roslyn, a development experience close to "write and run"; built-in plugins such as system cleanup, extensible by the community (see §7).
- 👥 **Friends + teams** — friends share sticky notes and sync dashboards; the team space manages configuration centrally (see §4.3).

### A.2 Design Logic Breakdown

- **Baseboard-style** — not "a window", but part of the desktop: in AppBar mode it docks to the screen edge, occupying no taskbar space and not appearing in the Alt+Tab list. Think of it as "adding a smart frame to the monitor".
- **Multi-window × multi-panel** — A/B dual screens configured independently, multiple tabs per window, panels freely dragged and arranged within a tab, assembling information panels like building blocks.
- **Use-and-go** — a global hotkey summons/hides with one press, and every operation takes no more than two clicks; data is auto-saved, auto-synced, auto-refreshed.
- **Direct browser connection** — connects directly to the browser (or self-launches a hidden browser) via the Chrome DevTools Protocol to scrape any web page element, without the page itself providing an API; what you see is what you get.

### A.3 Why It's So Good

- ✅ **Zero interference** — no pop-up notifications (unless you want them), no stealing focus, no taskbar occupancy; it sits quietly at the screen edge.
- ✅ **Extremely lightweight** — native WPF (.NET 10), not Electron, not a web shell; memory footprint about 80MB, startup < 1 second.
- ✅ **Highly customizable** — dark/light/custom JSON themes (see §4.4), panels freely combined, width/position/opacity all adjustable.
- ✅ **Data autonomy** — sticky notes, config, and data dashboards are all stored locally + optional cloud sync; usable without registration, and the code is auditable.
- ✅ **Continuously evolving** — Velopack silent auto-update (see §4.10); with the plugin system + MCP protocol, the capability boundary is decided by the community.

### A.4 Comparison with Similar Solutions

| Solution | Always-resident | Information density | Data scraping | AI capability | Cross-device | Footprint |
|------|--------|----------|----------|---------|--------|------|
| Windows Sticky Notes | ❌ Separate window | Low | ❌ | ❌ | ✅ Requires login | System app |
| Notion | ❌ Needs to be opened | High | ❌ | ✅ Paid | ✅ | Web App |
| Rainmeter | ✅ Desktop widget | Medium | ❌ | ❌ | ❌ | Desktop beautification |
| Monitor secondary screen | ✅ | High | ❌ | ❌ | ❌ | Hardware |
| **SideDesk** | **✅ Sidebar** | **High** | **✅ Direct CDP** | **✅ Tool Calling** | **✅ Automatic** | **Native lightweight** |

---

> **Document notes**: This document is compiled from hands-on inspection of the codebase. For fine-grained component interactions, field-level definitions of backend interfaces, and the behavior of plugin bridge methods, if used for production integration, please take the corresponding source code as authoritative (client `Services/`, `Controls/`; backend `src/module/sidebar/`; plugin spec `docs/html-plugin-spec.md`).
