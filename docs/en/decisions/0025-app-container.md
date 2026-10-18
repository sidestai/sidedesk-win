# ADR-0025: Composition root (AppContainer) and the retirement discipline for static singletons

> **English edition.** Source of truth: [0025-app-container.md](../../decisions/0025-app-container.md) (Chinese). Translated 2026-10-07. The Chinese version is authoritative; this translation follows on a best-effort basis.

- Date: 2026-10-03
- Status: **Shipped** (composition root `AppContainer` + phased migration of legacy singletons wrapped up (#270 batch 7 completed, `.Instance` down from 483 to ~70))
- Related: issue #72 (UI-layer componentization overhaul, this ADR is the architectural companion of its Stage 5); ADR-0001 (src layout), ADR-0017 (declarative UI, card migration of Stage 4e)

## Background

`#72`'s audit counted: `XxxService.Instance` **483 occurrences** across the repo (the 151 counted by the `uiInstance` gate is only the UI-layer subset), while the `AppContainer` composition root listed in roadmap Stage 1 **was never delivered** — `App.xaml.cs`'s `OnStartup` remains ad-hoc assembly to this day:

```csharp
WebSocketServerService.Instance.MessageReceived += OnWebSocketMessageReceived;
WebSocketServerService.Instance.Start();
…
Services.McpServerService.Instance.Start();
Services.WindowUsageService.Instance.Start();
Services.CloudSyncService.Instance.Start();   // plus two more duplicates at 575 / 686
```

The `Start()` of the same service is scattered across multiple **conditional** call sites (for example `CloudSyncService.Instance.Start()` is judged separately at startup assembly, after login, and at "cloud sync was just enabled by default this time"), and no single place knows "who should start what, and whether it has already started" — this is the classic symptom of a missing composition root: assembly knowledge scattered across call sites instead of centralized in one place.

## Decision

### 1. Build a **hand-written** composition root, do not pull in a third-party DI framework

`src/SideDesk/Composition/AppContainer.cs`: registration (instance or factory) + resolution + diagnostics, about a hundred lines.

Two reasons not to pull in a package:

- The needs are only "startup assembly + retrieval" — no scopes, no interception, no constructor-injection graph; the rest of a DI framework is a burden;
- The host assembly is given to plugin authors by `PluginBuildService` as a **metadata reference**, so one more third-party dependency means one more surface of plugin-side coupling.

### 2. The landing spot is `Composition/`, **not** `Framework/`

The layering in `docs/architecture.md` is `Program → App → MainWindow → Controls/Windows → Services → Models/Framework`, with dependencies **one-directionally downward**. `Framework/` (Lang / AppSettings / RuntimeLog) is the dependency-free infrastructure layer; the composition root **depends on all services**, so putting it there would reverse the dependency direction and break that layer's "zero-dependency" property. Hence a new `Composition/`, sitting between `App` and the other layers.

(At the gate level, incidentally confirmed: `check-registry` only scans `Settings.cs`, `Services/` (public classes), `UI/` (public types), `RuntimeLog` categories, `.md` paths, and plugin csproj files, and `Composition/` is not among them; `check-ui-decoupling`'s "800-line cap for non-baseline files" still applies.)

### 3. Three disciplines

1. **`AppContainer` is the only static entry point permitted in the repo** — its very existence is to make all other services stop being static singletons.
2. **New code may no longer use `XxxService.Instance`**; everything goes through the container. There is already a gate for this: the `uiInstance` count of `check-ui-decoupling` **may only decrease, never increase**.
3. **Registration happens in exactly one place, `App.OnStartup`**. Business code may not `Register` (otherwise it is just a service locator under a different name).

### 4. Exception: **data objects** statically bound by XAML keep their static instance

`AppSettings` **is not migrated to the container**. It has more than 9 bindings like this:

```xml
<Setter Property="Foreground" Value="{Binding Source={x:Static framework:AppSettings.Instance},
                                        Path=FontColor, Mode=OneWay, Converter=...}" />
```

(Theme switching and the appearance pipeline, see `Themes/Controls.xaml` and `Controls/NativeModePanel.xaml`.) `x:Static` requires a **statically accessible** member; hiding the instance inside the container would leave these bindings nowhere to go — and this binding chain is already in production.

**Criterion** (not "config objects are all exempt", but rather look at the shape of the consumer):

- The **consumer of that static member is an XAML binding**, and it carries the "binding source (application-level data)" responsibility → **keep** the static instance, and write a sentence at the declaration explaining why (e.g. "the theme-switching pipeline binds this instance via `{x:Static}`, see ADR-0025 §4");
- The consumer is **C# code** (even if reading config) → migrate to the container per this ADR; for example `ApiKeyService`'s token read goes through `Application.Current as App).AppSettings`, unrelated to the container, and needs no extra handling;
- **Services** (with behavior, with a lifecycle) → always migrate to the container, no exception exists.

In other words: this discipline targets "service location", not "data reachability". `AppSettings` is the latter.

### 5. Migration order (phased, not a one-shot refactor)

Progress by "rework risk from low to high":

1. **Stateless services** (e.g. `DialogService`: no fields, no lifecycle) — pure call-site replacement, zero behavioral risk;
2. **Stateful services** (e.g. `SystemMetricsService` / `ScreenTimeHourlyService`: holding timers) — need to guarantee the premise "the instance in the container is unique", and relax the `private` constructor to `internal` for the assembler to construct;
3. **Cross-layer services** (`DataPollingService` / `CloudSyncService` and other 30+ reference heavyweights) — need to solve along the way the duplicate-start problem of "who is responsible for Start/Stop" (the three `CloudSyncService.Start()` in the background).

One PR per batch, using the decrease in `uiInstance` count as the objective metric of "net effect".

## Consequences

- **Positive**: assembly knowledge is centralized in one place; replacing an implementation (test doubles, future implementation swaps) no longer requires touching call sites; issues like duplicate `Start()` become visible at a glance at the assembly point; "where should this be registered" has a single answer for new services.
- **Cost**: one more layer of indirection (`Resolve<T>()` throws when it cannot be found rather than failing at compile time); therefore **an unregistered lookup must throw and name the type** (this implementation does), surfacing the problem on the startup path rather than deep in the runtime.
- **What is not done**: no `IServiceProvider` compatibility layer, no scope/lifecycle management, and not migrating all 483 references within this ADR's scope — that is phased work; this ADR only sets the discipline and the order.
- **Testing**: `AppContainer.Clear()` provides case isolation; the container itself has unit tests (register/resolve/unregistered throws/lazy factory construction).
