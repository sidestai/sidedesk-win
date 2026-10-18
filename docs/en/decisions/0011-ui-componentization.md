# ADR-0011: UI-layer componentization—filling in the missing application architecture layer

> **English edition.** Source of truth: [0011-ui-componentization.md](../../decisions/0011-ui-componentization.md) (Chinese). Translated 2026-10-07. The Chinese version is authoritative; this translation follows on a best-effort basis.

- Date: 2026-09-21
- Status: Implemented (Stages 1-5 complete; the #72 roadmap is closed, and 4a dialog group / 4b notification center / 4d settings pages / 4e cards / Stage 5 composition-root support have all landed—see ADR-0025)
- Related: `docs/ui-componentization.md` (authoring conventions); `src/SideDesk/ViewModels/`, `src/SideDesk/Controls/ThemedWindow.cs`, `src/SideDesk/Services/UI/DialogService.cs`

## Background

On 2026-09-21, an audit of "whether the UI is componentized into containers and the frontend is cleanly decoupled" reached the measured conclusion: **the container skeleton is real, but the decoupling is fake**.

| Metric | Measured value |
|---|---|
| XAML declaration lines | 3,865 |
| code-behind lines | 26,226 (**678%**—the UI is actually imperatively `new`ed up in C#) |
| ViewModel file count | 0 |
| `DataContext` usage across the whole UI layer | 2 places; `{Binding}` 25 places / only 7 XAML files |
| Direct access to `XxxService.Instance` in the UI layer | **238 places** |
| Bare `new *Dialog/Window` / `.ShowDialog()` | 39 / 75 places; bare `MessageBox.Show` 198 places (the unified `ThemedMessageBox` wrapper only 50 places) |
| `Controls/NativeModePanel.xaml.cs` | 11,502 lines / 367 methods / 24-branch switch / `public static Instance` |
| Static singletons | 32 |

**Key finding: the project already has "half a" UI framework**—`Themes/Styles.xaml` (28 named + 4 implicit styles, complete `ControlTemplate` overrides), `Services/ThemeManager`, `Converters.cs` (9 converters), and an **already-in-production binding pipeline** (`App.xaml` drives skinning with `{Binding Source={x:Static AppSettings.Instance}, Path=FontColor, Converter=...}`, and `Framework/AppSettings.cs` is already a complete INPC implementation).

What is missing is not a "framework" but the **application architecture layer**: there is no ViewModel system, no DI/composition root, no `DialogService`/`NavigationService`, no page abstraction. None of the previous 10 ADRs in `docs/decisions/` touched UI layering—**the status quo drifted into place, it was not decided**.

## Decision

**Promote the already-working binding mechanism from the theme layer to the business layer and fill in the application architecture layer; migrate in phases without a rewrite.**

Specific decisions:

1. **Hand-write the ViewModel infrastructure, do not pull in `CommunityToolkit.Mvvm`**—`AppSettings` already implements this project's INPC paradigm (private field + `NotifyPropertyChanged` in the setter), so it can simply be copied, consistent with the project's "dependencies pinned tightly" style, with zero new dependencies.
2. **The landing spot is set as `src/SideDesk/ViewModels/`**—derived backwards from the gate rules: PRs that change `Framework/**` must attach an ADR (`tools/check-pr.ps1`), every public class in `Services/**` must be registered in the registry (red line #6), whereas `ViewModels/`, `Controls/`, `Views/` are not within any gate's scan scope.
3. **The ViewModel exposes only semantics, presentation belongs to XAML**—e.g. `EnvScanLine.IsMissing` rather than `Foreground`, with the style determined by `DataTemplate` + `DataTrigger`.
4. **Dialogs uniformly go through the `ThemedWindow` base class + `DialogService`**—the base class reclaims the 75 scattered instances of the `SourceInitialized += (e) => App.UpdateWindowDwmTheme(this)` boilerplate across the codebase (audit count; this migration has already eliminated 1, leaving 74 across the codebase to be absorbed batch by batch in Stage 4a).
5. **One PR per phase, each independently releasable**—Stage 1 infrastructure (pure additions) → Stage 2 pilot → Stage 3 anti-rot gate → Stage 4 bulk migration (dialog group / notification center / SettingsWindow's 16 pages / NativeModePanel's 24 cards) → Stage 5 wrap-up.

## Rationale

1. **Do not build a framework from scratch**: the audit confirms the style layer and binding pipeline are already mature and in production; the cost should be spent on "promotion" rather than "rebuilding". Treating it as a from-scratch build would reimplement the existing 28 styles and 9 converters.
2. **The landing spot is derived backwards from the gates, not by intuition**: `ViewModels/` was chosen to avoid the registry's bidirectional orphan detection and the ADR mandate on `Framework/`—driving the compliance cost to zero so the migration can be batched.
3. **Separation of semantics/presentation is the pilot's core output**: the pilot's first version had `EnvScanLine` carry `Bold`/`Muted`/`MarginTop`, which was then corrected to semantic flags. Leaving presentation fields in the VM would force both skinning and restyling to touch the ViewModel, effectively moving the coupling from code-behind into the VM.
4. **`AppContainer` was pulled from Stage 1**: most of `App.OnStartup` is not `.Start()` calls but subscriptions to App's own event handlers (`OnWebSocketMessageReceived`/`OnBackendWsMessage`/`OnNotificationReady`…) + TitleLock business rules; extracting it would necessarily relocate these handlers, **violating Stage 1's "zero behavior change" constraint**, so it was moved to a separate PR to verify the startup-assembly ordering dependencies individually.
5. **`NativeModePanel` is scheduled last**: it takes on 9 classes of responsibility (panel rendering / drag-and-drop reordering / persistence / sharing / AI calls / voice ASR / Win32 window transfer…), making it the epicenter of coupling in the whole project; it must be touched only after the infrastructure, pilot, and gate are all in place.

## Consequences

- **Benefits**: the UI is testable for the first time—`EnvScanViewModel`'s 13 unit tests run without WPF or real hardware, filling the UI layer's zero coverage; `ThemedWindow` incidentally fixes a pre-existing defect (before the cleanup, on theme switch **already-open windows did not update the title bar**, which was set only once at creation); build warnings 539 → 535.
- **The plugin compatibility surface has been verified to be very small**: `PluginBuildService` hands the entire host assembly to plugin authors as a metadata reference, but the 4 shipped plugins only use `ISideDeskPlugin` / `Lang` / `RuntimeLog`—these three need frozen compatibility, while the remaining host types can be freely refactored.
- **Cost**: migrating `NativeModePanel` (11,502 lines) and `SettingsWindow` (6,830 lines) is on the order of weeks; during the migration there is no automated UI regression, so each phase must be manually tested (launch / docking / card add-delete-drag / settings page switching / dialogs / skin and language switching).
- **Risk**: `ModuleControl`'s 4 companion styles (`ModuleBorder`/`ModuleHeaderTitle`/`ModuleMenuButton`/`ModuleResizeGrip`) are the card appearance contract; when splitting the 24 cards in 4e they must be reused, otherwise skinning will break the look.
