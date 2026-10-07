# SideDesk User Manual

> **English edition.** Source of truth: [user-manual.md](../user-manual.md) (Chinese). Translated 2026-10-07. The Chinese version is authoritative; this translation follows on a best-effort basis.

> Version: v1.0
> Audience: Windows desktop users
> Note: This manual explains how to use the SideDesk client day to day. The screenshots in this document come from the internal test directory `.smoke/` and must be replaced with product screenshots before release.

---

## Document scope (how it divides work with the SideDesk Product and Developer Documentation)

The repository has two product documents with different responsibilities; they are not maintained in duplicate:

| Document | Audience | Question it answers | Form |
|---|---|---|---|
| **This manual** (`user-manual.md`) | End users | **How to use it** | Installation, UI layout, step-by-step operation of each module, settings, account and teams, FAQ (with screenshots) |
| [SideDesk-产品与开发者文档](product-and-developer-docs.md) | Product / component authors / third-party developers / operations | **What it is, how to integrate** | Product form, component data model, public APIs (local HTTP / MCP / WebSocket / backend REST / plugin bridge), plugin / backend / build conventions |

One-line division: **For daily operation, this manual is authoritative; for integration, extension, and third-party development, the SideDesk Product and Developer Documentation is authoritative.**
This manual only covers usage paths and does not repeat the component data model or interface details; those all defer to the developer documentation above.

---

## Contents

1. [About the software](#1-about-the-software)
2. [Installation and startup](#2-installation-and-startup)
3. [UI layout](#3-ui-layout)
4. [Basic operations](#4-basic-operations)
5. [Module reference](#5-module-reference)
6. [Settings](#6-settings)
7. [Account and cloud sync](#7-account-and-cloud-sync)
8. [Teams and sharing](#8-teams-and-sharing)
9. [Browser extension (element picker)](#9-browser-extension-element-picker)
10. [FAQ](#10-faq)
11. [Appendix: screenshot inventory](#11-appendix-screenshot-inventory)

---

## 1. About the software

SideDesk is a Windows desktop sidebar program. When it runs, it docks a narrow panel on each side of the screen. The panels can hold small modules such as sticky notes, to-dos, timers, a calendar, and file shortcuts. Once started, the program stays resident in the background.

Its main purpose is to keep the things you would otherwise switch windows to see at the edge of the screen, cutting down on back-and-forth switching. You can use most local features without signing in; signing in unlocks cloud sync and team sharing.

The software has several parts, but day-to-day use involves only the first:

| Part | Description |
|---|---|
| SideDesk client | The Windows desktop program this manual covers |
| Element picker extension | A Chrome browser extension used with the "Data dashboard" module |
| Web admin console | For operations staff and enterprise administrators; ordinary users never touch it |
| Server | Deployed by the software vendor; users do not install it |

---

## 2. Installation and startup

### 2.1 Requirements

- Windows 10 (19041 or later) or Windows 11, 64-bit
- A screen resolution of 1920×1080 or higher is recommended; on lower resolutions, reduce the sidebar width or use "floating" mode
- A network connection is required for sign-in, cloud sync, data dashboard scraping, and the plugin marketplace

### 2.2 Installation

1. Download the installer from the official site (China region `sidedesk.bigjing.com`, international region `sidedesk.desktxp.com`).
2. Double-click the installer and follow the prompts to finish installation.
3. After installation, a "SideDesk" shortcut appears on the desktop and an icon appears in the notification area (system tray) at the lower-right of the taskbar.

### 2.3 Startup and exit

- Startup: double-click the shortcut, or open it from the Start menu. The sidebars appear on both sides of the screen immediately.
- "Launch at startup" is checked by default; you can turn it off in [Settings → General](#6-settings).
- Exit: click `…` in the upper-right of the sidebar → "Exit" in the bottom menu. Closing the window alone does not exit the program.

### 2.4 Updates

The program periodically checks for new versions and updates itself automatically; no manual action is needed during an update. To check immediately, trigger it manually in "Settings → Tools".

---

## 3. UI layout

![Sidebar overview](.smoke/FINAL_sidebar_overview.png)

A sidebar is divided from top to bottom into three parts:

| Area | Contents |
|---|---|
| Title bar | On the left, the number and the name "SideDesk"; on the right, the `…` main menu button |
| Module area | The scrollable area in the middle; each small feature is a "module" with its own title bar |
| Status bar | A single row at the bottom showing a few live numbers (keystroke/mouse counts, memory, etc.), with the "AI assistant" entry on the right |

Other UI elements:

- **Module title bar**: shows the module icon and name, with a `▾` button on the right; clicking it opens that module's menu (the same as right-clicking the module).
- **Two bars, left and right**: you can open just one side or both; the two sides do not affect each other.
- **Multiple windows**: a single sidebar is called a "SideDesk"; you can create several and switch between them via the numbered items at the top of the main menu (such as `1. Home`, `2. New window`).
- **Floating icon column**: when the mouse moves to the screen edge, a vertical column of small icons may appear for quickly opening frequently used windows.

The main menu contains:

![Main menu and Add module](.smoke/X_01_addmenu_components.png)

| Menu item | What it does |
|---|---|
| 1. Home / 2. New window … | Switch the current SideDesk |
| Create SideDesk | Create a new SideDesk window |
| Import share | Enter a share code to add modules someone shared with you |
| Add module | Expand the list of modules you can add |
| Manage SideDesks | Manage the SideDesks you have created |
| Notification center | View past notifications |
| Settings | Open the settings window |
| Tools | Built-in utilities |
| Close panel | Hide the current sidebar |
| Username / Exit | Show the signed-in user; exit the program |

---

## 4. Basic operations

### 4.1 Adding a module

`…` → "Add module" → click the module name you want; the module appears at the end of the current sidebar.

Available modules: Group, Shortcut, Sticky note, Notes, Today's to-do, Clipboard favorites, System info, Screen time, File area, Data dashboard, Timer, Countdown, Pomodoro clock, Signal lights, Check-in, Image carousel, Daily activity, Calendar, Friends, Baidu search, DeepSeek assistant, plus two submenus "Add data block" and "Plugins", and "Add from team component library…".

### 4.2 Module context menu

Right-click a module, or click the `▾` at the right of the module title bar:

![Module menu example](.smoke/D_D02_dashboard_compmenu.png)

| Menu item | Description |
|---|---|
| Module settings | Open that module's settings dialog (contents differ per module) |
| Share module | Share the module with others or a team |
| Layout / Columns / Style / View | Adjust how the module is displayed; only some modules have this |
| Hide module frame | Remove the border and title so the content sits directly on the desktop |
| Pin on top | Fix the module above the scroll area so it does not scroll away with the content |
| Delete module | Delete the module |

You can drag modules to change their display order.

### 4.3 Adjusting width and position

`…` → "Settings" → "General" lets you choose which side to dock on (left / right / both / hidden) and the width of each side (5–500 pixels).

With "Enable floating" on, the sidebar normally stays tucked at the screen edge and expands when the mouse moves over it — handy on smaller screens.

### 4.4 Hiding and showing

- "Close panel" in the main menu hides it temporarily.
- The program provides a global hotkey to show/hide the sidebar; the exact keys and how to change them are in "Settings → Tools".

---

## 5. Module reference

### 5.1 Sticky notes

The module lists existing sticky notes; clicking one opens a separate sticky note window where you edit the text directly.

![Sticky note window](.smoke/X_07c_theme_light_full.png)

**Editing and preview**:
- The window supports two modes, **Markdown source editing** and **rendered preview**; click the button at the bottom of the window to switch.
- In editing mode you can **paste images** (Ctrl+V); the image is stored in the note.
- In preview mode, Markdown syntax such as headings, lists, code blocks, and tables is rendered.

**Pinning to the desktop**:
- Click the "Pin" button in the sticky note window to pin the note anywhere on the desktop, independent of the sidebar.
- A pinned note stays on top; click it to edit again or unpin it.

**Basic operations**:
- The bottom of the window has "Save" and "Copy all" buttons.
- You can also skip Save and just close the window after editing; the content is kept.
- New note: module menu → "Module settings", or follow the prompt in the module's blank area.
- Notes come in two kinds: module notes (bound to that module) and global notes (listable from anywhere).

### 5.2 Today's to-do

Type into the input box at the bottom of the module and press Enter to add an item; click the box to the left of an item to mark it done.

![To-do module](.smoke/X_99_final_left.png)

- To-dos are valid for the current day and are archived the next day, so they do not pile up.
- Items can be dragged to reorder.

### 5.3 Shortcuts

Used to put frequently used files, folders, and web addresses on the sidebar.

![New shortcut group](.smoke/C04b_shortcut_dialog.png)

- First create and name a "shortcut group"; you can then create several groups to hold items separately.
- To add: choose Add file / folder / web address / cloud file from the `▾` menu in a group, or drag files directly onto the group.
- Web-address entries get the site favicon automatically.
- Double-click an entry to open it.

### 5.4 File area

Similar to shortcuts, but shows folder contents as large icons / small icons / list and supports drag-and-drop.

![File area menu](.smoke/M_A03_filearea_layout.png)

- The menu lets you switch layout (large icons, small icons, list, pop-up display) and column count (1–4 columns).
- "Add file", "Add folder", and "Add cloud file" correspond to local files, local folders, and cloud files respectively.

### 5.5 Clipboard favorites

Saves clipboard content you want to keep long-term (text, images, file paths).

![Favorite clipboard content](.smoke/C03d_clipboard_dialog.png)

- After copying content, choose "Favorite" in the module menu; it lists recent clipboard content, and you check the items and click "Add".
- Favorited items are kept permanently; click one to copy it back to the clipboard.
- There is also a "Clipboard history" module for viewing recently auto-recorded content (about 100 entries), which is not kept long-term.

### 5.6 Timer / Countdown

- **Timer**: counts up. The round button in the title bar starts/pauses it; you can add several and run them at once.
- **Countdown**: set a target time; the module shows the time remaining, and when the module has no entries it shows "No countdowns".

### 5.7 Pomodoro clock

![Pomodoro module](.smoke/X_99_final_left.png)

- The drop-down at the top selects the mode: Pomodoro / Short break / Long break.
- The ring in the middle shows the time remaining, and the button below starts or pauses.
- The bottom shows the number of pomodoros completed this round.
- You can change the default durations in "Module settings".

### 5.8 Check-in

For recording counts like "how many times I drank water today".

![Add check-in](.smoke/T_D10_picker_dialog.png)

- The upper half of the module settings dialog is common check-ins (drink water, stand up and move, look into the distance, take medicine, deep breathing, take a walk); click one to add it. "Custom check-in" lets you enter your own text and pick an icon and color.
- The lower half is the list of added check-ins, each of which you can edit or delete.
- In use, click a button and the number in its upper-right increases by one.
- The module menu lets you change "Columns" (1–4) and "Style" (text only, icon only, icon above text, icon beside text).

![Check-in in four columns](.smoke/T_D05_4col.png)

![Icon-only style](.smoke/T_D08_style2.png)

### 5.9 Signal lights

Shows a few colored dots used to mark status.

![Configure signal lights](.smoke/M_C04_signallight_dialog_full.png)

- You can set the arrangement direction (horizontal / vertical), light style, light size, spacing, and alignment.
- Each light's color and size can be set individually, and lights can be added or removed.
- A light's state can be changed by an external program; request the interface documentation separately for details.

### 5.10 Data dashboard

Shows a number or text from a web page in the sidebar, refreshing automatically at a set interval.

![Add data item](.smoke/D_D06_dialog_combos.png)

Steps:

1. In the data dashboard module menu, choose "Add data item".
2. Enter the "data item name", for example `bing天气`.
3. Choose the retrieval method (page selector).
4. Enter the target web page address.
5. Choose the selector type (XPath / CSS, etc.) and enter the selector content — for this, picking with the browser extension is recommended, see [Chapter 9](#9-browser-extension-element-picker).
6. Enter the refresh interval; the default is 60 seconds.
7. Choose the owning team (Personal / a team).
8. Enter the variable name, which must be unique within its scope.
9. Choose the browser and browser profile; if no browser is open, the program uses a background browser to read the page.
10. Click "OK".

The dialog has three other tabs at the top:

- **Data templates**: pick one of the existing templates and just fill in a few details such as the web address.

  ![Data templates tab](.smoke/D_D07_dialog_tab_数据模板.png)

- **Data template marketplace**: browse and import templates others have made.
- **My data dashboards**: manage the data items you have created.

A few notes on data templates:

- Templates are published by their authors to the server and carry a server ID; when you pick a template, the program copies the template's data point settings into your dashboard, after which scraping works offline too.
- When the template author updates the template, the data point settings of dashboards that reference it are overwritten with the new template automatically; your own choices such as browser / profile are unaffected.
- Therefore the data points of a dashboard that comes from a template cannot be edited directly on the client; to edit freely, create your own dashboard under the "New" tab.
- The browser and profile are chosen only when adding a data item; templates themselves do not include these two.

"Layout" in the module menu lets you display 1–4 columns.

**About variables**: each data item corresponds to a "variable", and the variable name is that piece of data's identifier. The same variable stays consistent across devices; several data items can also be aggregated into one display through a "variable set" using sum, average, max, min, or count.

### 5.11 System info

Shows local metrics such as CPU, memory, and network. No configuration needed.

### 5.12 Screen time / Usage statistics / Daily activity

- **Screen time**: you must first turn on "Usage time tracking"; recording begins once it is on, and the module shows "No data" while it is off. The module menu has style options.
- **Usage statistics**: counts foreground usage time by application.
- **Daily activity**: shows each day's counts for various records as a dot matrix.

  ![Daily activity menu](.smoke/D_C04_dailyactivity_submenu.png)

  The module menu lets you switch "View" (Today / This week / This month) and "Data type", and refresh manually. Check-in counts are also aggregated here.

### 5.13 Calendar

Shows the current date and a monthly calendar. No options.

### 5.14 Image carousel

Cycles through images in a specified directory. On first use the module prompts that no directory is set; choose a directory via the title bar `▾` → settings.

### 5.15 Baidu search

Embeds a web page window in the sidebar for searching and browsing directly. Similar embedded web modules can host other frequently used sites.

### 5.16 Friends

Shows the friends list and online status (such as "Offline"). Friend relationships are added in the admin console or the client; once added, both sides can see the sticky notes, data items, and other content the other shares.

### 5.17 Group

Puts several modules into one group that can be collapsed and given a background color.

### 5.18 Digital employees

After signing in, shows the list of available digital employees, whose number is configured by the server. The module menu lets you set how many are shown per row (1–5).

### 5.19 Plugins

"Add module → Plugins" lists the installed plugin modules.

![Plugin submenu](.smoke/X_05_plugin_submenu.png)

- Installing a plugin: install from the plugin marketplace on the "Settings → Plugins" page, or import a local plugin package.
- Built-in plugins currently include "Greeting component" and "System cleaner".
- To learn how to write plugins, request the plugin documentation separately.

### 5.20 AI assistant

The "AI assistant" entry at the right of the status bar at the bottom of the sidebar. Opening it lets you type or speak a request, and it carries out actions such as creating a sticky note, checking to-dos, switching themes, and controlling the Pomodoro clock for you.

- It requires signing in and configuring a usable model key (configure it in "Settings → Tools" or on the account page).
- This feature is assistive; operations that delete something ask for confirmation first.

### 5.21 Notes

Notes is a multi-card notes panel for managing several independent notes at once within the sidebar.

- Each note is shown as a card; clicking a card opens a separate editing pop-up.
- Notes support **Markdown syntax**, rendered the same way as sticky notes.
- Click "Add note" in the module's blank area to create a card; cards can be deleted.
- Note data is stored locally and can be carried along via cloud sync.

### 5.22 DeepSeek assistant

A side-mounted AI quick Q&A panel, good for keeping a lightweight chat window resident on the desktop.

- Add it by choosing "DeepSeek assistant" in "Add module".
- You must configure a usable model key in "Settings → Tools" before using it.
- The panel goes through the local proxy path; the key is not sent to third parties.

---

## 6. Settings

`…` → "Settings" opens the settings window, with a category list on the left.

![Settings - General](.smoke/X_08_settings_nav.png)

| Category | What you can set |
|---|---|
| General | Dock position (left/right/both), left and right sidebar widths (5–500px), whether floating is on (expands on hover), launch at startup |
| SideDesk windows | Each SideDesk's name, monitor, and module composition |
| Account | Profile, sign in/out, cloud sync switch, see [Chapter 7](#7-account-and-cloud-sync) |
| Teams | Teams to join and leave |
| Friends | Friends and friend requests |
| Cloud space | Cloud drive account and file settings |
| Appearance | Theme mode (dark/light/follow system), color theme, background transparency (0–100%), whether to also hide the title when the frame is hidden, whether to show the notification bar, border color for shared and team components |
| Program management | Programs allowed to launch via shortcuts |
| Plugins | Enable/disable/uninstall installed plugins, plugin marketplace entry |
| Tools | Local service port, AI model key, hotkeys, check for updates, etc. |

![Appearance settings](.smoke/X_07b_theme_options.png)

After changing settings, click "Save" to apply. Most settings take effect immediately; a few (such as dock position and width) require reopening the sidebar.

---

## 7. Account and cloud sync

### 7.1 Signing in

Sign in from the area above the username row in `…`, or in "Settings → Account". Both browser authorization and phone-number verification-code sign-in are supported. When signed out, local modules work normally, but sync and sharing are unavailable.

### 7.2 Cloud sync

![Settings - Account](.smoke/X_09a_account.png)

- "Cloud sync" switch: when on, local configuration is backed up to the server every 30 minutes, and synced once more when the program exits.
- "Sync now": triggers a sync manually.
- "Encrypted sync": when on, backup content is encrypted before upload.
- The page shows the last sync time. To move to a new computer, or between an office and a home computer, sign in and sync to get the same modules and configuration.

Synced content includes the SideDesk structure, module configuration, and module data. A few things that only make sense locally (such as some temporary records) are not synced.

---

## 8. Teams and sharing

### 8.1 Sharing a module

Choose "Share module" in the module menu, select whether to share with a person or a team and whether the recipient can operate it (read-only or writable), then confirm to generate a share code.

### 8.2 Receiving a share

The other person enters the share code in `…` → "Import share" to add it. Shared modules that are added carry a colored border (change the color in "Settings → Appearance").

A person can be in several teams at once without switching teams — modules shared from different teams can be mixed in the same SideDesk.

### 8.3 Team component library

`…` → "Add module" → "Add from team component library…", choose a team to list the modules it has shared; once added, data is shared with the team.

![Team component library](.smoke/X_10_teamlibrary_dialog.png)

If the list is empty, no one in that team has shared a module yet; you need to change the ownership of your own modules to the team in their settings.

### 8.4 Member activity notices

When a team member changes a shared card or SideDesk, other members get a notice in the notification bar and notification center saying who did what. To avoid flooding, notices are sent only when content actually changes; value changes scraped by the data dashboard do not count as member activity and do not trigger a notice.

---

## 9. Browser extension (element picker)

Used with the data dashboard to grab an element's selector by clicking it on a web page.

### 9.1 Installation

1. Enter `chrome://extensions/` in the address bar.
2. Turn on "Developer mode" in the upper-right.
3. Click "Load unpacked" and select the extension folder.

### 9.2 Usage

1. Open the web page you want data from and sign in to a state where the data is visible.
2. Click the extension icon in the browser toolbar.
3. Click "Start picking"; the button turns green to indicate picking mode is active.
4. Move the mouse; the target element gets a blue highlight box, and you click that element.
5. The selector appears in the text box in the extension panel; click "Copy".
6. Go back to the data item settings in SideDesk and paste it into "Selector content".
7. Press `ESC` to exit picking mode.

### 9.3 Options

| Option | What it does |
|---|---|
| Prefer ID | Uses `#id` when the element has an id attribute |
| Use class | Includes class names in the selector |
| Show tag names | Keeps tag names such as div and span in the selector |
| Auto-handle duplicate elements | Adds `:nth-child` when there are many same-type sibling elements |

### 9.4 Notes

- For dynamically generated page elements, the selector may stop working after a redesign; prefer elements with a unique id.
- After setting it up you can close that web page; SideDesk reads it in the background on its own.
- For pages that require sign-in, pick in a browser and profile that is signed in, and specify the same browser and profile in the data item.

---

## 10. FAQ

**The sidebar is blocking the window below it**
In "Settings → General", change the dock position to a single side or "hidden", or reduce the width or turn on floating mode.

**I cannot see a module**
The module may have been scrolled below, or collapsed into a group; you can also check in "Manage SideDesks" whether the current SideDesk contains that module.

**The data dashboard never updates**
Check in turn: whether the target web address opens normally, whether the account is still signed in, whether the selector points at an element that changes, and whether the refresh interval is set too large. After a redesign or failure, pick the selector again with the extension.

**After changing computers the configuration is wrong**
Confirm both computers are signed in to the same account and that cloud sync is on in "Settings → Account", then click "Sync now" once.

**Local content was overwritten after syncing**
Cloud sync treats the record on the server as authoritative. When several devices change the same module at once, finish syncing on one device before syncing on another.

**Too many notifications**
Turn off "Show notification bar" in "Settings → Appearance", or clear them in the notification center. Team activity notices are sent only when content actually changes.

**The program does not start with Windows**
Check whether launch at startup is on in "Settings → General"; some security software blocks startup items, and you need to allow it in the security software.

**Sidebar text or icons are cut off**
This is usually caused by too small a width or too high a system scaling factor; increase the width a bit.

**Uninstalling**
Uninstall from Windows "Apps & features". To keep your data before uninstalling, run "Sync now" once first. You can choose whether to delete the local data directory during uninstall.

---

## 11. Appendix: screenshot inventory

The test screenshots referenced in this document are all in the `.smoke/` directory. They come from the development environment; some backgrounds contain unrelated content, and they must be retaken before release.

| File | Content | Ready to use? |
|---|---|---|
| `FINAL_sidebar_overview.png` | Left sidebar overview | Yes |
| `X_99_final_left.png` | Left sidebar (Pomodoro / to-do / signal lights / sticky note, etc.) | Yes |
| `X_01_addmenu_components.png` | Main menu + Add module list | Retake (dev window in background) |
| `D_D02_dashboard_compmenu.png` | Module context menu | Yes |
| `D_C04_dailyactivity_submenu.png` | Daily activity menu | Yes |
| `C04b_shortcut_dialog.png` | New shortcut group | Yes |
| `M_A03_filearea_layout.png` | File area menu and layout | Yes |
| `C03d_clipboard_dialog.png` | Favorite clipboard content | Yes |
| `T_D10_picker_dialog.png` | Add check-in | Yes |
| `T_D05_4col.png` | Check-in with 4 columns | Yes |
| `T_D08_style2.png` | Check-in icon-only style | Yes |
| `M_C04_signallight_dialog_full.png` | Configure signal lights | Yes |
| `D_D06_dialog_combos.png` | Add data item | Yes |
| `D_D07_dialog_tab_数据模板.png` | Data templates tab | Yes |
| `X_05_plugin_submenu.png` | Plugin submenu | Yes |
| `X_08_settings_nav.png` | Settings - General | Yes |
| `X_07b_theme_options.png` | Theme mode drop-down | Yes |
| `X_09a_account.png` | Settings - Account | Yes |
| `X_10_teamlibrary_dialog.png` | Team component library | Yes |
| `X_07c_theme_light_full.png` | Sticky note window | Retake (dev window in background) |

Screenshots still missing and needing to be taken: Manage SideDesks, Notification center, and the "SideDesk windows / Teams / Friends / Cloud space / Program management / Plugins / Tools" pages in settings, the Countdown and Timer running states, Image carousel settings, the Baidu search module, the Digital employees module, the sign-in window, the plugin marketplace, and the Import share dialog.

---

*This manual describes day-to-day use. Content about integrating external programs, interface addresses, and writing plugins is outside its scope; request it separately when needed.*
