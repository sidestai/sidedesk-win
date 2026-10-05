# 便签 Markdown 渲染

便签（`StickyNote.Content`）存的是 Markdown 源码，编辑器打开时**默认渲染**、双击正文切回源码编辑。
能力集对齐 codex 桌面版（GFM + 代码高亮 + mermaid 流程图 + KaTeX 公式），**全离线随包，不走 CDN**。

## 数据流

```
StickyNote.Content（纯文本，DB 的 content TEXT 列不动）
  → MarkdownService.ToHtml()            C# 侧 Markdig 解析（Services/MarkdownService.cs）
  → MarkdownPreviewHost.Render(html)    推给渲染页（Controls/MarkdownPreviewHost.cs）
  → resources/mdview/app.js             填 HTML + 按需加载三个库
  → KaTeX / Prism / mermaid             画出来
```

解析放在 C# 而不是页面侧的原因：本机没有可随包分发的 JS 解析器构建；且 C# 纯函数可被单测断言
（`tests/SideDesk.Tests/MarkdownServiceTests.cs` 钉死了输出形状），前端只负责"画"。

## 输出契约（前端依赖，改动即破坏）

| Markdown | HTML 产物 | 消费方 |
|---|---|---|
| ` ```mermaid ` | `<div class="mermaid" data-mermaid-source="转义源码">` | mermaid bundle（优先读 data 属性） |
| 其他围栏 | `<pre><code class="language-x">`（Markdig 默认） | Prism |
| `$…$` / `$$…$$` | `<span class="katex-src" data-tex="…">` / `<div class="katex-src katex-block" …>` | app.js → KaTeX |
| GFM 表格 / 任务列表 / 自动链接 | Markdig 默认 | 页面 CSS |

## 分区折叠（#155）

长便签（清单、会议记录）要能把次要段落收起来只看重点。折叠**只做在 DOM 层**：

```
root.innerHTML = html            // ① Markdig 产物原样落地，一行字符串都不改
  → setupSections(root)          // ② 遍历顶层子节点，按 h1~h6 打标记
  → 点击标题 → applyFold(sec)     // ③ 切 class，显隐由 CSS 的 .sd-folded 管
```

- 标题 → `class="sd-sec-head" data-sd-sec="<序号>"`，并在最前面插一个 `.sd-sec-toggle` 箭头
- 属于某节的节点 → `data-sd-sec-body="<序号> <父节序号>…"`（**空格分隔的多值**，子节内容随父节一起收起，
  查询用 `[data-sd-sec-body~="N"]`）
- 折叠态记在 `state.collapsed`（按节序号），**只活在页面里**——换便签（`clear`）即清空，符合"仅会话内记忆"

**为什么不在 C# 侧改 HTML 字符串**：正文允许内联 HTML（见下方安全契约），用正则往里插 `<section>` 必踩雷；
且 `MarkdownService` 的输出有单测钉着形状（本文档「输出契约」表），改它会连带破坏前端契约。

## 渲染页与随包资产

`src/SideDesk/resources/mdview/`（随包，csproj 的 Content 声明）：

- `index.html` / `app.css` / `app.js`——**零内联脚本**，颜色一律走 CSS 变量 `--sd-*`（宿主按当前主题下发）
- `vendor/prism`（Prism 1.30.0 + 30 个语言包拼成的 `prism-langs.js`）、
  `vendor/katex`（0.16.22 UMD）、`vendor/mermaid`（11.12.0 IIFE）
- 资产来源、版本、更新步骤与 mermaid 的隐式契约（不暴露全局、主题靠 body class、渲染后改 class 名）
  统一记在 `resources/mdview/VENDOR.md`——**换版本前先读它**

体积约 8.9MB（mermaid 占 8.1MB）。`app.js` 按需加载：没有公式/代码/流程图的便签一分钱不花，
这也是"打开即渲染"在常见便签上不慢的原因。

## 安全契约（两处合起来才完整）

1. Markdown 语义允许内联 HTML，所以 `MarkdownService` **不转义正文 HTML**（与 GitHub / VS Code 预览同姿态）——
   单测 `正文HTML标签_原样放行_安全性交由渲染页CSP兜底` 明确钉住这一点
2. 安全性由 `MarkdownPreviewHost.Csp` 兜底：`script-src 'self'`（**不含 `'unsafe-inline'`**）
   → 正文里透传的内联 `<script>` 与 `onerror=` 都不执行；`frame-src 'none'`、`connect-src 'none'`（页面不联网）；
   `style-src` 留 `'unsafe-inline'` 是因为 mermaid 会往 SVG 注入 `<style>`

CSP 由宿主经 `WebResourceRequested` 注入响应头（不信页面自带 meta，与 `HtmlPluginHost` 同策略）。

### 便签图片（#216）：走同虚拟主机，不开 CSP 洞
- 粘贴 / 拖入的图片落盘到 `%LocalAppData%\SideDesk\note-images\<noteId>\<hash>.png`，正文插入
  `![](https://sd-mdview.local/note-images/<noteId>/<hash>.png)`；`MarkdownPreviewHost.OnWebResourceRequested`
  对 `/note-images/*` 走独立物理根目录喂图。
- 虚拟主机仍是 `sd-mdview.local`，CSP 的 `img-src 'self'` **已放行同主机图片**，无需放宽 `img-src`
  （更不该加 `data:` 以外的外源）——这是"正文允许内联 HTML 但不开 XSS 洞"的关键：图片是同源静态文件，
  正文里的 `<img onerror=>` 仍被 `script-src 'self'`（无 `'unsafe-inline'`）拦死。
- 路径越界防护沿用渲染页同款：解析后的绝对路径必须落在 `note-images` 根目录内，否则 404。
- 便签删除（`StickyNoteManager.Delete`）调用 `StickyNoteImageService.DeleteNoteImages` 回收该便签全部图片，避免孤儿文件。

## 宿主要点（踩过的坑，别重犯）

- **必须用 `WebView2CompositionControl`（视觉宿主）**：便签窗是 `AllowsTransparency=true` 的分层窗口，
  普通 `WebView2` 是子 HWND，在分层窗口里渲染不出来
- **初始化前必须让它走一次布局**（`Visibility=Visible + Opacity=0 + UpdateLayout()`）：
  `Collapsed` 的元素不参与布局 → 模板里的合成面 `PART_image` 不存在 → `EnsureCoreWebView2Async`
  **永不返回**。实机症状是"便签打开一片空白、编辑框又被藏了、无法输入"（2026-09-22 踩到）
- **不要自造 `ControlTemplate`**：SDK 自带默认模板（编译进程序集的 BAML，含 `PART_image`/`PART_imageTP`），
  自造会覆盖它并触发上一条
- **颜色要转 CSS 序**：WPF 是 `#AARRGGBB`，CSS 是 `#RRGGBB(AA)`。照搬 8 位串会被浏览器当成
  "红 255 / 绿 30 / 蓝 30 / 透明 12%"，实机症状是"预览底色变暗红"（见 `MarkdownPreviewHost.CssHex`，有单测钉住）
- `App.DisposeWebView2InVisualTree` 要同时认 `WebView2` 与 `WebView2CompositionControl`，
  且便签窗 `Closed` 时主动释放——窗口一关就退出 `Application.Windows`，退出时的兜底就够不着了（漏了会进程卡死）
- **先等就绪再切视图**：`ShowPreview` 必须 `await EnsureReadyAsync()` 成功后才藏编辑框——
  先藏再初始化，一旦初始化出问题用户就停在一片空白且无法输入的死状态
- 双超时兜底：控件初始化 15s、页面 ready 8s，任一超时都降级为纯编辑器，不留白板

## 交互

| 动作 | 结果 |
|---|---|
| 打开有内容的便签 | 直接进渲染态 |
| 打开新便签 / 空便签 | 编辑态（新便签切渲染会让它入不了库——`SaveIfChanged` 会复位 `_isNewNote`） |
| 双击正文 / 标题栏按钮 | 编辑 ⇄ 预览切换 |
| `Ctrl+S` | 保存，留在当前态 |
| `Ctrl+Enter` | 保存 + 回预览 |
| `ESC` | 预览态 → 编辑态 → 关闭（两段都先落库；编辑态一把关的习惯要多按一次） |
| 点击标题（预览态） | 收起 / 展开该节（含子节），同级节互不影响（#155） |
| 预览里的外链 | 交系统浏览器打开（页面自身不导航） |
| WebView2 不可用 | 降级为纯编辑器，切换按钮隐藏 |

## 测试

- 单测：`MarkdownServiceTests`（20 条，纯函数，覆盖围栏/表格/公式/代码块保护/转义）
- 渲染页 e2e（无 WPF 宿主时）：headless Edge + `chrome.webview` 桩喂真实 `MarkdownService` 输出，
  断言 `.katex` / `pre code .token` / `.mermaid-wrapper svg` 都出现——本机用过一次，脚本未入库
