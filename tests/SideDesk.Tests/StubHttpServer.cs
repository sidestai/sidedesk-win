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

        /// <summary>收到的请求流水（路径 + 是否带 Cookie），失败诊断用。</summary>
        public IReadOnlyList<string> Log { get { lock (_log) return _log.ToArray(); } }

        public StubHttpServer(Func<StubRequest, (string ContentType, byte[] Body)> handler)
        {
            _handler = handler;
            _listener = new TcpListener(IPAddress.Loopback, 0);
            _listener.Start();
            Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            _ = AcceptLoopAsync();
        }

        private async Task AcceptLoopAsync()
        {
            while (!_disposed)
            {
                TcpClient client;
                try { client = await _listener.AcceptTcpClientAsync(); }
                catch { return; }
                _ = Task.Run(() => ServeAsync(client));
            }
        }

        private async Task ServeAsync(TcpClient client)
        {
            try
            {
                using (client)
                using (var stream = client.GetStream())
                {
                    var buffer = new byte[8192];
                    int n = await stream.ReadAsync(buffer.AsMemory(0, buffer.Length));
                    var lines = Encoding.ASCII.GetString(buffer, 0, n).Split("\r\n");
                    var parts = lines[0].Split(' ');
                    var path = parts.Length > 1 ? parts[1] : "/";

                    var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    for (int i = 1; i < lines.Length; i++)
                    {
                        var idx = lines[i].IndexOf(':');
                        if (idx > 0) headers[lines[i][..idx].Trim()] = lines[i][(idx + 1)..].Trim();
                    }

                    var (contentType, body) = _handler(new StubRequest(path, headers));
                    lock (_log) _log.Add($"{path} cookie={headers.GetValueOrDefault("Cookie") ?? "-"}");
                    var head = $"HTTP/1.1 200 OK\r\nContent-Type: {contentType}\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n";
                    await stream.WriteAsync(Encoding.ASCII.GetBytes(head));
                    await stream.WriteAsync(body);
                    await stream.FlushAsync();
                }
            }
            catch { /* 客户端提前断开：忽略 */ }
        }

        public void Dispose()
        {
            _disposed = true;
            try { _listener.Stop(); } catch { }
        }
    }
}
