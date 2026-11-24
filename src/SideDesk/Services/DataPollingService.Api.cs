using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using ChromeProtocol.Domains;
using ChromeProtocol.Runtime.Messaging.WebSockets;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Win32;
using SideDesk.Models;


namespace SideDesk.Services;

/// <summary>数据轮询：API 请求模式与取值表达式（#333 从主文件拆出）。</summary>
public partial class DataPollingService
{
    /// <summary>API 请求模式轮询：直接 HTTP GET/POST 取数，不经浏览器</summary>
    private static readonly HttpClient _httpClient = new() { Timeout = TimeSpan.FromSeconds(20) };

    private async Task PollApiAsync(DataDashboardItem item)
    {
        try
        {
            var isPost = string.Equals(item.ApiMethod, "POST", StringComparison.OrdinalIgnoreCase);
            using var req = new HttpRequestMessage(isPost ? HttpMethod.Post : HttpMethod.Get, item.TargetUrl);
            if (isPost)
                req.Content = new StringContent(item.ApiBody ?? "", Encoding.UTF8, "application/json");

            string body;
            using (var resp = await _httpClient.SendAsync(req))
            {
                if (!resp.IsSuccessStatusCode)
                    Framework.RuntimeLog.Debug($"[DataPolling] ✗ API request failed \"{item.Label}\": HTTP {(int)resp.StatusCode}");
                body = await resp.Content.ReadAsStringAsync();
            }

            var value = ExtractApiValue(body, item.ResponseExtract, item.ApiExtractType);
            if (value != "--") value = Models.DataDashboardItem.ApplyValueExtract(value, item.ExtractRegex, item.ExtractFormat);
            UpdateItemValue(item, value);
            Framework.RuntimeLog.Debug($"[DataPolling] ✓ API \"{item.Label}\" = \"{value}\"");
        }
        catch (Exception ex)
        {
            Framework.RuntimeLog.Debug($"[DataPolling] ✗ API request error \"{item.Label}\": {ex.GetType().Name}: {ex.Message}");
            UpdateItemValue(item, "--");
        }
    }

    /// <summary>从 API 响应中提取值：extractType=regex 时按正则首匹配（有分组取首分组）；否则按 JSON 路径（如 data.list[0].count）取值；留空返回整个响应；非 JSON 时回退返回原文</summary>
    private static string ExtractApiValue(string body, string? extract, string? extractType)
    {
        if (string.IsNullOrWhiteSpace(extract))
            return string.IsNullOrWhiteSpace(body) ? "--" : body.Trim();
        // 正则提取：首个匹配；含捕获组时取首分组，否则取整段匹配
        if (string.Equals(extractType, "regex", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                var m = System.Text.RegularExpressions.Regex.Match(body, extract);
                if (!m.Success) return "--";
                var text = m.Groups.Count > 1 ? m.Groups[1].Value : m.Value;
                return string.IsNullOrWhiteSpace(text) ? "--" : text;
            }
            catch (Exception ex)
            {
                Framework.RuntimeLog.Debug($"[DataPolling] regex extraction failed ({extract}): {ex.Message}");
                return "--";
            }
        }
        try
        {
            var token = Newtonsoft.Json.Linq.JToken.Parse(body).SelectToken(extract);
            if (token == null) return "--";
            var text = token.Type == Newtonsoft.Json.Linq.JTokenType.Object || token.Type == Newtonsoft.Json.Linq.JTokenType.Array
                ? token.ToString(Newtonsoft.Json.Formatting.None)
                : token.ToString();
            return string.IsNullOrWhiteSpace(text) ? "--" : text;
        }
        catch (Exception ex)
        {
            Framework.RuntimeLog.Debug($"[DataPolling] response extraction failed ({extract}): {ex.Message}");
            return string.IsNullOrWhiteSpace(body) ? "--" : body.Trim();
        }
    }

    /// <summary>更新数据项的值并触发事件（同一数据源的重复实例一并同步，保证多个窗口面板都收到更新）</summary>
    private void UpdateItemValue(DataDashboardItem item, string value)
        => ApplyItemUpdate(item, value, DateTime.Now, null);

    /// <summary>更新取数状态但保留最后一次成功值与时间戳，供卡片显示错误并等待用户手动处理</summary>
    private void UpdateItemError(DataDashboardItem item, string? error)
        => ApplyItemUpdate(item, item.Value, item.LastUpdated, error);

    private void ApplyItemUpdate(DataDashboardItem item, string value, DateTime? lastUpdated, string? error)
    {
        item.Value = value; item.LastUpdated = lastUpdated; item.LastError = error;

        List<DataDashboardItem>? group = null;
        lock (_itemsLock)
        {
            _itemGroups.TryGetValue(GetItemIdentity(item), out group);
        }

        if (group != null)
        {
            foreach (var dup in group)
            {
                if (!ReferenceEquals(dup, item)) { dup.Value = value; dup.LastUpdated = lastUpdated; dup.LastError = error; }
                DataUpdated?.Invoke(dup.Id, value);
            }
        }
        else
        {
            DataUpdated?.Invoke(item.Id, value);
        }
    }

    /// <summary>
    /// 获取或建立浏览器 CDP 连接（连接池复用）。
    /// forceLaunch=true 时允许再试一次自动启动隐藏浏览器。
}
