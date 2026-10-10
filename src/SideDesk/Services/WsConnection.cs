using System;
using System.Buffers.Binary;
using System.IO;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace SideDesk.Services;

/// <summary>
/// 单个 WebSocket 连接的生命周期（internal 实现细节，见 <see cref="WebSocketServerService"/>）：
/// 握手 → 按帧读取（掩码校验 / 控制帧 / 分片重组）→ 串行化写入。
/// </summary>
internal sealed class WsConnection : IDisposable
{
    private readonly TcpClient _client;
    private readonly NetworkStream _stream;
    private readonly Action<string> _onMessage;
    private readonly SemaphoreSlim _writeLock = new(1, 1);

    private byte[] _recv = new byte[8192];
    private int _recvLen;
    private MemoryStream? _fragments;
    private byte _fragmentOpcode;
    private volatile bool _closed;
    private bool _disposed;

    public Guid Id { get; }

    private WsConnection(Guid id, TcpClient client, Action<string> onMessage)
    {
        Id = id;
        _client = client;
        _stream = client.GetStream();
        _onMessage = onMessage;
    }

    /// <summary>完成握手；非 WebSocket 升级请求（或握手期间客户端消失）返回 null，并尽量回一个 400。</summary>
    public static async Task<WsConnection?> AcceptAsync(Guid id, TcpClient client, Action<string> onMessage, CancellationToken ct)
    {
        var stream = client.GetStream();
        var head = await ReadHeadAsync(stream, ct).ConfigureAwait(false);
        if (head == null) return null;

        var accept = WsProtocol.ComputeAccept(head);
        if (accept == null || !WsProtocol.IsUpgradeRequest(head))
        {
            await TryWriteAsync(stream, WsProtocol.BuildBadRequestResponse(), ct).ConfigureAwait(false);
            return null;
        }

        await TryWriteAsync(stream, WsProtocol.BuildHandshakeResponse(accept), ct).ConfigureAwait(false);
        return new WsConnection(id, client, onMessage);
    }

    /// <summary>读循环：直到对端关闭、协议错误或服务停止。</summary>
    public async Task RunAsync(CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested && !_closed)
            {
                if (_recvLen == _recv.Length && !GrowBuffer())
                {
                    await CloseAsync(1009, "帧超出上限").ConfigureAwait(false);
                    break;
                }
                int n = await _stream.ReadAsync(_recv.AsMemory(_recvLen), ct).ConfigureAwait(false);
                if (n == 0) break;   // 对端关闭
                _recvLen += n;
                if (!await DrainFramesAsync().ConfigureAwait(false)) break;
            }
        }
        // 只吞「服务停止 / 本连接已被主动断开」这一种；其余异常（对端异常断开等）上抛，
        // 由 WebSocketServerService.HandleClientAsync 记入诊断——与原 HttpListener 实现同口径。
        catch (OperationCanceledException) { }   // 静默: 服务停止或本连接已被主动断开，属正常退出
        catch (ObjectDisposedException) { }      // 静默: 同上，Abort() 关闭套接字后读循环被唤醒
    }

    /// <summary>发送一帧文本（服务端帧不掩码）；连接已断时抛异常，由调用方按「发送失败」处理。</summary>
    public Task SendTextAsync(string text) => SendFrameAsync(WsProtocol.OpText, Encoding.UTF8.GetBytes(text));

    /// <summary>立即断开（服务停止 / 清理路径；不做关闭握手）。</summary>
    public void Abort()
    {
        _closed = true;
        try { _client.Close(); }
        catch { }   // 静默: 连接已断或已释放，关闭失败无补救动作
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _closed = true;
        try { _stream.Dispose(); }
        catch { }   // 静默: 释放路径，异常不得外溢
        try { _client.Dispose(); }
        catch { }   // 静默: 同上
        _writeLock.Dispose();
        _fragments?.Dispose();
    }

    // ── 内部 ────────────────────────────────────────────────────────────────

    /// <summary>消费缓冲区里所有完整帧；返回 false 表示连接应结束。</summary>
    private async Task<bool> DrainFramesAsync()
    {
        while (true)
        {
            var status = WsProtocol.TryParseFrame(_recv, _recvLen, out var frame, out int consumed, out string? error);
            if (status == WsParseStatus.NeedMore) return true;
            if (status == WsParseStatus.Error)
            {
                await CloseAsync(1002, error ?? "协议错误").ConfigureAwait(false);
                return false;
            }

            _recvLen -= consumed;
            if (_recvLen > 0) Array.Copy(_recv, consumed, _recv, 0, _recvLen);

            if (!await HandleFrameAsync(frame).ConfigureAwait(false)) return false;
        }
    }

    private async Task<bool> HandleFrameAsync(WsFrame frame)
    {
        switch (frame.Opcode)
        {
            case WsProtocol.OpPing:
                await SendFrameAsync(WsProtocol.OpPong, frame.Payload).ConfigureAwait(false);
                return true;

            case WsProtocol.OpPong:
                return true;

            case WsProtocol.OpClose:
                await CloseAsync(1000, string.Empty).ConfigureAwait(false);
                return false;

            case WsProtocol.OpText:
            case WsProtocol.OpBinary:
                if (frame.Fin)
                {
                    Deliver(frame.Opcode, frame.Payload);
                    return true;
                }
                _fragments = new MemoryStream();
                _fragmentOpcode = frame.Opcode;
                _fragments.Write(frame.Payload, 0, frame.Payload.Length);
                return true;

            case WsProtocol.OpContinuation:
                if (_fragments == null)
                {
                    await CloseAsync(1002, "意外的续帧").ConfigureAwait(false);
                    return false;
                }
                if (_fragments.Length + frame.Payload.Length > WsProtocol.MaxMessageBytes)
                {
                    await CloseAsync(1009, "消息超出上限").ConfigureAwait(false);
                    return false;
                }
                _fragments.Write(frame.Payload, 0, frame.Payload.Length);
                if (frame.Fin)
                {
                    var opcode = _fragmentOpcode;
                    var data = _fragments.ToArray();
                    _fragments.Dispose();
                    _fragments = null;
                    Deliver(opcode, data);
                }
                return true;

            default:
                await CloseAsync(1002, "未知 opcode").ConfigureAwait(false);
                return false;
        }
    }

    /// <summary>把完整消息交给上层；与原 HttpListener 实现一致，只上报文本消息。</summary>
    private void Deliver(byte opcode, byte[] payload)
    {
        if (opcode != WsProtocol.OpText || payload.Length == 0) return;
        _onMessage(Encoding.UTF8.GetString(payload));
    }

    private async Task SendFrameAsync(byte opcode, byte[] payload)
    {
        if (_closed) return;
        var frame = WsProtocol.EncodeFrame(opcode, payload);
        await _writeLock.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_closed) return;
            await _stream.WriteAsync(frame).ConfigureAwait(false);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    /// <summary>发关闭帧（尽力而为，失败即忽略）——关闭握手不需要等对端回应。</summary>
    private async Task CloseAsync(ushort code, string reason)
    {
        var payload = new byte[2 + Encoding.UTF8.GetByteCount(reason)];
        BinaryPrimitives.WriteUInt16BigEndian(payload, code);
        Encoding.UTF8.GetBytes(reason, payload.AsSpan(2));
        try { await SendFrameAsync(WsProtocol.OpClose, payload).ConfigureAwait(false); }
        catch { }   // 静默: 关闭帧尽力而为，对端已走时不阻断清理
    }

    private bool GrowBuffer()
    {
        if (_recv.Length >= WsProtocol.MaxFrameBytes + 16) return false;
        Array.Resize(ref _recv, Math.Min(_recv.Length * 2, WsProtocol.MaxFrameBytes + 16));
        return true;
    }

    /// <summary>逐字节读到请求头结束（<c>\r\n\r\n</c>）；连接在读到完整的头之前关闭则返回 null。</summary>
    private static async Task<string?> ReadHeadAsync(NetworkStream stream, CancellationToken ct)
    {
        var head = new MemoryStream();
        var one = new byte[1];
        while (true)
        {
            int n = await stream.ReadAsync(one.AsMemory(0, 1), ct).ConfigureAwait(false);
            if (n == 0) return null;
            head.WriteByte(one[0]);
            if (head.Length >= 4)
            {
                var a = head.GetBuffer();
                int l = (int)head.Length;
                if (a[l - 4] == (byte)'\r' && a[l - 3] == (byte)'\n' && a[l - 2] == (byte)'\r' && a[l - 1] == (byte)'\n')
                    break;
            }
            if (head.Length > 32 * 1024) return null;   // 防御：异常大的请求头
        }
        return Encoding.UTF8.GetString(head.ToArray());
    }

    private static async Task TryWriteAsync(NetworkStream stream, byte[] data, CancellationToken ct)
    {
        try { await stream.WriteAsync(data, ct).ConfigureAwait(false); }
        catch { }   // 静默: 握手响应写失败即对端已走，由调用方按连接失败处理
    }
}
