using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ChromeProtocol.Core;
using ChromeProtocol.Domains;
using ChromeProtocol.Runtime.Messaging.WebSockets;
using SideDesk.Framework;

namespace SideDesk.Services;

/// <summary>
/// 经 CDP 浏览器把 SVG 图标栅格化为 PNG（issue #50）：WPF 无法直接解码 SVG，
/// 仅声明 SVG 图标（无栅格候选）的站点此前永远无图标。流程：attach 一个 page 标签页 →
/// Page.navigate 到 SVG URL（使后续 fetch 同源，不污染画布）→ 等 readyState=complete →
/// Runtime.evaluate 自足 JS：fetch 同源取 SVG 文本 → Blob → Image → canvas 居中缩放到
/// 64×64 → toDataURL('image/png') → base64 解码为字节。
/// 无浏览器/超时/内容非 SVG/加载失败一律返回 null 快速失败（favicon 在渲染兜底路径上，
/// 绝不拖慢直连快路径），任何分支都不抛出。
/// </summary>
internal static class CdpSvgRasterizer
{
    /// <summary>输出 PNG 边长：缓存图标用于分组/列表小尺寸展示，64 足够。</summary>
    internal const int OutputSize = 64;

    /// <summary>整体超时；与 CdpPageFetcher 同量级，快速失败。</summary>
    internal const int DefaultTimeoutMs = CdpPageFetcher.DefaultTimeoutMs;

    /// <summary>导航后与 fetch 同源就绪的轮询间隔/上限（readyState 轮询，最多约 4 秒）。</summary>
    private const int ReadyPollIntervalMs = 200;
    private const int ReadyPollMaxCount = 20;

    /// <summary>
    /// 栅格化 JS（自足 async IIFE，经 Runtime.evaluate awaitPromise 执行）：
    /// fetch 本页 location.href（导航到 SVG URL 后即为同源）→ 校验内容确为 SVG →
    /// Image 解码（无固有尺寸时按 180×180 兜底）→ canvas contain 缩放居中 → toDataURL。
    /// </summary>
    private const string RasterJs = """
        (async () => {
          const S = 64;
          const res = await fetch(location.href, { cache: 'no-store' });
          if (!res.ok) return null;
          const txt = await res.text();
          if (!/<svg[\s>]/i.test(txt)) return null;
          const blob = new Blob([txt], { type: 'image/svg+xml' });
          const u = URL.createObjectURL(blob);
          try {
            const img = new Image();
            await new Promise((ok, err) => { img.onload = ok; img.onerror = () => err(new Error('img load failed')); img.src = u; });
            let w = img.naturalWidth || 0, h = img.naturalHeight || 0;
            if (!w || !h) { w = 180; h = 180; }
            const c = document.createElement('canvas');
            c.width = S; c.height = S;
            const ctx = c.getContext('2d');
            const s = Math.min(S / w, S / h);
            ctx.drawImage(img, (S - w * s) / 2, (S - h * s) / 2, w * s, h * s);
            return c.toDataURL('image/png');
          } finally { URL.revokeObjectURL(u); }
        })()
        """;

    /// <summary>把 SVG URL 栅格化为 PNG 字节。任何失败都返回 null，绝不抛出。</summary>
    public static async Task<byte[]?> TryRasterizeAsync(string svgUrl, int timeoutMs = DefaultTimeoutMs)
    {
        var port = CdpPageFetcher.ResolvePort();
        if (port <= 0 || string.IsNullOrWhiteSpace(svgUrl)) return null;

        using var cts = new CancellationTokenSource(timeoutMs);
        DefaultProtocolClient? client = null;
        Target.TargetIDType? openedTarget = null;
        try
        {
            // 复用 CdpPageFetcher 的连接与端口接缝：同一浏览器连接缓存、同一测试注入点
            client = await CdpPageFetcher.ClientProvider(port).WaitAsync(cts.Token).ConfigureAwait(false);
            if (client == null)
            {
                RuntimeLog.Debug("Favicon", $"svg 栅格化 skip：端口 {port} 无可用浏览器连接（url={svgUrl}）");
                return null;
            }

            // 目标标签页：复用浏览器已有 page；没有则开后台标签页、用完关闭（与 CdpPageFetcher 同策略）
            var targets = await client.SendCommandAsync(Target.GetTargets()).WaitAsync(cts.Token).ConfigureAwait(false);
            var page = targets.TargetInfos.FirstOrDefault(t => t.Type == "page");
            Target.TargetIDType targetId;
            if (page != null) targetId = page.TargetId;
            else
            {
                var created = await client.SendCommandAsync(Target.CreateTarget("about:blank", Background: true)).WaitAsync(cts.Token).ConfigureAwait(false);
                targetId = created.TargetId;
                openedTarget = targetId;
            }
            var attach = await client.SendCommandAsync(Target.AttachToTarget(targetId, Flatten: true)).WaitAsync(cts.Token).ConfigureAwait(false);
            var sessionId = attach.SessionId.Value;

            // 先导航到 SVG URL 本身：之后页内 fetch(location.href) 即同源，canvas 不会被污染
            var nav = await client.SendCommandAsync(Page.Navigate(svgUrl), sessionId: sessionId).WaitAsync(cts.Token).ConfigureAwait(false);
            if (!string.IsNullOrEmpty(nav.ErrorText))
            {
                RuntimeLog.Debug("Favicon", $"svg 栅格化导航失败 {svgUrl}：{nav.ErrorText}");
                return null;
            }

            // 等 readyState=complete 再 evaluate，避免 fetch 打在旧文档（about:blank/复用页原页面）上
            for (int i = 0; i < ReadyPollMaxCount; i++)
            {
                var rs = await client.SendCommandAsync(Runtime.Evaluate("document.readyState", ReturnByValue: true), sessionId: sessionId).WaitAsync(cts.Token).ConfigureAwait(false);
                if (string.Equals(rs.Result?.Value?.ToString(), "complete", StringComparison.OrdinalIgnoreCase)) break;
                await Task.Delay(ReadyPollIntervalMs, cts.Token).ConfigureAwait(false);
            }

            var eval = await client.SendCommandAsync(
                Runtime.Evaluate(RasterJs, ReturnByValue: true, AwaitPromise: true),
                sessionId: sessionId).WaitAsync(cts.Token).ConfigureAwait(false);
            if (eval.ExceptionDetails != null)
            {
                RuntimeLog.Debug("Favicon", $"svg 栅格化 JS 失败 {svgUrl}：{eval.ExceptionDetails.Text}");
                return null;
            }

            // toDataURL 恒返回 data:image/png;base64, 前缀；null/空/前缀不符都视为失败
            const string PngDataPrefix = "data:image/png;base64,";
            var dataUrl = eval.Result?.Value?.ToString();
            if (string.IsNullOrEmpty(dataUrl) || !dataUrl.StartsWith(PngDataPrefix, StringComparison.Ordinal))
            {
                RuntimeLog.Debug("Favicon", $"svg 栅格化无有效输出 {svgUrl}（挑战页/非 SVG 内容）");
                return null;
            }
            var png = Convert.FromBase64String(dataUrl[PngDataPrefix.Length..]);
            RuntimeLog.Debug("Favicon", $"svg 栅格化成功 {svgUrl} → png {png.Length}B");
            return png;
        }
        catch (OperationCanceledException)
        {
            RuntimeLog.Debug("Favicon", $"svg 栅格化超时 {svgUrl}（{timeoutMs}ms）");
            return null;
        }
        catch (Exception ex)
        {
            RuntimeLog.Debug("Favicon", $"svg 栅格化失败 {svgUrl}：{ex.GetType().Name}: {ex.Message}");
            return null;
        }
        finally
        {
            // 只关自开的标签页；复用用户标签页时会话随 SideDesk 的 WS 连接释放（与 CdpPageFetcher 同策略）
            try
            {
                if (client != null && openedTarget != null)
                    await client.SendCommandAsync(Target.CloseTarget(openedTarget)).ConfigureAwait(false);
            }
            catch { }
        }
    }
}
