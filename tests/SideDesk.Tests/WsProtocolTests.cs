using System;
using System.Buffers.Binary;
using System.Text;
using SideDesk.Services;
using Xunit;

namespace SideDesk.Tests
{
    /// <summary>
    /// WsProtocol：RFC 6455 握手与分帧的纯函数（自实现传输层，见 WebSocketServerService）。
    /// </summary>
    public class WsProtocolTests
    {
        private const string SampleHead =
            "GET /chat HTTP/1.1\r\n" +
            "Host: server.example.com\r\n" +
            "Upgrade: websocket\r\n" +
            "Connection: Upgrade\r\n" +
            "Sec-WebSocket-Key: dGhlIHNhbXBsZSBub25jZQ==\r\n" +
            "Sec-WebSocket-Version: 13\r\n\r\n";

        [Fact]
        public void ComputeAccept_RFC6455示例取值()
        {
            // RFC 6455 §1.3 的官方示例：该 Key 必须得到该 Accept
            Assert.Equal("s3pPLMBiTxaQ9kYGzzhZRbK+xOo=", WsProtocol.ComputeAccept(SampleHead));
            Assert.True(WsProtocol.IsUpgradeRequest(SampleHead));
        }

        [Fact]
        public void IsUpgradeRequest_普通HTTP请求为假()
        {
            const string head = "GET / HTTP/1.1\r\nHost: 127.0.0.1\r\n\r\n";
            Assert.False(WsProtocol.IsUpgradeRequest(head));
            Assert.Null(WsProtocol.ComputeAccept(head));
        }

        [Fact]
        public void IsUpgradeRequest_Connection多值token也认()
        {
            const string head =
                "GET / HTTP/1.1\r\nConnection: keep-alive, Upgrade\r\nUpgrade: WebSocket\r\n" +
                "Sec-WebSocket-Key: dGhlIHNhbXBsZSBub25jZQ==\r\n\r\n";
            Assert.True(WsProtocol.IsUpgradeRequest(head));
        }

        [Theory]
        [InlineData(0, 2)]
        [InlineData(125, 2)]
        [InlineData(126, 4)]
        [InlineData(65535, 4)]
        [InlineData(65536, 10)]
        public void EncodeFrame_按载荷长度选头部(int payloadLen, int expectedHeaderLen)
        {
            var frame = WsProtocol.EncodeFrame(WsProtocol.OpText, new byte[payloadLen]);
            Assert.Equal(expectedHeaderLen, frame.Length - payloadLen);
            Assert.Equal(0x81, frame[0]);              // FIN + text
            Assert.Equal(0, frame[1] & 0x80);          // 服务端帧不掩码
        }

        [Fact]
        public void TryParseFrame_解析带掩码文本帧()
        {
            var payload = Encoding.UTF8.GetBytes("hello");
            var frame = MaskedFrame(WsProtocol.OpText, payload, fin: true);

            var status = WsProtocol.TryParseFrame(frame, frame.Length, out var parsed, out int consumed, out var error);

            Assert.Equal(WsParseStatus.Ok, status);
            Assert.Null(error);
            Assert.Equal(frame.Length, consumed);
            Assert.Equal(WsProtocol.OpText, parsed.Opcode);
            Assert.True(parsed.Fin);
            Assert.Equal("hello", Encoding.UTF8.GetString(parsed.Payload));
        }

        [Fact]
        public void TryParseFrame_数据不足返回NeedMore()
        {
            var frame = MaskedFrame(WsProtocol.OpText, Encoding.UTF8.GetBytes("hello"), fin: true);
            Assert.Equal(WsParseStatus.NeedMore,
                WsProtocol.TryParseFrame(frame, frame.Length - 2, out _, out _, out _));
        }

        [Fact]
        public void TryParseFrame_未掩码即协议错误()
        {
            // 客户端→服务端方向必须掩码（RFC 6455 §5.1）
            var frame = WsProtocol.EncodeFrame(WsProtocol.OpText, Encoding.UTF8.GetBytes("x"));
            Assert.Equal(WsParseStatus.Error,
                WsProtocol.TryParseFrame(frame, frame.Length, out _, out _, out var error));
            Assert.NotNull(error);
        }

        [Fact]
        public void TryParseFrame_控制帧超125字节即协议错误()
        {
            var frame = MaskedFrame(WsProtocol.OpPing, new byte[126], fin: true);
            Assert.Equal(WsParseStatus.Error,
                WsProtocol.TryParseFrame(frame, frame.Length, out _, out _, out _));
        }

        [Fact]
        public void TryParseFrame_RSV非零即协议错误()
        {
            var frame = MaskedFrame(WsProtocol.OpText, Array.Empty<byte>(), fin: true);
            frame[0] |= 0x40;
            Assert.Equal(WsParseStatus.Error,
                WsProtocol.TryParseFrame(frame, frame.Length, out _, out _, out _));
        }

        [Fact]
        public void TryParseFrame_识别分片头与续帧()
        {
            var part1 = MaskedFrame(WsProtocol.OpText, Encoding.UTF8.GetBytes("he"), fin: false);
            var part2 = MaskedFrame(WsProtocol.OpContinuation, Encoding.UTF8.GetBytes("llo"), fin: true);

            Assert.Equal(WsParseStatus.Ok, WsProtocol.TryParseFrame(part1, part1.Length, out var f1, out _, out _));
            Assert.False(f1.Fin);
            Assert.Equal(WsProtocol.OpText, f1.Opcode);

            Assert.Equal(WsParseStatus.Ok, WsProtocol.TryParseFrame(part2, part2.Length, out var f2, out _, out _));
            Assert.True(f2.Fin);
            Assert.Equal(WsProtocol.OpContinuation, f2.Opcode);
        }

        [Fact]
        public void TryParseFrame_消费长度只算一帧()
        {
            var a = MaskedFrame(WsProtocol.OpText, Encoding.UTF8.GetBytes("one"), fin: true);
            var b = MaskedFrame(WsProtocol.OpText, Encoding.UTF8.GetBytes("two!"), fin: true);
            var joined = new byte[a.Length + b.Length];
            a.CopyTo(joined, 0);
            b.CopyTo(joined, a.Length);

            Assert.Equal(WsParseStatus.Ok, WsProtocol.TryParseFrame(joined, joined.Length, out _, out int consumed, out _));
            Assert.Equal(a.Length, consumed);
        }

        /// <summary>构造一个客户端→服务端的掩码帧（<paramref name="fin"/> 控制是否末帧）。</summary>
        private static byte[] MaskedFrame(byte opcode, byte[] payload, bool fin)
        {
            var mask = new byte[] { 0x11, 0x22, 0x33, 0x44 };
            int len = payload.Length;
            int headerLen = 2 + (len < 126 ? 0 : len <= ushort.MaxValue ? 2 : 8) + 4;
            var buf = new byte[headerLen + len];
            buf[0] = (byte)((fin ? 0x80 : 0x00) | opcode);

            int offset;
            if (len < 126)
            {
                buf[1] = (byte)(0x80 | len);
                offset = 2;
            }
            else if (len <= ushort.MaxValue)
            {
                buf[1] = 0x80 | 126;
                BinaryPrimitives.WriteUInt16BigEndian(buf.AsSpan(2), (ushort)len);
                offset = 4;
            }
            else
            {
                buf[1] = 0x80 | 127;
                BinaryPrimitives.WriteUInt64BigEndian(buf.AsSpan(2), (ulong)len);
                offset = 10;
            }

            mask.CopyTo(buf, offset);
            offset += 4;
            for (int i = 0; i < len; i++) buf[offset + i] = (byte)(payload[i] ^ mask[i & 3]);
            return buf;
        }
    }
}
