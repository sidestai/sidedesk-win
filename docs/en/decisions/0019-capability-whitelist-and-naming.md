# ADR-0019: Capability Whitelist, Naming Uniqueness and Layered Isolation

> **English edition.** Source of truth: [0019-capability-whitelist-and-naming.md](../../decisions/0019-capability-whitelist-and-naming.md) (Chinese). Translated 2026-10-07. The Chinese version is authoritative; this translation follows on a best-effort basis.

- Date: 2026-09-28
- Status: **Landed (the trusted two layers of §6)** — §1/§2/§5 implemented (#162/#163); §3's supersede interaction and scope of effect settled by #214 (see §7);
  §5's **static half is active** (the [5] segment of `tools/check-module-manifest.ps1` reads `resources/capabilities.v1.json`). The **untrusted layer (WASM)** of §6 has been landed by ADR-0026/ADR-0027
- Related: issue #136, #214; ADR-0017 (declarative UI), ADR-0018 (module Sidecar runtime)
- **Revises** ADR-0011's "plugin compatibility surface verified to be minimal" — the untrusted layer will end the status quo of "plugins referencing host assemblies," which is a **planned breaking change** (see "Consequences")

## Background

### The capability whitelist does not start from zero: the field already exists, nobody reads it

`PluginConfig.Permissions` (`Services/Plugins/PluginConfig.cs:66-68`) **already exists**, and its own comment says:

> Declarative permission list (**reserved field, no enforcement gateway in the current version**)

And it is **read nowhere in the codebase** (verified: `grep '\.Permissions'` has no hits under `src/` or `plugins/`).
So what this ADR does is not "add a field" but wire up a field that **has already been declared, already written into manifests, but consumed by no code**.

### Today the only constraint in effect is a version gate, not a capability gate

| Manifest field | Today's role | Is it a capability gate |
|---|---|---|
| `apiVersion` | "Reject loading unknown versions" | ❌ Version gate |
| `minHostVersion` | Minimum host version | ❌ Version gate |
| `mode: native \| html` | Chooses the load path | ❌ Path selection, does not limit "what it can do" |
| `permissions` | **None** (zero reads) | ❌ Exists in the manifest, not in execution |

`mode: native` DLL plugins are **in-process, fully privileged** — same address space as the host, same .NET identity.
ADR-0018 §4 already decided that modules do not connect directly and that the unit of reuse is a **capability**; this ADR decides **where capabilities come from, who may use them, and who checks**.

### An existing pattern to reuse: bidirectional orphan detection

`check-registry.ps1`'s `[3/5]` (`:58-72`) does **bidirectional** detection on `logCategories`, and **both directions are ERROR**:

- Used in code but not in the registry → `代码用而注册表无` ("used in code but not in the registry")
- In the registry but unused in code → `注册表有而代码未用（死分类清理）` ("in the registry but unused in code (dead-category cleanup)")

This ADR's capability registry **follows the same pattern** (and that gate's scan surface already covers `plugins/**`, see `check-registry.ps1:61` — i.e. **plugin code is already within the audit surface**, which is the ready-made basis for "the host is the audit surface," not a new promise).

## Decision

### 1. The host capability registry is the sole source of criteria

Add a capability registry `capabilities.v1.json` under `src/SideDesk/resources/`, **isomorphic** to ADR-0017's two registries: distributed with the package, shared between CI and runtime. An **added benefit** of placing it in that directory is that it automatically falls into `check-wiring` ("new files under `resources/**` must be declared in the csproj"), at zero new gate cost.

> **When this ADR refers to not-yet-created files, it writes only the file name, not the full path** — because `check-registry`'s `docPaths`
> (`tools/check-registry.ps1:94-113`) validates that path references in documents **actually exist**, which is what it should do
> (guarding against documents referencing moved/deleted files). Writing a planned file as a full path makes it correctly report an error.
> Both files in this section are created in P3. **I was caught by this gate once while writing the ADR**, recorded here to avoid repeating the mistake.

All `capabilities` / `provides` in a manifest **must** be in this table — modules may not invent capabilities on their own.

### 2. Declaration, authorization, enforcement: three distinct moments

| Moment | Action | Failure consequence |
|---|---|---|
| Install | The user sees which capabilities the module wants, and **grants or denies** | Not granted → that capability is always denied at runtime |
| Handshake (ADR-0018 §3) | The module reports the capabilities it actually uses; the host validates **⊆ authorized** | `capability_not_declared` / `capability_not_granted` |
| Call | The API Bus checks before each routing | Denied and audited |

**A capability is not a "documentation convention," it is enforced at runtime**: a module has **no** channel to bypass the Bus and directly reach host objects — precisely the piece `mode: native` lacks today (it is in-process and can reach everything).

### 3. Horizontal reuse is carried by capabilities (continues ADR-0018 §4)

- `capabilities` — which capabilities the module **consumes** (existing field semantics)
- `provides` — which capabilities the module **provides** (new), and **the provided capabilities must also exist in the host capability registry**
- Base modules (log/store/HTTP/test) are delivered as **host capabilities + one plugin SDK**; the SDK shape is deferred to P3
- **A capability can have only one provider**; a second one declaring the same name is rejected. Taking over requires an explicit `supersede` and **user confirmation**
- **Sidecars still do not communicate directly** (ADR-0018 §4 unchanged)

### 3.1 Supersede interaction and scope of effect (#214 landed)

The former "open" item ("the interaction and scope of effect of `supersede` (global? per-user?)") is now settled:

| Question | Decision | Rationale |
|---|---|---|
| Where the interaction happens | An explicit button in the **install-time authorization window** (`ModuleAuthorizationWindow`), one capability at a time | Taking over is "the user deciding on a capability list," in the same family as §2's grant/deny; not reusing a settings card because it is not a persistent configuration |
| Who may trigger it | Only the **user**: `ModuleAuthorizationStore.SetSupersedeConsent` is the sole switch, and code paths may not call it themselves | "One capability, one provider" is the default rule; breaking it must be a human action |
| Scope of effect | **Machine-level, per-user** (`%LocalAppData%\SideDesk\module-authorizations.json`, **not cloud-synced**) | Same file and semantics as §2's authorization — a different machine should decide anew |
| Consequence of not confirming | At handshake `capability_supersede_pending` → `HandshakeRejected` (**no retry**) | Reported **separately** from `capability_not_declared`: the former is "declared a takeover but didn't ask the user," the latter "didn't declare at all." The UI must distinguish the two |
| Meaningless declaration | `supersedes` lists a capability not in `provides` → `capability_supersede_invalid` | Otherwise the user sees a takeover that never takes effect |
| How the old provider knows | `Superseded` event + audit log (v1 form) | The module-side protocol action to actually "yield" is deferred to the plugin SDK finalization (see "Open") |
| Can it be undone | Yes: `RevokeSupersedeConsent` instantly restores the original provider | A user decision must be reversible, otherwise one misclick is permanent damage |

### 4. Naming uniqueness: rules per namespace, and distinguish **who checks**

Name collisions are **inevitable** once there are multiple modules, not accidental. Going through each category:

| Namespace | Who declares | Collision consequence | Rule | Who checks |
|---|---|---|---|---|
| `moduleId` | Module manifest | Two modules with the same name | **Globally unique**; form `^[a-z][a-z0-9-]*$` (following the repo's existing convention; all 4 current ones are kebab) | Static + runtime |
| **Capability name** | Provider's `provides` | Two providers fight for the same capability | One capability, one provider (see §3) | Static + runtime |
| Method name / event topic / error `kind` | Module | **The API Bus routes by name** — a collision means crossed wires | **Must start with that module's `moduleId`** (`desk-clock.toggle` / `desk-clock.changed`) | Static + runtime |
| **i18n domain** | The manifest's `i18nDomain` field | **The most collision-prone**: the repo already has **34 top-level prefix domains** (`settings` 539 / `nativePanel` 453 / `common` 273 / …); semantic keys being globally unique is a hard constraint of `check-i18n` `[1/5]` | **Must fall under the reserved domain** `plugin.`, **and must contain no hyphen** (see ⚠️ below); **must not use an existing app domain**; unique across modules | Static + runtime |
| Node type | v1 **host only** | None | Already excluded by ADR-0017 §5 (plugins may not define custom nodes) | — |
| Config key | The module's config schema | Collision within the module | Unique within the module scope | Authoritative path |
| Log category | Module | Collides with the `logCategories` registry | Must be registered and unique — **bidirectional orphan detection already exists, reuse it directly** | Static |

> ⚠️ **The i18n domain is a separate field, not a direct concatenation of `moduleId` — this was only discovered when writing G5.**
> The draft wrote the two as the same (`plugin.<moduleId>.*`), but `moduleId` is kebab (`system-cleaner`),
> while **the `@key` form regex of both paths contains no hyphen** (`check-ui-yaml.ps1:46` and
> `UiDocumentValidator`'s `RxKeyRef`, both `^@[A-Za-z0-9_.]+$`), and **none of the 1756 existing semantic keys
> contains a hyphen** (verified). So using a kebab id directly as an i18n domain would be rejected by the gate.
>
> **The solution is to split the two**: `moduleId` is **install-time identity** (kebab allowed, compatible with the existing 4), and
> `i18nDomain` is a **key-space prefix** (must have no hyphen). The two have different constraints, hence two fields.
> The cost is one more field; the benefit is **not breaking already-installed modules** (none of the existing 4 manifests declares an i18n domain,
> so this adjustment is zero-breakage — verified).

**The `plugin.` reserved domain is currently empty** (verified: of the 1756 semantic keys, 0 start with `plugin.`), so this can be written now without waiting for a migration.

### 5. Check the in-repo statically, the installed at runtime — **this division must be written down**

**Third-party modules do not enter the repo, and the static gate cannot reach them.** Without writing it clearly, one mistakenly assumes the static gate covers everything.

| | What is checked | Where | When |
|---|---|---|---|
| **Static** | All in-repo manifests: `moduleId` uniqueness and form, `i18nDomain` form and reserved domain, capability-provider uniqueness, method/event namespace prefixes | `check-module-manifest.ps1` (placed in `tools/`, **landed**) | Every PR |
| **Runtime** | Installed modules: whether `moduleId` is already installed, whether a capability already has a provider, whether the key prefix is compliant | The host's install/handshake path, **the same place** as capability-subset validation | P3 |

Both use the **same criteria** (§1's registry + keymap + prefix rules); only the data sources fed to them differ.

### 6. Layered isolation: three layers, **the same capability API**

| Layer | Applies to | Isolation means | Today's state |
|---|---|---|---|
| **Trusted** | Official / audited modules | Sidecar process (ADR-0018) | Process boundary newly built; reclamation mechanism exists (`SidecarReaper`) |
| **Untrusted** | Third-party | **WASM sandbox** | ✅ Landed by ADR-0026/ADR-0027 (unified contract `IModuleRuntime` + runtime pool `ModuleRuntimePool`) |
| **Display-only** | Just wants a card | Schema only, **no code** | ✅ Effectively present (ADR-0017's declaration-only card) |

The three layers **share the same capability API**: module authors learn it once. The layer is a **deployment/trust property**, not a programming-model difference — otherwise each layer needs its own SDK and developers must gamble on which layer they will belong to.

**The HTML sandbox (third path) has two existing precedents to copy** (`Services/Plugins/HtmlPluginHost.cs`):
`window.sideDesk` exposes only **3 methods** (`:245-247`); the envelope `{v:1,id,method,params}` is already JSON-RPC-shaped (`:259`); `switch` denies by default (`:273`); navigation whitelist — only the plugin's own virtual host domain is allowed, everything else is canceled and handed to the system browser (`Core_NavigationStarting :171-183`), and `window.open` is disabled outright (`:186-193`).

## Consequences

**Benefits**
- The `permissions` field in the manifest that **was already written but read by no code** starts working — what is being added is enforcement, not documentation.
- Name collisions go from "discovered after launch" to "rejected at install," and **both directions** can be checked (reusing the existing orphan-detection paradigm).
- Three isomorphic-layer APIs ⇒ module authors need not predict which layer they will belong to.
- The unit of reuse is a **capability** rather than direct inter-plugin connections ⇒ the capability boundary is not broken through (argued in ADR-0018 §4).

**Costs and boundaries**
1. **`mode: native`'s fully-privileged status quo will end** — this is a **planned breaking change**: today native plugins can reference host assemblies
   (`ISideDeskPlugin.CreateUI()` returns any `UIElement`). After switching to capability access, **the compatibility surface of existing plugins narrows**.
   ADR-0011 once judged "the plugin compatibility surface is verified to be minimal"; this ADR **revises that judgment**: a small compatibility surface does not mean it needn't change, but that one should **change while it is still small**.
2. **One more gate** (`check-module-manifest.ps1`) to maintain, and it and the runtime validation are **two implementations of the same criteria** —
   `check-i18n` and ADR-0017's authoritative path already had this "two implementations, one criteria" once, and the cost is real (must be changed in sync).
3. Install-time authorization introduces **user interaction**, a new UI surface (and a new failure surface: how a module behaves after the user denies needs an explicit expression).
4. The WASM layer is **not in this batch** (heavy dependency + requires security review). Before that, "untrusted third-party" is effectively **unusable** —
   this ADR's honest statement is: **v1 supports trusted modules only**; WASM is the door that turns untrusted from "unsupported" to "supported."

## Open / Deferred

- **WASM runtime selection and security review** → already landed by ADR-0026/ADR-0027 (the earlier judgment "the repo has no WASM runtime, suggest separate chartering" has been fulfilled).
- **The concrete plugin SDK shape** → P3 (done together with the capability API finalization, otherwise rework follows).
- **The supersede interaction and scope of effect** (global? per-user?) → P3.
- **Initial entries of the capability registry**: which capabilities to list concretely (`log.*` / `store.*` / `http.*` / `test.*` …)
  → P3, settled with the SDK; this ADR only fixes **the location and shape of the criteria source**.
- **The implementation of `check-module-manifest.ps1`** → P0/P1, together with the gate extensions (ADR-0021).
