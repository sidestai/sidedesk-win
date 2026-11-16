using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;

namespace SideDesk.Services;

/// <summary>
/// FaviconService 的抓取节流与失败负缓存 partial（#874）：并发限流 + 失败分级。
/// 负缓存持久化到 favicon-failed.json，重启后对已知失败网址不再重抓；
/// 永久失败（站点可达但拒绝/无图标）为终态——不再自动重试，只有抓取成功才清除；
/// 瞬时失败（网络不可达）短 TTL，网络恢复后可自愈。
/// </summary>
public static partial class FaviconService
{
    // 网址 favicon 重抓节流 + 失败负缓存：分组内多个网址项缓存图标同时失效时，
    // 避免并发发起大量 HTTP 抓取；对确实抓不到 favicon 的网址记录失败时刻，TTL 内不再重试，
    // 防止每次渲染都对同一失败网址重复抓取（呼应“缓存图标丢失时重新获取一次”的语义）。
    private static readonly SemaphoreSlim _fetchThrottle = new(3, 3);
    private static readonly Dictionary<string, FailRecord> _fetchFailed = LoadFailed();
    private static readonly TimeSpan _fetchRetryInterval = TimeSpan.FromMinutes(10);
    private static string FailedFile => Path.Combine(DataDir, "favicon-failed.json");

    /// <summary>负缓存记录：失败时刻 + 是否永久失败（站点可达但拒绝/无图标）。</summary>
    private sealed class FailRecord
    {
        public DateTime FailedAtUtc { get; set; }
        public bool Permanent { get; set; }
    }

    private static Dictionary<string, FailRecord> LoadFailed()
    {
        try
        {
            if (File.Exists(FailedFile))
                return JsonConvert.DeserializeObject<Dictionary<string, FailRecord>>(File.ReadAllText(FailedFile)) ?? new();
        }
        catch (Exception ex) { Framework.RuntimeLog.Debug("Favicon", $"failed-index load failed: {ex.Message}"); }
        return new();
    }

    private static void SaveFailed()
    {
        try
        {
            Directory.CreateDirectory(DataDir);
            File.WriteAllText(FailedFile, JsonConvert.SerializeObject(_fetchFailed, Formatting.Indented));
        }
        catch (Exception ex) { Framework.RuntimeLog.Debug("Favicon", $"failed-index save failed: {ex.Message}"); }
    }

    /// <summary>
    /// 后台节流抓取网站 favicon：命中本地缓存立即返回（不占限流额度），否则排队等信号量后再抓取。
    /// 供“分组内多个网址项缓存图标同时失效需批量重抓”的场景使用，避免并发 HTTP 风暴；
    /// 失败负缓存已持久化（#874）：永久失败不再重试，瞬时失败 TTL 内不重试。
    /// </summary>
    public static async Task<string?> FetchFaviconThrottledAsync(string url)
    {
        var cached = GetValidCachedOrPurge(url);
        if (cached != null) return cached;

        var key = NormalizeKey(url);
        if (key == null) return null;

        if (IsFetchSuppressed(key)) return null;

        await _fetchThrottle.WaitAsync().ConfigureAwait(false);
        try { return (await FetchFaviconCoreAsync(url).ConfigureAwait(false)).Path; }
        finally { _fetchThrottle.Release(); }
    }

    /// <summary>网址是否处于失败负缓存中：供渲染层在调度图标自愈前短路，
    /// 已知失败的网址连抓取任务都不再发起（#874）。</summary>
    public static bool IsKnownFailed(string url)
    {
        var key = NormalizeKey(url);
        return key != null && IsFetchSuppressed(key);
    }

    /// <summary>负缓存判定：永久失败为终态（不再自动重试，成功抓取才清除）；瞬时失败 TTL 内抑制。</summary>
    private static bool IsFetchSuppressed(string key)
    {
        lock (_fetchFailed)
        {
            if (!_fetchFailed.TryGetValue(key, out var rec)) return false;
            return rec.Permanent || DateTime.UtcNow - rec.FailedAtUtc < _fetchRetryInterval;
        }
    }

    /// <summary>一次抓取过程中的失败信号：任一网络类失败 → 整体按瞬时处理（断网期间别把图标判死）。</summary>
    private sealed class FetchSignals
    {
        public bool SawTransient;

        public void FromHttpException(Exception ex)
        {
            bool permanent = ex is HttpRequestException { StatusCode: { } code } && IsPermanentHttpStatus(code);
            if (!permanent) SawTransient = true;   // 网络不可达/超时/5xx 等：站点状态未知，按瞬时
        }
    }

    /// <summary>永久失败状态码：站点可达但明确拒绝/不存在，短期内重试无意义。</summary>
    private static bool IsPermanentHttpStatus(HttpStatusCode code)
        => code is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden
            or HttpStatusCode.NotFound or HttpStatusCode.Gone;

    private static void RecordFailed(string key, bool permanent)
    {
        lock (_fetchFailed)
        {
            _fetchFailed[key] = new FailRecord { FailedAtUtc = DateTime.UtcNow, Permanent = permanent };
            SaveFailed();
        }
    }

    private static void ClearFailed(string key)
    {
        lock (_fetchFailed)
        {
            if (_fetchFailed.Remove(key)) SaveFailed();
        }
    }
}