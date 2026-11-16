using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading.Tasks;

namespace SideDesk.Tests
{
    /// <summary>桩服务收到的一次请求（够用即可）：路径 + 请求头。</summary>
    internal sealed record StubRequest(string Path, IReadOnlyDictionary<string, string> Headers)
    {
        public string? Header(string name) => Headers.TryGetValue(name, out var v) ? v : null;
        public bool HasCookie(string name) => Header("Cookie")?.Contains(name + "=") == true;
    }

    /// <summary>
    /// 极简本地 HTTP 桩服务（TcpListener 手写响应）：单测里模拟"站点/反爬页/图标"，
    /// 让直连路径可被真实走通（HttpListener 绑 127.0.0.1 需 URL 预留，故不用）。
    /// </summary>
    internal sealed class StubHttpServer : IDisposable
    {
        private readonly TcpListener _listener;
        private readonly Func<StubRequest, (string ContentType, byte[] Body)> _handler;
        private readonly List<string> _log = new();
        private volatile bool _disposed;

        public int Port { get; }
        public string BaseUrl => $"http://127.0.0.1:{Port}/";

        /// <summary>可选状态码覆写（默认 200）：负缓存等用例需要 401/404 这类非 200 应答。</summary>
        public Func<StubRequest, int>? StatusFor { get; set; }

        /// <summary>收到的请求流水（路径 + 是否带 Cookie），失败诊断用。</summary>
        public IReadOnlyList<string> Log { get { lock (_log) return _log.ToArray(); } }

        public StubHttpServer(Func<StubRequest, (string ContentType, byte[] Body)> handler)
        {
            _handler = handler;
            _listener = new TcpListener(IPAddress.Loopback, 0);
            _listener.Start();
            Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            AcceptLoopInBackground();
        }

        /// <summary>
        /// 收连接循环跑在**专用线程**上（<see cref="TaskCreationOptions.LongRunning"/> 会新建 OS 线程，
        /// 不经线程池）。这条是硬要求，不是优化：
        ///
        /// 全量单测档（1866 条、多集合并行）下 .NET 线程池会被占满，池上**排队**的工作项能等上十几秒
        /// 才被调度。原先此处是 `_ = AcceptLoopAsync()` + 每连接 `Task.Run(...)`，桩服务因此也排在池里：
        /// 客户端连得上（内核 backlog 接了），却迟迟没人 accept/应答，于是**一直干等到自己的超时**
        /// —— 实测这是 Wine 档两条红的本相（FaviconService 的 8s HttpClient、TavernAI 桥的 120s 各中一次，
        /// 失败时长恰好等于各自超时值；#617 / #620）。桩服务是测试基建，不该由宿主的线程池脸色决定。
        /// </summary>
        private void AcceptLoopInBackground() =>
            Task.Factory.StartNew(AcceptLoop, CancellationToken.None,
                TaskCreationOptions.LongRunning, TaskScheduler.Default);

        private void AcceptLoop()
        {
            while (!_disposed)
            {
                TcpClient client;
                try { client = _listener.AcceptTcpClient(); }
                catch { return; }   // Stop() 会让 accept 抛错退出
                try { client.ReceiveTimeout = 5000; } catch { /* 设置失败不致命 */ }
                Task.Factory.StartNew(() => Serve(client), CancellationToken.None,
                    TaskCreationOptions.LongRunning, TaskScheduler.Default);
            }
        }

        private void Serve(TcpClient client)
        {
            try
            {
                using (client)
                using (var stream = client.GetStream())
                {
                    var (path, headers, bodyPending) = ReadHead(stream);
                    Drain(stream, bodyPending);

                    var request = new StubRequest(path, headers);
                    var (contentType, body) = _handler(request);
                    lock (_log) _log.Add($"{path} cookie={headers.GetValueOrDefault("Cookie") ?? "-"}");
                    int status = StatusFor?.Invoke(request) ?? 200;
                    var head = $"HTTP/1.1 {status} {Reason(status)}\r\nContent-Type: {contentType}\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n";
                    stream.Write(Encoding.ASCII.GetBytes(head));
                    stream.Write(body);
                    stream.Flush();
                }
            }
            catch { /* 客户端提前断开：忽略 */ }
        }

        private static string Reason(int status) => status switch
        {
            200 => "OK",
            401 => "Unauthorized",
            403 => "Forbidden",
            404 => "Not Found",
            500 => "Internal Server Error",
            _ => "Status",
        };

        /// <summary>
        /// 读满请求头（读到空行为止）并解析出请求行与头。**不能只读一次**：请求头常被切成多个 TCP
        /// 段，单次读会把请求行/头截断，桩于是按残缺信息应答。返回值里的 <c>bodyPending</c> 是
        /// 尚未读完的请求体字节数。
        /// </summary>
        private static (string Path, Dictionary<string, string> Headers, int BodyPending) ReadHead(NetworkStream stream)
        {
            var acc = new List<byte>(1024);
            var buf = new byte[4096];
            int headEnd;
            while ((headEnd = IndexOfHeadEnd(acc)) < 0)
            {
                int n = stream.Read(buf, 0, buf.Length);
                if (n <= 0) break;
                acc.AddRange(buf.AsSpan(0, n).ToArray());
                if (acc.Count > 64 * 1024) break;   // 防御：畸形请求别把内存吃光
            }

            var text = Encoding.ASCII.GetString(acc.ToArray());
            var headText = headEnd >= 0 ? text[..headEnd] : text;
            var lines = headText.Split("\r\n");
            var parts = lines[0].Split(' ');
            var path = parts.Length > 1 ? parts[1] : "/";

            var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 1; i < lines.Length; i++)
            {
                var idx = lines[i].IndexOf(':');
                if (idx > 0) headers[lines[i][..idx].Trim()] = lines[i][(idx + 1)..].Trim();
            }

            int have = headEnd >= 0 ? text.Length - (headEnd + 4) : 0;
            int pending = 0;
            if (headers.TryGetValue("Content-Length", out var cl) && int.TryParse(cl, out var want))
                pending = Math.Max(0, want - have);
            return (path, headers, pending);
        }

        /// <summary>
        /// 把请求体读干净再应答。服务端若带着未读数据直接 close，内核会回 RST，而此刻客户端可能还在
        /// 发送请求体 —— 它拿到的是连接重置，而不是响应（POST 类用例偶发这正是成因）。
        /// </summary>
        private static void Drain(NetworkStream stream, int pending)
        {
            var buf = new byte[4096];
            while (pending > 0)
            {
                int n = stream.Read(buf, 0, Math.Min(buf.Length, pending));
                if (n <= 0) return;
                pending -= n;
            }
        }

        private static int IndexOfHeadEnd(List<byte> data)
        {
            for (int i = 0; i + 3 < data.Count; i++)
                if (data[i] == (byte)'\r' && data[i + 1] == (byte)'\n' && data[i + 2] == (byte)'\r' && data[i + 3] == (byte)'\n')
                    return i;
            return -1;
        }


        public void Dispose()
        {
            _disposed = true;
            try { _listener.Stop(); } catch { }
        }
    }
}
