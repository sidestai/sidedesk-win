using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace SideDesk.Services;

/// <summary>
/// 后端接口共用骨架（#402）：Bearer 注入 + 统一信封解包 + 认证失败记账 + 受保护的响应映射。
///
/// <para><b>为什么存在</b>：<see cref="FriendService"/> / <see cref="TeamService"/> /
/// <see cref="DigitalEmployeeApiService"/> 各自抄了一份完全相同的「六件套」
/// —— BaseUrl / HttpClient / GetToken / CreateRequest / ParseResponseTokenAsync / LastAuthFailed
/// —— 于是每个接口方法都要把「建请求 → HttpLog 发送 → 解信封」再排一遍。同一段约 15 行的
/// 骨架在不同文件里逐字重复 8 次。</para>
///
/// <para><b>信封约定</b>（后端统一）：HTTP 200 携带 <c>{ code, msg, data }</c>。认证失败既可能
/// 是 HTTP 401/403，也可能是 HTTP 200 包着 <c>code: 401/403</c> —— 后端两种形态都出现过，
/// 故两个层面都要认。</para>
///
/// <para><b>失败必回落，异常不出边界</b>：网络、解析、**以及响应映射**三类失败都不向外抛。
/// 前两类落成 <see cref="ApiEnvelope.TransportFailed"/>，映射失败由三个映射通道
/// （<see cref="SendListAsync{T}"/> / <see cref="SendObjectAsync{T}"/> /
/// <see cref="SendMappedAsync{TResult}"/>）记日志后回落。这是重写时差点丢掉的一条：
/// 重构前各方法把 <c>ToObject</c> 包在自己的 try/catch 里，改由共用骨架承载后必须显式接住，
/// 否则后端一个畸形字段就会把「优雅降级」变成调用方异常。</para>
///
/// <para><b>LastAuthFailed 口径</b>：HTTP 401/403 或业务 code 401/403 → 置 true；
/// HTTP 成功且业务 code 非 401/403 → 复位 false；其余（HTTP 其他错误码）→ 不改写。
/// 语义即属性名承诺的「最近一次请求是否因认证失败」。</para>
/// </summary>
internal sealed class BackendApiClient
{
    private readonly HttpClient _http;
    private readonly string _logTag;
    private readonly string _baseUrl;

    /// <param name="logTag">日志前缀，如 <c>[Friend]</c>。沿用各服务原有标签，保住既有日志检索口径。</param>
    /// <param name="timeout">沿用各服务原有超时（30s / 15s），不在此统一 —— 统一超时是行为变更，不是重构。</param>
    /// <param name="handler">仅测试注入；生产传 null 走默认 handler。</param>
    internal BackendApiClient(string logTag, TimeSpan timeout, HttpMessageHandler? handler = null)
    {
        _logTag = logTag;
        _baseUrl = Constants.URLs.ServerBaseUrl;
        _http = handler == null
            ? new HttpClient { Timeout = timeout }
            : new HttpClient(handler) { Timeout = timeout };
    }

    /// <summary>最近一次请求是否因认证失败（401/403）。口径见类型注释。</summary>
    internal bool LastAuthFailed { get; private set; }

    /// <summary>裸客户端：仅极少数不走统一信封的调用用（如头像 OSS 签名直传）。</summary>
    internal HttpClient Http => _http;

    /// <summary>
    /// 发请求并解信封。<paramref name="path"/> 以 <c>/</c> 开头，相对
    /// <see cref="Constants.URLs.ServerBaseUrl"/>；<paramref name="body"/> 非空时序列化为
    /// JSON 请求体（传空 JObject 即等价于原来的显式 <c>"{}"</c>）。
    /// </summary>
    internal async Task<ApiEnvelope> SendAsync(HttpMethod method, string path, JObject? body = null)
    {
        try
        {
            using var req = new HttpRequestMessage(method, _baseUrl + path);
            req.Headers.TryAddWithoutValidation("Authorization", "Bearer " + GetToken());
            if (body != null)
                req.Content = new StringContent(body.ToString(Formatting.None), Encoding.UTF8, "application/json");

            using var resp = await HttpLog.SendAsync(_http, req).ConfigureAwait(false);
            string json = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
            Framework.RuntimeLog.Debug($"{_logTag} {(int)resp.StatusCode} {method.Method} {path}: {json}");

            var (ok, msg, data, authFlag) = ParseEnvelope(resp.StatusCode, json);
            if (authFlag.HasValue) LastAuthFailed = authFlag.Value;
            return new ApiEnvelope(ok, msg, data, TransportFailed: false, TransportError: null);
        }
        catch (Exception ex)
        {
            // 请求没送出去 / 响应不是 JSON —— 调用方据此回落（各接口回落值不同）
            Framework.RuntimeLog.Debug($"{_logTag} {method.Method} {path} 请求失败: {ex.Message}");
            return new ApiEnvelope(false, "", null, TransportFailed: true, TransportError: ex.Message);
        }
    }

    /// <summary>
    /// 取列表：data 须为 JSON 数组，映射为 <c>List&lt;T&gt;</c>；data 不是数组时回落 null。
    /// 映射失败同样回落 null（不抛）—— 与重构前各方法把 ToObject 包在自身 try/catch 里的语义一致。
    /// </summary>
    internal async Task<List<T>?> SendListAsync<T>(HttpMethod method, string path, JObject? body = null)
    {
        var r = await SendAsync(method, path, body).ConfigureAwait(false);
        if (r.Data is not JArray arr) return null;
        try
        {
            return arr.ToObject<List<T>>() ?? new List<T>();
        }
        catch (Exception ex)
        {
            LogMapFailure(method, path, ex);
            return null;
        }
    }

    /// <summary>取对象：data 须为 JSON 对象，映射为 <typeparamref name="T"/>；否则回落 null（映射失败也不抛）。</summary>
    internal async Task<T?> SendObjectAsync<T>(HttpMethod method, string path, JObject? body = null) where T : class
    {
        var r = await SendAsync(method, path, body).ConfigureAwait(false);
        if (r.Data is not JObject obj) return null;
        try
        {
            return obj.ToObject<T>();
        }
        catch (Exception ex)
        {
            LogMapFailure(method, path, ex);
            return null;
        }
    }

    /// <summary>
    /// 自定义映射的受保护通道：把「从 data 里逐字段取」这类方法特定的解包逻辑包起来，
    /// 映射异常记日志后回落 <paramref name="fallback"/>。用于形状与上面两个通道都不吻合的少数接口
    /// （取码、取模板详情等）。
    /// </summary>
    internal async Task<TResult> SendMappedAsync<TResult>(HttpMethod method, string path,
        Func<JToken?, TResult> map, TResult fallback, JObject? body = null)
    {
        var r = await SendAsync(method, path, body).ConfigureAwait(false);
        try
        {
            return map(r.Data);
        }
        catch (Exception ex)
        {
            LogMapFailure(method, path, ex);
            return fallback;
        }
    }

    private void LogMapFailure(HttpMethod method, string path, Exception ex)
        => Framework.RuntimeLog.Debug($"{_logTag} {method.Method} {path} 响应映射失败（已回落）: {ex.Message}");

    /// <summary>
    /// 纯函数：HTTP 状态 + 响应体 → 信封语义。抽成静态是为了能被单测逐分支钉死 ——
    /// 网络路径在单测里无法穷举，而全部分支判断都集中在这里。
    /// </summary>
    /// <returns>
    /// <c>Ok</c>=业务成功（HTTP 成功且 code==200）；<c>Msg</c>=后端提示语；
    /// <c>Data</c>=data 节点；<c>AuthFlag</c>=是否改写 LastAuthFailed，<c>null</c> 表示不改写。
    /// </returns>
    /// <exception cref="Newtonsoft.Json.JsonException">响应体不是合法 JSON —— 由调用方按传输失败处理</exception>
    internal static (bool Ok, string Msg, JToken? Data, bool? AuthFlag) ParseEnvelope(HttpStatusCode status, string json)
    {
        bool httpAuth = status == HttpStatusCode.Unauthorized || status == HttpStatusCode.Forbidden;
        bool httpOk = (int)status is >= 200 and < 300;

        if (!httpOk)
            return (false, "", null, httpAuth ? true : null);   // 非认证类 HTTP 错误不改写标记

        var root = JObject.Parse(json);
        int code = root["code"]?.Value<int>() ?? 0;
        string msg = root["msg"]?.Value<string>() ?? "";

        if (code == 401 || code == 403)
            return (false, msg, null, true);

        // 业务非 200 必须把 data 一并丢掉：调用方（列表/对象方法）只判 data 的存在性、
        // 不看成功标志，留着 data 会把「后端报错但捎带数据」渲染成真实数据。
        // 这条守卫在旧三处 ParseResponseTokenAsync 里都有（`if (bizCode != 200) return null;`），
        // 重写时丢过一次 —— 由回归测试钉住。
        if (code != 200)
            return (false, msg, null, false);

        // HTTP 成功且业务非认证失败 → 复位标记（这正是属性名承诺的语义）
        return (true, msg, root["data"], false);
    }

    /// <summary>读当前账号 token。取不到（非 WPF 宿主 / 未登录）返回空串，不抛。</summary>
    private static string GetToken()
        => (System.Windows.Application.Current as SideDesk.App)?.AppSettings.AccountToken ?? "";
}

/// <summary>
/// 一次请求的信封结果。<see cref="TransportFailed"/>=请求发送或响应解析阶段失败
/// （未拿到可用信封），此时 <see cref="TransportError"/> 为异常原文、<see cref="Data"/> 为 null。
/// </summary>
internal readonly record struct ApiEnvelope(bool Ok, string Msg, JToken? Data, bool TransportFailed, string? TransportError);
