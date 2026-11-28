# Sticky Note Markdown Rendering

> **English edition.** Source of truth: [markdown-preview.md](../markdown-preview.md) (Chinese). Translated 2026-10-07. The Chinese version is authoritative; this translation follows on a best-effort basis.

Sticky notes (`StickyNote.Content`) store Markdown source; opening the editor **renders by default**, and double-clicking the body switches back to source editing. The capability set aligns with the codex desktop version (GFM + formulas + mermaid diagrams), **native rendering as the primary path, pulling up WebView2 only when mermaid is needed**.

## Data flow (#349 native rendering architecture)

```
StickyNote.Content (plain text; the DB's content TEXT column is untouched)
  → MarkdownFlowRenderer.ToFlowDocument(md)   Markdig parse on the C# side → WPF FlowDocument
  → MarkdownPreviewControl.Render(md)          hosted by FlowDocumentScrollViewer
  ├─ body/lists/tables/code/quotes/images/links        pure WPF vector, zero WebView2
  ├─ formulas $…$ / $$…$$                              MathFlowRenderer (WpfMath) → FormulaControl
  └─ mermaid fence                                     Tag placeholder container → MermaidRenderEngine fills it asynchronously
```

Parsing lives in C# rather than the page side: a pure function can be asserted by unit tests (`tests/SideDesk.Tests/MarkdownFlowRendererTests.cs` pins down the structure), and body preview does not depend on the browser at all.

## Output contract (the control layer depends on it; changing it breaks things)

| Markdown | FlowDocument product | Consumer |
|---|---|---|
| ` ```mermaid ` | `BlockUIContainer`, `Tag="mermaid:<source>"` | `MarkdownPreviewControl` → MermaidRenderEngine |
| Other fences | `Paragraph` (Consolas monospace) | Displayed directly |
| `$…$` / `$$…$$` | `InlineUIContainer`/`BlockUIContainer` wrapping FormulaControl | WpfMath rendering |
| GFM tables / task lists / autolinks | WPF Table / ☑☐ Run / Hyperlink | Native |

## Render layer

- **Body** (headings/lists/tables/code/quotes/images/links): `MarkdownFlowRenderer` Markdig AST → FlowDocument, fully vector
- **Formulas** (LaTeX): `MathFlowRenderer` (WpfMath) → FormulaControl; on failure, degrade to monospace source
- **mermaid** (all types): `MermaidRenderEngine` lazily loads a hidden WebView2 to run mermaid.js → SVG → SharpVectors → DrawingImage
  - Only **notes containing a `mermaid` fence** pull up the engine; body preview has zero WebView2 cost
  - Cached by source SHA256 (the same diagram is rendered only once)
  - On failure/timeout, degrade to monospace source

## Bundled assets

`src/SideDesk/resources/mdview/` (bundled, declared as Content in the csproj):

- `mermaid-engine.html` — the mermaid rendering engine page (a hidden WebView2 navigates to it, occupying no visible area)
- `vendor/mermaid` (11.12.0 IIFE) — **the only bundled front-end library**
- Asset sources, versions, update steps, and the implicit contract with mermaid are all recorded together in `resources/mdview/VENDOR.md`

## Security contract

Native WPF rendering **executes no scripts and parses no HTML**:

1. Markdown semantics allow inline HTML → `MarkdownFlowRenderer` **degrades to monospace plain text** (does not parse/execute tags)
2. External images that fail to load asynchronously degrade to alt text; `sd-mdview.local` image URLs are reverse-resolved to local file paths (path-traversal protection)
3. The mermaid engine page's CSP is `default-src 'self'`, with no network access

### Sticky note images (#216)

- Pasted / dragged-in images are written to disk at `%LocalAppData%\SideDesk\note-images\<noteId>\<hash>.png`, and `![](https://sd-mdview.local/note-images/<noteId>/<hash>.png)` is inserted into the body
- `MarkdownFlowRenderer.ResolveNoteImagePath` reverse-resolves the virtual-host URL to a local path and loads it directly (not through WebView2)
- `sd-mdview.local` is resolved locally only. Missing files, empty note IDs, path traversal, or decode failures never fall through to external loading or insert an `Image` with `Source=null`
- Local-image failures show diagnosable fallback text. The placeholder retains the original URL so rich-text round trips restore the original Markdown image reference
- Clipboard screenshots often store zero in the unused Alpha byte of their DIB data; paste encodes them as opaque bitmaps. Legacy screenshots whose Alpha is entirely zero but whose RGB contains data are repaired on load, preventing transparent blanks
- Path-traversal protection: the resolved absolute path must remain within the corresponding image root
- Paste and drop reject empty note IDs, preventing invalid `note-images//...` references
- Orphaned images are reclaimed when a note is deleted

## Interactions

| Action | Result |
|---|---|
| Open a note with content | Goes straight to render mode |
| Open a new / empty note | Edit mode |
| Double-click the body / title-bar button | Toggle between Edit ⇄ Preview |
| `Ctrl+S` | Save, stay in the current mode |
| `Ctrl+Enter` | Save + return to preview |
| `ESC` | Preview → Edit → Close |
| External link in preview | Opened by the system browser |
| Formula/mermaid render failure | Degrade to monospace source (leaves no blank canvas) |

## Tests

- Unit tests: `MarkdownFlowRendererTests` (structure pinned down), `MathFlowRendererTests` (degradation contract)
- Integration test: `StickyNotePreviewE2ETests` (opens a window and renders on the real path)
