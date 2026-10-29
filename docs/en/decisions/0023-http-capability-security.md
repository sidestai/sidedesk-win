# ADR-0023: The Security Surface of the http.* Capability — A Restricted Egress Family Design

> **English edition.** Source of truth: [0023-http-capability-security.md](../../decisions/0023-http-capability-security.md) (Chinese). Translated 2026-10-07. The Chinese version is authoritative; this translation follows on a best-effort basis.

- Date: 2026-09-30
- Status: **Settled; v1 lands with this batch** (issue #162 consumer-side extension; continues ADR-0019's capability registry, #169 API Bus v1, #171 authorization layer)
- Related: issue #162; ADR-0018 §4 (the unit of reuse is a capability), ADR-0019 (§2 three moments, §6 layers)
- No superseding relationship

## Background

API Bus v1 (#169) implemented the log/test/store families, and `http.fetch` **explicitly returns -32000 not implemented** — because the http family is
the only capability that opens **network egress** for modules, and the security surface must be shaped before opening the door (this ADR is that "shaping").

### Threat model (modules are third-party code on the untrusted boundary)

| Threat | Form | This design's countermeasure |
|---|---|---|
| SSRF hitting the intranet | A module makes the host fetch `http://192.168.x.x/admin`, a local service on `127.0.0.1` | **Post-resolution IP blocklist** (see §1): loopback/private/link-local all denied |
| Cloud metadata theft | `169.254.169.254` (cloud instance metadata, containing credentials) | The link-local range is in the blocklist |
| Data exfiltration | A module POSTs locally-read data to an arbitrary external host | **Authorization gate + audit**: the http.* family must be explicitly granted (official modules **not seeded**); every call logs URL/status; v2 adds a target whitelist (open) |
| Resource exhaustion | A huge response / slow endpoint drags down the host | Hard limits: response 2 MiB, request body 64 KiB, total timeout 10s (§2) |
| Redirect bypass | First hop public → 302 to the intranet | v1 **forbids automatic redirects** (§3) |
| DNS rebinding | Resolves to a public IP at check time, re-resolves to the intranet at connect time | **Not fully solved in v1** (honest note, see "Open"); mitigation: no redirects + the blocklist also checks literal IPs |

## Decision

### 1. Egress blocklist (a deny-by-default IP layer)

Resolve **all** IP addresses of the URL's hostname; if any hits the blocklist, deny (a `http.denied` business error, code 2003):

- Loopback: `127.0.0.0/8`, `::1`; literal IPs and the `localhost` hostname are judged the same
- Private: `10.0.0.0/8`, `172.16.0.0/12`, `192.168.0.0/16`, `fc00::/7`
- Link-local (including cloud metadata): `169.254.0.0/16`, `fe80::/10`

Non-http/https schemes, non-absolute URLs, and resolution failures → denied with the same code. **v1 has no exemption switch** (discuss a tuning-level switch only when intranet scenarios really arise, and it should be a **per-module exception in the authorization UI**, not a global back door).

### 2. Hard limits (following existing habits: guarding against pathological input is the host's job)

| Item | Limit | Behavior on exceed |
|---|---|---|
| Total timeout (connect + read) | 10 s | `http.timeout` (2004) |
| Response body | 2 MiB | `http.too_large` (2005) |
| Request body | 64 KiB | `http.request_too_large` (2006) |
| Transport-layer failure (connection errors other than DNS) | — | `http.error` (2008) |

### 3. Methods and redirects

- Only **GET / POST** (others → `http.method` 2007)
- **Request headers use a per-header allowlist** (#850, 2026-10-29): `http.fetch` accepts an optional `headers`
  (string→string object) and permits only `authorization` / `content-type` / `accept`; anything else →
  `http.denied` (2003, message carries `header_not_allowed`). Limits: at most 8 headers, each value ≤ 4 KiB,
  each name ≤ 64 chars; **values containing CR/LF are rejected outright** (header injection surface).
  Without a `content-type`, a request with a body still uses the fixed `text/plain; charset=utf-8`; content
  headers are ignored when there is no body. The allowlist is closed by "what is allowed" rather than a
  blocklist — adding a header means changing both this section and `ModuleApiBus.HeaderAllowList`
- **Forbid automatic redirects**: a 3xx returns the status to the module as-is, for it to decide (the redirect target is still constrained by the same blocklist — because
  the module must fetch again, and validation happens at that hop)

### 4. Processing model: serial with the frame pump

Host capability calls and the NDJSON frame pump are **serial** (finish one frame before reading the next) — the 10s limit is the maximum delay a slow call imposes on subsequent frames.
**The cost, truthfully**: a module that declares http.* and also depends on a timely event stream has its slow fetch crowd out its own events (blocking itself, not across modules). Across modules there is no mutual impact (one module, one Sidecar, one process, one pump). Async parallelization is left open.

### 5. Authorization and audit (reusing the existing three layers)

- **Declaration**: the module's handshake capabilities include `http.*` (ADR-0019 §4)
- **Authorization**: `ModuleAuthorizationStore` grants the http family — **the official-module seed does not include it** (pomodoro seeds only timer/config);
  not granted → 2002 `capability_not_granted` (the existing #171 path)
- **Audit**: every call `RuntimeLog.Info("[api-bus] http {module} {method} {url} → {status} {bytes}")` —
  the full URL goes into the log (including the query string; the query string may carry credentials, v1 prioritizes audit visibility, noted on the record).
  **Request headers are logged by name only, never by value** (#850): successful lines append
  `hdr=[authorization,content-type]`, the `Authorization` value never reaches the log, and rejected
  headers likewise appear by name only

### 6. Wire shape (ADR-0020 lesson: do not serialize C# records)

```json
// Request: http.fetch { "url": "https://...", "method": "GET", "body": "…", "headers": { "Authorization": "Bearer …" } }
//          method / body / headers are all optional; headers accepts only authorization / content-type / accept
// Success: { "status": 200, "contentType": "text/plain", "body": "…" }
// Failure: error { "code": 2003..2008, "message": "http.denied: …" }   // 2008 = http.error transport failure
```

body is **UTF-8 text only** (binary/base64 open).

## Consequences

**Benefits**: the http family goes from "unimplemented placeholder" to **usable with guardrails**; the three known attack surfaces (SSRF/exhaustion/injection) are closed as of v1.

**Costs and boundaries**
1. DNS rebinding TOCTOU is not fully solved (mutable between the two resolutions of validation and connection) — the thorough solution is "pin the resolved IP for the connection,"
   which would break TLS SNI/virtual hosts; not done in v1;
2. Self-hosted intranet services (e.g. a local Ollama) are **unreachable** in v1 — a deliberate cost of deny-by-default;
3. Under the serial processing model, a slow fetch crowds out the same module's event stream (§4);
4. Full-URL auditing may write credentials from the query string into the log (§5).

## Open / Deferred

- **DNS rebinding IP pinning**: needs connection-layer cooperation (SNI separation); do it when a real attack surface appears
- **Per-module target whitelist** (the third dimension of the authorization UI: not just "may it http" but "which domains it may reach") → with #163's authorization UI
- Binary body (base64), streaming, parallel processing → open when real demand appears

## Change log

| Date | Change | Related |
|---|---|---|
| 2026-10-29 | §3 closes the "request header allowlist" open item: `headers` parameter + authorization/content-type/accept per-header allowlist + injection-surface and length limits; §5 audit logs header names only; §6 wire shape gains `headers` | #850 |
