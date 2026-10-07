# Key file map

> **English edition.** Source of truth: [file-map.md](../file-map.md) (Chinese). Translated 2026-10-07. The Chinese version is authoritative; this translation follows on a best-effort basis.

Look here first for feature entry points, to avoid blind searching in giant files. For UI directory boundaries (where new UI types go among Views / UI / Windows / Controls), see the "UI directory boundaries" section of [ui-componentization.md](ui-componentization.md) (#390).

## Giant files (check the partial structure before changing)

> Registers identity and responsibility only (volatile state data such as size is left out; for object-level registration see `registry.json`)

| File | Content |
|---|---|
| `src/SideDesk/Views/SettingsWindow.xaml.cs` | Settings main window (the largest in the repo); both `.MyData`/`.Voice` partials have been deleted as their respective pages migrated out; the developer/plugins/LLM/About/program manager/friends/cloud space/teams/tools/appearance pages have fully migrated out (`Views/DeveloperSettingsPage.xaml`, `Views/PluginsSettingsPage.xaml`, `Views/LlmKeysSettingsPage.xaml`, `Views/AboutSettingsPage.xaml`, `Views/ProgramManagerSettingsPage.xaml`, `Views/FriendsSettingsPage.xaml`, `Views/CloudSpaceSettingsPage.xaml`, `Views/TeamsSettingsPage.xaml`, `Views/ToolsSettingsPage.xaml`, `Views/AppearanceSettingsPage.xaml`, `Views/AccountSettingsPage.xaml`, `Views/ModulesSettingsPage.xaml`, `Views/GeneralSettingsPage.xaml`, `Views/ShortcutsSettingsPage.xaml`, `Views/WindowsSettingsPage.xaml`, `Views/MyDataSettingsPage.xaml`); the diagnostic shard `SettingsWindow.Diagnostics.cs` was removed entirely along with the tools page migration; standalone child windows include the cloud space WebDAV / S3 editors (`Views/CloudSpaceEditWindow.xaml`, `Views/S3SourceEditWindow.xaml`), the single-line input box shared with the teams page (`Views/TextInputWindow.xaml`), the two child windows of the data dashboard page (`Views/DataTemplateEditorWindow.xaml`, `Views/CdpTestResultWindow.xaml`), and the two child windows of the micro-screen window page (`Views/WindowStructureEditorWindow.xaml`, `Views/MySharesWindow.xaml`) |
| `src/SideDesk/App.xaml.cs` | startup wiring, theme switching, global hotkeys, tray, i18n initialization (giant file) |
| `src/SideDesk/Views/MainWindow.xaml.cs` | main sidebar shell; already split into `.FloatingContext` `.MobileVoice` `.VoiceHotkey` `.VoiceInject` `.VoicePolish` partials |
| `src/SideDesk/Controls/NativeModePanel.xaml.cs` | native mode panel (split into 27 partials after Stage 4e: AddCards / CheckIn / ClipboardCard / ClipboardHistoryCard / Countdown / CountdownCard / Dashboard / DataBlocks / Drag / DshCard / EmployeeCard / Events / FileAreaCard / FriendCard / PluginCard / Pomodoro / PomodoroCard / ScreenTime / State / StickyCard / TimerCard / TodoCard / Voice / VoiceStream / WebBaiduCard; most of each card's visuals have migrated into the self-drawn nodes under `UI/Yaml/Nodes/`, while behavior stays in the partial) |

## Feature entry quick reference

| Feature | Entry |
|---|---|
| Program entry / Velopack bootstrap | `Program.cs` |
| i18n core (Lang.T/TF, dictionary loading) | `Framework/Lang.cs` |
| Settings persistence | `Settings.cs`, `Framework/AppSettings.cs` |
| Composition root / service wiring | `Composition/AppContainer.cs` (ADR-0025); registration point `App.xaml.cs`'s `OnStartup` |
| Theme/skin | `Services/ThemeManager.cs` + `Themes/*.xaml` + `resources/themes/*.json` |
| Plugin loading/compilation/market | `Services/Plugins/` (Loader/Build/MarketBridge/HtmlHost) |
| Module runtime (trusted Sidecar / untrusted sandbox) | `Services/Modules/` (ADR-0018/0026/0027: unified contract + runtime pool + capability bus) + `contracts/{pomodoro,dsh}/v1/` |
| AI chat | `AIChatDialog.cs`, AI-related services under `Services/` |
| Cloud drive (S3/WebDAV/Baidu) | `Models/S3Source.cs`, `Models/WebDavSource.cs`, `BaiduPanWindow.*`, `CloudDrivePickerWindow.*` |
| Data dashboard templates | `Models/DataDashboard.cs` + `data-templates/builtin-templates.json` |
| Voice/hotkeys | engine and streaming pipeline `Services/Voice/` (ADR-0014); wiring in the `MainWindow.*Voice*.cs` partials |
| Win32 interop | `NativeMethods.cs`, `AppBarWindow.cs` |
| Commands/converters | `Commands.cs`, `Converters.cs` |
| ApiRegion backend domain | `Constants.cs` (the switch is defined in the csproj `Choose` block) |
