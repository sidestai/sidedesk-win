using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using SideDesk.Services;
using Xunit;

namespace SideDesk.Tests
{
    /// <summary>favicon 抓取/解码修复（issue #42）：HTML 伪装检测、大尺寸优先、多帧 ICO 选最大帧</summary>
    [Collection("PomodoroServiceSeam")]   // 用例内改写 FaviconService.DirOverride/缓存静态，与 CdpPageFetcherTests 串行防互踩（#123 同族）
    public class FaviconServiceTests : IDisposable
    {
        private readonly string _dir = Path.Combine(Path.GetTempPath(), "sidedesk-favicon-test-" + Guid.NewGuid().ToString("N"));

        public FaviconServiceTests() => Directory.CreateDirectory(_dir);
        public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

        // ---------- GuessExt:魔数与伪装检测 ----------

        [Theory]
        [InlineData(new byte[] { 0x89, 0x50, 0x4E, 0x47 }, "https://x/a.ico", ".png")]   // PNG 魔数优先于 URL 后缀
        [InlineData(new byte[] { 0xFF, 0xD8, 0xFF }, "https://x/a", ".jpg")]
        [InlineData(new byte[] { (byte)'G', (byte)'I', (byte)'F', (byte)'8', (byte)'9', (byte)'a' }, "https://x/a", ".gif")]
        [InlineData(new byte[] { 0, 0, 1, 0, 4, 0 }, "https://x/favicon.ico", ".ico")]    // 真 ICO 魔数
        public void 魔数识别(byte[] bytes, string url, string expected)
            => Assert.Equal(expected, FaviconService.GuessExt(url, bytes));

        [Theory]
        [InlineData("<!DOCTYPE html><html>404</html>")]   // HTML 错误页（200 返回）——曾被存成 .ico
        [InlineData("  \r\n<html>blocked</html>")]        // 带空白前缀的 HTML
        public void HTML伪装内容_返回null(string html)
            => Assert.Null(FaviconService.GuessExt("https://x/favicon.ico", Encoding.UTF8.GetBytes(html)));

        [Fact]
        public void 未知内容且URL非ico_返回null()
            => Assert.Null(FaviconService.GuessExt("https://x/icon?id=1", new byte[] { 0x01, 0x02, 0x03 })); // 无图片后缀且魔数不识

        [Fact]
        public void 未知内容但URL是ico_交给解码器()
            => Assert.Equal(".ico", FaviconService.GuessExt("https://x/favicon.ico", new byte[] { 0x01, 0x02, 0x03 }));

        // ---------- ParseFaviconLink:尺寸优先 ----------

        [Fact]
        public void 多icon声明_取最大sizes()
        {
            var html = "<head>"
                + "<link rel=\"icon\" href=\"/16.png\" sizes=\"16x16\">"
                + "<link rel=\"icon\" href=\"/180.png\" sizes=\"180x180\">"
                + "<link rel=\"icon\" href=\"/32.png\" sizes=\"32x32\">"
                + "</head>";
            Assert.Equal("https://x.com/180.png", FaviconService.ParseFaviconLink(html, "https://x.com/"));
        }

        [Fact]
        public void apple_touch_icon_参与竞选_可胜过小icon()
        {
            var html = "<head>"
                + "<link rel=\"icon\" href=\"/16.png\" sizes=\"16x16\">"
                + "<link rel=\"apple-touch-icon\" href=\"/180.png\" sizes=\"180x180\">"
                + "</head>";
            Assert.Equal("https://x.com/180.png", FaviconService.ParseFaviconLink(html, "https://x.com/"));
        }

        [Fact]
        public void 无sizes声明_仍是有效候选()
        {
            var html = "<head><link rel=\"icon\" href=\"/f.png\"></head>";
            Assert.Equal("https://x.com/f.png", FaviconService.ParseFaviconLink(html, "https://x.com/"));
        }

        [Fact]
        public void dataURI跳过_取下一个()
        {
            var html = "<head>"
                + "<link rel=\"icon\" href=\"data:image/png;base64,xxxx\">"
                + "<link rel=\"icon\" href=\"/real.png\" sizes=\"32x32\">"
                + "</head>";
            Assert.Equal("https://x.com/real.png", FaviconService.ParseFaviconLink(html, "https://x.com/"));
        }

        [Fact]
        public void 相对href_解析为绝对()
        {
            var html = "<head><link rel=\"shortcut icon\" href=\"img/fav.ico\"></head>";
            Assert.Equal("https://x.com/page/img/fav.ico", FaviconService.ParseFaviconLink(html, "https://x.com/page/")); // HTML 相对路径按当前页解析
        }

        // ---------- GetValidCachedOrPurge:坏缓存自愈(实机取证驱动) ----------

        [Fact]
        public void 坏缓存_不可解码_被清除且返回null()
        {
            FaviconService.DirOverride = _dir;
            FaviconService.ResetCacheForTests();
            try
            {
                // 伪造旧版遗留:HTML 内容存成 .ico(实机取证的原样形态)
                var bad = Path.Combine(_dir, "favicons", "https___chat_deepseek_com.ico");
                Directory.CreateDirectory(Path.GetDirectoryName(bad)!);
                File.WriteAllText(bad, "<!DOCTYPE html><html>anti-bot page</html>");
                File.WriteAllText(Path.Combine(_dir, "favicon-cache.json"),
                    "{\"https://chat.deepseek.com\": " + System.Text.Json.JsonSerializer.Serialize(bad) + "}");
                FaviconService.ResetCacheForTests();

                var got = FaviconService.GetValidCachedOrPurge("https://chat.deepseek.com");
                Assert.Null(got);                    // 不可解码 → null（调用方据此重抓）
                Assert.False(File.Exists(bad));      // 坏文件已删（否则永久占坑,heal 被短路）
            }
            finally { FaviconService.DirOverride = null; FaviconService.ResetCacheForTests(); }
        }

        [Fact]
        public void 好缓存_直接返回路径()
        {
            FaviconService.DirOverride = _dir;
            try
            {
                var ico = Path.Combine(AppContext.BaseDirectory, "fixtures", "multi-frame.ico");
                Directory.CreateDirectory(Path.Combine(_dir, "favicons"));
                var good = Path.Combine(_dir, "favicons", "ok.ico");
                File.Copy(ico, good, true);
                File.WriteAllText(Path.Combine(_dir, "favicon-cache.json"),
                    "{\"https://ok.example\": " + System.Text.Json.JsonSerializer.Serialize(good) + "}");
                FaviconService.ResetCacheForTests();

                Assert.Equal(good, FaviconService.GetValidCachedOrPurge("https://ok.example"));
            }
            finally { FaviconService.DirOverride = null; FaviconService.ResetCacheForTests(); }
        }

        // ---------- 多帧 ICO 解码:选最大帧 ----------

        [Fact]
        public void 多帧ICO_LoadFileIcon取最大帧()
        {
            // fixture 由 python(zlib 真压缩)生成:16×16 + 32×32 双 PNG 帧——手工 C# 拼 PNG 的 CRC/deflate 易错,
            // 二进制 fixture 比生成器可靠(与「测真工件而非复制品」同则)
            var ico = Path.Combine(AppContext.BaseDirectory, "fixtures", "multi-frame.ico");
            Assert.True(File.Exists(ico), "fixture 未拷贝到输出目录");
            var src = FaviconService.LoadFileIcon(ico);
            Assert.NotNull(src);
            Assert.Equal(32, src!.PixelWidth); // 修复前 BitmapImage 取第 0 帧(16)
        }

        // ---------- CDP 兜底降级链(issue #49):直连失败/被拒 → 真实浏览器取字节 ----------

        // 丢弃端口(RFC 863):连上去立即被拒,直连必失败且无等待——用它模拟"直连抓不到"的站点
        private const string DeadUrl = "http://127.0.0.1:9/";
        private static readonly byte[] PngBytes = { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3, 4 };

        private static CdpFetchResult Html(string s) => new(Encoding.UTF8.GetBytes(s));

        [Fact]
        public async Task 直连全失败_CDP兜底抓页面并解析图标入库()
        {
            FaviconService.DirOverride = _dir;
            var origin = FaviconService.CdpFetchOverride;
            var asked = new List<string>();
            try
            {
                FaviconService.CdpModeGateOverride = () => true;   // 无头测试无 App：CDP 模式闸注入
                FaviconService.CdpFetchOverride = url =>
                {
                    asked.Add(url);
                    return Task.FromResult<CdpFetchResult?>(url.EndsWith("/icon.png")
                        ? new CdpFetchResult(PngBytes)
                        : Html("<head><link rel=\"apple-touch-icon\" href=\"/icon.png\" sizes=\"180x180\"></head>"));
                };

                var path = await FaviconService.FetchFaviconAsync(DeadUrl);

                Assert.NotNull(path);
                Assert.EndsWith(".png", path!);
                Assert.Equal(PngBytes, File.ReadAllBytes(path!));       // 落盘的是 CDP 取回的真图标
                Assert.Contains("http://127.0.0.1:9/icon.png", asked);  // 页面声明的候选也走 CDP 取回
            }
            finally { FaviconService.CdpModeGateOverride = null; FaviconService.CdpFetchOverride = origin; FaviconService.DirOverride = null; FaviconService.ResetCacheForTests(); }
        }

        [Fact]
        public async Task 直连返回反爬HTML_判非图片_转CDP取真图标()
        {
            FaviconService.DirOverride = _dir;
            var origin = FaviconService.CdpFetchOverride;
            var asked = new List<string>();
            using var server = new StubHttpServer(req => req.Path.StartsWith("/icon")
                ? ("text/html", Encoding.UTF8.GetBytes("<html>anti-bot challenge</html>"))   // 图标 URL 直连拿到反爬页
                : ("text/html", Encoding.UTF8.GetBytes("<head><link rel=\"icon\" href=\"/icon.png\" sizes=\"180x180\"></head>")));
            try
            {
                FaviconService.CdpModeGateOverride = () => true;   // 无头测试无 App：CDP 模式闸注入
                FaviconService.CdpFetchOverride = url =>
                {
                    asked.Add(url);
                    return Task.FromResult<CdpFetchResult?>(new CdpFetchResult(PngBytes));
                };

                var path = await FaviconService.FetchFaviconAsync(server.BaseUrl);

                Assert.NotNull(path);
                Assert.EndsWith(".png", path!);
                Assert.Equal(PngBytes, File.ReadAllBytes(path!));
                Assert.Contains(server.BaseUrl + "icon.png", asked);    // 直连内容被拒后确实走了 CDP
            }
            finally { FaviconService.CdpModeGateOverride = null; FaviconService.CdpFetchOverride = origin; FaviconService.DirOverride = null; FaviconService.ResetCacheForTests(); }
        }

        [Fact]
        public async Task CDP也无浏览器_保持空占位_不写坏缓存()
        {
            FaviconService.DirOverride = _dir;
            var origin = FaviconService.CdpFetchOverride;
            try
            {
                FaviconService.CdpFetchOverride = _ => Task.FromResult<CdpFetchResult?>(null);

                Assert.Null(await FaviconService.FetchFaviconAsync(DeadUrl));
                Assert.False(Directory.Exists(Path.Combine(_dir, "favicons")),
                    "兜底同样失败时不应落任何文件（保持空占位，等下次重抓）");
            }
            finally { FaviconService.CdpModeGateOverride = null; FaviconService.CdpFetchOverride = origin; FaviconService.DirOverride = null; FaviconService.ResetCacheForTests(); }
        }

        [Fact]
        public async Task CDP取回的也是反爬页_判非图片_不落缓存()
        {
            FaviconService.DirOverride = _dir;
            var origin = FaviconService.CdpFetchOverride;
            try
            {
                FaviconService.CdpFetchOverride = _ => Task.FromResult<CdpFetchResult?>(Html("<html>blocked</html>"));

                Assert.Null(await FaviconService.FetchFaviconAsync(DeadUrl));
                Assert.False(Directory.Exists(Path.Combine(_dir, "favicons")),
                    "非图片内容被 GuessExt 拒绝后不得落盘（否则又是坏图标占坑）");
            }
            finally { FaviconService.CdpModeGateOverride = null; FaviconService.CdpFetchOverride = origin; FaviconService.DirOverride = null; FaviconService.ResetCacheForTests(); }
        }

        // ---------- 仅 SVG 图标站点：CDP 栅格化兜底(issue #50) ----------

        private static readonly byte[] SvgBytes = "<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 16 16\"><circle cx=\"8\" cy=\"8\" r=\"7\"/></svg>"u8.ToArray();

        [Fact]
        public async Task 仅SVG图标站点_栅格候选全灭_经CDP栅格化落盘PNG()
        {
            FaviconService.DirOverride = _dir;
            var originFetch = FaviconService.CdpFetchOverride;
            var originRaster = FaviconService.CdpSvgRasterOverride;
            var asked = new List<string>();
            // 站点只声明 SVG 图标：直连取到 .svg 字节被跳过，/favicon.ico 返回 HTML 伪装被拒
            using var server = new StubHttpServer(req => req.Path.EndsWith(".svg")
                ? ("image/svg+xml", SvgBytes)
                : ("text/html", Encoding.UTF8.GetBytes("<head><link rel=\"icon\" href=\"/icon.svg\"></head>")));
            try
            {
                FaviconService.CdpModeGateOverride = () => true;
                FaviconService.CdpFetchOverride = _ => Task.FromResult<CdpFetchResult?>(null);   // 无栅格候选可取
                FaviconService.CdpSvgRasterOverride = url =>
                {
                    asked.Add(url);
                    return Task.FromResult<byte[]?>(PngBytes);   // 假栅格化器：返回合法 PNG 魔数字节
                };

                var path = await FaviconService.FetchFaviconAsync(server.BaseUrl);

                Assert.NotNull(path);
                Assert.EndsWith(".png", path!);
                Assert.Equal(PngBytes, File.ReadAllBytes(path!));        // 落盘的是栅格化产物，可解码
                Assert.Contains(server.BaseUrl + "icon.svg", asked);     // 确实把 SVG 候选交给栅格化
            }
            finally { FaviconService.CdpModeGateOverride = null; FaviconService.CdpFetchOverride = originFetch; FaviconService.CdpSvgRasterOverride = originRaster; FaviconService.DirOverride = null; FaviconService.ResetCacheForTests(); }
        }

        [Fact]
        public async Task SVG栅格化也失败_保持空占位_不落缓存()
        {
            FaviconService.DirOverride = _dir;
            var originRaster = FaviconService.CdpSvgRasterOverride;
            try
            {
                FaviconService.CdpSvgRasterOverride = _ => Task.FromResult<byte[]?>(null);

                Assert.Null(await FaviconService.FetchFaviconAsync(DeadUrl));
                Assert.False(Directory.Exists(Path.Combine(_dir, "favicons")),
                    "SVG 兜底失败时同样不得落盘（与栅格候选失败同语义）");
            }
            finally { FaviconService.CdpModeGateOverride = null; FaviconService.CdpSvgRasterOverride = originRaster; FaviconService.DirOverride = null; FaviconService.ResetCacheForTests(); }
        }

        // ---------- 失败负缓存持久化(#874)：失败落盘、重启后不再重抓；永久/瞬时分级 TTL ----------

        private static string KeyOf(string url) => new Uri(url).GetLeftPart(UriPartial.Authority).ToLowerInvariant();

        [Fact]
        public async Task 永久失败401_落盘负缓存_重启后仍抑制不再抓取()
        {
            FaviconService.DirOverride = _dir;
            FaviconService.ResetCacheForTests();
            using var server = new StubHttpServer(_ => ("text/html", Encoding.UTF8.GetBytes("<html>denied</html>")));
            server.StatusFor = _ => 401;
            try
            {
                FaviconService.CdpModeGateOverride = () => false;
                var key = KeyOf(server.BaseUrl);

                Assert.Null(await FaviconService.FetchFaviconThrottledAsync(server.BaseUrl));
                var failedFile = Path.Combine(_dir, "favicon-failed.json");
                Assert.True(File.Exists(failedFile));                        // 失败已持久化
                using (var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(failedFile)))
                    Assert.True(doc.RootElement.GetProperty(key).GetProperty("Permanent").GetBoolean());  // 401 → 永久
                Assert.True(FaviconService.IsKnownFailed(server.BaseUrl));
                int requestsAfterFirst = server.Log.Count;
                Assert.True(requestsAfterFirst > 0);

                // 模拟重启：从盘上重载负缓存，长 TTL 内直接抑制，不再发任何 HTTP
                FaviconService.ResetCacheForTests();
                Assert.Null(await FaviconService.FetchFaviconThrottledAsync(server.BaseUrl));
                Assert.Equal(requestsAfterFirst, server.Log.Count);
            }
            finally { FaviconService.CdpModeGateOverride = null; FaviconService.DirOverride = null; FaviconService.ResetCacheForTests(); }
        }

        [Fact]
        public async Task 瞬时失败_连接拒绝_记瞬时_短TTL内抑制_过期后允许重试()
        {
            FaviconService.DirOverride = _dir;
            FaviconService.ResetCacheForTests();
            try
            {
                FaviconService.CdpModeGateOverride = () => false;
                var key = KeyOf(DeadUrl);
                var failedFile = Path.Combine(_dir, "favicon-failed.json");

                Assert.Null(await FaviconService.FetchFaviconThrottledAsync(DeadUrl));
                Assert.True(File.Exists(failedFile));
                DateTime firstTs;
                using (var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(failedFile)))
                {
                    Assert.False(doc.RootElement.GetProperty(key).GetProperty("Permanent").GetBoolean()); // 网络类 → 瞬时
                    firstTs = doc.RootElement.GetProperty(key).GetProperty("FailedAtUtc").GetDateTime();
                }

                // 短 TTL 内再调：被抑制，失败时刻不刷新
                Assert.Null(await FaviconService.FetchFaviconThrottledAsync(DeadUrl));
                using (var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(failedFile)))
                    Assert.Equal(firstTs, doc.RootElement.GetProperty(key).GetProperty("FailedAtUtc").GetDateTime());

                // 把失败时刻回拨 11 分钟（超过瞬时 10 分钟 TTL）→ 重载后应放行重试并刷新记录
                var node = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(failedFile))!.AsObject();
                node[key]!["FailedAtUtc"] = DateTime.UtcNow.AddMinutes(-11).ToString("o");
                File.WriteAllText(failedFile, node.ToJsonString());
                FaviconService.ResetCacheForTests();
                Assert.False(FaviconService.IsKnownFailed(DeadUrl));   // 瞬时 TTL 过期 → 放行
                Assert.Null(await FaviconService.FetchFaviconThrottledAsync(DeadUrl));   // 仍失败，但确实重试了
                using (var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(failedFile)))
                {
                    var ts = doc.RootElement.GetProperty(key).GetProperty("FailedAtUtc").GetDateTime();
                    Assert.True(DateTime.UtcNow - ts < TimeSpan.FromMinutes(1), "TTL 过期后应真实重试并刷新失败时刻");
                }
            }
            finally { FaviconService.CdpModeGateOverride = null; FaviconService.DirOverride = null; FaviconService.ResetCacheForTests(); }
        }

        [Fact]
        public async Task 永久失败_终态_回拨30天仍不再抓取()
        {
            FaviconService.DirOverride = _dir;
            FaviconService.ResetCacheForTests();
            using var server = new StubHttpServer(_ => ("text/html", Encoding.UTF8.GetBytes("<html>denied</html>")));
            server.StatusFor = _ => 401;
            try
            {
                FaviconService.CdpModeGateOverride = () => false;
                var key = KeyOf(server.BaseUrl);
                var failedFile = Path.Combine(_dir, "favicon-failed.json");

                Assert.Null(await FaviconService.FetchFaviconThrottledAsync(server.BaseUrl));
                int requestsAfterFirst = server.Log.Count;

                // 把失败时刻回拨 30 天：永久失败是终态，没有 TTL 过期一说，重载后仍抑制
                var node = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(failedFile))!.AsObject();
                node[key]!["FailedAtUtc"] = DateTime.UtcNow.AddDays(-30).ToString("o");
                File.WriteAllText(failedFile, node.ToJsonString());
                FaviconService.ResetCacheForTests();

                Assert.True(FaviconService.IsKnownFailed(server.BaseUrl));
                Assert.Null(await FaviconService.FetchFaviconThrottledAsync(server.BaseUrl));
                Assert.Equal(requestsAfterFirst, server.Log.Count);   // 未发任何 HTTP
            }
            finally { FaviconService.CdpModeGateOverride = null; FaviconService.DirOverride = null; FaviconService.ResetCacheForTests(); }
        }

        [Fact]
        public async Task 失败后站点恢复_抓取成功_清除负缓存()
        {
            FaviconService.DirOverride = _dir;
            FaviconService.ResetCacheForTests();
            using var server = new StubHttpServer(req => req.Path.EndsWith(".png")
                ? ("image/png", PngBytes)
                : ("text/html", Encoding.UTF8.GetBytes("<head><link rel=\"icon\" href=\"/icon.png\"></head>")));
            server.StatusFor = _ => 401;
            try
            {
                FaviconService.CdpModeGateOverride = () => false;
                var key = KeyOf(server.BaseUrl);
                var failedFile = Path.Combine(_dir, "favicon-failed.json");

                Assert.Null(await FaviconService.FetchFaviconAsync(server.BaseUrl));   // 先 401 → 记入负缓存
                Assert.True(File.Exists(failedFile));

                server.StatusFor = null;   // 站点恢复（手动添加快捷项等直接抓取路径不受 TTL 限制）
                Assert.NotNull(await FaviconService.FetchFaviconAsync(server.BaseUrl));
                using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(failedFile));
                Assert.False(doc.RootElement.TryGetProperty(key, out _));              // 成功即清除，自愈不被负缓存挡死
            }
            finally { FaviconService.CdpModeGateOverride = null; FaviconService.DirOverride = null; FaviconService.ResetCacheForTests(); }
        }
    }
}
