/* 便签 Markdown 渲染页胶水（#87）
 *
 * 职责：收宿主的 {v:1,type:"render",html,theme,font} → 填 HTML → 按需加载三个库渲染 → 回报统计。
 * 设计要点：
 *  - **按需加载**：没公式/代码/流程图的便签不会下载对应库（mermaid bundle 8.4MB，绝大多数便签用不上）
 *  - **只在切换态时渲染一次**：不做输入即渲染，所以没有闪烁问题
 *  - **零硬编码文案**：页面不出现任何提示语（出现即是漏了 i18n），错误只回报给宿主去记日志
 *  - mermaid bundle 不暴露全局，主题靠 body 的 vscode-dark 类 + #markdown-mermaid 的 data-* 配置
 */
(function () {
  'use strict';

  var state = {
    html: '',          // 最近一次下发的 HTML（主题变化时本地重跑，省一次往返）
    theme: null,
    stats: {}
  };

  var loaders = {};    // 库名 → Promise（每类只加载一次）

  function post(msg) {
    try {
      if (window.chrome && chrome.webview) chrome.webview.postMessage(msg);
    } catch (e) { /* 宿主已销毁：静默 */ }
  }

  function log(stage, message) { post({ v: 1, type: 'error', stage: stage, message: String(message) }); }

  function tick(ms) { return new Promise(function (r) { setTimeout(r, ms); }); }

  /** 注入同源脚本（CSP script-src 'self' 放行；外部源一律不可用，这也是"资源必须随包"的原因） */
  function loadScript(src) {
    if (loaders[src]) return loaders[src];
    loaders[src] = new Promise(function (resolve, reject) {
      var el = document.createElement('script');
      el.src = src;
      el.onload = function () { resolve(true); };
      el.onerror = function () { reject(new Error('load failed: ' + src)); };
      document.head.appendChild(el);
    });
    return loaders[src];
  }

  function setVars(theme, font) {
    if (theme && theme.vars) {
      for (var k in theme.vars) {
        if (Object.prototype.hasOwnProperty.call(theme.vars, k)) {
          document.documentElement.style.setProperty(k, theme.vars[k]);
        }
      }
    }
    if (font) {
      if (font.family) document.documentElement.style.setProperty('--sd-font', font.family);
      if (font.size) document.documentElement.style.setProperty('--sd-font-size', font.size + 'px');
    }
    // mermaid 的明暗开关：它读 body 的 class（顺带触发它内部的 MutationObserver 重渲染）
    document.body.classList.toggle('vscode-dark', !!(theme && theme.isDark));
  }

  // ---------- 三类内容的渲染（各自按需加载） ----------

  function renderMath(root) {
    var nodes = root.querySelectorAll('.katex-src');
    if (!nodes.length) return Promise.resolve(0);
    ensureKatexCss();
    return loadScript('vendor/katex/katex.min.js').then(function () {
      var n = 0;
      for (var i = 0; i < nodes.length; i++) {
        var el = nodes[i];
        try {
          katex.render(el.getAttribute('data-tex') || '', el, {
            displayMode: el.classList.contains('katex-block'),
            throwOnError: false,          // 写错的公式退化成红色原文，不炸整页
            output: 'htmlAndMathml'       // 保可访问性与复制保真
          });
          n++;
        } catch (e) { log('katex', e.message); }
      }
      return n;
    }).catch(function (e) { log('katex-load', e.message); return 0; });
  }

  function renderHighlight(root) {
    var nodes = root.querySelectorAll('pre code[class*="language-"]');
    if (!nodes.length) return Promise.resolve(0);
    return loadScript('vendor/prism/prism.js')
      .then(function () { return loadScript('vendor/prism/prism-langs.js'); })
      .then(function () {
        for (var i = 0; i < nodes.length; i++) {
          try { Prism.highlightElement(nodes[i]); } catch (e) { log('prism', e.message); }
        }
        // token 配色跟随明暗：两个主题 CSS 常驻、用 disabled 切换
        var dark = document.body.classList.contains('vscode-dark');
        var l = document.getElementById('prism-light'), d = document.getElementById('prism-dark');
        if (l && d) { l.disabled = dark; d.disabled = !dark; }
        return nodes.length;
      })
      .catch(function (e) { log('prism-load', e.message); return 0; });
  }

  /** KaTeX 样式表：**必须挂**——公式排版大部分靠内联样式能"看起来对"，
   *  但 `.katex-mathml`（可访问性用的 MathML 副本）的隐藏规则只在 CSS 里，
   *  漏挂表现为公式重复显示两遍（HTML 版 + 浏览器原生 MathML 版）。 */
  function ensureKatexCss() {
    if (document.getElementById('katex-css')) return;
    var link = document.createElement('link');
    link.rel = 'stylesheet';
    link.id = 'katex-css';
    link.href = 'vendor/katex/katex.min.css';
    document.head.appendChild(link);
  }

  function ensurePrismThemes() {
    if (document.getElementById('prism-light')) return;
    [['prism-light', 'vendor/prism/prism-light.css'], ['prism-dark', 'vendor/prism/prism-dark.css']]
      .forEach(function (p) {
        var link = document.createElement('link');
        link.rel = 'stylesheet';
        link.id = p[0];
        link.href = p[1];
        document.head.appendChild(link);
      });
  }

  function renderMermaid(root) {
    var nodes = root.querySelectorAll('.mermaid');
    if (!nodes.length) return Promise.resolve(0);
    return loadScript('vendor/mermaid/mermaid.js').then(function () {
      // bundle 不暴露全局，也没有可调用的 run()：靠它监听的窗口事件 / body class 变化触发扫描。
      // 两条路都给（版本升级改了内部事件名也不会哑掉），随后等 SVG 出现。
      try { window.dispatchEvent(new Event('vscode.markdown.updateContent')); } catch (e) { }
      return waitFor(function () {
        // 注意选择器要兼容重命名：渲染成功的元素 class 会从 mermaid 变成 mermaid-wrapper
        if (root.querySelector('.mermaid svg, .mermaid-wrapper svg')) return true;
        document.body.classList.toggle('vscode-dark');   // 兜底：触发它的 MutationObserver
        document.body.classList.toggle('vscode-dark');
        return false;
      }, 2500).then(function () {
        stripControlBars();
        return root.querySelectorAll('.mermaid svg, .mermaid-wrapper svg').length;
      });
    }).catch(function (e) { log('mermaid-load', e.message); return 0; });
  }

  /** mermaid bundle 渲染后会插入自带控制条（含硬编码 "mermaid" 字样与图标字体）：420px 的便签里
   *  它既是噪声又要多带字体文件，直接摘掉。 */
  function stripControlBars() {
    var bars = document.querySelectorAll('.mermaid-control-bar');
    for (var i = 0; i < bars.length; i++) {
      if (bars[i].parentNode) bars[i].parentNode.removeChild(bars[i]);
    }
  }

  function waitFor(pred, budgetMs) {
    var start = Date.now();
    return new Promise(function (resolve) {
      (function loop() {
        var ok = false;
        try { ok = pred(); } catch (e) { ok = false; }
        if (ok || Date.now() - start > budgetMs) return resolve(ok);
        setTimeout(loop, 120);
      })();
    });
  }

  // ---------- 主流程 ----------

  function render(payload) {
    var started = Date.now();
    state.html = payload.html || '';
    state.theme = payload.theme || null;
    setVars(state.theme, payload.font);
    ensurePrismThemes();

    var root = document.getElementById('content');
    root.innerHTML = state.html;   // ① 标题/正文/表格/任务列表立刻可见

    // ②③④ 按需串行：先便宜的后贵的（KaTeX ~280KB → Prism ~190KB → mermaid 8.4MB）
    return renderMath(root)
      .then(function (math) {
        state.stats.katex = math;
        return renderHighlight(root);
      })
      .then(function (code) {
        state.stats.prism = code;
        return renderMermaid(root);
      })
      .then(function (mmd) {
        state.stats.mermaid = mmd;
        state.stats.ms = Date.now() - started;
        post({ v: 1, type: 'rendered', ms: state.stats.ms, katex: state.stats.katex, prism: state.stats.prism, mermaid: state.stats.mermaid });
      })
      .catch(function (e) { log('render', e.message); });
  }

  function clearAll() {
    document.getElementById('content').innerHTML = '';
    state.html = '';
  }

  function onHostMessage(e) {
    var msg = e && e.data;
    if (!msg || msg.v !== 1) return;
    if (msg.type === 'render') {
      // 同一份 html 且只是主题变了：本地重跑即可（避免宿主再传一遍大字符串）
      render(msg.html === undefined ? Object.assign({}, msg, { html: state.html }) : msg);
    } else if (msg.type === 'theme') {
      state.theme = msg.theme;
      setVars(msg.theme, msg.font);
      if (state.html) render({ html: state.html, theme: msg.theme, font: msg.font });
      else { var r = document.getElementById('content'); renderHighlight(r); renderMermaid(r); }
    } else if (msg.type === 'clear') {
      clearAll();
    }
  }

  // 双击正文 → 回报宿主切到编辑态（宿主侧另有 WPF 命中测试兜底）
  document.addEventListener('dblclick', function () {
    post({ v: 1, type: 'dblclick' });
  });

  // 外链交宿主开系统浏览器（页面自身不导航，也不联网）
  document.addEventListener('click', function (e) {
    var a = e.target && e.target.closest ? e.target.closest('a[href]') : null;
    if (!a) return;
    var href = a.getAttribute('href') || '';
    if (/^https?:/i.test(href)) {
      e.preventDefault();
      post({ v: 1, type: 'link', href: href });
    }
  });

  if (window.chrome && chrome.webview) {
    chrome.webview.addEventListener('message', onHostMessage);
    post({ v: 1, type: 'ready' });
  }
})();
