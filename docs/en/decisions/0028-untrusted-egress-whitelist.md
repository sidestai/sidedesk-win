# ADR-0028: Egress whitelist for the untrusted layer — turning "cannot touch anything" from documentation into mechanism

> **English edition.** Source of truth: [0028-untrusted-egress-whitelist.md](../../decisions/0028-untrusted-egress-whitelist.md) (Chinese). Translated 2026-10-07. The Chinese version is authoritative; this translation follows on a best-effort basis.

- **Status**: Shipped (the per-tier egress gate in `ModuleApiBus` + the `httpDomains` section in `ModuleAuthorizationStore`; the policy semantics are in `docs/wasm-sandbox.md` §8)
- **Date**: 2026-10-04
- **Related**: issue #292 (the origin of this ADR), ADR-0026 §1/§3.3/§5 (the sandbox layer and the "shared Bus" decision), ADR-0023 (SSRF constraints of the http capability), ADR-0019 §2 (the three moments of declaration), ADR-0027 (runtime contract and pool)

## 1. Background: the self-contradiction #292 pointed out

ADR-0026 §1 positions the sandbox layer as "**everything** except declared capabilities: a module has only linear memory — no files, network, process, or registry"; while §3.3 simultaneously decides: a module's capability requests are all routed into **`ModuleApiBus` (the same instance as the Sidecar layer)**, and that Bus's default implementation registers **`http.fetch`** (ADR-0023: SSRF blacklist + caps + audit).

The combined result of both holding is: **an untrusted module inside the sandbox can make network requests**. ADR-0026 §5 records this as open, with a correct rationale:

> The threat model differs. Sidecar is "a trusted module being induced" (an SSRF blacklist stops it from being hit into the intranet); the sandbox is "an untrusted module actively acting" (egress is itself a **data-exfiltration channel**, and a blacklist cannot stop this direction).

A blacklist is a **deny list**, and it is utterly insensitive to "the module sending the user's stuff to an attacker's server" — that server is a legitimate public address.

## 2. Decisions

### 2.1 The gate lives in one place, `ModuleApiBus`, and takes its value by **trust tier**

`InvokeAsync` gains a `ModuleTrustTier tier` parameter (default `Trusted`, so existing call sites need zero changes), and the two hosts each pass in their own tier. The gate's position is **after the declaration-coverage check and before dispatch**:

```
Install-time authorization (module-level) → declaration coverage (method-level) → 【new】egress whitelist (untrusted tier + http.*) → dispatch → audit
```

Putting it here rather than inside the `http.fetch` implementation is to keep **one criterion in only one place** (ADR-0019 §5's old rule): the sandbox layer and the Sidecar layer share `http.fetch`, and writing the gate into the handler would lose the "which layer it came from" information inside the handler (the handler signature has no tier).

### 2.2 Untrusted layer: **deny-all** by default, allow requires install-time per-host authorization

- An empty whitelist = `http.*` always denied (fail-closed).
- The rejection form is an **error frame** (code `2009 http.domain_not_authorized`), not an exception, and certainly not "return an empty result" — consistent with ADR-0018 §6 hard rule 3.
- Authorization is an **install-time** user action (ADR-0019 §2's first moment), in the same file and with the same semantics as module-level authorization.

### 2.3 Trusted layer unchanged

Trusted modules continue to go through ADR-0023 (SSRF blacklist + caps + audit), **with no whitelist added**. Rationale: adding a whitelist to trusted modules changes the definition of "trusted", which is a separate decision; this ADR only patches the hole in the untrusted layer.

### 2.4 The SSRF blacklist still applies on both layers (defense in depth)

A whitelist is an **allow list** and a blacklist is a **deny list**; the two are not substitutes: even if some untrusted module is authorized for `api.example.com`, if that domain resolves to `169.254.169.254` (cloud metadata), ADR-0023's guard still blocks it. **Only passing both layers gets egress.**

### 2.5 Storage: a new `httpDomains` section in `module-authorizations.json`

Same file as module authorization (`%LocalAppData%\SideDesk\module-authorizations.json`), same semantics: **machine-level, per user, not cloud-synced** (a different machine should decide anew).

Shape: `{"httpDomains": {"<moduleId>": ["api.example.com", "*.cdn.example.com"]}}`.

### 2.6 Wildcard semantics: `*.example.com` covers subdomains, not the parent domain or other domains

- Matches: `a.example.com`, `a.b.example.com`
- Does not match: `example.com` (the parent domain must be authorized separately), `evil-example.com` (suffix not equivalent)
- This is consistent with the existing intuitions of TLS certificate wildcards and Cookie Domain wildcards — no new semantics are invented.
- Comparison is case-insensitive (`Uri.Host` lowercases itself).

### 2.7 Authorization interaction UI deferred

This ADR delivers only the **mechanism**: the criterion, storage, deny-by-default, audit, tests. The window that lets the user "see which domains a module wants to connect to and grant them" is the same thing as the "distribution and install-authorization UI" already deferred in ADR-0026 §5, and both wait for the first real untrusted module — the same stance as ADR-0017 §5.

**Before the UI lands, the egress capability of an untrusted module is effectively 0.** This is the intentional direction: the gate first, then the allowance.

## 3. Relationship with ADR-0026

ADR-0026 §1's table writes the sandbox layer as "cannot touch anything", while §3.3 decides to share the Bus — this ADR closes that crack, by **adding a per-trust-tier gate to the shared Bus**, rather than building a separate capability surface for the sandbox:

| Option | Judgment |
|---|---|
| The sandbox layer does not connect to the Bus and implements its own capability set | ❌ one more set of criteria = one more drift point (already rejected in ADR-0026 §3.3) |
| Branch by tier in the Bus and forbid `http.*` on the untrusted layer | ✅ one criterion in one place; the layer is a parameter |
| **And give each module a domain list** (this ADR) | ✅ adds minimal expressiveness on top of the previous row: not "can it egress" but "where can it go" |

## 4. Consequences

**Benefits**
- ADR-0026 §1's promise goes from "a documentation convention" to "runtime enforcement": deny-all by default, allowance requires a human action + per-domain accounting.
- The data-exfiltration channel goes from "open by default" to "closed by default", and **rejections have a name** (2009) and an audit line.
- The whitelist and the SSRF blacklist stack into two layers, in different directions (allow vs deny), neither replacing the other.

**Costs and boundaries**
1. **`InvokeAsync` gains a parameter**: the default preserves existing call sites, but "forgetting to pass the tier" would silently be handled as the trusted layer — this ADR requires **both hosts to pass it explicitly**, with tests pinning it (the sandbox-side cases go through the real `WasmModuleHost` path).
2. **Before the UI lands, untrusted module egress is 0** (§2.7). This is intentional, but must be stated clearly so it is not read as "the feature is already usable".
3. **Wildcards of wildcards**: `*.example.com` cannot express "any subdomain but excluding one"; when there is a real need, add explicit exclusion entries, rather than making the wildcard more complex.
4. **Only covers `http.*`**: if another outbound capability family (e.g. `ws.*`) is added in the future, this gate must be extended in step — the gate's criterion is "method-family prefix + tier", and new families must be remembered. This is written here as a review checklist item.

## 5. Open / Deferred

- **Authorization UI / manifest declaration**: a module declares in its manifest "I want to connect to these domains", presented to the user at install time → together with ADR-0026 §5.
- **Externalizing per-domain auditing**: currently audit lines go into RuntimeLog (same shape as the rest of the Bus's audit); DB/dashboard is a separate batch.
- **Per-tier limits on egress volume and frequency**: currently reuses ADR-0023's unified cap (2 MiB / 10s), not tiered.
