using System;
using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace SideDesk.Services;

/// <summary>帧解析结果：数据不足（等下一个 TCP 分段）/ 解析出一帧 / 协议错误。</summary>
internal enum WsParseStatus
{
    NeedMore,
    Ok,
    Error,
}

/// <summary>一帧 WebSocket 数据（载荷已去掩码）。</summary>
internal readonly struct WsFrame
{
    public readonly byte Opcode;
    public readonly bool Fin;
    public readonly byte[] Payload;

    public WsFrame(byte opcode, bool fin, byte[] payload)
    {
        Opcode = opcode;
        Fin = fin;
        Payload = payload;
    }

    /// <summary>控制帧（opcode 高位为 1）：close / ping / pong，可穿插在分片消息中间。</summary>
    public bool IsControl => (Opcode & 0x8) != 0;
}

/// <summary>
/// RFC 6455 握手与分帧的纯函数（internal：仅供 <see cref="WebSocketServerService"/> 及其单测使用）。
/// <para>
/// 为什么自实现而不用 <c>HttpListener.AcceptWebSocketAsync</c>：那条路要走 Windows 8+ http.sys 的
/// WebSocket 升级 API，而 Wine 的 http.sys 没实现它 —— 表现为宿主 19191 能接受普通 HTTP 请求、
/// 唯独升级握手在 <c>InitialFillAsync</c> 期间被复位（#584 取证）。改用原始套接字后不再依赖 http.sys，
/// Windows 与 Wine 两侧行为一致（同 #591 对测试假网关的做法）。
/// </para>
/// </summary>
internal static class WsProtocol
{
    /// <summary>RFC 6455 规定的握手魔数 GUID。</summary>
    private const string MagicGuid = "258EAFA5-E914-47DA-95CA-C5AB0DC85B11";

    public const byte OpContinuation = 0x0;
    public const byte OpText = 0x1;
    public const byte OpBinary = 0x2;
    public const byte OpClose = 0x8;
    public const byte OpPing = 0x9;
    public const byte OpPong = 0xA;

    /// <summary>单帧载荷上限：超出即视为协议错误（本地扩展桥没有大帧场景）。</summary>
    public const int MaxFrameBytes = 8 * 1024 * 1024;
    /// <summary>单条（重组后）消息上限。</summary>
    public const int MaxMessageBytes = 8 * 1024 * 1024;

    /// <summary>是否为 WebSocket 升级请求（Upgrade: websocket + Connection 含 Upgrade + 有 Key）。</summary>
    public static bool IsUpgradeRequest(string head)
        => HeaderContainsToken(head, "Upgrade", "websocket")
           && HeaderContainsToken(head, "Connection", "Upgrade")
           && !string.IsNullOrEmpty(FindHeader(head, "Sec-WebSocket-Key"));

    /// <summary>由 <c>Sec-WebSocket-Key</c> 算出响应里的 <c>Sec-WebSocket-Accept</c>；缺 Key 返回 null。</summary>
    public static string? ComputeAccept(string head)
    {
        var key = FindHeader(head, "Sec-WebSocket-Key");
        if (string.IsNullOrEmpty(key)) return null;
        return Convert.ToBase64String(SHA1.HashData(Encoding.ASCII.GetBytes(key + MagicGuid)));
    }

    /// <summary>构造 101 切换协议响应（不含 <c>Sec-WebSocket-Extensions</c>，即拒绝 permessage-deflate 等扩展）。</summary>
    public static byte[] BuildHandshakeResponse(string accept)
        => Encoding.ASCII.GetBytes(
            "HTTP/1.1 101 Switching Protocols\r\n" +
            "Upgrade: websocket\r\n" +
            "Connection: Upgrade\r\n" +
            "Sec-WebSocket-Accept: " + accept + "\r\n\r\n");

    /// <summary>构造非升级请求的拒绝响应。</summary>
    public static byte[] BuildBadRequestResponse()
        => Encoding.ASCII.GetBytes("HTTP/1.1 400 Bad Request\r\nConnection: close\r\nContent-Length: 0\r\n\r\n");

    /// <summary>编码一个服务端发出的帧（FIN=1、不掩码 —— 掩码只用于客户端→服务端方向）。</summary>
    public static byte[] EncodeFrame(byte opcode, ReadOnlySpan<byte> payload)
    {
        int len = payload.Length;
        int headerLen = len < 126 ? 2 : len <= ushort.MaxValue ? 4 : 10;
        var buf = new byte[headerLen + len];
        buf[0] = (byte)(0x80 | opcode);
        if (len < 126)
        {
            buf[1] = (byte)len;
        }
        else if (len <= ushort.MaxValue)
        {
            buf[1] = 126;
            BinaryPrimitives.WriteUInt16BigEndian(buf.AsSpan(2), (ushort)len);
        }
        else
        {
            buf[1] = 127;
            BinaryPrimitives.WriteUInt64BigEndian(buf.AsSpan(2), (ulong)len);
        }
        payload.CopyTo(buf.AsSpan(headerLen));
        return buf;
    }

    /// <summary>
    /// 从 <paramref name="buf"/> 前 <paramref name="len"/> 字节里解析一帧；<paramref name="consumed"/>
    /// 是这一帧占用的字节数，调用方据此移动缓冲区。客户端帧必须带掩码（RFC 6455 §5.1）。
    /// </summary>
    public static WsParseStatus TryParseFrame(byte[] buf, int len, out WsFrame frame, out int consumed, out string? error)
    {
        frame = default;
        consumed = 0;
        error = null;

        if (len < 2) return WsParseStatus.NeedMore;

        byte b0 = buf[0];
        byte b1 = buf[1];
        bool fin = (b0 & 0x80) != 0;
        byte opcode = (byte)(b0 & 0x0F);
        if ((b0 & 0x70) != 0)
        {
            error = "RSV 位非零（未协商任何扩展）";
            return WsParseStatus.Error;
        }

        bool masked = (b1 & 0x80) != 0;
        if (!masked)
        {
            error = "客户端帧未掩码";
            return WsParseStatus.Error;
        }

        long payloadLen = b1 & 0x7F;
        int offset = 2;
        if (payloadLen == 126)
        {
            if (len < 4) return WsParseStatus.NeedMore;
            payloadLen = BinaryPrimitives.ReadUInt16BigEndian(buf.AsSpan(2));
            offset = 4;
        }
        else if (payloadLen == 127)
        {
            if (len < 10) return WsParseStatus.NeedMore;
            ulong v = BinaryPrimitives.ReadUInt64BigEndian(buf.AsSpan(2));
            if (v > MaxFrameBytes)
            {
                error = $"帧长度 {v} 超出上限";
                return WsParseStatus.Error;
            }
            payloadLen = (long)v;
            offset = 10;
        }

        bool isControl = (opcode & 0x8) != 0;
        if (isControl && (!fin || payloadLen > 125))
        {
            error = "控制帧不得分片且载荷不得超过 125 字节";
            return WsParseStatus.Error;
        }
        if (!isControl && payloadLen > MaxFrameBytes)
        {
            error = $"帧长度 {payloadLen} 超出上限";
            return WsParseStatus.Error;
        }

        if (len < offset + 4) return WsParseStatus.NeedMore;
        int maskOffset = offset;
        offset += 4;

        if (len < offset + payloadLen) return WsParseStatus.NeedMore;

        var payload = new byte[payloadLen];
        for (int i = 0; i < payloadLen; i++)
            payload[i] = (byte)(buf[offset + i] ^ buf[maskOffset + (i & 3)]);

        consumed = offset + (int)payloadLen;
        frame = new WsFrame(opcode, fin, payload);
        return WsParseStatus.Ok;
    }

    /// <summary>在请求头里取指定头字段的值（大小写不敏感，取首个匹配）；没有则返回 null。</summary>
    private static string? FindHeader(string head, string name)
    {
        foreach (var line in head.Split('\n'))
        {
            int idx = line.IndexOf(':');
            if (idx <= 0) continue;
            if (!line.AsSpan(0, idx).Trim().Equals(name, StringComparison.OrdinalIgnoreCase)) continue;
            return line[(idx + 1)..].Trim();
        }
        return null;
    }

    /// <summary>头字段值里是否含指定 token（按逗号分隔，大小写不敏感）。</summary>
    private static bool HeaderContainsToken(string head, string name, string token)
    {
        var value = FindHeader(head, name);
        if (value == null) return false;
        foreach (var t in value.Split(','))
            if (t.Trim().Equals(token, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }
}
