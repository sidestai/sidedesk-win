using System;
using System.Collections.Concurrent;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using Newtonsoft.Json.Linq;

namespace SideDesk.Services;

/// <summary>
/// mermaid 图渲染引擎（#349）：懒加载单例 WebView2 跑 mermaid.js → SVG → SharpVectors → ImageSource。
///
/// <para><b>为什么保留 WebView2</b>：mermaid 全类型兼容（用户明确要求）只能跑 mermaid.js 官方实现；
/// 但 WebView2 只是<b>后台渲染引擎</b>，不占可视区域、不进预览控件视觉树——正文预览已全原生
/// （<see cref="MarkdownFlowRenderer"/>），只有含 <c>```mermaid</c> 围栏的便签才会拉起本引擎。</para>
///
/// <para><b>生命周期</b>：首次 <see cref="RenderAsync"/> 才建隐藏窗 + WebView2；进程内单例复用，
/// 按源码 SHA256 缓存结果（同图只渲一次）。释放走 <see cref="Shutdown"/>（应用退出前调用）。</para>
/// </summary>
public static class MermaidRenderEngine
{
    private const string LogCat = "StickyMarkdown";
    private static readonly ConcurrentDictionary<string, ImageSource?> Cache = new();
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static Window? _hostWindow;
    private static WebView2? _view;
    private static bool _initStarted;
    private static bool _ready;
    private static bool _disposed;
    private static readonly TaskCompletionSource<bool> ReadyTcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private static readonly ConcurrentDictionary<string, TaskCompletionSource<ImageSource?>> Pending = new();

    /// <summary>渲染 mermaid 源码为 ImageSource；失败/超时返回 null（调用方降级为等宽源码）。</summary>
    public static async Task<ImageSource?> RenderAsync(string mermaidSource, int timeoutMs = 8000)
    {
        if (string.IsNullOrWhiteSpace(mermaidSource) || _disposed) return null;
        var hash = Sha256(mermaidSource);
        if (Cache.TryGetValue(hash, out var cached)) return cached;

        try
        {
            if (!await EnsureReadyAsync(timeoutMs)) return null;
            var tcs = new TaskCompletionSource<ImageSource?>(TaskCreationOptions.RunContinuationsAsynchronously);
            Pending[hash] = tcs;

            var payload = new JObject
            {
                ["type"] = "render",
                ["id"] = hash,
                ["source"] = mermaidSource,
                ["dark"] = App.FrontendThemeParam == "dark",
            };
            _view?.CoreWebView2?.PostWebMessageAsJson(payload.ToString(Newtonsoft.Json.Formatting.None));

            var completed = await Task.WhenAny(tcs.Task, Task.Delay(timeoutMs));
            if (completed != tcs.Task)
            {
                Pending.TryRemove(hash, out _);
                Cache[hash] = null;
                return null;
            }
            var result = await tcs.Task;
            Cache[hash] = result;
            return result;
        }
        catch (Exception ex)
        {
            Framework.RuntimeLog.Debug(LogCat, $"mermaid 渲染失败: {ex.Message}");
            Cache[hash] = null;
            return null;
        }
    }

    /// <summary>引擎就绪（建隐藏窗 + WebView2 + 导航到本地 mermaid 页）。幂等。</summary>
    private static async Task<bool> EnsureReadyAsync(int timeoutMs)
    {
        if (_disposed) return false;
        if (_ready) return true;
        if (_initStarted)
        {
            // 上一次初始化还在飞：等它完成或超时
            var done = await Task.WhenAny(ReadyTcs.Task, Task.Delay(timeoutMs));
            return done == ReadyTcs.Task && _ready;
        }
        _initStarted = true;

        try
        {
            // 深离屏隐藏窗承载 WebView2（控件必须在可视树上才能初始化，但窗口可完全不显示）
            await Application.Current.Dispatcher.InvokeAsync(() =>
            {
                _hostWindow = new Window
                {
                    Width = 1,
                    Height = 1,
                    Left = -32000,
                    Top = -32000,
                    ShowInTaskbar = false,
                    WindowStyle = WindowStyle.None,
                    ShowActivated = false,
                    AllowsTransparency = true,
                    Opacity = 0,
                };
                _view = new WebView2
                {
                    Width = 1,
                    Height = 1,
                };
                _hostWindow.Content = _view;
                _hostWindow.Show();
                _hostWindow.Hide();
            });

            var env = await WebView2Shared.GetAsync();
            await _view!.EnsureCoreWebView2Async(env);
            var core = _view.CoreWebView2;
            core.Settings.AreDevToolsEnabled = false;
            core.Settings.IsStatusBarEnabled = false;
            core.Settings.AreDefaultContextMenusEnabled = false;
            core.WebMessageReceived += OnWebMessage;
            core.Navigate("https://sd-mdview.local/mermaid-engine.html");

            // 等页面脚本回报 ready（mermaid.js 加载完）
            var done = await Task.WhenAny(ReadyTcs.Task, Task.Delay(8000));
            if (done != ReadyTcs.Task) throw new TimeoutException("mermaid 引擎页就绪超时");
            _ready = true;
            Framework.RuntimeLog.Debug(LogCat, "mermaid 渲染引擎就绪");
            return true;
        }
        catch (Exception ex)
        {
            Framework.RuntimeLog.Warn(LogCat, $"mermaid 引擎初始化失败: {ex.Message}");
            _initStarted = false;
            return false;
        }
    }

    private static void OnWebMessage(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        try
        {
            var msg = JObject.Parse(e.WebMessageAsJson);
            switch (msg.Value<string>("type"))
            {
                case "ready":
                    ReadyTcs.TrySetResult(true);
                    break;
                case "svg":
                    var id = msg.Value<string>("id") ?? "";
                    var svg = msg.Value<string>("svg");
                    if (Pending.TryRemove(id, out var tcs))
                    {
                        var img = string.IsNullOrEmpty(svg) ? null : SvgToImageSource(svg);
                        tcs.TrySetResult(img);
                    }
                    break;
                case "error":
                    var errId = msg.Value<string>("id") ?? "";
                    if (Pending.TryRemove(errId, out var errTcs))
                        errTcs.TrySetResult(null);
                    Framework.RuntimeLog.Debug(LogCat, $"mermaid 页错误: {msg.Value<string>("message")}");
                    break;
            }
        }
        catch (Exception ex)
        {
            Framework.RuntimeLog.Debug(LogCat, $"mermaid 引擎消息解析失败: {ex.Message}");
        }
    }

    /// <summary>SVG 文本 → WPF ImageSource（SharpVectors WpfDrawing）。</summary>
    internal static ImageSource? SvgToImageSource(string svg)
    {
        try
        {
            using var reader = new StringReader(svg);
            using var converter = new SharpVectors.Converters.FileSvgReader(null, false);
            var drawing = converter.Read(reader);
            if (drawing == null) return null;
            var img = new DrawingImage(drawing);
            img.Freeze();
            return img;
        }
        catch (Exception ex)
        {
            Framework.RuntimeLog.Debug(LogCat, $"SVG 转 ImageSource 失败: {ex.Message}");
            return null;
        }
    }

    /// <summary>应用退出前释放引擎（隐藏窗 + WebView2）。</summary>
    public static void Shutdown()
    {
        if (_disposed) return;
        _disposed = true;
        try
        {
            if (_view?.CoreWebView2 != null)
                _view.CoreWebView2.WebMessageReceived -= OnWebMessage;
            _view?.Dispose();
            _hostWindow?.Close();
        }
        catch (Exception ex)
        {
            Framework.RuntimeLog.Debug(LogCat, $"mermaid 引擎释放失败: {ex.Message}");
        }
        _view = null;
        _hostWindow = null;
        Cache.Clear();
    }

    private static string Sha256(string s)
    {
        using var sha = SHA256.Create();
        return Convert.ToHexString(sha.ComputeHash(Encoding.UTF8.GetBytes(s))).ToLowerInvariant();
    }
}
