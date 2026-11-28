using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;

namespace SideDesk.Services;

/// <summary>
/// 回环 HTTP 监听器：<see cref="System.Net.HttpListener"/> 的等价替代，基于原始 <see cref="TcpListener"/>
/// （internal 实现细节，见 <see cref="HttpProtocol"/> 的注释说明为什么要自实现）。
/// <para>
/// 只覆盖本仓用到的 API 子集：<c>Prefixes.Add</c> / <c>Start</c> / <c>Stop</c> / <c>Close</c> /
/// <c>IsListening</c> / <c>GetContextAsync</c>。一个连接只处理一个请求，响应固定
/// <c>Connection: close</c>（调用方都是「写完即 Close」，与 http.sys 语义等价）。
/// </para>
/// <para>
/// 绑定 IPv4 回环（与 <see cref="WebSocketServerService"/> 同款）；有 IPv6 栈时再补一个 <c>::1</c>
/// 监听器，让 <c>localhost</c> 解析到 <c>::1</c> 的客户端也能连上。刻意**不用** <c>Socket.DualMode</c>：
/// Wine 的 ws2_32 在双栈套接字上接受 IPv4 连接时给出的地址与套接字家族不匹配，.NET 构造
/// <c>IPEndPoint</c> 会抛 <see cref="ArgumentException"/> 并打死测试主机（accept 的同步完成路径，实测 586 个用例后崩溃）。
/// </para>
/// </summary>
internal sealed class LoopbackHttpListener : IDisposable
{
    private readonly List<string> _prefixes = new();
    private readonly List<TcpListener> _listeners = new();
    private Channel<TcpClient>? _accepted;
    private CancellationTokenSource? _cts;
    private bool _listening;

    /// <summary>监听前缀集合（只用 <c>Add</c>；绑定取首个前缀的端口）。</summary>
    public IList<string> Prefixes => _prefixes;

    /// <summary>是否正在监听。</summary>
    public bool IsListening => _listening;

    /// <summary>启动监听；端口被占等失败时抛异常（由调用方决定记日志还是重试）。</summary>
    public void Start()
    {
        if (_listening) return;
        if (_prefixes.Count == 0) throw new InvalidOperationException("未设置监听前缀");

        int port = new Uri(_prefixes[0]).Port;
        _listeners.Add(Bind(IPAddress.Loopback, port));
        TryBindIpv6(port);

        var accepted = Channel.CreateUnbounded<TcpClient>();
        _accepted = accepted;
        _cts = new CancellationTokenSource();
        _listening = true;
        foreach (var listener in _listeners)
            _ = PumpAsync(accepted, listener, _cts.Token);
    }

    /// <summary>停止监听（幂等）：挂起的 <see cref="GetContextAsync"/> 随之抛出，调用方据此退出接受循环。</summary>
    public void Stop()
    {
        if (!_listening && _cts == null) return;
        _listening = false;

        try { _cts?.Cancel(); }
        catch { }   // 静默: 取消已释放的令牌源无补救动作
        foreach (var listener in _listeners)
        {
            try { listener.Stop(); }
            catch { }   // 静默: 停止已停止/已释放的监听器无补救动作
        }
        _listeners.Clear();
        _accepted?.Writer.TryComplete();
        _accepted = null;
        _cts?.Dispose();
        _cts = null;
    }

    /// <inheritdoc cref="Stop"/>
    public void Close() => Stop();

    /// <summary>等待下一个请求；空连接与坏请求被丢弃后继续等待。</summary>
    public async Task<LoopbackHttpContext> GetContextAsync()
    {
        var accepted = _accepted ?? throw new ObjectDisposedException(nameof(LoopbackHttpListener));
        var token = _cts?.Token ?? throw new ObjectDisposedException(nameof(LoopbackHttpListener));
        while (true)
        {
            TcpClient client;
            try { client = await accepted.Reader.ReadAsync(token).ConfigureAwait(false); }
            catch (OperationCanceledException) { throw new ObjectDisposedException(nameof(LoopbackHttpListener)); }
            catch (ChannelClosedException) { throw new ObjectDisposedException(nameof(LoopbackHttpListener)); }

            var context = await LoopbackHttpContext.TryReadAsync(client).ConfigureAwait(false);
            if (context != null) return context;
            try { client.Close(); }
            catch { }   // 静默: 已放弃的连接，关闭失败无补救动作
        }
    }

    public void Dispose() => Stop();

    /// <summary>把一个监听器上接受的连接送进队列，供 <see cref="GetContextAsync"/> 取用。</summary>
    private static async Task PumpAsync(Channel<TcpClient> accepted, TcpListener listener, CancellationToken token)
    {
        try
        {
            while (!token.IsCancellationRequested)
            {
                var client = await listener.AcceptTcpClientAsync(token).ConfigureAwait(false);
                await accepted.Writer.WriteAsync(client, token).ConfigureAwait(false);
            }
        }
        catch (Exception)
        {
            // 静默: 停止监听（套接字或令牌已释放）即结束泵，等待方由 GetContextAsync 统一抛出
        }
    }

    private static TcpListener Bind(IPAddress address, int port)
    {
        var listener = new TcpListener(address, port);
        listener.Start();
        return listener;
    }

    /// <summary>有 IPv6 栈时补一个 <c>::1</c> 监听器（<c>localhost</c> 可能解析到它）；失败则只留 IPv4。</summary>
    private void TryBindIpv6(int port)
    {
        try { _listeners.Add(Bind(IPAddress.IPv6Loopback, port)); }
        catch (SocketException ex)
        {
            Framework.RuntimeLog.Debug($"[HttpListener] ::1:{port} 绑定失败，仅监听 IPv4 回环: {ex.Message}");
        }
    }
}

/// <summary>单个请求 + 其响应（对应 <c>HttpListenerContext</c>）。</summary>
internal sealed class LoopbackHttpContext
{
    public LoopbackHttpRequest Request { get; }
    public LoopbackHttpResponse Response { get; }

    private LoopbackHttpContext(LoopbackHttpRequest request, LoopbackHttpResponse response)
    {
        Request = request;
        Response = response;
    }

    /// <summary>读齐一个请求；连接在读满前关闭 / 请求头非法时返回 null（由调用方丢弃该连接）。</summary>
    internal static async Task<LoopbackHttpContext?> TryReadAsync(TcpClient client)
    {
        try
        {
            client.NoDelay = true;
            var stream = client.GetStream();
            var buffer = new MemoryStream();
            var chunk = new byte[8192];

            int headLength = -1;
            HttpRequestHead head;
            while (true)
            {
                var status = HttpProtocol.TryParseRequestHead(buffer.GetBuffer(), (int)buffer.Length, out head, out int parsed, out _);
                if (status == HttpParseStatus.Ok) { headLength = parsed; break; }
                if (status == HttpParseStatus.Error) return null;
                if (!await FillAsync(stream, buffer, chunk).ConfigureAwait(false)) return null;
            }

            long bodyLength = Math.Min(head.ContentLength, HttpProtocol.MaxBodyBytes);
            while (buffer.Length < headLength + bodyLength)
            {
                if (!await FillAsync(stream, buffer, chunk).ConfigureAwait(false)) return null;
            }

            var body = new byte[bodyLength];
            Array.Copy(buffer.GetBuffer(), headLength, body, 0, (int)bodyLength);

            var host = head.Header("Host") ?? "127.0.0.1";
            if (!Uri.TryCreate($"http://{host}{head.Target}", UriKind.Absolute, out var url)) return null;

            var request = new LoopbackHttpRequest(head.Method, url, body, ResolveEncoding(head), client.Client.RemoteEndPoint);
            return new LoopbackHttpContext(request, new LoopbackHttpResponse(stream, client));
        }
        catch (Exception ex)
        {
            Framework.RuntimeLog.Debug($"[HttpListener] 读取请求失败，丢弃该连接: {ex.Message}");
            return null;
        }
    }

    /// <summary>把一段网络数据读进缓冲；对端关闭或超出总量上限返回 false。</summary>
    private static async Task<bool> FillAsync(NetworkStream stream, MemoryStream buffer, byte[] chunk)
    {
        int read = await stream.ReadAsync(chunk.AsMemory(), default).ConfigureAwait(false);
        if (read == 0) return false;
        buffer.Write(chunk, 0, read);
        return buffer.Length <= HttpProtocol.MaxHeadBytes + HttpProtocol.MaxBodyBytes;
    }

    /// <summary>从 Content-Type 的 charset 取请求体编码；缺失或未知按 UTF-8。</summary>
    private static Encoding ResolveEncoding(HttpRequestHead head)
    {
        var contentType = head.Header("Content-Type");
        int idx = contentType?.IndexOf("charset=", StringComparison.OrdinalIgnoreCase) ?? -1;
        if (idx < 0) return Encoding.UTF8;

        var name = contentType![(idx + 8)..].Split(';')[0].Trim().Trim('"');
        try { return Encoding.GetEncoding(name); }
        catch (ArgumentException ex)
        {
            Framework.RuntimeLog.Debug($"[HttpListener] 未知 charset '{name}'，按 UTF-8 处理: {ex.Message}");
            return Encoding.UTF8;
        }
    }
}

/// <summary>单个 HTTP 请求（对应 <c>HttpListenerRequest</c> 的用到的子集）。</summary>
internal sealed class LoopbackHttpRequest
{
    public string HttpMethod { get; }
    public Uri Url { get; }
    public Stream InputStream { get; }
    public Encoding ContentEncoding { get; }
    public NameValueCollection QueryString { get; }
    public EndPoint? RemoteEndPoint { get; }

    internal LoopbackHttpRequest(string method, Uri url, byte[] body, Encoding encoding, EndPoint? remoteEndPoint)
    {
        HttpMethod = method;
        Url = url;
        InputStream = new MemoryStream(body, writable: false);
        ContentEncoding = encoding;
        QueryString = HttpProtocol.ParseQuery(url.Query);
        RemoteEndPoint = remoteEndPoint;
    }
}

/// <summary>单个 HTTP 响应（对应 <c>HttpListenerResponse</c> 的用到的子集）。</summary>
internal sealed class LoopbackHttpResponse
{
    private readonly NetworkStream _stream;
    private readonly TcpClient _client;
    private bool _headSent;
    private bool _closed;
    private bool _chunkedBody;

    public int StatusCode { get; set; } = 200;
    public string? ContentType { get; set; }

    /// <summary>响应体长度（&lt;0 表示未知——自动改用分块传输，与 http.sys 对无 Content-Length 的 HTTP/1.1 响应一致）。</summary>
    public long ContentLength64 { get; set; } = -1;

    /// <summary>显式要求分块传输（流式响应）。</summary>
    public bool SendChunked { get; set; }

    /// <summary>自定义响应头（写出响应头之前设置才生效）。</summary>
    public NameValueCollection Headers { get; } = new();

    public Stream OutputStream { get; }

    internal LoopbackHttpResponse(NetworkStream stream, TcpClient client)
    {
        _stream = stream;
        _client = client;
        OutputStream = new ResponseStream(this);
    }

    /// <summary>结束响应：补发响应头（若尚未发出）、chunked 终止块，然后关闭连接。</summary>
    public void Close()
    {
        if (_closed) return;
        _closed = true;
        try
        {
            EnsureHeadSent();
            if (_chunkedBody) _stream.Write(HttpProtocol.ChunkTerminator);
            _stream.Flush();
        }
        catch (Exception ex)
        {
            Framework.RuntimeLog.Debug($"[HttpListener] 响应写出失败（对端可能已断开）: {ex.Message}");
        }
        finally
        {
            try { _stream.Dispose(); }
            catch { }   // 静默: 释放路径，异常不得外溢
            try { _client.Close(); }
            catch { }   // 静默: 同上
        }
    }

    internal void WriteBody(ReadOnlySpan<byte> data)
    {
        if (_closed || data.Length == 0) return;
        EnsureHeadSent();
        if (_chunkedBody) _stream.Write(HttpProtocol.EncodeChunk(data));
        else _stream.Write(data);
    }

    internal async ValueTask WriteBodyAsync(ReadOnlyMemory<byte> data, CancellationToken token)
    {
        if (_closed || data.Length == 0) return;
        EnsureHeadSent();
        if (_chunkedBody) await _stream.WriteAsync(HttpProtocol.EncodeChunk(data.Span), token).ConfigureAwait(false);
        else await _stream.WriteAsync(data, token).ConfigureAwait(false);
    }

    internal void Flush()
    {
        if (_closed) return;
        EnsureHeadSent();
        _stream.Flush();
    }

    private void EnsureHeadSent()
    {
        if (_headSent) return;
        _headSent = true;

        // 长度未知且非 204/304 时改走分块传输 —— 与 http.sys 对无 Content-Length 的 HTTP/1.1 响应一致
        _chunkedBody = SendChunked || (ContentLength64 < 0 && StatusCode != 204 && StatusCode != 304);

        List<KeyValuePair<string, string>>? extra = null;
        foreach (string key in Headers)
        {
            extra ??= new List<KeyValuePair<string, string>>();
            extra.Add(new KeyValuePair<string, string>(key, Headers[key] ?? ""));
        }

        var head = HttpProtocol.BuildResponseHead(StatusCode, ContentType, ContentLength64, _chunkedBody, extra);
        _stream.Write(head, 0, head.Length);
    }

    /// <summary>把响应体的写入透传到套接字（chunked 模式下自动分块）。</summary>
    private sealed class ResponseStream : Stream
    {
        private readonly LoopbackHttpResponse _owner;

        public ResponseStream(LoopbackHttpResponse owner) => _owner = owner;

        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override void Write(byte[] buffer, int offset, int count) => _owner.WriteBody(buffer.AsSpan(offset, count));

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
            => _owner.WriteBodyAsync(buffer, cancellationToken);

        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
            => _owner.WriteBodyAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override void Flush() => _owner.Flush();

        public override Task FlushAsync(CancellationToken cancellationToken)
        {
            _owner.Flush();
            return Task.CompletedTask;
        }

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing) _owner.Close();
            base.Dispose(disposing);
        }
    }
}
