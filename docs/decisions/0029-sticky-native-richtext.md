# ADR-0029：便签渲染去 WebView——WPF 原生所见即所得，存储仍为 Markdown

- **状态**：部分落地。本期（#356）接入黄色桌面便签 `StickyDesktopService`——`RichNoteEditor`（原生 WYSIWYG 编辑面）
  + `MarkdownFlowRenderer`（Markdown→FlowDocument，#349 起）+ `FlowDocumentMarkdownWriter`（FlowDocument→Markdown 回写）
  + `DetailsBlock`（`<details>` 折叠块）+ 顶栏图钉/工具条（粗体/图片/折叠）/窗内搜索。深色编辑器 `StickyNotePanel`
  的原生化与其 WebView 预览路径删除（§2.5）为**后续项，本期未执行**，`StickyNotePanel.Preview.cs`/`ImagePaste.cs` 暂留。
- **日期**：2026-10-06
- **关联**：ADR-0011（UI 组件化、巨类只减不增）、`docs/markdown-preview.md`（两条渲染路径的分工）

## 1. 背景

便签原先的编辑面是「`TextBox` 手写 Markdown 源码 + `WebView2` 预览」（`MarkdownPreviewHost` +
`resources/mdview`，约 8.9MB 随包资产，mermaid 占 8.1MB）。这条路径的代价：

- **冷启动慢**：预览要拉浏览器渲染进程，实测冷路径 2.8s（导航到页面就绪 2000–2050ms，偶发 WebView2 初始化 5204ms），
  不得不引入「窗口/宿主复用 + 离屏预热」一整套机制来摊薄（`WarmupAsync`）。
- **闪烁与空白窗**：分层窗口里 `WebView2CompositionControl` 的初始化时序敏感，踩过「首帧露源码」「两个面都不可见」
  等多个坑（issue #87 / #298），要靠占位与「先等就绪再切视图」兜。
- **退出兜底复杂**：`WebView2` 运行时会在进程退出时吊住事件循环，必须遍历可视树逐个 `Dispose`。

而便签的真实诉求是「快速记一段带图带粗体的东西」，并不需要 mermaid / KaTeX / 代码高亮这些重型渲染。

## 2. 决定

### 2.1 便签改 WPF 原生 `RichTextBox`/`FlowDocument` 所见即所得（WYSIWYG）

编辑面是 `RichNoteEditor`（`src/SideDesk/Controls/RichNoteEditor.cs`）：一张 `RichTextBox` + 可选最小工具条，
黄色桌面便签与深色编辑器共用。本地即时渲染、零 WebView2、无预览态（所编即所见）。

### 2.2 存储仍是 Markdown（`StickyNote.Content` 与 DB schema 一字不动）

编辑面与存储之间用一对转换器桥接：

- 载入：`MarkdownFlowRenderer.ToFlowDocument(markdown)`（内部自建 Markdig `Pipeline` 解析）映射成 `FlowDocument`。
- 回写：`FlowDocumentMarkdownWriter.Write(doc)`（`internal`，沿 `UiTokens` 先例不进 registry）把 `FlowDocument` 收敛回 Markdown 子集。

块级结构（标题级别 / 围栏语言 / 引用 / 分割线 / 列表有序性）挂在 `Block.Tag`（`FlowBlockMeta`）供回写还原，折叠块挂在
`Section.Tag`（`DetailsState`）；图片经 `NoteImageService` 解析回 `note-images` 物理文件建 `BitmapImage`，用
`InlineUIContainer` 承载、canonical url 挂在容器 `Tag`。

### 2.3 支持子集与降级

- **子集**（渲染 + 回写）：标题 h1–h6、段落、粗体/斜体/删除线、行内代码、链接、图片、
  无序/有序/任务列表（可嵌套）、引用、分割线、围栏代码块（等宽、无着色）、GFM 表格、
  折叠块（`<details>/<summary>`，首行三角 ▶/▼ 点击展开收起，#356）。
- **降级**（便签放弃 JS 库能力）：`mermaid` → 等宽代码块显示源码；`$…$`/`$$…$$` → 原样 TeX 文本；
  彩色 emoji → WPF 单色；子集外属性（颜色/字号/内联 HTML）→ 回写归一化丢弃。

### 2.4 记事（`DeskNotePanel`）不动，仍走 WebView

记事保留 `MarkdownPreviewHost` + `resources/mdview` 全能力（mermaid/KaTeX/Prism）。
`MarkdownPreviewHost`、`MarkdownService.ToHtml`、CSP 注入、虚拟主机喂图**全部保留**，只服务记事。

### 2.5 `StickyNotePanel` 原生化时将删除的东西（后续项，本期 #356 未执行）

待深色编辑器 `StickyNotePanel` 也迁到 `RichNoteEditor` 时，一并删除：`StickyNotePanel.Preview.cs`（进出预览态 +
加载占位）、`StickyNotePanel.ImagePaste.cs`（基于 `TextBox` 的粘贴，能力迁进 `RichNoteEditor`）、`WarmupAsync`
（WebView 预热失去意义）、`_previewHost`/`_modeButton`/`DisposePreview` 及相关状态位。**本期这些文件与状态位暂留**；
`App.DisposeWebView2InVisualTree` 保留（记事仍建 `WebView2CompositionControl`）。

## 3. 被否方案

| 方案 | 判断 |
|---|---|
| **改存 RTF / FlowDocument-XAML** | ❌ 需迁移全部存量便签；`StickyNote.Preview` 会显示 RTF/XAML 乱码；图片要内联 base64 或自定义处理；与记事存储分叉；`MarkdownService` 及其单测对便签失效。风险远大于收益。 |
| **保留 Markdown 源码编辑 + 仅把预览换原生** | ❌ 仍是「编辑/预览」两态，闪烁与切换时序的坑还在，且没拿到 WYSIWYG 的直观收益。 |
| **便签也继续用 WebView，只优化预热** | ❌ 治标：8.9MB 资产、浏览器进程、退出兜底、分层窗口时序坑一个都没消除，而便签并不需要重型渲染。 |
| **采用（本文）：原生 WYSIWYG + 仍存 Markdown** | ✅ DB/`Preview`/图片回收/引用 URL 全不动，存量零迁移，与记事存储口径一致，内容仍是可移植 Markdown。 |

## 4. 后果

**利好**
- 便签打开即渲染，无浏览器进程、无预热、无「空白窗/闪烁」时序坑；退出兜底不再涉及便签。
- 存储零迁移，存量便签与图片引用原样可用；`Preview`、`DeleteNoteImages` 回收、虚拟主机 URL 全不动。
- 编辑面与记事都基于 Markdig 但各走各路：`MarkdownFlowRenderer` 自建 `Pipeline` 渲染 `FlowDocument`（便签），
  `MarkdownService.ToHtml` 渲染记事 HTML（`ToHtml` 不变，记事不受影响）。

**代价与边界**
1. **WYSIWYG 后不能直接手写 Markdown 源码**：习惯手写 markdown 的用法消失（「全所见即所得」的固有代价）。
2. **往返非 100% 无损**：限定子集内稳定；子集外格式（颜色、复杂嵌套、内联 HTML）回写时被归一化丢弃。
   存量含内联 HTML 的便签按纯文本降级渲染。
3. **mermaid/KaTeX/代码彩色高亮在便签失效**：存量含这些的便签降级为源码文本（记事仍完整支持）。
4. **emoji 单色**：编辑器内 emoji 不再彩色（侧栏列表仍用 `Emoji.Wpf.TextBlock` 保彩色）。
5. **外部富文本粘贴降级为纯文本**：把外来的颜色/字体/字号挡在子集外，粗斜体请用 `Ctrl+B/I` 施加。

## 5. 测试

- `MarkdownFlowRendererTests`（STA，结构断言：粗体 → `Run.FontWeight=Bold`、图片 → `InlineUIContainer(Image)`、
  标题级别入 `Tag`、mermaid/数学降级形状）。
- `FlowDocumentMarkdownWriterTests`（STA，子集往返：markdown → FlowDocument → markdown ≈ 原文；溢出属性被归一化）。
- `RichNoteEditorTests`（STA，`Load`/`GetMarkdown` 往返、`IsEmpty`、`PlainText`、图片引用保留）。
- `MarkdownServiceTests` 保留（记事仍用 `ToHtml`）。原 `StickyNotePreviewE2ETests`（断言基于 WebView 预览与加载占位）
  随便签预览路径一并移除。
