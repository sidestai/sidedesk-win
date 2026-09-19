using System;
using System.IO;
using System.Net.Http;
using System.Threading.Tasks;

namespace SideDesk.Services
{
    /// <summary>
    /// 网络请求日志：把发往后端的 request/response 全量写入本地日志文件，便于排查同步问题。
    /// 日志文件：%LocalAppData%\SideDesk\Logs\http.log（超过大小上限自动滚动为 http.old.log）。
    /// <see cref="Enabled"/> 为总开关（读取 Settings.HttpLogEnabled，默认开启）；
    /// 请求/响应体超长时截断，Authorization 头自动脱敏。
    /// </summary>
    public static class HttpLog
    {
        /// <summary>是否写日志（由启动时从 Settings 读取，运行时可随时切换）</summary>
        public static bool Enabled = true;

        /// <summary>单条请求/响应体的最大记录长度，超出截断</summary>
        private const int MaxBodyLen = 4000;

        /// <summary>日志文件最大字节数，超出滚动</summary>
        private const long MaxFileSize = 8 * 1024 * 1024;

        private static readonly object _lock = new();
        private static readonly string _dir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SideDesk", "Logs");
        private static readonly string _filePath = Path.Combine(_dir, "http.log");

        /// <summary>日志文件完整路径（供 UI 展示/打开）</summary>
        public static string FilePath => _filePath;

        /// <summary>
        /// 发送请求并记录日志。返回的响应内容已缓冲为字符串，调用方可照常 ReadAsStringAsync。
        /// 关闭日志时等价于直接 http.SendAsync。
        /// logBody=false：二进制/流式安全模式——完全不读请求体（流式上传体一旦预读即被排干）、
        /// 不缓冲不重建响应（流式/文件下载原样透传），仅记请求行与响应状态码；
        /// 此时应传 completionOption: HttpCompletionOption.ResponseHeadersRead 保留流式语义。
        /// </summary>
        public static async Task<HttpResponseMessage> SendAsync(HttpClient http, HttpRequestMessage req,
            bool logBody = true, HttpCompletionOption completionOption = HttpCompletionOption.ResponseContentRead)
        {
            if (!Enabled)
                return await http.SendAsync(req, completionOption).ConfigureAwait(false);

            // 关联 ID：同一请求的 --> 与 <-- 行携带同一短 ID，便于在并发日志中配对
            string rid = Guid.NewGuid().ToString("N")[..8];
            string uri = RedactUri(req.RequestUri);

            string? reqBody = null;
            if (logBody)
            {
                // 读取请求体（发送前读取不影响发送：StringContent 可重复读取）
                try
                {
                    if (req.Content != null)
                        reqBody = await req.Content.ReadAsStringAsync().ConfigureAwait(false);
                }
                catch { }
            }

            Log(logBody
                ? $"--> #{rid} {req.Method} {uri}{FormatAuth(req)}\n{Truncate(reqBody)}"
                : $"--> #{rid} {req.Method} {uri} [body not logged]{FormatAuth(req)}");

            HttpResponseMessage resp;
            try
            {
                resp = await http.SendAsync(req, completionOption).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                Log($"<-- !! #{rid} {req.Method} {uri} request error: {ex.Message}");
                throw;
            }

            if (!logBody)
            {
                Log($"<-- #{rid} {(int)resp.StatusCode} {req.Method} {uri} [stream passthrough]");
                return resp;
            }

            // 缓冲响应体后重建 Content，调用方可继续读取
            string respBody = "";
            try { respBody = await resp.Content.ReadAsStringAsync().ConfigureAwait(false); } catch { }
            resp.Content = new StringContent(respBody, System.Text.Encoding.UTF8, "application/json");

            Log($"<-- #{rid} {(int)resp.StatusCode} {req.Method} {uri}\n{Truncate(respBody)}");
            return resp;
        }

        /// <summary>query 中需要脱敏的参数名（小写比较）：下载直链/签名 URL 常携带凭据</summary>
        private static readonly string[] _sensitiveQueryKeys =
        {
            "access_token", "token", "signature", "sig", "secret",
            "x-amz-signature", "x-amz-credential", "x-amz-security-token"
        };

        /// <summary>URI 脱敏：query 中的敏感参数值仅保留前 4 字符（无敏感参数时原样返回，避免热路径分配）</summary>
        private static string RedactUri(Uri? uri)
        {
            if (uri == null) return "";
            string s = uri.ToString();
            int q = s.IndexOf('?');
            if (q < 0 || q == s.Length - 1) return s;

            var pairs = s[(q + 1)..].Split('&');
            bool changed = false;
            for (int i = 0; i < pairs.Length; i++)
            {
                int eq = pairs[i].IndexOf('=');
                if (eq <= 0) continue;
                string key = pairs[i][..eq].ToLowerInvariant();
                foreach (var k in _sensitiveQueryKeys)
                {
                    if (key == k)
                    {
                        string val = pairs[i][(eq + 1)..];
                        if (val.Length > 4)
                            pairs[i] = pairs[i][..(eq + 1)] + val[..4] + "****";
                        changed = true;
                        break;
                    }
                }
            }
            return changed ? s[..(q + 1)] + string.Join('&', pairs) : s;
        }

        private static string FormatAuth(HttpRequestMessage req)
        {
            string? auth = null;
            if (req.Headers.TryGetValues("Authorization", out var vals))
            {
                foreach (var v in vals) { auth = v; break; }
            }
            if (string.IsNullOrEmpty(auth)) return "";
            // 脱敏（通用，覆盖 Bearer / OSS V1 / AWS SigV4 等任意 scheme）：保留 scheme 与凭据前 4 位
            int sp = auth!.IndexOf(' ');
            if (sp > 0 && auth.Length - sp - 1 > 12)
                auth = auth[..sp] + " " + auth.Substring(sp + 1, 4) + "****";
            else if (auth.Length > 15)
                auth = auth[..8] + "****";
            return $" [Auth: {auth}]";
        }

        private static string Truncate(string? s)
        {
            if (string.IsNullOrEmpty(s)) return "(empty)";
            if (s!.Length <= MaxBodyLen) return s;
            return s.Substring(0, MaxBodyLen) + $"\n...[truncated, total length {s.Length}]";
        }

        private static void Log(string message)
        {
            try
            {
                lock (_lock)
                {
                    if (!Directory.Exists(_dir)) Directory.CreateDirectory(_dir);
                    var info = new FileInfo(_filePath);
                    if (info.Exists && info.Length > MaxFileSize)
                    {
                        string old = Path.Combine(_dir, "http.old.log");
                        if (File.Exists(old)) File.Delete(old);
                        File.Move(_filePath, old);
                    }
                    File.AppendAllText(_filePath,
                        $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] {message}\n\n");
                }
            }
            catch
            {
                // 日志写入失败不影响网络请求本身
            }
        }
    }
}
