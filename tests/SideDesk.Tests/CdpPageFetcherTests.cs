using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Threading.Tasks;
using SideDesk.Services;
using Xunit;

namespace SideDesk.Tests
{
    /// <summary>
    /// CDP 兜底抓取集成测试（issue #49）：起真实 headless 浏览器，验证「导航 + getResponseBody」
    /// 真能取回 HTML 与二进制图标（单测用假抓取器只能证明降级逻辑，证明不了 CDP 管线本身）。
    ///
    /// 默认跳过（Category=Integration）——需要本机浏览器与进程启动权限：
    ///   dotnet test tests/SideDesk.Tests --filter Category=Integration
    /// 无 Edge/Chrome 时用例直接返回（不误判为失败）。
    /// </summary>
    [Trait("Category", "Integration")]
    [Collection("PomodoroServiceSeam")]   // 用例内改写 FaviconService.DirOverride，与 FaviconServiceTests 串行防互踩（#123 同族）
    public class CdpPageFetcherTests : IDisposable
    {
        private const string DeepSeek = "https://chat.deepseek.com/";

        // 2×2 真 PNG（74 字节，可被 WPF 解码）：只造魔数不造内容的假字节会让"能解码"验成假阴性
        private static readonly byte[] Png =
        {
            0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00, 0x00, 0x00, 0x0D, 0x49, 0x48, 0x44, 0x52,
            0x00, 0x00, 0x00, 0x02, 0x00, 0x00, 0x00, 0x02, 0x08, 0x02, 0x00, 0x00, 0x00, 0xFD, 0xD4, 0x9A,
            0x73, 0x00, 0x00, 0x00, 0x11, 0x49, 0x44, 0x41, 0x54, 0x78, 0x9C, 0x63, 0xF8, 0xCF, 0xC0, 0xC0,
            0xF0, 0x1F, 0x8C, 0x80, 0x18, 0x00, 0x1D, 0xF0, 0x03, 0xFD, 0xD3, 0xD0, 0x7D, 0x26, 0x00, 0x00,
            0x00, 0x00, 0x49, 0x45, 0x4E, 0x44, 0xAE, 0x42, 0x60, 0x82,
        };

        private readonly string _profile = Path.Combine(Path.GetTempPath(), "sidedesk-cdp-test-" + Guid.NewGuid().ToString("N"));
        private Process? _browser;
        private StubHttpServer? _server;

        public void Dispose()
        {
            try { if (_browser is { HasExited: false }) _browser.Kill(entireProcessTree: true); } catch { }
            _server?.Dispose();
            try { Directory.Delete(_profile, true); } catch { }
        }

        private static string? FindBrowserExe()
        {
            var candidates = new[]
            {
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Microsoft", "Edge", "Application", "msedge.exe"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Microsoft", "Edge", "Application", "msedge.exe"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Google", "Chrome", "Application", "chrome.exe"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Google", "Chrome", "Application", "chrome.exe"),
            };
            foreach (var c in candidates) if (File.Exists(c)) return c;
            return null;
        }

        private static int FreePort()
        {
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            listener.Stop();
            return port;
        }

        /// <summary>起 headless 浏览器（参数对齐 DataPollingService 的隐藏浏览器）并等 CDP 就绪。</summary>
        private async Task<int> StartBrowserAsync(string exe)
        {
            int port = FreePort();
            var psi = new ProcessStartInfo(exe) { UseShellExecute = false, CreateNoWindow = true };
            foreach (var arg in new[]
            {
                "--headless=new", $"--remote-debugging-port={port}", $"--user-data-dir={_profile}",
                "--no-first-run", "--no-default-browser-check", "--disable-extensions",
                "--user-agent=Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/153.0.0.0 Safari/537.36",
                "about:blank",
            }) psi.ArgumentList.Add(arg);
            _browser = Process.Start(psi)!;

            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(3) };
            var deadline = DateTime.UtcNow.AddSeconds(25);
            while (DateTime.UtcNow < deadline)
            {
                try
                {
                    var version = await http.GetStringAsync($"http://127.0.0.1:{port}/json/version");
                    if (version.Contains("webSocketDebuggerUrl")) return port;
                }
                catch { /* 未就绪，继续等 */ }
                await Task.Delay(300);
            }
            throw new InvalidOperationException($"浏览器 CDP 未在 25s 内就绪（{exe}，端口 {port}）");
        }

        /// <summary>把 CDP 事件流落盘（固定路径，测试后直接读），返回日志路径。</summary>
        private static string StartTrace()
        {
            var path = Path.Combine(Path.GetTempPath(), "cdp-trace.log");
            try { File.Delete(path); } catch { }
            CdpPageFetcher.Trace = line => { try { File.AppendAllText(path, line + Environment.NewLine); } catch { } };
            return path;
        }

        [Fact]
        public async Task 本地站点_HTML与二进制图标均可经CDP取回()
        {
            var exe = FindBrowserExe();
            if (exe == null) return;   // 无浏览器：跳过（不是失败）

            _server = new StubHttpServer(req => req.Path.StartsWith("/icon")
                ? ("image/png", Png)
                : ("text/html", Encoding.UTF8.GetBytes("<head><link rel=\"apple-touch-icon\" href=\"/icon.png\" sizes=\"180x180\"></head>")));
            var port = await StartBrowserAsync(exe);
            CdpPageFetcher.PortOverride = port;
            StartTrace();
            try
            {
                var page = await CdpPageFetcher.TryFetchAsync(_server.BaseUrl, timeoutMs: 20000);
                Assert.NotNull(page);
                var html = Encoding.UTF8.GetString(page!.Bytes);
                Assert.Contains("apple-touch-icon", html);
                Assert.Equal(_server.BaseUrl + "icon.png", FaviconService.ParseFaviconLink(html, _server.BaseUrl));

                var icon = await CdpPageFetcher.TryFetchAsync(_server.BaseUrl + "icon.png", timeoutMs: 20000);
                Assert.NotNull(icon);
                Assert.Equal(Png, icon!.Bytes);   // 二进制走 base64 分支，字节需完全一致
            }
            finally { CdpPageFetcher.PortOverride = 0; CdpPageFetcher.Trace = null; }
        }

        [Fact]
        public async Task 本地站点_反爬门站点_整链兜底落真图标()
        {
            var exe = FindBrowserExe();
            if (exe == null) return;

            // 复刻 deepseek 实测形态（2026-09 取证）：整站被反爬门挡住（无 cookie 只见挑战壳，
            // 挑战壳 JS 置 cookie 后自刷新），真页面同时声明 180×180 apple-touch-icon(PNG)
            // 与一个 rel=icon 的 SVG（且被错标成 type=image/x-icon），图标本身也要过门。
            var png = Png;
            var svg = Encoding.UTF8.GetBytes("<svg xmlns=\"http://www.w3.org/2000/svg\"></svg>");
            var gate = Encoding.UTF8.GetBytes("<html><body>gate<script>document.cookie='pass=1;path=/';location.reload()</script></body></html>");
            var realPage = Encoding.UTF8.GetBytes(
                "<head><link rel=\"apple-touch-icon\" sizes=\"180x180\" href=\"/icon-180.png\">"
                + "<link rel=\"icon\" type=\"image/x-icon\" href=\"/favicon.svg\"></head>");
            _server = new StubHttpServer(req =>
            {
                var passed = req.HasCookie("pass");
                if (req.Path.StartsWith("/icon-180.png")) return passed ? ("image/png", png) : ("text/html", gate);
                if (req.Path.StartsWith("/favicon.svg")) return passed ? ("image/svg+xml", svg) : ("text/html", gate);
                return passed ? ("text/html", realPage) : ("text/html", gate);
            });

            var port = await StartBrowserAsync(exe);
            CdpPageFetcher.PortOverride = port;
            var cacheDir = Path.Combine(Path.GetTempPath(), "sidedesk-cdp-chain-" + Guid.NewGuid().ToString("N"));
            FaviconService.DirOverride = cacheDir;
            FaviconService.ResetCacheForTests();
            var tracePath = StartTrace();
            try
            {
                var path = await FaviconService.FetchFaviconAsync(_server.BaseUrl);

                Assert.True(path != null,
                    "整链未落到图标；服务端请求流水：" + Environment.NewLine + string.Join(Environment.NewLine, _server.Log)
                    + Environment.NewLine + "CDP 事件轨迹：" + Environment.NewLine
                    + (File.Exists(tracePath) ? File.ReadAllText(tracePath) : "<空>"));
                Assert.EndsWith(".png", path!);                 // 选中 180×180 PNG，而非同页声明的 SVG
                Assert.Equal(png, File.ReadAllBytes(path!));    // 字节来自过门后的浏览器兜底取回
                Assert.NotNull(FaviconService.LoadFileIcon(path!));
            }
            finally
            {
                FaviconService.DirOverride = null;
                FaviconService.ResetCacheForTests();
                CdpPageFetcher.PortOverride = 0;
                CdpPageFetcher.Trace = null;
            }
        }

        [Fact]
        public async Task 真实站点_整链兜底_直连抓不到的站点也能落真图标()
        {
            var exe = FindBrowserExe();
            if (exe == null) return;

            var port = await StartBrowserAsync(exe);
            CdpPageFetcher.PortOverride = port;
            var cacheDir = Path.Combine(Path.GetTempPath(), "sidedesk-cdp-fav-" + Guid.NewGuid().ToString("N"));
            FaviconService.DirOverride = cacheDir;
            FaviconService.ResetCacheForTests();
            try
            {
                // 直连对 chat.deepseek.com 返回 202 空体（TLS 指纹反爬）——正是 issue #49 的现场
                var path = await FaviconService.FetchFaviconAsync(DeepSeek);
                if (path == null)
                {
                    // 全新 profile 的 headless 首访可能仍被 WAF 拦（真实用户 profile 有 token cookie）：
                    // 记为跳过而不判失败，避免把站点风控误当功能缺陷；直连探针用于区分网络不通与反爬
                    string probe;
                    try
                    {
                        using var h = new HttpClient { Timeout = TimeSpan.FromSeconds(8) };
                        var resp = await h.GetAsync(DeepSeek);
                        probe = $"status={(int)resp.StatusCode} len={(await resp.Content.ReadAsByteArrayAsync()).Length}";
                    }
                    catch (Exception ex) { probe = "exception=" + ex.GetType().Name + ": " + ex.Message; }
                    File.WriteAllText(Path.Combine(Path.GetTempPath(), "cdp-deepseek-result.txt"),
                        $"SKIP 直连探针：{probe}");
                    return;
                }

                File.WriteAllText(Path.Combine(Path.GetTempPath(), "cdp-deepseek-result.txt"),
                    $"OK path={path} bytes={new FileInfo(path).Length}");
                Assert.True(File.Exists(path), "兜底成功应落盘");
                Assert.NotNull(FaviconService.LoadFileIcon(path));   // 能解码才是真图标（非 HTML 防爬页）
            }
            finally
            {
                FaviconService.CdpFetchOverride = url => CdpPageFetcher.TryFetchAsync(url);
                FaviconService.DirOverride = null;
                FaviconService.ResetCacheForTests();
                CdpPageFetcher.PortOverride = 0;
            }
        }

        [Fact]
        public async Task 本地站点_JS挑战页自刷新_取刷新后的真页面()
        {
            var exe = FindBrowserExe();
            if (exe == null) return;

            // 模拟 WAF 挑战页：首屏是壳，JS 解出 token 后自刷新到真页面（deepseek 实机形态的本地复刻）
            _server = new StubHttpServer(req => req.Path.StartsWith("/real")
                ? ("text/html", Encoding.UTF8.GetBytes("<head><link rel=\"icon\" href=\"/icon.png\" sizes=\"180x180\"></head>"))
                : ("text/html", Encoding.UTF8.GetBytes("<html><body>challenge<script>location.href='/real'</script></body></html>")));
            var port = await StartBrowserAsync(exe);
            CdpPageFetcher.PortOverride = port;
            var tracePath = StartTrace();
            try
            {
                var page = await CdpPageFetcher.TryFetchAsync(_server.BaseUrl, timeoutMs: 20000);

                Assert.True(page != null,
                    "未取到页面；CDP 事件轨迹：" + Environment.NewLine
                    + (File.Exists(tracePath) ? File.ReadAllText(tracePath) : "<空>"));
                var html = Encoding.UTF8.GetString(page!.Bytes);
                Assert.Contains("icon.png", html);                    // 取到的是自刷新后的真页面
                Assert.DoesNotContain("location.href='/real'", html); // 而非挑战壳
            }
            finally { CdpPageFetcher.PortOverride = 0; CdpPageFetcher.Trace = null; }
        }
    }
}
