using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Text;

namespace SideDesk.Services;

/// <summary>请求头解析结果：数据不足（等下一个 TCP 分段）/ 解析成功 / 协议错误。</summary>
internal enum HttpParseStatus
{
    NeedMore,
    Ok,
    Error,
}

/// <summary>已解析的 HTTP/1.1 请求头（请求行 + 头字段）。</summary>
internal readonly struct HttpRequestHead
{
    public readonly string Method;
    public readonly string Target;
    public readonly string Version;
    public readonly Dictionary<string, string> Headers;

    public HttpRequestHead(string method, string target, string version, Dictionary<string, string> headers)
    {
        Method = method;
        Target = target;
        Version = version;
        Headers = headers;
    }

    /// <summary>取头字段值（大小写不敏感）；没有则返回 null。</summary>
    public string? Header(string name) => Headers.TryGetValue(name, out var value) ? value : null;

    /// <summary>Content-Length（缺失或非法一律按 0）。</summary>
    public long ContentLength => long.TryParse(Header("Content-Length"), out var n) && n > 0 ? n : 0;
}

/// <summary>
/// HTTP/1.1 请求头解析与响应构造的纯函数（internal：仅供 <see cref="LoopbackHttpListener"/> 及其单测使用）。
/// <para>
/// 为什么自实现而不用 <c>System.Net.HttpListener</c>：后者在 Windows 上走 http.sys，而 Wine 的
/// <c>httpapi.dll</c> 把取消请求用到的 <c>HttpCancelHttpRequest</c> 实现成**空桩**（导出存在、
/// 函数体是 <c>__wine_spec_unimplemented_stub</c>）——.NET 在
/// <c>HttpListenerResponse.Abort()</c>/关闭请求队列时调到它，Wine 直接
/// <c>unimplemented function ... aborting</c> 打死整个进程。改用原始套接字后 Windows 与 Wine
/// 两侧行为一致（同 #614 对 WebSocket 桥、#584 对测试假网关的做法）。
/// </para>
/// </summary>
internal static class HttpProtocol
{
    /// <summary>请求头最大字节数（超出即视为协议错误）。</summary>
    public const int MaxHeadBytes = 32 * 1024;

    /// <summary>请求体最大字节数（超出部分被截断——本机回环面没有大 body 场景）。</summary>
    public const int MaxBodyBytes = 8 * 1024 * 1024;

    /// <summary>chunked 编码的终止块。</summary>
    public static readonly byte[] ChunkTerminator = Encoding.ASCII.GetBytes("0\r\n\r\n");

    private static readonly byte[] HeadEnd = Encoding.ASCII.GetBytes("\r\n\r\n");

    private static readonly Dictionary<int, string> ReasonPhrases = new()
    {
        [200] = "OK",
        [204] = "No Content",
        [302] = "Found",
        [400] = "Bad Request",
        [401] = "Unauthorized",
        [403] = "Forbidden",
        [404] = "Not Found",
        [405] = "Method Not Allowed",
        [500] = "Internal Server Error",
        [502] = "Bad Gateway",
    };

    /// <summary>状态码对应的原因短语（未登记的一律空串）。</summary>
    public static string ReasonPhrase(int status) => ReasonPhrases.TryGetValue(status, out var phrase) ? phrase : "";

    /// <summary>
    /// 从 <paramref name="buf"/> 前 <paramref name="len"/> 字节里解析请求头；
    /// <paramref name="headLength"/> 是头部（含空行）占用的字节数，body 自该偏移开始。
    /// </summary>
    public static HttpParseStatus TryParseRequestHead(byte[] buf, int len, out HttpRequestHead head, out int headLength, out string? error)
    {
        head = default;
        headLength = 0;
        error = null;

        int end = IndexOfHeadEnd(buf, len);
        if (end < 0)
        {
            if (len > MaxHeadBytes)
            {
                error = "请求头超出上限";
                return HttpParseStatus.Error;
            }
            return HttpParseStatus.NeedMore;
        }

        headLength = end;
        var lines = Encoding.Latin1.GetString(buf, 0, end - HeadEnd.Length).Split("\r\n");

        var requestLine = lines[0].Split(' ');
        if (requestLine.Length < 3)
        {
            error = "请求行格式非法";
            return HttpParseStatus.Error;
        }

        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 1; i < lines.Length; i++)
        {
            var line = lines[i];
            int colon = line.IndexOf(':');
            // 非法头行一律跳过（宽容处理，与 http.sys 一致不视为致命）
            if (colon <= 0) continue;
            var name = line[..colon].Trim();
            if (name.Length == 0) continue;
            var value = line[(colon + 1)..].Trim();
            headers[name] = headers.TryGetValue(name, out var prev) ? prev + ", " + value : value;
        }

        head = new HttpRequestHead(requestLine[0], requestLine[1], requestLine[2], headers);
        return HttpParseStatus.Ok;
    }

    /// <summary>构造响应头（含起始行与结尾空行）；响应一律 <c>Connection: close</c>。</summary>
    public static byte[] BuildResponseHead(int status, string? contentType, long contentLength, bool chunked, IEnumerable<KeyValuePair<string, string>>? extraHeaders)
    {
        var sb = new StringBuilder();
        sb.Append("HTTP/1.1 ").Append(status).Append(' ').Append(ReasonPhrase(status)).Append("\r\n");
        if (!string.IsNullOrEmpty(contentType))
            sb.Append("Content-Type: ").Append(contentType).Append("\r\n");
        if (chunked)
            sb.Append("Transfer-Encoding: chunked\r\n");
        else if (status != 204 && status != 304)
            sb.Append("Content-Length: ").Append(Math.Max(0, contentLength)).Append("\r\n");
        sb.Append("Connection: close\r\n");
        if (extraHeaders != null)
        {
            foreach (var header in extraHeaders)
                sb.Append(header.Key).Append(": ").Append(header.Value).Append("\r\n");
        }
        sb.Append("\r\n");
        return Encoding.ASCII.GetBytes(sb.ToString());
    }

    /// <summary>把一个数据块编码成 chunked 传输的一段（含长度行与结尾 CRLF）。</summary>
    public static byte[] EncodeChunk(ReadOnlySpan<byte> payload)
    {
        var header = Encoding.ASCII.GetBytes(payload.Length.ToString("x") + "\r\n");
        var chunk = new byte[header.Length + payload.Length + 2];
        header.CopyTo(chunk, 0);
        payload.CopyTo(chunk.AsSpan(header.Length));
        chunk[^2] = (byte)'\r';
        chunk[^1] = (byte)'\n';
        return chunk;
    }

    /// <summary>
    /// 解析 URL 查询串为 <see cref="NameValueCollection"/>（键与值均做 URL 解码，<c>+</c> 视为空格）——
    /// 语义与 <c>HttpListenerRequest.QueryString</c> 一致，供 <see cref="LoopbackHttpRequest.QueryString"/> 使用。
    /// </summary>
    public static NameValueCollection ParseQuery(string? rawQuery)
    {
        var collection = new NameValueCollection();
        if (string.IsNullOrEmpty(rawQuery)) return collection;
        foreach (var pair in rawQuery.TrimStart('?').Split('&'))
        {
            if (pair.Length == 0) continue;
            int idx = pair.IndexOf('=');
            var name = idx < 0 ? pair : pair[..idx];
            if (name.Length == 0) continue;
            var value = idx < 0 ? "" : pair[(idx + 1)..];
            collection[UrlDecode(name)] = UrlDecode(value);
        }
        return collection;
    }

    private static string UrlDecode(string value) => Uri.UnescapeDataString(value.Replace("+", "%20"));

    /// <summary>定位请求头结束（<c>\r\n\r\n</c>）之后的首个偏移；未出现返回 -1。</summary>
    private static int IndexOfHeadEnd(byte[] buf, int len)
    {
        for (int i = HeadEnd.Length - 1; i < len; i++)
        {
            if (buf[i] != HeadEnd[^1] || buf[i - 1] != HeadEnd[^2] || buf[i - 2] != HeadEnd[^3] || buf[i - 3] != HeadEnd[0])
                continue;
            return i + 1;
        }
        return -1;
    }
}
