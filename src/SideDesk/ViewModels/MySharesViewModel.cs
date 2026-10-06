using System;
using System.Collections.ObjectModel;
using System.Threading.Tasks;
using SideDesk.Framework;
using SideDesk.Services;

namespace SideDesk.ViewModels;

/// <summary>
/// 「我的分享」窗口（[UI-2] #72 Stage 4d 第十五批）：列出正在分享的微屏与卡片，
/// 可逐项取消分享。整改前这是 <c>MyShares_Click</c> 里命令式搭出来的 620×480 窗口
/// （含行构建与取消分享的 HTTP 调用），零测试覆盖。
/// 现在窗口壳在 <c>Views/MySharesWindow.xaml</c>，列表与取消分享在本 VM；
/// 服务端读写经 <see cref="IWindowsSeam"/>。
/// </summary>
public sealed class MySharesViewModel : ViewModelBase
{
    private readonly IWindowsSeam _seam;

    public MySharesViewModel(IWindowsSeam? seam = null)
    {
        _seam = seam ?? new WindowsSeam();
        RefreshCommand = new AsyncRelayCommand(LoadAsync);
        _ = LoadAsync();
    }

    // ==================== 注入的宿主能力（由窗口 code-behind 接线） ====================

    /// <summary>确认框：返回 true 表示用户确认</summary>
    public Func<string, string, bool> Confirm { get; set; } = (msg, title) => true;

    /// <summary>提示框（第三参为 true 时语义上是警告）</summary>
    public Action<string, string, bool> Alert { get; set; } = (msg, title, warn) => { };

    // ==================== 展示 ====================

    /// <summary>分享记录行</summary>
    public ObservableCollection<ShareRowViewModel> Rows { get; } = new();

    private string _statusText = "";
    /// <summary>状态文本（加载中 / 空态 / 拉取失败）</summary>
    public string StatusText
    {
        get => _statusText;
        private set => SetProperty(ref _statusText, value);
    }

    private bool _statusVisible = true;
    /// <summary>状态文本可见</summary>
    public bool StatusVisible
    {
        get => _statusVisible;
        private set => SetProperty(ref _statusVisible, value);
    }

    /// <summary>重新拉取分享列表</summary>
    public AsyncRelayCommand RefreshCommand { get; }

    // ==================== 加载 ====================

    /// <summary>拉取我的分享列表并渲染</summary>
    public async Task LoadAsync()
    {
        Rows.Clear();
        StatusVisible = true;
        StatusText = Lang.T("common.loading");

        var (rows, error) = await _seam.LoadMySharesAsync();
        if (rows == null)
        {
            StatusText = error ?? Lang.T("settings.fetchShareListFailed");
            return;
        }
        if (rows.Count == 0)
        {
            StatusText = Lang.T("settings.noShareRecords");
            return;
        }

        StatusVisible = false;
        foreach (var r in rows)
            Rows.Add(new ShareRowViewModel(r));
    }

    /// <summary>取消一条分享（复制模式的副本已归属接收者本人，取消仅失效链接；引用模式会连带清除导入记录）</summary>
    public async Task CancelAsync(ShareRowViewModel row)
    {
        if (row == null || row.IsCancelling) return;

        string confirmMsg = row.IsCopyMode
            ? Lang.TF("settings.cancelShareConfirmKeepCopies", row.Title)
            : Lang.TF("settings.cancelShareConfirmClearRecords", row.Title);
        if (!Confirm(confirmMsg, Lang.T("settings.cancelShare"))) return;

        row.IsCancelling = true;
        var (ok, msg) = await _seam.CancelShareAsync(row.ShareId);
        if (ok)
        {
            Rows.Remove(row);
            if (Rows.Count == 0)
            {
                StatusVisible = true;
                StatusText = Lang.T("settings.noShareRecords");
            }
        }
        else
        {
            row.IsCancelling = false;
            Alert(msg, Lang.T("common.error"), true);
        }
    }
}

/// <summary>一条分享记录：标题（含等级与模式）+ 明细（短码 / 使用次数 / 浏览 / 导入者 / 创建时间）</summary>
public sealed class ShareRowViewModel : ViewModelBase
{
    public ShareRowViewModel(ShareRowData data)
    {
        ShareId = data.ShareId;
        IsCopyMode = data.IsCopyMode;
        Title = data.Title;
        TitleText = $"{data.Title}  [{data.Level}·{data.Mode}]";
        DetailText = Lang.TF("settings.shareCodeStats", data.Code, data.UsedText, data.MaxUsesText,
            data.Views, data.ImporterCount, data.Created);
    }

    /// <summary>分享记录 Id（取消分享用）</summary>
    public string ShareId { get; }

    /// <summary>是否复制模式（取消分享的提示文案不同）</summary>
    public bool IsCopyMode { get; }

    /// <summary>标题（确认文案里用）</summary>
    public string Title { get; }

    /// <summary>标题行：「标题  [等级·模式]」</summary>
    public string TitleText { get; }

    /// <summary>明细行：短码 / 已用 / 上限 / 浏览 / 导入者 / 创建时间</summary>
    public string DetailText { get; }

    private bool _isCancelling;
    /// <summary>正在取消（禁用按钮防重复点击）</summary>
    public bool IsCancelling
    {
        get => _isCancelling;
        set
        {
            if (SetProperty(ref _isCancelling, value)) OnPropertyChanged(nameof(CancelEnabled));
        }
    }

    /// <summary>「取消分享」按钮可用</summary>
    public bool CancelEnabled => !IsCancelling;
}
