using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using SideDesk.Framework;
using SideDesk.Services;

namespace SideDesk.ViewModels;

/// <summary>
/// 设置-开发者页（[UI-2] #72 Stage 4d）的 ViewModel：API 密钥管理 + AI 环境体检入口 + 隐藏测试面板的揭示状态。
/// <para>
/// 整改前这些状态与流程散在 <c>SettingsWindow</c> 主文件与它的 <c>.ApiKey.cs</c> / <c>.EnvScan.cs</c>
/// 两个 partial 里，界面由 code-behind 命令式拼装；现在状态与命令在本类，界面在
/// <c>Views/DeveloperSettingsPage.xaml</c>。
/// </para>
/// <para>
/// 需要 owner 窗口的两件事（消息框、新建密钥对话框）由页面 code-behind 后置注入——
/// owner 必须是窗口自身，而窗口晚于 ViewModel 存在（同 4c 的 ShowMessage 处理）。
/// 密钥服务、剪贴板、延时同样可注入，故本类单测脱离 WPF、网络与剪贴板。
/// </para>
/// </summary>
public sealed class DeveloperSettingsViewModel : ViewModelBase
{
    private readonly Func<Task<List<ApiKeyInfo>?>> _listKeys;
    private readonly Func<string, string?, Task<(bool ok, string msg, string key)>> _createKey;
    private readonly Func<int, Task<(bool ok, string msg)>> _deleteKey;
    private readonly Func<string?> _accountToken;
    private readonly Action<string> _copyToClipboard;
    private readonly Func<TimeSpan, Task> _delay;
    private readonly Func<(int Docs, int Chunks)> _memoryStats;
    private readonly Func<int> _clearMemory;

    private bool _isLoading;
    private bool _isLoggedIn;
    private bool _hasCreatedKey;
    private string _createdKey = "";
    private bool _isCreatedKeyCopied;
    private string _emptyText;
    private bool _hasEmptyText = true;
    private bool _isPageVisible;
    private bool _isTestPanelVisible;
    private int _f12Count;

    /// <param name="listKeys">密钥列表；默认 <c>ApiKeyService.ListAsync</c></param>
    /// <param name="createKey">新建密钥；默认 <c>ApiKeyService.CreateAsync</c></param>
    /// <param name="deleteKey">删除密钥；默认 <c>ApiKeyService.DeleteAsync</c></param>
    /// <param name="accountToken">账号 token；默认读当前 AppSettings（未登录返回空）</param>
    /// <param name="copyToClipboard">写剪贴板；默认 <c>Clipboard.SetText</c>（失败静默）</param>
    /// <param name="delay">「已复制」文案的复位延时；默认 <c>Task.Delay</c></param>
    public DeveloperSettingsViewModel(
        Func<Task<List<ApiKeyInfo>?>>? listKeys = null,
        Func<string, string?, Task<(bool ok, string msg, string key)>>? createKey = null,
        Func<int, Task<(bool ok, string msg)>>? deleteKey = null,
        Func<string?>? accountToken = null,
        Action<string>? copyToClipboard = null,
        Func<TimeSpan, Task>? delay = null,
        Func<(int Docs, int Chunks)>? memoryStats = null,
        Func<int>? clearMemory = null)
    {
        // 默认实现经组合根取用（ADR-0025）：解析写在 ?? 右侧 —— 用例总是显式传替身，
        // 短路后不会碰容器（测试环境没有启动装配，无条件解析会抛错）
        _listKeys = listKeys ?? Composition.AppContainer.Resolve<ApiKeyService>().ListAsync;
        _createKey = createKey ?? Composition.AppContainer.Resolve<ApiKeyService>().CreateAsync;
        _deleteKey = deleteKey ?? Composition.AppContainer.Resolve<ApiKeyService>().DeleteAsync;
        _accountToken = accountToken ?? (() => (Application.Current as App)?.AppSettings?.AccountToken);
        _copyToClipboard = copyToClipboard ?? DefaultCopy;
        _delay = delay ?? Task.Delay;
        _memoryStats = memoryStats ?? (() => MemoryStoreService.Stats());
        _clearMemory = clearMemory ?? (() => MemoryStoreService.ClearAll());
        _emptyText = Lang.T("settings.apiKey.noKeysHint");

        NotificationTest = new NotificationTestViewModel();

        CreateCommand = new AsyncRelayCommand(CreateAsync, () => IsLoggedIn && PickKeyDraft is not null);
        DeleteCommand = new AsyncRelayCommand(p => DeleteAsync(p as ApiKeyRowViewModel), p => p is ApiKeyRowViewModel);
        CopyCorpCodeCommand = new AsyncRelayCommand(
            p => CopyCorpCodeAsync(p as ApiKeyRowViewModel),
            p => p is ApiKeyRowViewModel { HasCorpCode: true });
        CopyCreatedKeyCommand = new AsyncRelayCommand(CopyCreatedKeyAsync, () => HasCreatedKey);
        OpenEnvScanCommand = new RelayCommand(() => OpenEnvScan?.Invoke());
        ClearMemoryCommand = new RelayCommand(ClearMemory);
    }

    /// <summary>密钥列表（列表空态由 <see cref="HasEmptyText"/> 另判）</summary>
    public ObservableCollection<ApiKeyRowViewModel> Keys { get; } = new();

    /// <summary>隐藏的通知测试面板 ViewModel（面板自身管载荷，揭示状态在本类）</summary>
    public NotificationTestViewModel NotificationTest { get; }

    /// <summary>已登录：XAML 据此在「登录提示」与「新建+列表」之间切换</summary>
    public bool IsLoggedIn
    {
        get => _isLoggedIn;
        private set => SetProperty(ref _isLoggedIn, value);
    }

    /// <summary>刚创建出完整密钥：一次性展示框可见（后端只存哈希，刷新后再也拿不到）</summary>
    public bool HasCreatedKey
    {
        get => _hasCreatedKey;
        private set => SetProperty(ref _hasCreatedKey, value);
    }

    /// <summary>刚创建的完整密钥</summary>
    public string CreatedKey
    {
        get => _createdKey;
        private set => SetProperty(ref _createdKey, value);
    }

    /// <summary>刚复制过完整密钥：按钮文案切「已复制」</summary>
    public bool IsCreatedKeyCopied
    {
        get => _isCreatedKeyCopied;
        private set => SetProperty(ref _isCreatedKeyCopied, value);
    }

    /// <summary>空态文案：拉取失败与「还没有密钥」用不同措辞</summary>
    public string EmptyText
    {
        get => _emptyText;
        private set => SetProperty(ref _emptyText, value);
    }

    /// <summary>是否显示空态文案</summary>
    public bool HasEmptyText
    {
        get => _hasEmptyText;
        private set => SetProperty(ref _hasEmptyText, value);
    }

    private string _memoryStatsText = "";
    /// <summary>记忆库存量文案（#430）：文档 N · 分块 M</summary>
    public string MemoryStatsText
    {
        get => _memoryStatsText;
        private set => SetProperty(ref _memoryStatsText, value);
    }

    /// <summary>清空记忆（#430）：二次确认 → 清库 → 提示 → 刷新存量</summary>
    public RelayCommand ClearMemoryCommand { get; }

    /// <summary>刷新记忆存量（进入本页时调用；失败清空文案不抛）</summary>
    public void RefreshMemory()
    {
        try
        {
            var (docs, chunks) = _memoryStats();
            MemoryStatsText = Lang.TF("settings.memory.stats", docs, chunks);
        }
        catch (Exception ex)
        {
            MemoryStatsText = "";
            RuntimeLog.Info("[MemoryStore] stats failed: " + ex.Message);
        }
    }

    private void ClearMemory()
    {
        if (ConfirmClearMemory?.Invoke(Lang.T("settings.memory.clearConfirm"), Lang.T("settings.memory.title")) != true) return;
        try
        {
            var removed = _clearMemory();
            ShowMessage?.Invoke(Lang.T("settings.memory.title"), Lang.TF("settings.memory.cleared", removed));
        }
        catch (Exception ex)
        {
            RuntimeLog.Warn("Settings", "[MemoryStore] clear failed: " + ex.Message);
        }
        RefreshMemory();
    }

    /// <summary>本页当前是否可见（由页面 code-behind 在 IsVisibleChanged 时同步；F12 计数以此为条件）</summary>
    public bool IsPageVisible
    {
        get => _isPageVisible;
        set => SetProperty(ref _isPageVisible, value);
    }

    /// <summary>隐藏的通知测试面板是否已揭示（本页连按 10 次 F12）</summary>
    public bool IsTestPanelVisible
    {
        get => _isTestPanelVisible;
        private set => SetProperty(ref _isTestPanelVisible, value);
    }

    /// <summary>消息框显示（标题, 正文）；由页面 code-behind 注入（owner 须为窗口自身）</summary>
    public Action<string, string>? ShowMessage { get; set; }

    /// <summary>删除前确认（正文, 标题）→ 是否确认；由页面 code-behind 注入</summary>
    public Func<string, string, bool>? ConfirmDelete { get; set; }

    /// <summary>清空记忆的二次确认（#430）；未注入时视为已确认（与 <see cref="ConfirmDelete"/> 同口径）</summary>
    public Func<string, string, bool>? ConfirmClearMemory { get; set; }

    /// <summary>弹「新建密钥」对话框取备注名与归属；用户取消返回 null；由页面 code-behind 注入</summary>
    public Func<Task<ApiKeyDraft?>>? PickKeyDraft { get; set; }

    /// <summary>打开 AI 环境体检窗口（非模态）；由页面 code-behind 注入</summary>
    public Action? OpenEnvScan { get; set; }

    /// <summary>新建密钥（未登录或未接对话框时不可用）</summary>
    public ICommand CreateCommand { get; }

    /// <summary>删除某行密钥，参数为 <see cref="ApiKeyRowViewModel"/></summary>
    public ICommand DeleteCommand { get; }

    /// <summary>复制某行的团队密文，参数为 <see cref="ApiKeyRowViewModel"/></summary>
    public ICommand CopyCorpCodeCommand { get; }

    /// <summary>复制刚创建的完整密钥</summary>
    public ICommand CopyCreatedKeyCommand { get; }

    /// <summary>打开 AI 环境体检（#61）</summary>
    public ICommand OpenEnvScanCommand { get; }

    /// <summary>切到本页时调用：未登录只显示提示，已登录拉取密钥列表</summary>
    public void OnPageShown()
    {
        RefreshMemory();   // #430：记忆存量与登录态无关，进页即刷新
        if (string.IsNullOrEmpty(_accountToken()))
        {
            IsLoggedIn = false;
            Keys.Clear();
            HasCreatedKey = false;
            HasEmptyText = false;
            return;
        }
        IsLoggedIn = true;
        _ = LoadAsync();
    }

    /// <summary>拉取密钥列表：失败与空列表用不同空态文案区分</summary>
    public async Task LoadAsync()
    {
        if (_isLoading) return;
        _isLoading = true;
        try
        {
            var keys = await _listKeys();
            Keys.Clear();
            if (keys is null)
            {
                EmptyText = Lang.T("settings.apiKey.loadFailedRetry");
                HasEmptyText = true;
                return;
            }
            if (keys.Count == 0)
            {
                EmptyText = Lang.T("settings.apiKey.noKeysHint");
                HasEmptyText = true;
                return;
            }
            HasEmptyText = false;
            foreach (var key in keys) Keys.Add(new ApiKeyRowViewModel(key));
        }
        finally
        {
            _isLoading = false;
        }
    }

    /// <summary>新建：先取备注名与归属，成功后展示完整密钥（仅此一次）并刷新列表</summary>
    public async Task CreateAsync()
    {
        if (PickKeyDraft is null) return;
        var draft = await PickKeyDraft();
        if (draft is null) return; // 用户取消

        var name = draft.Name;
        if (name == "") name = Lang.T("settings.apiKey.title"); // 留空时用默认备注

        var (ok, msg, key) = await _createKey(name, draft.CorpId);
        if (!ok)
        {
            ShowMessage?.Invoke(Lang.T("common.notice"),
                string.IsNullOrEmpty(msg) ? Lang.T("settings.apiKey.createFailed") : msg);
            return;
        }
        CreatedKey = key;
        HasCreatedKey = true;
        await LoadAsync();
    }

    /// <summary>删除：确认后调后端（删除立即失效），成功即刷新列表</summary>
    public async Task DeleteAsync(ApiKeyRowViewModel? row)
    {
        if (row is null) return;
        if (ConfirmDelete?.Invoke(Lang.T("settings.apiKey.deleteConfirm"), Lang.T("settings.apiKey.deleteKey")) != true)
            return;

        var (ok, msg) = await _deleteKey(row.Id);
        if (!ok)
        {
            ShowMessage?.Invoke(Lang.T("common.notice"),
                string.IsNullOrEmpty(msg) ? Lang.T("common.deletionFailed") : msg);
            return;
        }
        await LoadAsync();
    }

    /// <summary>复制完整密钥：按钮文案切「已复制」1.5 秒后复位</summary>
    public async Task CopyCreatedKeyAsync()
    {
        if (string.IsNullOrEmpty(CreatedKey)) return;
        _copyToClipboard(CreatedKey);
        IsCreatedKeyCopied = true;
        await _delay(TimeSpan.FromMilliseconds(1500));
        IsCreatedKeyCopied = false;
    }

    /// <summary>复制团队密钥的 corpId 密文：该行文案切「已复制」1.2 秒后复位</summary>
    public async Task CopyCorpCodeAsync(ApiKeyRowViewModel? row)
    {
        if (row is null || !row.HasCorpCode) return;
        _copyToClipboard(row.CorpCode);
        row.IsCorpCodeCopied = true;
        await _delay(TimeSpan.FromMilliseconds(1200));
        row.IsCorpCodeCopied = false;
    }

    /// <summary>本页连按 F12：满 10 次揭示隐藏的测试面板（非本页可见时不计数，揭示后不再计）</summary>
    public void OnF12Pressed()
    {
        if (!IsPageVisible || IsTestPanelVisible) return;
        if (++_f12Count >= 10) IsTestPanelVisible = true;
    }

    /// <summary>默认剪贴板写入：与整改前一致，失败静默（剪贴板被占用等场景不打断用户）</summary>
    private static void DefaultCopy(string text)
    {
        try { Clipboard.SetText(text); } catch { /* 无剪贴板访问权时忽略 */ }
    }
}

/// <summary>「新建密钥」对话框的返回：备注名 + 归属团队（null = 个人）</summary>
public sealed record ApiKeyDraft(string Name, string? CorpId);
