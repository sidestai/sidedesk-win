# 0009. favicon fetching degradation chain: direct connection → CDP browser fallback

> **English edition.** Source of truth: [0009-favicon-cdp-fallback.md](../../decisions/0009-favicon-cdp-fallback.md) (Chinese). Translated 2026-10-07. The Chinese version is authoritative; this translation follows on a best-effort basis.

Date: 2026-09-21 | Related issues: #49 (mechanism completion of #42) | Supplementary: #50 (SVG-only icon sites, see the "Supplementary" section at the end)

## Background

Icons for frequently used URLs are fetched by `FaviconService`. After issue #42 fixed three classes of problems ("bad content written to cache / small images upscaled and blurred / wrong frame selected from multi-frame images"), a re-check on real hardware still showed no icons:

- `chat.deepseek.com` returns a **202 empty body** (behind a proxy) / a **403 CloudFront block page** (direct connection) to a direct .NET `HttpClient` request—the page cannot be fetched, so the icon link cannot be resolved;
- With a real browser (verified by comparison with curl + a browser UA) it returns a **200 real page**, which declares:
  ```html
  <link rel="apple-touch-icon" sizes="180x180" href="https://fe-static.deepseek.com/chat/icon-180.png">
  <link rel="icon" type="image/x-icon" href="https://fe-static.deepseek.com/chat/favicon.svg">
  ```
  That is, `rel=icon` points to an **SVG** (and is mislabeled by the site as `type=image/x-icon`), while the usable raster icon is the 180×180 PNG of `apple-touch-icon` (the existing parser prioritizes by sizes area, so it happens to select this one);
- The CDN icon itself **can be fetched directly** (200 / 7384 bytes / PNG magic number)—so the only missing step is "obtaining the real page".

Conclusion: **The anti-scraping check blocks the .NET client's fingerprint, not the browser**; icon fetching needs a fallback channel with a real browser context.

## Decision

`FaviconService.FetchFaviconAsync` adopts a **degradation chain**: **direct connection (fast path) → CDP browser (anti-scraping fallback)**.

Add `Services/CdpPageFetcher.cs` (internal static): it reuses the existing `CdpBrowserService`'s CDP connection, navigates a **background tab** in the browser to the target URL, then retrieves the raw bytes via `Network.getResponseBody`—handling HTML and image binaries uniformly, without introducing `fetch()` (blocked cross-origin by CORS) or any new dependency.

- **Trigger timing**: direct page fetch fails / empty body / no icon declaration can be parsed; or a candidate's direct content is judged not to be an image (`GuessExt` → null).
- **Fail fast when unavailable**: no browser connection / timeout (default 8s) → return null, preserving the existing "empty placeholder, retry on throttle" semantics, never slowing the fast path, and never self-starting the browser (following the existing decision that "CDP self-start is disabled").
- **The gate is in settings**: the port comes from `Settings.CdpDebugPort` (the hidden browser and the user's browser use the same convention); tests use the `PortOverride` seam (same idea as ADR-0003).

## Implementation evidence (pitfalls already hit—do not repeat)

Measured CDP event stream (the trace dumped to disk by `tests/SideDesk.Tests/CdpPageFetcherTests.cs` + the request log of the stub service):

| Fact | Consequence |
|---|---|
| `ResourceTypeType.ToString()` is a record dump (`"ResourceTypeType { Value = Document }"`), the real value is in `.Value` | Judging a document by `ToString()=="Document"` **never matches** |
| **Sub-resource requests also carry loaderId** (under the same loaderId there are requests with `type=Other`) | Judging a document only by loaderId will **mistakenly claim a sub-resource** (in practice it captured `/icon.png` as the document) |
| A new navigation **aborts** the previous document → `Network.loadingFailed` | When the challenge page self-refreshes, the first document necessarily reports a failure; you must wait past the settling window before judging, otherwise you get a false failure |
| Event arrival order ≠ navigation order | Taking only the "last claimed document" gets the wrong one (in practice it fetched back the gateway page) → you must look up "the currently displayed document" by the frame tree's **live LoaderId** |
| The WAF challenge page calls `location.reload(true)` after solving the token via JS | Taking only the first document gets the **challenge shell**; you must wait for the page's self-refresh to settle (settling window 1.2s) |

## On-device acceptance (2026-09-21, real machine + headless Edge 153, port 9222)

First fetch on a cold profile (hidden browser with no UA override) → edge 403 block page (919 bytes), empty placeholder;
**A second fetch on the same profile succeeds through the whole chain**:

```
[Favicon] page https://chat.deepseek.com len=0                      ← .NET direct connection: 202 empty body
[CDP] WebSocket connected: ws://127.0.0.1:9222/...                  ← app reuses existing CDP connection
[Favicon] cdp ok https://chat.deepseek.com len=10072                ← browser fetches the real page
[Favicon] page ... via cdp len=9824 parsed=https://fe-static.deepseek.com/chat/icon-180.png
[Favicon] cand https://fe-static.deepseek.com/chat/icon-180.png len=7384 ext=.png
[Favicon] heal https://chat.deepseek.com -> ...favicons\https___chat_deepseek_com.png
```

The dumped file is verified to be a **true 180×180 PNG (7384 bytes)**. Two empirical inferences:

- **A first visit on a cold profile can only get the WAF challenge page** (the challenge continues to be solved in the tab, the token lands in the profile) → a retry after warm-up succeeds;
  the user's real browser profile is naturally warm → it succeeds on the first try. The throttled retry (10-minute TTL) happens to cover this warm-up path.
- When the hidden browser **does not override the UA**, it carries the `HeadlessChrome` marker, and some sites (CloudFront edge) return 403 directly,
  not even giving the challenge page; switching to a normal Chrome UA enters the challenge flow (measured comparison on the same profile).

## Impact

- Icons from anti-scraping sites (AWS WAF / CloudFront / TLS-fingerprint types) can be retrieved in the **user's real browser context**: the user's browser has already passed the gate (it has the token cookie), and the hidden browser can also solve the JS challenge on its own.
- Adds a soft dependency on "browser availability": when there is no browser, behavior is the same as before (empty placeholder).
- **SVG candidates go through rasterization fallback** (completed in issue #50): WPF cannot decode SVG directly, so previously `.svg` candidates were **actively skipped**; it is now changed to "collect → after all raster candidates are exhausted, rasterize to PNG via CDP", see the "Supplementary" section at the end.
- Each fallback uses one background tab navigation (reusing an existing tab, not creating a new window; only when there is no page does it open a background page and close it at the end).

## Alternatives considered and reasons for rejection

| Option | Reason for rejection |
|---|---|
| Direct .NET connection only (including finer UA/header spoofing) | The site blocks on the TLS/JA3 fingerprint; changing headers has no effect (measured curl 200 / .NET 403) |
| Introducing headless self-start | Conflicts with the existing "CDP self-start disabled (2026-06-09)" decision; and the install size / startup cost is high |
| In-page `fetch()` to get bytes | The target site has no CORS headers; cross-origin is blocked by the browser (same-origin policy), and binaries cannot be fetched |
| Introducing an SVG rendering library (SharpVectors etc.) | Size and maintenance cost outweigh the benefit; evaluate only if the later "SVG-only sites" requirement materializes |

## Supplementary (2026-10-02, issue #50): rasterization fallback for SVG-only icon sites

**Problem**: when a site declares only an SVG icon (`<link rel="icon" href="/favicon.svg">`, with no raster candidate),
both byte-fetching channels (direct and CDP) can only get the SVG itself, and WPF's `BitmapImage`/`IconBitmapDecoder` cannot decode SVG →
so beyond `GuessExt` it also has to be skipped on the consumer side → the icon is always empty.

**Decision**: following the "borrow a real browser context" route already chosen in this ADR, extend CDP from **byte fetching** to **rasterization**—
add `Services/CdpSvgRasterizer.cs` (internal static), which inside a browser tab performs
`fetch(location.href)` → `Blob` → `Image` → `canvas(64×64, contain centered)` → `toDataURL('image/png')`,
and returns the base64 to be decoded into PNG bytes. **No SVG rendering library is introduced** (following the rejection reasons in the table above).

- **Same-origin is a hard constraint**: canvas export requires that the image source not taint the canvas. The approach is to **first navigate the tab to the icon URL itself**,
  so that the in-page `fetch(location.href)` is same-origin; after navigating, poll `document.readyState === 'complete'` before evaluating,
  to avoid the fetch hitting the old document of a reused page.
- **`GuessExt` adds SVG recognition**: it is recognized only with a `.svg` suffix + content containing the `<svg` marker (anti-scraping/error pages often return HTML under a `.svg` suffix;
  judging by suffix alone would send HTML into rasterization as if it were SVG).
- **The consumer side changes from discarding to collecting**: the candidate loop in `FetchFaviconAsync` collects `.svg` candidates into `svgCandidates`,
  and after all raster candidates are exhausted it goes through the fallback uniformly; the failure semantics match those of raster candidates (return null, **do not write to cache**, keep the empty placeholder and retry by TTL).
- **Seam**: `FaviconService.CdpSvgRasterOverride` (an injectable fake rasterizer, same idea as `CdpFetchOverride`).

**Acceptance**: two test cases in `tests/SideDesk.Tests/FaviconServiceTests.cs` cover—when the stub service declares only an SVG icon,
the whole chain dumps a decodable PNG to disk; when rasterization fails, it keeps the empty placeholder and does not dump to disk.
