using System;
using System.Net.Http;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using Newtonsoft.Json.Linq;
using SideDesk.Framework;
using SideDesk.Services;

namespace SideDesk.ViewModels;

/// <summary>
/// 导入分享对话框（[UI-2] #72 Stage 4c）的 ViewModel：短码/链接 → 查询预览 → 确认导入的两步流程。
/// <para>
/// 「导入落库」要动 MainWindow 的窗口配置与 dock 状态，故由调用方以委托注入；
/// 「查询预览」默认走真实服务端接口 —— 两者在测试里都可换成替身，
/// 本类因此不持有窗口引用，脱离 WPF 也能跑。
/// </para>
/// <para>
/// 消息框的 owner 必须是对话框自身，而窗口构造晚于 ViewModel，
/// 故经 <see cref="ShowMessage"/> 由窗口后置注入，不走构造参数。
/// </para>
/// </summary>
public sealed class ShareImportViewModel : ViewModelBase
{
    private readonly Func<string, Task<SharePreviewInfo>> _previewLookup;
    private readonly Func<string, string, Task> _importExecutor;

    private string _shareCode = "";
    private string _queryButtonText;
    private string _importButtonText;
    private bool _hasPreview;
    private string _previewTitle = "";
    private string _previewTypeText = "";
    private string _previewModeText = "";
    private string? _cachedCode;
    private string _cachedShareLevel = "";

    /// <param name="importExecutor">执行导入，参数为短码与分享级别（bar/item）；由 MainWindow 传入</param>
    /// <param name="previewLookup">查询预览；默认调服务端 /api/sidebar/share/{code}</param>
    public ShareImportViewModel(
        Func<string, string, Task> importExecutor,
        Func<string, Task<SharePreviewInfo>>? previewLookup = null)
    {
        _importExecutor = importExecutor ?? throw new ArgumentNullException(nameof(importExecutor));
        _previewLookup = previewLookup ?? LookupPreviewFromServerAsync;
        _queryButtonText = Lang.T("common.query");
        _importButtonText = Lang.T("nativePanel.confirmImport");

        QueryCommand = new AsyncRelayCommand(QueryAsync);
        // 只有查询成功（拿到短码与分享级别）才放开导入，与原实现的 importBtn.IsEnabled 一致
        ImportCommand = new AsyncRelayCommand(ImportAsync, () => _cachedCode is not null);
    }

    /// <summary>用户输入的短码或分享链接（绑定输入框）</summary>
    public string ShareCode
    {
        get => _shareCode;
        set => SetProperty(ref _shareCode, value);
    }

    /// <summary>查询按钮文案：查询中切「查询中…」，结束后复位</summary>
    public string QueryButtonText
    {
        get => _queryButtonText;
        private set => SetProperty(ref _queryButtonText, value);
    }

    /// <summary>导入按钮文案：导入中切「导入中…」，结束后复位</summary>
    public string ImportButtonText
    {
        get => _importButtonText;
        private set => SetProperty(ref _importButtonText, value);
    }

    /// <summary>预览区是否可见（查询成功后才显示）</summary>
    public bool HasPreview
    {
        get => _hasPreview;
        private set => SetProperty(ref _hasPreview, value);
    }

    /// <summary>预览标题：条目级用条目显示名，窗口级用窗口标题</summary>
    public string PreviewTitle
    {
        get => _previewTitle;
        private set => SetProperty(ref _previewTitle, value);
    }

    /// <summary>预览类型行（模块窗口 / 窗口含 N 个模块）</summary>
    public string PreviewTypeText
    {
        get => _previewTypeText;
        private set => SetProperty(ref _previewTypeText, value);
    }

    /// <summary>预览模式行（副本 / 引用实时数据）</summary>
    public string PreviewModeText
    {
        get => _previewModeText;
        private set => SetProperty(ref _previewModeText, value);
    }

    /// <summary>消息框显示（标题, 正文）；由窗口构造后注入（owner 须为窗口自身）</summary>
    public Action<string, string>? ShowMessage { get; set; }

    /// <summary>查询预览（查询中禁用自身）</summary>
    public ICommand QueryCommand { get; }

    /// <summary>确认导入（未查询成功时不可用，导入中禁用自身）</summary>
    public ICommand ImportCommand { get; }

    /// <summary>
    /// 步骤1：抠短码 → 查服务端预览 → 填预览区并放开导入。
    /// 失败按原实现两分：服务端明确回报失败用其 msg，网络/解析异常套「查询失败」模板。
    /// </summary>
    public async Task QueryAsync()
    {
        string input = ShareCode.Trim();
        if (string.IsNullOrEmpty(input)) return;

        string code = ExtractCode(input);
        RuntimeLog.Debug($"[ImportShare] user input: '{input}' -> code: '{code}'");

        QueryButtonText = Lang.T("nativePanel.querying");
        ResetPreview();
        try
        {
            var preview = await _previewLookup(code);
            PreviewTitle = preview.ShareLevel == "item" ? preview.DisplayName : preview.BarTitle;
            PreviewTypeText = preview.ShareLevel == "item"
                ? Lang.TF("nativePanel.typeModuleWindow", preview.ItemType, preview.BarTitle)
                : Lang.TF("nativePanel.typeWindowModulesIn", preview.ItemCount);
            PreviewModeText = Lang.TF("nativePanel.shareMode", preview.ShareMode == "copy"
                ? Lang.T("settings.shareModeCopyHint")
                : Lang.T("nativePanel.referenceLiveDataHint"));
            HasPreview = true;
            _cachedCode = code;
            _cachedShareLevel = preview.ShareLevel;
        }
        catch (ShareQueryFailedException ex)
        {
            RuntimeLog.Debug($"[ImportShare] preview failed: {ex.Message}");
            ShowMessage?.Invoke(Lang.T("screenTime.queryFailed"), ex.Message);
        }
        catch (Exception ex)
        {
            RuntimeLog.Debug($"[ImportShare] preview error: {ex.Message}");
            ShowMessage?.Invoke(Lang.T("common.error"), Lang.TF("nativePanel.queryFailed", ex.Message));
        }
        finally
        {
            QueryButtonText = Lang.T("common.query");
            CommandManager.InvalidateRequerySuggested(); // 预览结果决定导入命令可用性
        }
    }

    /// <summary>
    /// 步骤2：用缓存的短码与分享级别执行导入。
    /// 关窗与成功提示都在注入的执行器里（与原实现同序：先关窗再提示）。
    /// </summary>
    public async Task ImportAsync()
    {
        if (_cachedCode is null) return;
        ImportButtonText = Lang.T("nativePanel.importing");
        try
        {
            await _importExecutor(_cachedCode, _cachedShareLevel);
        }
        finally
        {
            ImportButtonText = Lang.T("nativePanel.confirmImport");
        }
    }

    /// <summary>从分享链接里抠短码（形如 https://host/s/XXXX）；非链接输入原样当短码</summary>
    private static string ExtractCode(string input)
    {
        if (!input.Contains("/s/")) return input;
        var parts = input.Split("/s/");
        return parts.Length > 1 ? parts[1].Trim().TrimEnd('/') : input;
    }

    /// <summary>查询前清掉上一次的预览与导入资格（与原实现一致：改了输入必须重查才能导入）</summary>
    private void ResetPreview()
    {
        HasPreview = false;
        PreviewTitle = "";
        PreviewTypeText = "";
        PreviewModeText = "";
        _cachedCode = null;
        _cachedShareLevel = "";
    }

    /// <summary>真实查询：GET /api/sidebar/share/{code}，带账号 token</summary>
    private static async Task<SharePreviewInfo> LookupPreviewFromServerAsync(string code)
    {
        var token = (Application.Current as App)?.AppSettings?.AccountToken;
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
        string previewUrl = $"{Constants.URLs.ServerBaseUrl}/api/sidebar/share/{Uri.EscapeDataString(code)}";
        RuntimeLog.Debug($"[ImportShare] preview request: GET {previewUrl}");
        using var req = new HttpRequestMessage(HttpMethod.Get, previewUrl);
        req.Headers.TryAddWithoutValidation("Authorization", "Bearer " + token);
        using var resp = await HttpLog.SendAsync(http, req);
        string json = await resp.Content.ReadAsStringAsync();
        RuntimeLog.Debug($"[ImportShare] preview response HTTP {(int)resp.StatusCode}: {json}");
        var root = JObject.Parse(json);

        if (root["code"]?.ToObject<int>() != 200)
            throw new ShareQueryFailedException(root["msg"]?.ToString() ?? Lang.T("nativePanel.shareExpiredOrMissing"));

        var d = root["data"]!;
        return new SharePreviewInfo(
            ShareLevel: d["shareLevel"]?.ToString() ?? "bar",
            ShareMode: d["shareMode"]?.ToString() ?? "copy",
            BarTitle: d["barTitle"]?.ToString() ?? Lang.T("settings.untitledWindow"),
            ItemType: d["itemType"]?.ToString() ?? "",
            ItemTitle: d["itemTitle"]?.ToString() ?? "",
            ItemCount: d["itemCount"]?.ToObject<int>() ?? 0);
    }
}

/// <summary>一条分享的服务端预览（/api/sidebar/share/{code} 响应的 data 段）</summary>
public sealed record SharePreviewInfo(
    string ShareLevel, string ShareMode, string BarTitle, string ItemType, string ItemTitle, int ItemCount)
{
    /// <summary>条目级分享的显示名：条目标题优先，其次条目类型，最后回落到所在窗口标题</summary>
    public string DisplayName => !string.IsNullOrEmpty(ItemTitle) ? ItemTitle
        : !string.IsNullOrEmpty(ItemType) ? ItemType
        : BarTitle;
}

/// <summary>服务端明确回报的查询失败（分享已过期/不存在）——用户可见正文直接取服务端 msg</summary>
public sealed class ShareQueryFailedException : Exception
{
    public ShareQueryFailedException(string message) : base(message)
    {
    }
}
