# UI Componentization Guidelines

> **English edition.** Source of truth: [ui-componentization.md](../ui-componentization.md) (Chinese). Translated 2026-10-07. The Chinese version is authoritative; this translation follows on a best-effort basis.

The unified way to write UI code. **All new UIs follow this; when changing old UIs, migrate them cluster by cluster along the `#72` roadmap.**

Reference implementation (just copy it): `src/SideDesk/Views/EnvScanWindow.xaml` + `src/SideDesk/Views/EnvScanWindow.xaml.cs` + `src/SideDesk/ViewModels/EnvScanViewModel.cs`.

## UI directory boundaries (where new UI types go, #390)

Four UI directories, each owning one kind of UI unit. Decide placement with this table:

| Directory | What it is | Typical residents | Rule |
|---|---|---|---|
| `Views/` | UI units bound to a settings/business flow | settings pages (`XxxSettingsPage`), dialogs (`XxxDialog`), flow sub-windows (`AddWindowDialog`, `BaiduPanWindow`) | pages, dialogs, sub-windows that open/close within some user flow |
| `Windows/` | host-level standalone windows | `MarketWindow`, `NotificationCenterWindow`, `AIChatWebWindow` (WebView2 shell) | has its own entry point (tray/hotkey/market invoked directly), belongs to no settings flow |
| `UI/` | the card domain (data-dashboard subsystem) | `CardCatalog`, declarative card sources `Yaml/Cards/*Source` | dashboard cards and their data sources |
| `Controls/` | reusable panel controls mounted on the sidebar | `NativeModePanel`, `SidebarPanel`, `StickyNotePanel` | module panels embedded in the MainWindow sidebar |

Two boundary rules:

- Unsure between "flow sub-window" and "host window"? Openable only from within some flow → `Views/`; has a standalone invocation entry → `Windows/`.
- Changes to the giant classes (App / SettingsWindow / MainWindow) split into partials in place (red line 8) — no new directories.

## Division of labor

| Layer | Responsibility | What it does not do |
|---|---|---|
| XAML | Layout, styles, binding expressions | No logic |
| code-behind | Wiring up `DataContext`, lifecycle (`Loaded`, etc.) | No service calls, no touching business data |
| ViewModel | State, commands, data transformation | No reference to any `System.Windows.Controls` type |

**Criterion**: if `XxxService.Instance`, `SqliteConnection`, `HttpClient` appear in the `code-behind`, or it exceeds ~50 lines, the logic is in the wrong layer.

## Code placement (hard rules decided by the gates)

| Placement | Gate cost |
|---|---|
| `src/SideDesk/ViewModels/` | ✅ Zero cost (`check-registry.ps1` does not scan this directory) |
| `src/SideDesk/Controls/`, `Views/`, `Windows/`, `Models/` | ✅ Zero cost |
| `src/SideDesk/Services/**` | ⚠️ Every public class must be registered in `docs/registry.json` (red line #6) |
| `src/SideDesk/Framework/**` | ⚠️ The PR that changes it must include an ADR (`tools/check-pr.ps1`) |

**Conclusion**: put ViewModels in `ViewModels/`, not in `Services/` or `Framework/`.

## How to write a ViewModel

Inherit from `src/SideDesk/ViewModels/ViewModelBase.cs` (INPC + `SetProperty` + `CallerMemberName`):

```csharp
private string _status = "";
public string Status
{
    get => _status;
    private set => SetProperty(ref _status, value);   // no notification if the value is unchanged
}
```

### Expose semantics only, not presentation

ViewModel properties describe **what** something is, not **what it looks like**. Font weight, color, and spacing are decided by the XAML `DataTemplate` + `DataTrigger`.

```csharp
// ✅ semantic
public bool IsMissing { get; init; }
// ❌ presentation —— reskinning/rework would require touching the ViewModel
public Brush Foreground { get; init; }
```

See the contrast between `src/SideDesk/ViewModels/EnvScanLine.cs` and `ReportLineTemplate` in `src/SideDesk/Views/EnvScanWindow.xaml`.

### Dependencies injected via the constructor

External dependencies such as services, the clipboard, and time all go through constructor parameters, with defaults pointing to the real implementations — this way unit tests can inject substitutes, **independent of WPF and real devices**:

```csharp
public EnvScanViewModel(
    Func<Task<HardwareInfo>>? scanHardware = null,   // default EnvScanService.ScanHardwareAsync
    Action<string>? copyToClipboard = null)          // default Clipboard.SetText
```

### Commands

Use `src/SideDesk/ViewModels/RelayCommand.cs` and `AsyncRelayCommand.cs` (do not implement `ICommand` yourself):

- Synchronous → `RelayCommand`; asynchronous → `AsyncRelayCommand` (comes with reentrancy protection + `async void` exception fallback)
- Availability goes through the `canExecute` delegate; WPF's `Button` is greyed out automatically, **no need to hand-write an `IsEnabled` binding**

```csharp
ScanCommand = new AsyncRelayCommand(ScanAsync);          // auto-disabled while running, prevents double-clicks
CopyCommand = new RelayCommand(Copy, () => _hw is not null);
```

## How to write XAML

### Use bindings, don't stuff controls by hand

```xml
<!-- ✅ declarative -->
<ItemsControl ItemsSource="{Binding HardwareLines}" ItemTemplate="{StaticResource ReportLineTemplate}" />

<!-- ❌ imperative: panel.Children.Add(new TextBlock { ... }) in code-behind -->
```

### Reuse existing styles, don't invent new control styles

`src/SideDesk/Themes/Styles.xaml` already has 28 named styles + 4 implicit styles (the `ControlTemplate`s for `Button`/`TextBox`/`ComboBox`/`DatePicker`/`Calendar`/`ScrollBar`/`ListBoxItem`/`CheckBox`/`RadioButton` have all been rewritten):

- Buttons: `StandardButtonStyle` / `PrimaryButtonStyle` / `GhostButtonStyle`
- Inputs: `GlobalTextBoxStyle` / `GlobalPasswordBoxStyle` / `GlobalComboBoxStyle`
- Cards: `ModuleBorder` / `ModuleHeaderTitle` / `ModuleMenuButton` / `ModuleResizeGrip`

Colors always use `{DynamicResource Brush*}`, and font sizes use `{DynamicResource FontSize*}` — **do not hard-code color values** (hard-coding breaks the look when reskinning; `tools/check-style.ps1` will record it).

## Colors and themes (applies equally to UIs built in C#)

A large amount of panel UI is built imperatively in code-behind (NativeModePanel / QuickGroupUIService / the various Dialogs); the `{DynamicResource}` rule on the XAML side has no equivalent here, and relying on self-discipline will inevitably regress. Two instances in a single day on 2026-09-21: text in a popup falling back to the system default black (#80), and the voice panel hotkey row falling out of the color scheme (#83). The rules are as follows:

1. **Use only theme keys for colors, and use dynamic references**: `el.SetResourceReference(TextBlock.ForegroundProperty, "BrushTextMain")`.
   `FindResource` is a snapshot (does not follow reskins); use it only where the value must be read immediately. `TryFindResource` silently returns null when nothing is found.
2. **The semantics of the foreground color depend on the background**, not on "whichever is brighter":
   - `BrushAccentText` (white) is **only for on top of accent-colored backgrounds** (blue buttons, badges)
   - On panel/dialog backgrounds use `BrushTextMain` (body) / `BrushTextSec` (secondary) / `BrushTextMuted` (de-emphasized)
   - When you move an element from a blue background onto a normal background, its foreground color must change with it — **this is the easiest step to miss** (#83 was exactly this)
3. **Popup content is not in the visual tree**; the foreground inheritance chain is broken, so the foreground must be set explicitly (#80).
4. **Do not invent new color values**: `Brushes.X` / `Color.FromRgb` / `#RRGGBB` are only allowed in `Themes/` and theme JSON.
5. New theme keys: `DarkTheme.xaml` and `LightTheme.xaml` **must both be added** (`check-style.ps1` enforces symmetry); custom themes in `resources/themes/*.json` are filled in as needed.

### Gates and self-check

`tools/check-style.ps1` (same as CI + `/test`):

- ERROR: theme keys are asymmetric between Dark↔Light; a resource key referenced by code does not exist in the repo's XAML (typo in a key name → null → does not follow the theme)
- WARN (report-level): a `TextBlock` built in C# has no explicitly set foreground color — most of these are legitimate patterns inherited from the host window, but **they break the look as soon as the host background changes**; when changing the host of such elements, first check whether this count has gone up

**Reskin self-check**: after adding/changing UI, look at both the light and dark themes (text assigned imperatively cannot refresh in real time anyway, so a theme change is only accurate after the control is rebuilt) — this is the only fallback beyond the mechanisms.

### Value converters

`src/SideDesk/Converters.cs` has 9 registered (`IntToString` / `Percent` / `BoolInverse` / `MetricLabel` / `FontToSpace` / `BoolToFontWeight` / `IntToCornerRadius` / `IntToThickness` / `StringToSolidColorBrush`). Prefer `DataTrigger` for expressing conditional styles; use converters for numeric/format mapping.

## Dialogs

Inherit from `src/SideDesk/Controls/ThemedWindow.cs` (automatically handles DWM title bar light/dark + live sync on theme switch), replacing the hand-written `SourceInitialized += (s,e) => App.UpdateWindowDwmTheme(this);` in each dialog.

On the XAML side, just change the root element:

```xml
<controls:ThemedWindow x:Class="SideDesk.XxxDialog"
        xmlns:controls="clr-namespace:SideDesk.Controls" ...>
```

Set `CloseOnEscape = true` when ESC-to-close is needed (off by default, to avoid changing existing interactions).

Callers go through `src/SideDesk/Services/UI/DialogService.cs`, which resolves the owner uniformly:

```csharp
_dialogs.ShowDialog(new RenameDialog(title, current));   // owner added automatically
_dialogs.ShowMessage(...);  _dialogs.Confirm(...);       // forwarded to ThemedMessageBox
```

### Keyboard semantics (Esc / Enter, codified 2026-10-09, #473)

**Esc — layered retreat.** Every window has semantic layers; Esc always retreats exactly one layer, and only closing at the outermost one:

| Shape | Behavior | Reference |
|---|---|---|
| Single-state dialog | Esc = cancel & close (`ThemedWindow.CloseOnEscape="True"`) | `TodoDialog` |
| Preview/edit two-state | Esc in preview returns to edit first; only Esc in edit closes | Sticky note `StickyNote`, note `DeskNotePanel` |
| Full-screen / immersive | Dedicated global Esc hook (swallows the key while armed) | `AIChatDialog` (agent session) |

New single-state dialogs default to `CloseOnEscape="True"`; two-state windows manage their own layering.

**Enter — per-domain submit**: Enter in a chat input = send (`AIChatDialog`); Enter in a form = confirm (`ServiceDialogs`, `TodoDialog` time box); Ctrl+Enter in a multi-line editor = save (sticky note / note explicit save). **Never bind bare Enter to submit inside multi-line editors** (conflicts with line breaks).

## i18n

- C#: `Lang.T("key")` / `Lang.TF("key", args...)`; XAML: `{l:T key}`
- **New keys** must go through the toolchain; do not hand-write Chinese:
  `tools/i18n/add-new-keys.ps1` (reads `new-keys.json`) → `tools/i18n/gen-dicts.ps1` → `tools/i18n/check-i18n.ps1`
- New DependencyProperties can use `Lang.Register(dp, key)` to get live language switching for free
- When changing a binding, note: `check-i18n.ps1` skips hard-coded-string scanning for binding expressions beginning with `{`, but reports WARN for `.Text=` assignment lines — **switching to a binding makes the gate looser, not stricter**

## Pre-commit self-check

```powershell
dotnet build SideDesk.slnx -c Debug
dotnet test SideDesk.slnx -c Debug --filter "Category!=Integration"
powershell -ExecutionPolicy Bypass -File tools/i18n/check-i18n.ps1    # both ERROR/WARN must be 0
powershell -ExecutionPolicy Bypass -File tools/check-registry.ps1     # ERROR must be 0
```

- New public class in `Services/` → registered in `docs/registry.json`?
- New `RuntimeLog` category → registered?
- New/changed user-visible text → passed `check-i18n.ps1`?
- New ViewModel → has a corresponding unit test? (Criterion for claiming this: can the test run independent of WPF?)

## Unit tests

A ViewModel should be able to run in a test host with no WPF, no real devices, and no dictionary. See `tests/SideDesk.Tests/EnvScanViewModelTests.cs`.

Note that the test host **does not load the language dictionary**, so `Lang.T(key)` falls back to returning the key itself — assert on structure and flags, not on specific translations (translations are guaranteed by `check-i18n`).
