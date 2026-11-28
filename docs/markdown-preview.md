# 便签 Markdown 渲染

便签（`StickyNote.Content`）存的是 Markdown 源码，编辑器打开时**默认渲染**、双击正文切回源码编辑。
能力集对齐 codex 桌面版（GFM + 公式 + mermaid 流程图），**原生渲染为主，mermaid 仅在需要时拉起 WebView2**。

## 数据流（#349 原生渲染架构）

```
StickyNote.Content（纯文本，DB 的 content TEXT 列不动）
  → MarkdownFlowRenderer.ToFlowDocument(md)   C# 侧 Markdig 解析 → WPF FlowDocument
  → MarkdownPreviewControl.Render(md)          FlowDocumentScrollViewer 承载
  ├─ 正文/列表/表格/代码/引用/图片/链接        纯 WPF 矢量，零 WebView2
  ├─ 公式 $…$ / $$…$$                          MathFlowRenderer（WpfMath）→ FormulaControl
  └─ mermaid 围栏                              Tag 占位容器 → MermaidRenderEngine 异步填图
```

解析放在 C# 而不是页面侧：纯函数可被单测断言（`tests/SideDesk.Tests/MarkdownFlowRendererTests.cs` 钉死结构），
且正文预览完全不依赖浏览器。

## 输出契约（控制层依赖，改动即破坏）

| Markdown | FlowDocument 产物 | 消费方 |
|---|---|---|
| ` ```mermaid ` | `BlockUIContainer`，`Tag="mermaid:<源码>"` | `MarkdownPreviewControl` → MermaidRenderEngine |
| 其他围栏 | `Paragraph`（Consolas 等宽） | 直接显示 |
| `$…$` / `$$…$$` | `InlineUIContainer`/`BlockUIContainer` 包 FormulaControl | WpfMath 渲染 |
| GFM 表格 / 任务列表 / 自动链接 | WPF Table / ☑☐ Run / Hyperlink | 原生 |

## 渲染层

- **正文**（标题/列表/表格/代码/引用/图片/链接）：`MarkdownFlowRenderer` Markdig AST → FlowDocument 全矢量
- **公式**（LaTeX）：`MathFlowRenderer`（WpfMath）→ FormulaControl；失败降级等宽源码
- **mermaid**（全类型）：`MermaidRenderEngine` 懒加载隐藏 WebView2 跑 mermaid.js → SVG → SharpVectors → DrawingImage
  - **仅含 `mermaid` 围栏的便签**才拉起引擎；正文预览零 WebView2 成本
  - 按源码 SHA256 缓存（同图只渲一次）
  - 失败/超时降级等宽源码

## 随包资产

`src/SideDesk/resources/mdview/`（随包，csproj 的 Content 声明）：

- `mermaid-engine.html`——mermaid 渲染引擎页（隐藏 WebView2 导航，不占可视区）
- `vendor/mermaid`（11.12.0 IIFE）——**唯一随包前端库**
- 资产来源、版本、更新步骤与 mermaid 的隐式契约统一记在 `resources/mdview/VENDOR.md`

## 安全契约

原生 WPF 渲染**不执行脚本、不解析 HTML**：

1. Markdown 语义允许内联 HTML → `MarkdownFlowRenderer` **降级为等宽纯文本**（不解析/不执行标签）
2. 外链图片异步加载失败降级 alt 文本；`sd-mdview.local` 图片 URL 反解本地文件路径（路径越界防护）
3. mermaid 引擎页 CSP 为 `default-src 'self'`，不联网

### 便签图片（#216）

- 粘贴 / 拖入的图片落盘到 `%LocalAppData%\SideDesk\note-images\<noteId>\<hash>.png`，正文插入
  `![](https://sd-mdview.local/note-images/<noteId>/<hash>.png)`
- `MarkdownFlowRenderer.ResolveNoteImagePath` 把虚拟主机 URL 反解为本地路径直接加载（不经 WebView2）
- `sd-mdview.local` 只走本地解析，文件缺失、noteId 为空、路径越界或解码失败时绝不误走外链，也不插入 `Source=null` 的空白 Image
- 本地图片失败时显示可诊断的降级文本；占位容器保留原 URL，富文本回写仍还原原 Markdown 图片引用
- 剪贴板截图的 DIB 常把未使用的 Alpha 字节置 0；粘贴时按不透明位图编码。旧版本已落盘的“Alpha 全 0 但 RGB 有内容”截图在载入时自动恢复，避免透明空白
- 路径越界防护：解析后的绝对路径必须落在对应图片根目录内
- 粘贴 / 拖入前拒绝空 noteId，避免生成 `note-images//...` 的非法引用
- 便签删除时回收孤儿图片

## 交互

| 动作 | 结果 |
|---|---|
| 打开有内容的便签 | 直接进渲染态 |
| 打开新便签 / 空便签 | 编辑态 |
| 双击正文 / 标题栏按钮 | 编辑 ⇄ 预览切换 |
| `Ctrl+S` | 保存，留在当前态 |
| `Ctrl+Enter` | 保存 + 回预览 |
| `ESC` | 预览态 → 编辑态 → 关闭 |
| 预览里的外链 | 交系统浏览器打开 |
| 公式/mermaid 渲染失败 | 降级等宽源码（不留白板） |

## 测试

- 单测：`MarkdownFlowRendererTests`（结构钉死）、`MathFlowRendererTests`（降级契约）
- 集成测试：`StickyNotePreviewE2ETests`（真实路径开窗渲染）
