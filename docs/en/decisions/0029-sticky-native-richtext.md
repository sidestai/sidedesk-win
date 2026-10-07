# ADR-0029: Sticky-note rendering de-WebView — WPF-native WYSIWYG, storage stays Markdown

> **English edition.** Source of truth: [0029-sticky-native-richtext.md](../../decisions/0029-sticky-native-richtext.md) (Chinese). Translated 2026-10-07. The Chinese version is authoritative; this translation follows on a best-effort basis.

- **Status**: Partially shipped. This cycle (#356) wires up the yellow desktop sticky note `StickyDesktopService` — `RichNoteEditor` (native WYSIWYG editing surface) + `MarkdownFlowRenderer` (Markdown→FlowDocument, since #349) + `FlowDocumentMarkdownWriter` (FlowDocument→Markdown write-back) + `DetailsBlock` (`<details>` collapsible block) + top-bar pin/toolbar (bold/image/collapse)/in-window search. The nativization of the dark editor `StickyNotePanel` and the removal of its WebView preview path (§2.5) are a **follow-up item, not executed this cycle**, and `StickyNotePanel.Preview.cs`/`ImagePaste.cs` remain for now.
- **Date**: 2026-10-06
- **Related**: ADR-0011 (UI componentization, giant classes only shrink), `docs/markdown-preview.md` (the division of labor of the two rendering paths)

## 1. Background

The sticky note's editing surface was previously "a `TextBox` hand-writing Markdown source + a `WebView2` preview" (`MarkdownPreviewHost` + `resources/mdview`, about 8.9MB of bundled assets, mermaid taking 8.1MB). The costs of this path:

- **Slow cold start**: the preview spins up a browser rendering process; the cold path measured 2.8s (navigation to page-ready 2000–2050ms, occasionally WebView2 init 5204ms), which forced the introduction of a whole "window/host reuse + off-screen warm-up" mechanism to amortize it (`WarmupAsync`).
- **Flicker and blank windows**: in a layered window, `WebView2CompositionControl`'s initialization timing is sensitive, and several pitfalls were hit ("first frame shows source", "neither surface is visible") (issue #87 / #298), patched with placeholders and "wait for ready before switching views".
- **Complex exit finalization**: the `WebView2` runtime holds the event loop at process exit, so the visual tree must be walked to `Dispose` each one.

But the sticky note's real need is "quickly jot down something with images and bold text", and it does not require the heavy rendering of mermaid / KaTeX / code highlighting.

## 2. Decisions

### 2.1 The sticky note switches to a WPF-native `RichTextBox`/`FlowDocument` WYSIWYG

The editing surface is `RichNoteEditor` (`src/SideDesk/Controls/RichNoteEditor.cs`): one `RichTextBox` + an optional minimal toolbar, shared by the yellow desktop sticky note and the dark editor. Local instant rendering, zero WebView2, no preview state (what you edit is what you see).

### 2.2 Storage is still Markdown (`StickyNote.Content` and the DB schema untouched)

A pair of converters bridge the editing surface and storage:

- Load: `MarkdownFlowRenderer.ToFlowDocument(markdown)` (internally builds its own Markdig `Pipeline`) maps into a `FlowDocument`.
- Write-back: `FlowDocumentMarkdownWriter.Write(doc)` (`internal`, following the `UiTokens` precedent of not entering the registry) converges the `FlowDocument` back into a Markdown subset.

Block-level structure (heading level / fence language / quote / horizontal rule / list orderedness) hangs on `Block.Tag` (`FlowBlockMeta`) for write-back restoration, collapsible blocks hang on `Section.Tag` (`DetailsState`); images are resolved by `NoteImageService` back into physical `note-images` files to build a `BitmapImage`, carried by an `InlineUIContainer`, with the canonical url hung on the container's `Tag`.

### 2.3 Supported subset and degradation

- **Subset** (rendering + write-back): headings h1–h6, paragraphs, bold/italic/strikethrough, inline code, links, images, unordered/ordered/task lists (nestable), quotes, horizontal rules, fenced code blocks (monospace, uncolored), GFM tables, collapsible blocks (`<details>/<summary>`, first-line triangle ▶/▼ toggles expand/collapse, #356).
- **Degradation** (sticky notes give up JS-library capabilities): `mermaid` → displayed as a monospace code block showing the source; `$…$`/`$$…$$` → verbatim TeX text; colored emoji → WPF monochrome; out-of-subset attributes (color/font size/inline HTML) → normalized and discarded on write-back.

### 2.4 The note (`DeskNotePanel`) is untouched, still on WebView

The note keeps `MarkdownPreviewHost` + `resources/mdview` at full capability (mermaid/KaTeX/Prism). `MarkdownPreviewHost`, `MarkdownService.ToHtml`, CSP injection, and virtual-host image feeding **are all kept**, serving only the note.

### 2.5 What will be deleted when `StickyNotePanel` is nativized (follow-up item, not executed this cycle #356)

When the dark editor `StickyNotePanel` also migrates to `RichNoteEditor`, delete together: `StickyNotePanel.Preview.cs` (entering/leaving preview state + loading placeholder), `StickyNotePanel.ImagePaste.cs` (`TextBox`-based paste, capability migrated into `RichNoteEditor`), `WarmupAsync` (WebView warm-up loses meaning), `_previewHost`/`_modeButton`/`DisposePreview` and related state flags. **This cycle these files and state flags remain**; `App.DisposeWebView2InVisualTree` is kept (the note still creates `WebView2CompositionControl`).

## 3. Rejected options

| Option | Judgment |
|---|---|
| **Change storage to RTF / FlowDocument-XAML** | ❌ requires migrating all existing sticky notes; `StickyNote.Preview` would show RTF/XAML garbage; images would need inline base64 or custom handling; forks from the note's storage; `MarkdownService` and its unit tests would fail for sticky notes. Risk far outweighs the benefit. |
| **Keep Markdown source editing + only swap the preview to native** | ❌ still two states "edit/preview", the flicker and switch-timing pitfalls remain, and it does not gain the intuitive benefit of WYSIWYG. |
| **Keep the sticky note on WebView too, only optimize warm-up** | ❌ treats the symptom: the 8.9MB assets, the browser process, the exit finalization, and the layered-window timing pitfalls are none removed, while the sticky note does not need heavy rendering. |
| **Adopt (this document): native WYSIWYG + still store Markdown** | ✅ DB/`Preview`/image reclamation/quoted URL all untouched, zero migration of existing data, consistent with the note's storage convention, and the content remains portable Markdown. |

## 4. Consequences

**Benefits**
- The sticky note renders on open, with no browser process, no warm-up, no "blank window/flicker" timing pitfalls; exit finalization no longer involves the sticky note.
- Zero storage migration: existing sticky notes and image references work as-is; `Preview`, `DeleteNoteImages` reclamation, and virtual-host URLs are all untouched.
- The editing surface and the note are both based on Markdig but go their separate ways: `MarkdownFlowRenderer` builds its own `Pipeline` to render a `FlowDocument` (sticky note), while `MarkdownService.ToHtml` renders the note's HTML (`ToHtml` unchanged, the note is unaffected).

**Costs and boundaries**
1. **After WYSIWYG you cannot directly hand-write Markdown source**: the habit of hand-writing markdown goes away (the inherent cost of "fully WYSIWYG").
2. **Round-trip is not 100% lossless**: stable within the limited subset; out-of-subset formatting (color, complex nesting, inline HTML) is normalized and discarded on write-back. Existing sticky notes containing inline HTML are rendered degraded as plain text.
3. **mermaid/KaTeX/colored code highlighting are lost in sticky notes**: existing sticky notes containing these are degraded to source text (the note still fully supports them).
4. **Monochrome emoji**: emoji inside the editor are no longer colored (the sidebar list still uses `Emoji.Wpf.TextBlock` to keep them colored).
5. **External rich-text paste degrades to plain text**: foreign colors/fonts/font sizes are kept out of the subset; please apply bold/italic with `Ctrl+B/I`.

## 5. Testing

- `MarkdownFlowRendererTests` (STA, structural assertions: bold → `Run.FontWeight=Bold`, image → `InlineUIContainer(Image)`, heading level into `Tag`, mermaid/math degradation shape).
- `FlowDocumentMarkdownWriterTests` (STA, subset round-trip: markdown → FlowDocument → markdown ≈ original; overflowing attributes are normalized).
- `RichNoteEditorTests` (STA, `Load`/`GetMarkdown` round-trip, `IsEmpty`, `PlainText`, image reference preservation).
- `MarkdownServiceTests` is kept (the note still uses `ToHtml`). The original `StickyNotePreviewE2ETests` (assertions based on the WebView preview and loading placeholder) was removed together with the sticky-note preview path.
