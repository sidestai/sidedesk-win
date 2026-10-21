using System;
using System.Net;
using Newtonsoft.Json.Linq;

namespace SideDesk.Services;

/// <summary>
/// <see cref="HttpServerService"/> 的**错误响应**（partial 拆分——主文件冻结只减不增，异常响应逻辑在此生长）。
/// </summary>
public sealed partial class HttpServerService
{
    /// <summary>
    /// 写 500 错误响应：异常消息进响应体（本机 127.0.0.1 服务，无泄露面）。
    /// 原先 500 只落 Debug（默认门槛 Info 不落盘）且响应体为空，瞬态异常现场无从回溯——
    /// 调用方已升 Error 落盘，这里补上可读的响应体。
    /// </summary>
    private static void WriteErrorResponse(LoopbackHttpResponse response, Exception ex)
    {
        try
        {
            WriteJson(response, 500, new JObject { ["error"] = ex.Message }.ToString());
        }
        catch
        {
            // 静默: 响应已起头或连接已断，写 500 体失败后无更多诊断可做，只需关连接
            try { response.Close(); } catch { } // 静默: Close 再失败即连接已死，无诊断价值
        }
    }
}
