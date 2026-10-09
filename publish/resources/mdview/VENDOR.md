# mdview 随包前端资产

便签 Markdown 渲染页（`index.html` + `app.js` + `app.css`）依赖的三个第三方库。
**全部离线随包，不走 CDN**（渲染页 CSP 为 `default-src 'self'`，外部源会被拦）。

| 库 | 版本 | 许可证 | 本机来源 |
|---|---|---|---|
| Prism | 1.30.0 | MIT | `%LOCALAPPDATA%\Programs\Qoder\resources\app\node_modules\prismjs\` |
| KaTeX | 0.16.22 | MIT | `%LOCALAPPDATA%\Programs\Microsoft VS Code\resources\app\node_modules\katex\dist\` |
| mermaid | 11.12.0 | MIT | `%LOCALAPPDATA%\Programs\Qoder\resources\app\extensions\markdown-mermaid\dist\preview\index.js` |

## 取用与更新

```powershell
# 更新 mermaid：拷新 bundle 覆盖（无构建步骤，IIFE 直接可用）
copy "$env:LOCALAPPDATA\Programs\Qoder\resources\app\extensions\markdown-mermaid\dist\preview\index.js" `
     src\SideDesk\resources\mdview\vendor\mermaid\mermaid.js
```

`prism-langs.js` 是**按依赖顺序拼接**的 30 个语言包单文件，重取时必须保持顺序
（`markup-templating → php`、`javascript → typescript → jsx → tsx`、`diff → git`、
`clike → csharp/java/go/kotlin/ruby/scala` 等，顺序错了高亮静默失效）：

```
c cpp markup-templating php javascript typescript jsx tsx clike csharp java go
kotlin ruby scala json yaml sql python bash powershell ini http diff git
markdown lua docker rust swift
```

## 已知契约（mermaid bundle）

- **不暴露全局**：无法 `mermaid.initialize(...)`；主题由 `document.body.classList` 是否含
  `vscode-dark` 决定，配置读 `#markdown-mermaid` span 的 `data-dark-mode-theme` /
  `data-light-mode-theme` / `data-max-text-size`
- 扫描 `.mermaid` 元素渲染，源码优先取元素的 `data-mermaid-source` 属性
- 渲染后会把元素 class 改成 `mermaid-wrapper` 并插入 `.mermaid-control-bar` 控制条
  （含硬编码 "mermaid" 字样）→ 渲染页会移除该控制条
- 重渲染要在**内容重建后**触发（改 body class 或重发内容），不能只靠再次 querySelector
