using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using ChromeProtocol.Core;
using ChromeProtocol.Domains;
using ChromeProtocol.Runtime.Messaging.WebSockets;
using SideDesk.Framework;

namespace SideDesk.Services;

/// <summary>CDP 抓取结果：响应体原始字节（base64 已解码）。</summary>
internal sealed record CdpFetchResult(byte[] Bytes);

/// <summary>
/// 经 CDP 浏览器抓取任意 URL 的响应体字节（issue #49）：让真实浏览器发起请求，
/// 用其 TLS 指纹绕开反爬（部分站点对 .NET HttpClient 直连返回 202 空体，图标抓不到）。
/// 流程：订阅 Network 事件 → Page.navigate 到目标 → Network.getResponseBody 取原始字节，
/// HTML 与图片二进制统一处理。无可用浏览器或超时 → null（快速失败，不拖慢直连快路径）。
/// </summary>
internal static class CdpPageFetcher
{
    /// <summary>整体超时；favicon 抓取在渲染兜底路径上，必须快速失败。</summary>
    internal const int DefaultTimeoutMs = 8000;

    /// <summary>取 CDP 客户端的接缝（集成测试可注入）；默认复用 CdpBrowserService 的连接缓存。</summary>
    internal static Func<int, Task<DefaultProtocolClient?>> ClientProvider { get; set; } = DefaultClientProvider;

    // 容器解析写在方法体里：只有真正取用（且接缝未被测试替换）时才碰容器（ADR-0025）
    private static Task<DefaultProtocolClient?> DefaultClientProvider(int port)
        => Composition.AppContainer.Resolve<CdpBrowserService>().GetOrConnectBrowserAsync(port);

    /// <summary>端口接缝：&gt;0 时覆盖设置值（集成测试无 App 宿主，需显式指定被测浏览器端口）。</summary>
    internal static int PortOverride { get; set; }

    /// <summary>事件追踪接缝：仅集成测试注入，用于把 CDP 事件流落盘定位（生产为 null 零开销）。</summary>
    internal static Action<string>? Trace { get; set; }

    /// <summary>读取设置中的浏览器调试端口；无 App 或读取异常返回 0（视为无浏览器可用）。</summary>
    internal static int ResolvePort()
    {
        if (PortOverride > 0) return PortOverride;
        try { return (System.Windows.Application.Current as App)?.AppSettings?.CdpDebugPort ?? 0; }
        catch { return 0; }
    }

    /// <summary>导航后的结算窗口：等页面自刷新（WAF 挑战页解出 token 后 location.reload）落定再取体。</summary>
    internal const int SettleMs = 1200;

    /// <summary>抓取 URL 的响应体字节。任何失败都返回 null，绝不抛出。</summary>
    public static async Task<CdpFetchResult?> TryFetchAsync(string url, int timeoutMs = DefaultTimeoutMs)
    {
        var port = ResolvePort();
        if (port <= 0 || string.IsNullOrWhiteSpace(url)) return null;

        using var cts = new CancellationTokenSource(timeoutMs);
        DefaultProtocolClient? client = null;
        Target.TargetIDType? openedTarget = null;
        try
        {
            client = await ClientProvider(port).WaitAsync(cts.Token).ConfigureAwait(false);
            if (client == null)
            {
                RuntimeLog.Debug("Favicon", $"cdp skip：端口 {port} 无可用浏览器连接（url={url}）");
                return null;
            }

            // 目标标签页：复用浏览器已有的 page（正常浏览器必有）；没有则开一个后台标签页、用完关闭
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

            // 订阅必须先于导航建立。文档认领判据：Type.Value == "Document" 且 frameId 与本帧一致
            // （子资源即使携带同一 loaderId，type 也是 Other；实测误领就出在这里）。
            // 注意 PrimitiveType 的 ToString() 是 record 转储（"ResourceTypeType { Value = Document }"），必须取 .Value。
            // 事件可能早于 Page.navigate 的响应到达，故先把文档请求缓冲、导航后按 frameId 认领。
            string? navFrameId = null;
            var pending = new List<KeyValuePair<string, Network.RequestIdType>>();   // 缓冲的文档请求（frameId, requestId）
            var docs = new List<Network.RequestIdType>();                            // 本帧文档请求，按到达顺序，取最后一次
            var byLoader = new Dictionary<string, Network.RequestIdType>(StringComparer.Ordinal);  // 加载器→文档请求（结算时反查"当前显示文档"）
            var finished = new HashSet<string>(StringComparer.Ordinal);
            var failed = new HashSet<string>(StringComparer.Ordinal);
            var gate = new object();

            using var subReq = client.SubscribeAsync(new AsyncDomainEventHandler<Network.RequestWillBeSent>(evt =>
            {
                lock (gate)
                {
                    if (!string.Equals(evt.Type?.Value, "Document", StringComparison.OrdinalIgnoreCase)) return Task.CompletedTask;
                    var fid = evt.FrameId?.Value;
                    if (navFrameId != null && fid != navFrameId) return Task.CompletedTask;
                    var loaderId = evt.LoaderId?.Value;
                    if (loaderId != null) byLoader[loaderId] = evt.RequestId;
                    if (navFrameId == null)
                    {
                        if (pending.Count < 32) pending.Add(new(fid ?? "", evt.RequestId));
                        return Task.CompletedTask;
                    }
                    // 重定向会对同一 requestId 重复上报——去重，避免把同一文档算成两次导航
                    foreach (var d in docs) if (d.Value == evt.RequestId.Value) return Task.CompletedTask;
                    docs.Add(evt.RequestId);
                    Trace?.Invoke($"docClaim req={evt.RequestId?.Value} url={evt.DocumentURL}");
                }
                return Task.CompletedTask;
            }), sessionId);
            using var subFin = client.SubscribeAsync(new AsyncDomainEventHandler<Network.LoadingFinished>(evt =>
            {
                lock (gate) { finished.Add(evt.RequestId?.Value ?? ""); Trace?.Invoke($"finished req={evt.RequestId?.Value}"); }
                return Task.CompletedTask;
            }), sessionId);
            using var subFail = client.SubscribeAsync(new AsyncDomainEventHandler<Network.LoadingFailed>(evt =>
            {
                lock (gate) { failed.Add(evt.RequestId?.Value ?? ""); Trace?.Invoke($"failed req={evt.RequestId?.Value} err={evt.ErrorText}"); }
                return Task.CompletedTask;
            }), sessionId);

            await client.SendCommandAsync(Network.Enable(), sessionId: sessionId).WaitAsync(cts.Token).ConfigureAwait(false);
            var nav = await client.SendCommandAsync(Page.Navigate(url), sessionId: sessionId).WaitAsync(cts.Token).ConfigureAwait(false);
            Trace?.Invoke($"navigate frame={nav.FrameId?.Value} loader={nav.LoaderId?.Value} err={nav.ErrorText}");
            if (!string.IsNullOrEmpty(nav.ErrorText))
            {
                RuntimeLog.Debug("Favicon", $"cdp navigate 失败 {url}：{nav.ErrorText}");
                return null;
            }

            lock (gate)
            {
                navFrameId = nav.FrameId?.Value;
                foreach (var p in pending) if (p.Key == navFrameId) docs.Add(p.Value);
                pending.Clear();
            }

            var picked = await WaitForSettledDocumentAsync(cts.Token, gate, docs, finished, failed).ConfigureAwait(false);
            if (picked == null)
            {
                RuntimeLog.Debug("Favicon", $"cdp 未取到已落定的主文档 {url}（frame={navFrameId}）");
                return null;
            }

            // 事件到达顺序未必等于导航先后（自刷新时实测会乱序）——以浏览器"当前显示的文档"为准
            var live = await ResolveLiveDocumentAsync(client, sessionId, navFrameId, gate, byLoader, cts.Token).ConfigureAwait(false);
            Trace?.Invoke($"liveDoc settled={picked.Value} live={live?.Value}");
            var target = live ?? picked;

            var body = await client.SendCommandAsync(Network.GetResponseBody(target), sessionId: sessionId).WaitAsync(cts.Token).ConfigureAwait(false);
            if (string.IsNullOrEmpty(body.Body)) return null;

            var bytes = body.Base64Encoded ? Convert.FromBase64String(body.Body) : Encoding.UTF8.GetBytes(body.Body);
            RuntimeLog.Debug("Favicon", $"cdp ok {url} len={bytes.Length} b64={body.Base64Encoded} docs={docs.Count}");
            return new CdpFetchResult(bytes);
        }
        catch (OperationCanceledException)
        {
            RuntimeLog.Debug("Favicon", $"cdp 超时 {url}（{timeoutMs}ms）");
            return null;
        }
        catch (Exception ex)
        {
            RuntimeLog.Debug("Favicon", $"cdp 失败 {url}：{ex.GetType().Name}: {ex.Message}");
            return null;
        }
        finally
        {
            // 只关自开的标签页；复用用户标签页时其会话随 SideDesk 的 WS 连接释放，不显式 detach
            try
            {
                if (client != null && openedTarget != null)
                    await client.SendCommandAsync(Target.CloseTarget(openedTarget)).ConfigureAwait(false);
            }
            catch { }
        }
    }

    /// <summary>取"当前显示文档"的请求：按帧树 live LoaderId 反查（自刷新链落定后即真页面）。</summary>
    private static async Task<Network.RequestIdType?> ResolveLiveDocumentAsync(
        DefaultProtocolClient client, string sessionId, string? navFrameId, object gate,
        Dictionary<string, Network.RequestIdType> byLoader, CancellationToken token)
    {
        try
        {
            var tree = await client.SendCommandAsync(Page.GetFrameTree(), sessionId: sessionId).WaitAsync(token).ConfigureAwait(false);
            var loaderId = FindFrameLoader(tree.FrameTree, navFrameId);
            if (loaderId == null) return null;
            lock (gate) { return byLoader.TryGetValue(loaderId, out var req) ? req : null; }
        }
        catch (Exception ex)
        {
            RuntimeLog.Debug("Favicon", $"cdp 帧树查询失败：{ex.Message}");
            return null;
        }
    }

    private static string? FindFrameLoader(Page.FrameTreeType? tree, string? frameId)
    {
        if (tree?.Frame == null) return null;
        if (tree.Frame.Id?.Value == frameId) return tree.Frame.LoaderId?.Value;
        if (tree.ChildFrames == null) return null;
        foreach (var child in tree.ChildFrames)
        {
            var found = FindFrameLoader(child, frameId);
            if (found != null) return found;
        }
        return null;
    }

    /// <summary>
    /// 取「落定」的主文档请求：等最后一次文档加载完成后，再等结算窗口内无新文档出现才返回。
    /// 覆盖 WAF 挑战页（challenge.js 解出 token 后 location.reload）、JS 跳转等自刷新链——
    /// 只取第一次文档会拿到挑战页而非真页面（issue #49 实机取证：aws-waf 站点即为如此）。
    ///
    /// 失败宽容：新导航会中止（abort）上一个文档请求，被中止的旧文档会报 loadingFailed。
    /// 该失败必须等过结算窗口（期间若出现后继文档则作废），只有「最后一个文档失败且无后继」才算失败。
    /// </summary>
    private static async Task<Network.RequestIdType?> WaitForSettledDocumentAsync(
        CancellationToken token, object gate, List<Network.RequestIdType> docs,
        HashSet<string> finished, HashSet<string> failed)
    {
        Network.RequestIdType? lastSeen = null;
        Network.RequestIdType? settled = null;
        var settleUntil = DateTime.UtcNow.AddMilliseconds(SettleMs);
        var started = DateTime.UtcNow;

        while (!token.IsCancellationRequested)
        {
            Network.RequestIdType? latest;
            bool done, failedHard, noneYet;
            lock (gate)
            {
                noneYet = docs.Count == 0;
                latest = noneYet ? null : docs[^1];
                if (latest != null && (lastSeen == null || lastSeen.Value != latest.Value))
                {
                    lastSeen = latest;
                    settleUntil = DateTime.UtcNow.AddMilliseconds(SettleMs);   // 出现新文档即重置结算窗口
                }
                done = latest != null && finished.Contains(latest.Value);
                failedHard = latest != null && failed.Contains(latest.Value);
                if (done) settled = latest;
            }

            // 始终认领不到主文档（帧/加载器口径异常）：尽早失败，不空耗整个超时
            if (noneYet && (DateTime.UtcNow - started).TotalMilliseconds > 3000) return null;

            if (DateTime.UtcNow >= settleUntil)
            {
                Trace?.Invoke($"settleWindowPassed docs={docs.Count} settled={settled?.Value} failedHard={failedHard}");
                if (failedHard) return null;    // 最后一个文档失败且窗口内无后继 → 真失败
                if (settled != null) return settled;
            }
            try { await Task.Delay(120, token).ConfigureAwait(false); }
            catch (OperationCanceledException) { break; }
        }
        return settled;
    }
}
