using System;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace SideDesk.Controls;

/// <summary>
/// 便签 Markdown 预览宿主（#87）：一个 WebView2 承载 <c>resources/mdview/</c> 渲染页，
/// 把 C# 侧转好的 HTML + 当前主题色推给页面，页面跑 KaTeX/Prism/mermaid 画出来。
///
/// 与 <see cref="Services.Plugins.HtmlPluginHost"/> 同源（虚拟主机托管 + Document 级 CSP 注入 +
/// postMessage 桥 + 主题广播 + 明确释放），差别与理由：
/// - 用 <b>WebView2CompositionControl</b>（视觉宿主）而非普通 WebView2：便签窗是
///   <c>AllowsTransparency=true</c> 的分层窗口，普通 WebView2 是子 HWND，在分层窗口里渲染不出来。
///   注意它没有默认 ControlTemplate，必须自带（见 <see cref="BuildTemplate"/>）
/// - CSP 比插件宿主更严：<c>script-src 'self'</c> 不含 'unsafe-inline'（页面零内联脚本）——
///   正文里透传的内联 &lt;script&gt; / onerror= 因此都不可执行，这是"Markdown 允许内联 HTML"的安全兜底
/// - 页面不联网（<c>connect-src 'none'</c>），所有资源随包
/// </summary>
public sealed class MarkdownPreviewHost : Border, IDisposable
{
    /// <summary>虚拟主机名（固定即可：多实例映射同一目录，Chromium 侧互不干扰）</summary>
    private const string VirtualHost = "sd-mdview.local";

    /// <summary>渲染页目录（随包：{BaseDirectory}/resources/mdview）</summary>
    internal static string ViewDir => Path.Combine(AppContext.BaseDirectory, "resources", "mdview");

    /// <summary>CSP：页面自身零内联脚本，故不放 'unsafe-inline'；mermaid 会往 SVG 注入 &lt;style&gt;，
    /// 所以 style-src 必须留 'unsafe-inline'；字体（KaTeX fonts/）走同源相对路径。</summary>
    internal const string Csp =
        "default-src 'self'; script-src 'self'; style-src 'self' 'unsafe-inline'; " +
        "img-src 'self' data:; font-src 'self' data:; connect-src 'none'; " +
        "frame-src 'none'; object-src 'none'; base-uri 'self'";

    private WebView2CompositionControl? _view;
    private bool _initStarted;
    private bool _ready;          // 页面回报 ready
    private bool _disposed;
    private string _pendingHtml = "";
    /// <summary>页面首次回报 ready 的信号（含超时兜底：导航成功但页面脚本没跑起来时不能干等）</summary>
    private readonly TaskCompletionSource<bool> _readyTcs = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>页面首次画完一次内容的信号（调用方据此决定何时把预览显形，避免"空面板 → 内容跳出"的二次闪烁）</summary>
    private readonly TaskCompletionSource<bool> _firstRenderTcs = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>渲染完成回报（页内统计：ms/katex/prism/mermaid 各渲染了几个）</summary>
    public event Action<int, int, int, int>? Rendered;

    /// <summary>页面内双击正文（宿主可据此切回编辑态）</summary>
    public event Action? DoubleClicked;

    /// <summary>页面内点击外链（交宿主开系统浏览器）</summary>
    public event Action<string>? LinkClicked;

    /// <summary>初始化失败（WebView2 运行时缺失等）：宿主据此降级到纯编辑器</summary>
    public event Action<string>? Failed;

    public MarkdownPreviewHost()
    {
        Background = Brushes.Transparent;    // 面板底色由便签窗注入（避免首帧白闪，见 BuildView）
        Visibility = Visibility.Collapsed;   // 默认编辑态，进预览时才显示
    }

    /// <summary>宿主控件本体（加进便签面板的内容区）。</summary>
    public FrameworkElement Element => this;

    /// <summary>
    /// 首次进入预览态时调用：建控件 + 初始化 WebView2 + 导航到渲染页（幂等；失败走 <see cref="Failed"/>）。
    /// </summary>
    public async Task<bool> EnsureReadyAsync()
    {
        if (_disposed) return false;
        if (_ready) return true;
        if (_initStarted) return false;   // 上一次已在初始化中/已失败，不重复起
        _initStarted = true;
        try
        {
            if (!Directory.Exists(ViewDir)) throw new DirectoryNotFoundException(ViewDir + " 不存在（随包资源缺失）");

            // 控件必须在 UI 线程创建（WPF 控件线程亲和），所以这里不 Task.Run，只给 await 环节加超时
            _view = new WebView2CompositionControl
            {
                // 不要自造 ControlTemplate！SDK 自带默认模板（编译进程序集的 BAML，含 PART_image 合成面）。
                // 自造模板会覆盖它 → 拿不到 PART_image → EnsureCoreWebView2Async 永不返回，
                // 表现为"便签打开一片空白且无法编辑"（2026-09-22 实机踩坑）。
                DefaultBackgroundColor = ToDrawingColor(Background),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Stretch,
            };
            Child = _view;
            _view.PreviewMouseLeftButtonDown += (_, e) => { if (e.ClickCount == 2) DoubleClicked?.Invoke(); };

            // 初始化前必须让模板实现出来（PART_image 合成面就位）——Collapsed 的元素不参与布局，
            // 合成面不存在时初始化会一直等下去（实机表现为 15s 超时）。
            // 这里用"可见但全透明 + 不参与命中测试"代替 Collapsed：既走布局，又不遮挡下面的编辑框。
            Visibility = Visibility.Visible;
            Opacity = 0;
            IsHitTestVisible = false;
            UpdateLayout();
            var t0 = System.Diagnostics.Stopwatch.StartNew();

            // ① 环境 + 控件初始化：这里会拉一个浏览器渲染进程，是首次打开的主要成本
            var env = await Services.WebView2Shared.GetAsync();
            var tEnv = t0.ElapsedMilliseconds;
            var initTask = _view.EnsureCoreWebView2Async(env);
            if (await Task.WhenAny(initTask, Task.Delay(15000)) != initTask)
                throw new TimeoutException("WebView2 初始化超时（15s）");
            await initTask;
            var tInit = t0.ElapsedMilliseconds;
            if (_disposed) return false;

            var core = _view.CoreWebView2;
            core.Settings.AreDevToolsEnabled = false;
            core.Settings.IsStatusBarEnabled = false;
            core.Settings.AreDefaultContextMenusEnabled = false;
            core.Settings.IsZoomControlEnabled = false;

            core.SetVirtualHostNameToFolderMapping(VirtualHost, ViewDir, CoreWebView2HostResourceAccessKind.Allow);
            core.AddWebResourceRequestedFilter($"https://{VirtualHost}/*", CoreWebView2WebResourceContext.Document);
            // #216 便签图片：同虚拟主机下的 /note-images/ 走独立物理根，由 OnWebResourceRequested 喂图
            core.AddWebResourceRequestedFilter($"https://{VirtualHost}/note-images/*", CoreWebView2WebResourceContext.Image);
            // 记事图片：同虚拟主机下的 /desk-note-images/ 走独立物理根
                        core.AddWebResourceRequestedFilter($"https://{VirtualHost}/desk-note-images/*", CoreWebView2WebResourceContext.Image);
            core.WebResourceRequested += OnWebResourceRequested;
            core.WebMessageReceived += OnWebMessageReceived;
            core.NavigationStarting += OnNavigationStarting;
            core.NewWindowRequested += (_, e) => e.Handled = true;  // 页面不弹新窗

            core.Navigate($"https://{VirtualHost}/index.html");

            // ② 等页面就绪（渲染页脚本首行即回报 ready）。导航"成功"但脚本没跑起来
            //（资源缺失/CSP 拦脚本）时不能干等成一片空白
            if (await Task.WhenAny(_readyTcs.Task, Task.Delay(8000)) != _readyTcs.Task)
                throw new TimeoutException("渲染页就绪超时（脚本未执行或资源缺失）");
            if (_disposed) return false;

            // 分段耗时留痕：定位"慢在哪一段"靠这行，不靠猜（环境 / WebView2 初始化 / 页面加载）
            Framework.RuntimeLog.Debug("StickyMarkdown",
                $"预览初始化分段: 环境 {tEnv}ms / WebView2 初始化 {tInit - tEnv}ms / 导航到页面就绪 {t0.ElapsedMilliseconds - tInit}ms");
            return true;
        }
        catch (Exception ex)
        {
            Framework.RuntimeLog.Warn("StickyMarkdown", $"预览初始化失败，降级为纯编辑器: {ex.Message}");
            ResetVisualState();   // 别把"透明又占位"的中间态留下
            Failed?.Invoke(ex.Message);
            return false;
        }
    }

    /// <summary>初始化用的中间视觉态复位（失败路径）。成功后由调用方 MakeInteractive 接管。</summary>
    private void ResetVisualState()
    {
        Visibility = Visibility.Collapsed;
        Opacity = 1;
        IsHitTestVisible = true;
    }

    /// <summary>渲染就绪后转成正式可见可交互（调用方在切换视图时调用）。</summary>
    public void MakeInteractive()
    {
        Opacity = 1;
        IsHitTestVisible = true;
        Visibility = Visibility.Visible;
    }

    /// <summary>
    /// 等页面把当前内容画完（首次 rendered 回报）。调用方据此把预览显形——
    /// 早显形会先露出一个空的底色面板、内容再跳出来，观感就是"闪烁"。
    /// </summary>
    public async Task<bool> WaitFirstRenderAsync(int budgetMs)
        => await Task.WhenAny(_firstRenderTcs.Task, Task.Delay(budgetMs)) == _firstRenderTcs.Task;

    /// <summary>推内容渲染（页面未就绪时暂存，ready 后补推）。</summary>
    public void Render(string html)
    {
        _pendingHtml = html ?? "";
        if (!_ready) return;
        Post(new JObject
        {
            ["v"] = 1,
            ["type"] = "render",
            ["html"] = _pendingHtml,
            ["theme"] = ThemePayload(),
            ["font"] = FontPayload(),
        });
    }

    /// <summary>主题变化：只推主题（页面用本地缓存的 html 重跑，省一次大字符串传输）。</summary>
    public void PushTheme()
    {
        if (!_ready || _disposed) return;
        Post(new JObject { ["v"] = 1, ["type"] = "theme", ["theme"] = ThemePayload(), ["font"] = FontPayload() });
    }

    /// <summary>切回编辑态：清空页面内容（释放渲染对象），控件本身留着复用。</summary>
    public void Clear()
    {
        if (_ready && !_disposed) Post(new JObject { ["v"] = 1, ["type"] = "clear" });
    }

    // ---------- 主题与字体下发 ----------

    /// <summary>
    /// 主题载荷：解析当前主题的实际颜色（含自定义 JSON 主题——ThemeManager 覆盖的是根级资源键，
    /// 所以必须运行时读，不能缓存）。派生色在这里按底色混出来，避免页面侧猜。
    /// </summary>
    private static JObject ThemePayload()
    {
        var bg = ResolveColor("BrushInputBG", Color.FromRgb(0x1E, 0x1E, 0x1E));
        var fg = ResolveColor("BrushTextMain", Colors.White);
        var fgSec = ResolveColor("BrushTextSec", fg);
        var fgMuted = ResolveColor("BrushTextMuted", fgSec);
        var border = ResolveColor("BrushBorder", bg);
        var accent = ResolveColor("BrushAccent", Color.FromRgb(0x3B, 0x82, 0xF6));
        var isDark = App.FrontendThemeParam == "dark";

        var vars = new JObject
        {
            ["--sd-bg"] = Hex(bg),
            ["--sd-fg"] = Hex(fg),
            ["--sd-fg-sec"] = Hex(fgSec),
            ["--sd-fg-muted"] = Hex(fgMuted),
            ["--sd-border"] = Hex(border),
            ["--sd-accent"] = Hex(accent),
            ["--sd-code-bg"] = Hex(Mix(bg, fg, isDark ? 0.10 : 0.05)),
            ["--sd-table-head"] = Hex(Mix(bg, fg, isDark ? 0.14 : 0.04)),
        };
        // 顺带给 vendor bundle 内联样式用的 --vscode-* 别名（否则残留元素落浏览器默认色）
        vars["--vscode-foreground"] = Hex(fg);
        vars["--vscode-disabledForeground"] = Hex(fgMuted);
        vars["--vscode-textCodeBlock-background"] = Hex(Mix(bg, fg, isDark ? 0.10 : 0.05));
        vars["--vscode-panel-border"] = Hex(border);

        return new JObject { ["isDark"] = isDark, ["vars"] = vars };
    }

    /// <summary>字号走 FS(14)——与便签编辑框（StickyNotePanel 里也是 FS(14)）同一算式，
    /// 编辑态与预览态切换时字号不跳。</summary>
    private static JObject FontPayload()
    {
        var size = Framework.AppSettings.Instance.FS(14);
        return new JObject
        {
            ["family"] = "Microsoft YaHei UI, Segoe UI, system-ui, sans-serif",
            ["size"] = Math.Round(size, 1),
        };
    }

    private static Color ResolveColor(string key, Color fallback)
    {
        try
        {
            if (Application.Current?.TryFindResource(key) is SolidColorBrush b) return b.Color;
        }
        catch { }
        return fallback;
    }

    /// <summary>
    /// WPF 颜色 → CSS 颜色。**顺序不同**：WPF 是 #AARRGGBB，CSS 是 #RRGGBB（带透明度才是 #RRGGBBAA）。
    /// 直接照搬 WPF 的 8 位串会让浏览器把 alpha 当红色读（#FF1E1E1E → 红 255/绿 30/蓝 30/透明 12%，
    /// 实机表现为"预览底色变成暗红"）。内部可见以便单测钉住这个契约。
    /// </summary>
    internal static string CssHex(Color c) => c.A == 255
        ? $"#{c.R:X2}{c.G:X2}{c.B:X2}"
        : $"#{c.R:X2}{c.G:X2}{c.B:X2}{c.A:X2}";

    private static string Hex(Color c) => CssHex(c);

    /// <summary>按比例把 fg 混进 bg（派生底色用；不引主题服务里的私有实现）</summary>
    private static Color Mix(Color bg, Color fg, double amount) => Color.FromArgb(
        bg.A,
        (byte)(bg.R + (fg.R - bg.R) * amount),
        (byte)(bg.G + (fg.G - bg.G) * amount),
        (byte)(bg.B + (fg.B - bg.B) * amount));

    private static System.Drawing.Color ToDrawingColor(Brush brush) =>
        brush is SolidColorBrush s ? System.Drawing.Color.FromArgb(s.Color.A, s.Color.R, s.Color.G, s.Color.B)
                                   : System.Drawing.Color.Transparent;

    // ---------- WebView2 事件 ----------

    /// <summary>文档响应注入 CSP（不信页面自带 meta，与 HtmlPluginHost 同策略）</summary>
    private void OnWebResourceRequested(object? sender, CoreWebView2WebResourceRequestedEventArgs e)
    {
        try
        {
            var uri = new Uri(e.Request.Uri);
            if (!string.Equals(uri.Host, VirtualHost, StringComparison.OrdinalIgnoreCase)) return;
            var rel = Uri.UnescapeDataString(uri.AbsolutePath).TrimStart('/');
            // #216 便签图片：同虚拟主机下的 /note-images/ 走独立物理根目录（与渲染页 ViewDir 隔离），
            // CSP img-src 'self' 已放行同主机，故无需放宽（安全契约见 docs/markdown-preview.md）
            string baseDir;
            bool isImage;
            if (rel.StartsWith("note-images/", StringComparison.OrdinalIgnoreCase))
            {
                baseDir = Services.NoteImageService.GetImagesRoot(Services.NoteImageKind.StickyNote);
                isImage = true;
            }
            else if (rel.StartsWith("desk-note-images/", StringComparison.OrdinalIgnoreCase))
            {
                baseDir = Services.NoteImageService.GetImagesRoot(Services.NoteImageKind.DeskNote);
                isImage = true;
                rel = rel.Substring("desk-note-images/".Length);
            }
            else
            {
                if (string.IsNullOrEmpty(rel)) rel = "index.html";
                baseDir = ViewDir;
                isImage = false;
            }
            var full = Path.GetFullPath(Path.Combine(baseDir, rel));
            if (!full.StartsWith(Path.GetFullPath(baseDir) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
                || !File.Exists(full))
            {
                e.Response = Response(404, "Not Found", "text/plain", Array.Empty<byte>()); // 路径越界防护（同插件宿主）
                return;
            }
            var headers = $"Content-Type: {(isImage ? InferImageContentType(full) : "text/html; charset=utf-8")}\nContent-Security-Policy: {Csp}";
            e.Response = Response(200, "OK", null, File.ReadAllBytes(full), headers);
        }
        catch (Exception ex)
        {
            Framework.RuntimeLog.Debug("StickyMarkdown", $"文档响应注入失败: {ex.Message}");
        }
    }

    /// <summary>按扩展名推断图片 Content-Type（便签图统一 .png，兜底 octet-stream）。</summary>
    private static string InferImageContentType(string path)
    {
        var ext = Path.GetExtension(path).ToLowerInvariant();
        return ext switch
        {
            ".png" => "image/png",
            ".jpg" or ".jpeg" => "image/jpeg",
            ".gif" => "image/gif",
            ".webp" => "image/webp",
            ".bmp" => "image/bmp",
            _ => "application/octet-stream"
        };
    }

    /// <summary>构造响应（环境从当前控件实例取——WebView2Shared 只暴露 GetAsync，没有静态 Environment）</summary>
    private CoreWebView2WebResourceResponse? Response(int status, string reason, string? contentType, byte[] body, string? extraHeaders = null)
    {
        var env = _view?.CoreWebView2?.Environment;
        if (env == null) return null;
        var headers = extraHeaders ?? $"Content-Type: {contentType}";
        return env.CreateWebResourceResponse(new MemoryStream(body), status, reason, headers);
    }

    private void OnNavigationStarting(object? sender, CoreWebView2NavigationStartingEventArgs e)
    {
        // 只允许本站内导航；外链交系统浏览器（页面已拦一层，这里是兜底）
        if (e.Uri.StartsWith($"https://{VirtualHost}/", StringComparison.OrdinalIgnoreCase)) return;
        e.Cancel = true;
        if (e.Uri.StartsWith("http", StringComparison.OrdinalIgnoreCase)) LinkClicked?.Invoke(e.Uri);
    }

    private void OnWebMessageReceived(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        try
        {
            var msg = JObject.Parse(e.WebMessageAsJson);
            switch (msg.Value<string>("type"))
            {
                case "ready":
                    _ready = true;
                    _readyTcs.TrySetResult(true);
                    Render(_pendingHtml);
                    break;
                case "rendered":
                    var ms = msg.Value<int?>("ms") ?? 0;
                    var katex = msg.Value<int?>("katex") ?? 0;
                    var prism = msg.Value<int?>("prism") ?? 0;
                    var mermaid = msg.Value<int?>("mermaid") ?? 0;
                    Framework.RuntimeLog.Debug("StickyMarkdown", $"渲染完成 {ms}ms（公式 {katex} / 代码 {prism} / 流程图 {mermaid}）");
                    _firstRenderTcs.TrySetResult(true);
                    Rendered?.Invoke(ms, katex, prism, mermaid);
                    break;
                case "dblclick":
                    DoubleClicked?.Invoke();
                    break;
                case "link":
                    var href = msg.Value<string>("href");
                    if (!string.IsNullOrEmpty(href)) LinkClicked?.Invoke(href);
                    break;
                case "error":
                    Framework.RuntimeLog.Debug("StickyMarkdown", $"页面报告 {msg.Value<string>("stage")}: {msg.Value<string>("message")}");
                    break;
            }
        }
        catch (Exception ex)
        {
            Framework.RuntimeLog.Debug("StickyMarkdown", $"页面消息解析失败: {ex.Message}");
        }
    }

    private void Post(JObject payload)
    {
        try { _view?.CoreWebView2?.PostWebMessageAsJson(payload.ToString(Formatting.None)); }
        catch (Exception ex) { Framework.RuntimeLog.Debug("StickyMarkdown", $"postMessage 失败: {ex.Message}"); }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try
        {
            if (_view?.CoreWebView2 is { } core)
            {
                core.ClearVirtualHostNameToFolderMapping(VirtualHost);
                core.WebResourceRequested -= OnWebResourceRequested;
                core.WebMessageReceived -= OnWebMessageReceived;
                core.NavigationStarting -= OnNavigationStarting;
            }
            _view?.Dispose();
        }
        catch (Exception ex)
        {
            Framework.RuntimeLog.Debug("StickyMarkdown", $"释放失败: {ex.Message}");
        }
        _view = null;
        Child = null;
    }
}
