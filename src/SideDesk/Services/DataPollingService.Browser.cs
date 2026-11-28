using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using ChromeProtocol.Domains;
using ChromeProtocol.Runtime.Messaging.WebSockets;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Win32;
using SideDesk.Models;


namespace SideDesk.Services;

/// <summary>数据轮询：浏览器连接、隐藏窗启动与 CDP 工具（#333 从主文件拆出）。</summary>
public partial class DataPollingService
{
    private async Task<BrowserConnection?> GetOrCreateConnectionAsync(DataDashboardItem item, Settings appSettings, bool forceLaunch = false)
    {
        var key = GetConnectionKey(item);

        // 快速检查：已有连接且存活
        lock (_connections)
        {
            if (_connections.TryGetValue(key, out var existing) && existing.Client != null)
                return existing;
        }

        await _connectLock.WaitAsync();
        try
        {
            // 双重检查
            lock (_connections)
            {
                if (_connections.TryGetValue(key, out var existing) && existing.Client != null)
                    return existing;
            }

            SetConnectionState(key, ConnectionState.Connecting);

            // 解析浏览器配置
            var (exePath, userDataDir, port) = ResolveBrowserConfig(item, appSettings);

            // 尝试连接已运行的浏览器（经全局守卫：同端口已有连接尝试进行中则复用，避免重复弹窗）
            var client = await CdpConnectGuard.ConnectAsync(port, () => ConnectBrowserAsync(port));
            if (client != null)
            {
                var conn = new BrowserConnection { Key = key, Client = client, Port = port, State = ConnectionState.Connected };
                lock (_connections) { _connections[key] = conn; }
                SetConnectionState(key, ConnectionState.Connected);
                Framework.RuntimeLog.Debug($"[DataPolling] ✓ browser connected: {key}, port={port}");
                return conn;
            }

            // 连接失败 → 自动启动隐藏浏览器（每会话只自动尝试一次，失败后不再反复拉起浏览器实例）
            if (!appSettings.EnableAutoLaunchHiddenBrowser || string.IsNullOrEmpty(exePath))
            {
                SetConnectionState(key, ConnectionState.Error);
                return null;
            }

            var hiddenLaunchKey = $"hiddenlaunch|{key}";
            var allowLaunch = forceLaunch || _autoLaunchDone.TryAdd(hiddenLaunchKey, 0);
            if (forceLaunch) _autoLaunchDone[hiddenLaunchKey] = 0;
            if (!allowLaunch)
            {
                SetConnectionState(key, ConnectionState.Error);
                Framework.RuntimeLog.Debug($"[DataPolling] ↷ hidden browser {key} already auto-launched once, no relaunch after failure");
                return null;
            }

            var launched = await LaunchHiddenBrowserAsync(key, exePath, userDataDir, port, item.TargetUrl, appSettings);
            if (launched != null)
            {
                SetConnectionState(key, ConnectionState.Connected);
                return launched;
            }

            SetConnectionState(key, ConnectionState.Error);
            return null;
        }
        finally
        {
            _connectLock.Release();
        }
    }

    /// <summary>
    /// 解析数据项对应的浏览器配置（exe路径、userData目录、CDP端口）
    /// </summary>
    private (string exePath, string userDataDir, int port) ResolveBrowserConfig(DataDashboardItem item, Settings appSettings)
    {
        // 默认浏览器（未指定 BrowserId）
        if (string.IsNullOrEmpty(item.BrowserId))
        {
            var defaultExe = FindDefaultBrowserExe();
            return (defaultExe, "", appSettings.CdpDebugPort);
        }

        // 指定了浏览器：从 ProgramRegistry 查找
        var registry = _programRegistry;
        var browser = registry.Browsers.FirstOrDefault(b => b.Id == item.BrowserId);
        if (browser == null)
            return (FindDefaultBrowserExe(), "", appSettings.CdpDebugPort);

        var exePath = browser.ExePath;
        var userDataDir = "";

        // 解析 Profile（userData 目录）
        if (!string.IsNullOrEmpty(item.ProfileId))
        {
            var profile = browser.Profiles.FirstOrDefault(p => p.Id == item.ProfileId);
            if (profile != null)
                userDataDir = profile.Directory;
        }

        // 为该浏览器分配独立端口（从 9300 起）
        var port = AllocatePort(item.BrowserId, item.ProfileId);
        return (exePath, userDataDir, port);
    }

    // 端口分配记录: key = browserId_profileId
    private readonly Dictionary<string, int> _allocatedPorts = new();

    /// <summary>为指定浏览器+Profile 分配固定端口</summary>
    private int AllocatePort(string browserId, string? profileId)
    {
        var key = $"{browserId}_{profileId ?? ""}";
        lock (_allocatedPorts)
        {
            if (_allocatedPorts.TryGetValue(key, out int existing))
                return existing;
            var port = _nextAutoPort++;
            if (_nextAutoPort > 9399) _nextAutoPort = 9300;
            _allocatedPorts[key] = port;
            return port;
        }
    }

    /// <summary>查找系统默认浏览器 exe 路径（从注册表 UserChoice 读取）</summary>
    public static string FindDefaultBrowserExe()
    {
        try
        {
            // 读取 Windows 默认浏览器 ProgId（如 MSEdgeHTM、ChromeHTML）
            using var userChoice = Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\Shell\Associations\UrlAssociations\http\UserChoice");
            var progId = userChoice?.GetValue("ProgId")?.ToString();
            if (!string.IsNullOrEmpty(progId))
            {
                // 从 HKCR\<ProgId>\shell\open\command 解析 exe 路径
                using var cmdKey = Registry.ClassesRoot.OpenSubKey($@"{progId}\shell\open\command");
                var cmd = cmdKey?.GetValue(null)?.ToString();
                if (!string.IsNullOrEmpty(cmd))
                {
                    // 命令格式: "C:\...\msedge.exe" -- "%1" 或 C:\...\msedge.exe "%1"
                    var exePath = cmd.StartsWith("\"")
                        ? cmd.Substring(1, cmd.IndexOf('"', 1) - 1)
                        : cmd.Split(' ')[0];
                    if (File.Exists(exePath))
                        return exePath;
                }
            }
        }
        catch (Exception ex)
        {
            Framework.RuntimeLog.Debug($"[DataPolling] failed to read default browser: {ex.Message}");
        }

        // 兜底：Edge 优先（Windows 自带）
        var candidates = new[]
        {
            @"C:\Program Files\Microsoft\Edge\Application\msedge.exe",
            @"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe",
            @"C:\Program Files\Google\Chrome\Application\chrome.exe",
            @"C:\Program Files (x86)\Google\Chrome\Application\chrome.exe"
        };
        return candidates.FirstOrDefault(File.Exists) ?? "";
    }

    /// <summary>
    /// 启动隐藏浏览器（headless 或 hidden 窗口模式）。
    /// 注：headless Chrome 可能只监听 IPv6 回环，连接侧已由 DiscoverWsUrisAsync 双栈探测兼容。
    /// </summary>
    private async Task<BrowserConnection?> LaunchHiddenBrowserAsync(string key, string exePath, string userDataDir, int port, string url, Settings appSettings)
    {
        // 如果未指定 userData 目录，使用专属目录避免与用户浏览器冲突
        if (string.IsNullOrEmpty(userDataDir))
        {
            userDataDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "SideDesk", "HeadlessProfile", key.Replace("_", "-"));
            Directory.CreateDirectory(userDataDir);
        }

        var mode = appSettings.HiddenBrowserMode;
        string args;
        if (mode == "headless")
        {
            args = $"--headless=new --user-agent=\"{FaviconService.NormalUserAgent}\" --remote-debugging-port={port} --user-data-dir=\"{userDataDir}\" --no-first-run --no-default-browser-check --disable-extensions \"{url}\""; // #51：headless 默认 UA 含 HeadlessChrome，部分站点边缘层直接 403
        }
        else
        {
            args = $"--remote-debugging-port={port} --user-data-dir=\"{userDataDir}\" --no-first-run --no-default-browser-check \"{url}\"";
        }

        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = exePath,
                Arguments = args,
                UseShellExecute = false,
                CreateNoWindow = mode == "headless",
                WindowStyle = mode == "headless" ? ProcessWindowStyle.Hidden : ProcessWindowStyle.Minimized
            };

            Framework.RuntimeLog.Debug($"[DataPolling] launching hidden browser: {exePath} {args}");
            Process? process;
            lock (_lifecycleLock)
            {
                if (_disposed) return null;
                process = Process.Start(psi);
                if (process != null) _launchedBrowserProcesses.Add(process);
            }
            if (process == null) return null;

            // 等待 CDP 就绪并直接建立正式连接（全程只建立 1 条连接，
            // 避免“就绪探测 + 正式连接”重复建连触发多次浏览器弹窗）
            var client = await ConnectWhenReadyAsync(port, TimeSpan.FromSeconds(15));
            if (client == null)
            {
                Framework.RuntimeLog.Debug($"[DataPolling] ✗ CDP ready timeout, port={port}");
                try { process.Kill(); } catch { }
                return null;
            }

            var conn = new BrowserConnection
            {
                Key = key,
                Client = client,
                Port = port,
                LaunchedProcess = process,
                State = ConnectionState.Connected
            };
            bool accepted;
            lock (_lifecycleLock)
            {
                accepted = !_disposed;
                if (accepted) lock (_connections) { _connections[key] = conn; }
            }
            if (!accepted)
            {
                client.Dispose();
                try { process.Kill(); }
                catch (Exception ex) { Framework.RuntimeLog.Debug($"[DataPolling] failed to stop browser after shutdown: {ex.Message}"); }
                return null;
            }
            Framework.RuntimeLog.Debug($"[DataPolling] ✓ hidden browser launched: {key}, port={port}, mode={mode}");
            return conn;
        }
        catch (Exception ex)
        {
            Framework.RuntimeLog.Debug($"[DataPolling] ✗ failed to launch hidden browser: {ex.Message}");
            return null;
        }
    }

    /// <summary>
    /// 等待 CDP 端口就绪，并直接返回成功连接的客户端。
    /// 探测成功的那条连接直接作为正式连接复用，全程只建立 1 条连接，
    /// 避免重复建连触发多次浏览器“允许远程调试”弹窗。
    /// </summary>
    private static async Task<DefaultProtocolClient?> ConnectWhenReadyAsync(int port, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            // headless Chrome 150 可能只监听 IPv6，且需带 GUID 的完整路径，逐个候选尝试
            foreach (var wsUri in await CdpBrowserService.DiscoverWsUrisAsync(port))
            {
                var client = new DefaultProtocolClient(wsUri, NullLogger.Instance);
                try
                {
                    using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                    await client.ConnectAsync(cts.Token);
                    var n = Interlocked.Increment(ref _totalConnections);
                    Framework.RuntimeLog.Debug($"[DataPolling] ★ CDP connection #{n} established (hidden browser ready): {wsUri}");
                    return client; // 连接成功，直接复用，不 Dispose
                }
                catch
                {
                    client.Dispose();
                }
            }
            await Task.Delay(500);
        }
        return null;
    }

    /// <summary>通过 WebSocket CDP 连接到浏览器（兼容 IPv4/IPv6 双栈与带 GUID 路径）</summary>
    private static async Task<DefaultProtocolClient?> ConnectBrowserAsync(int port)
    {
        foreach (var wsUri in await CdpBrowserService.DiscoverWsUrisAsync(port))
        {
            var client = new DefaultProtocolClient(wsUri, NullLogger.Instance);
            try
            {
                // 超时适当放宽：Edge “允许远程调试”弹窗需用户手动确认，太短会在确认前超时重试、叠加弹窗
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                await client.ConnectAsync(cts.Token);
                var n = Interlocked.Increment(ref _totalConnections);
                Framework.RuntimeLog.Debug($"[DataPolling] ★ CDP connection #{n} established (attaching to running browser): {wsUri}");
                return client;
            }
            catch (Exception ex)
            {
                Framework.RuntimeLog.Debug($"[DataPolling] connection to {wsUri} failed: {ex.Message}");
                client.Dispose();
            }
        }
        return null;
    }

    /// <summary>查找本服务记录过的 app 模式页面（按 URL 匹配并校验 target 仍存活，失效记录顺手清理）</summary>
    private static async Task<Target.TargetIDType?> FindRecordedAppTargetAsync(DefaultProtocolClient client, string url)
    {
        List<(DefaultProtocolClient client, Target.TargetIDType targetId, string url)> snapshot;
        lock (_openedAppTargetsLock)
        {
            snapshot = _openedAppTargets.Where(t => t.client == client && UrlMatches(t.url, url)).ToList();
        }
        if (snapshot.Count == 0) return null;
        try
        {
            var result = await client.SendCommandAsync(Target.GetTargets());
            foreach (var rec in snapshot)
            {
                if (result.TargetInfos.Any(t => t.TargetId == rec.targetId)) return rec.targetId;
                // target 已不存在（窗口被关闭）→ 移除失效记录
                lock (_openedAppTargetsLock)
                {
                    _openedAppTargets.RemoveAll(t => t.client == rec.client && t.targetId == rec.targetId && t.url == rec.url);
                }
            }
        }
        catch { }
        return null;
    }

    /// <summary>查找匹配 URL 的 page Tab（含重定向归属判定：登录跳转页的回调参数指向目标 URL 也算；单 Tab 兜底）</summary>
    private static async Task<Target.TargetIDType?> FindTabByUrlAsync(DefaultProtocolClient client, string url)
    {
        var result = await client.SendCommandAsync(Target.GetTargets());
        var pages = result.TargetInfos.Where(t => t.Type == "page").ToList();

        foreach (var tab in pages)
        {
            if (PageBelongsToUrl(tab.Url, url))
                return tab.TargetId;
        }

        if (pages.Count == 1) return pages[0].TargetId;
        return null;
    }

    /// <summary>查找 URL 严格匹配的 page Tab（不做单 Tab 兜底，供复用显示已打开窗口，避免误切无关窗口）</summary>
    private static async Task<Target.TargetIDType?> FindTabByUrlStrictAsync(DefaultProtocolClient client, string url)
    {
        var result = await client.SendCommandAsync(Target.GetTargets());
        foreach (var tab in result.TargetInfos)
        {
            if (tab.Type != "page") continue;
            if (string.IsNullOrEmpty(tab.Url)) continue;
            if (PageBelongsToUrl(tab.Url, url))
                return tab.TargetId;
        }
        return null;
    }

    /// <summary>判定页面是否属于目标 URL：URL 前缀匹配，或登录重定向页的回调参数
    /// （oauth_callback/redirect_uri/return_to/redirect/next）携带目标 URL（页面 URL 被重定向改写的场景）</summary>
    private static bool PageBelongsToUrl(string? pageUrl, string targetUrl)
    {
        if (string.IsNullOrEmpty(pageUrl)) return false;
        if (UrlMatches(pageUrl, targetUrl)) return true;
        if (!Uri.TryCreate(pageUrl, UriKind.Absolute, out var uri) || string.IsNullOrEmpty(uri.Query)) return false;
        foreach (var kv in uri.Query.TrimStart('?').Split('&'))
        {
            var eq = kv.IndexOf('=');
            if (eq <= 0) continue;
            var name = kv.Substring(0, eq);
            if (!string.Equals(name, "oauth_callback", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(name, "redirect_uri", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(name, "return_to", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(name, "redirect", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(name, "next", StringComparison.OrdinalIgnoreCase))
                continue;
            try
            {
                var val = Uri.UnescapeDataString(kv.Substring(eq + 1));
                if (UrlMatches(val, targetUrl)) return true;
            }
            catch { }
        }
        return false;
    }

    /// <summary>在已连接的浏览器中新建 Tab 并导航到 URL</summary>
    private static async Task<Target.TargetIDType?> CreateTabAsync(DefaultProtocolClient client, string url)
    {
        try
        {
            var result = await client.SendCommandAsync(Target.CreateTarget(url));
            Framework.RuntimeLog.Debug($"[DataPolling] new tab: {url} -> {result.TargetId}");
            await Task.Delay(2000); // 等待页面加载
            return result.TargetId;
        }
        catch (Exception ex)
        {
            Framework.RuntimeLog.Debug($"[DataPolling] ✗ failed to create tab: {ex.Message}");
            return null;
        }
    }


    /// <summary>探测浏览器默认的 User Data 目录</summary>
    private static string DetectDefaultUserDataDir(string browserExePath)
    {
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var browserName = Path.GetFileNameWithoutExtension(browserExePath).ToLower();

        if (browserName.Contains("chrome"))
            return Path.Combine(localAppData, "Google", "Chrome", "User Data");
        if (browserName.Contains("edge") || browserName.Contains("msedge"))
            return Path.Combine(localAppData, "Microsoft", "Edge", "User Data");
        if (browserName.Contains("brave"))
            return Path.Combine(localAppData, "BraveSoftware", "Brave-Browser", "User Data");

        return "";
    }

    /// <summary>导航已有 Tab 到 URL（用于自启动浏览器）</summary>
    private static async Task<Target.TargetIDType?> NavigateToUrlAsync(DefaultProtocolClient client, string url)
    {
        try
        {
            // 获取第一个 page target
            var result = await client.SendCommandAsync(Target.GetTargets());
            var page = result.TargetInfos.FirstOrDefault(t => t.Type == "page");
            if (page == null) return await CreateTabAsync(client, url);

            var attachResult = await client.SendCommandAsync(Target.AttachToTarget(page.TargetId, Flatten: true));
            var sessionId = attachResult.SessionId.Value;
            await client.SendCommandAsync(Page.Navigate(url), sessionId: sessionId);
            await Task.Delay(3000); // 等待页面加载
            return page.TargetId;
        }
        catch (Exception ex)
        {
            Framework.RuntimeLog.Debug($"[DataPolling] ✗ navigation failed: {ex.Message}");
            return null;
        }
    }

    /// <summary>Attach 到 Target 并执行 JS 获取元素文本</summary>
    private static async Task<string> EvaluateOnTargetAsync(DefaultProtocolClient client, Target.TargetIDType targetId, string selectorType, string selector)
    {
        var attachResult = await client.SendCommandAsync(Target.AttachToTarget(targetId, Flatten: true));
        var sessionId = attachResult.SessionId.Value;

        var jsExpression = BuildExtractJs(selectorType, selector);
        var evalResult = await client.SendCommandAsync(
            Runtime.Evaluate(jsExpression, ReturnByValue: true, AwaitPromise: true),
            sessionId: sessionId);

        if (evalResult.ExceptionDetails != null)
            Framework.RuntimeLog.Debug($"[DataPolling] ✗ JS exception: {evalResult.ExceptionDetails.Text}");

        var value = evalResult.Result?.Value?.ToString();
        return string.IsNullOrWhiteSpace(value) ? "--" : value;
    }

    /// <summary>构建取值 JS 表达式（xpath/css/regex/js 四种；空类型回退旧版自动识别）</summary>
    private static string BuildExtractJs(string selectorType, string selector)
    {
        var escaped = selector.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\n", "\\n").Replace("\r", "\\r");
        switch ((selectorType ?? "").ToLowerInvariant())
        {
            case "xpath":
                return $"(function(){{ var r = document.evaluate(\"{escaped}\", document, null, XPathResult.FIRST_ORDERED_NODE_TYPE, null); return r.singleNodeValue ? r.singleNodeValue.textContent.trim() : '--'; }})()";
            case "css":
                return $"(function(){{ var el = document.querySelector(\"{escaped}\"); return el ? el.textContent.trim() : '--'; }})()";
            case "regex":
                // 对页面可见文本做正则匹配：优先返回第一个捕获组，否则整体匹配
                return $"(function(){{ try {{ var m = document.body.innerText.match(new RegExp(\"{escaped}\")); return m ? (m[1] !== undefined ? m[1] : m[0]).trim() : '--'; }} catch(e) {{ return '--'; }} }})()";
            case "js":
                // 用户脚本经 CDP Runtime.evaluate 执行取数（可返回值或 Promise）
                return $"(function(){{ try {{ var v = new Function(\"{escaped}\")(); return (v === undefined || v === null) ? '--' : String(v); }} catch(e) {{ return '--'; }} }})()";
            default:
                // 旧版模板无类型：开头斜杠自动识别为 XPath，否则 CSS
                return selector.TrimStart().StartsWith("/")
                    ? BuildExtractJs("xpath", selector)
                    : BuildExtractJs("css", selector);
        }
    }

}
