using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Net.Http;
using System.Text;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using SideDesk.Framework;
using SideDesk.Models;
using SideDesk.Services;

namespace SideDesk.ViewModels;

/// <summary>
/// 设置-大模型页（[UI-2] #72 Stage 4d 第三批）：管理多组大模型 API Key，本地保存；
/// 登录且开启云同步时同步到云端。
/// <para>
/// 整改前是 <c>SettingsWindow.LlmKeys.cs</c> 的 626 行命令式实现：控件全靠代码建、
/// 域直接读 <c>AIConfigManager</c> 静态状态、云端接口内联在窗口里，测试无从下手。
/// 现在域经 <see cref="ILlmKeyStore"/>、云端经 <see cref="ILlmTokenCloud"/> 注入替身，
/// 登录态 / 语言 / 延时 / 确认框 / 提示框 / 打开链接 / 取焦点全部可注入，可脱离 WPF 与网络单测。
/// 列表与表单的状态都在本类，XAML 只负责长相（显隐走 <c>DataTrigger</c> 绑语义布尔）。
/// </para>
/// </summary>
public sealed class LlmKeysSettingsViewModel : ViewModelBase
{
    // ==================== 域 seam ====================

    /// <summary>大模型配置域（默认实现走 <see cref="AIConfigService"/>；单测注入替身，避免碰它的静态状态）</summary>
    public interface ILlmKeyStore
    {
        List<AIModelInfo> SupportedModels { get; }
        List<AIModelInfo> GetConfiguredModels();
        AIConfig GetConfig();
        void SaveConfig(AIConfig config);
        string GetApiKeyFor(string providerId);
        string? GetServerKeyId(string providerId);
        void SetServerKeyId(string providerId, string serverId);
        void AddOrUpdateCustomModel(AIModelInfo model, string? apiKey);
        void AddOrUpdateModel(AIModelInfo model);
        void RemoveModel(string providerId);
    }

    /// <summary>云端 token 接口（默认实现打服务端 <c>/api/sidebar/ai-token/*</c>；单测注入替身，不联网）</summary>
    public interface ILlmTokenCloud
    {
        Task<(bool ok, string? id)> SaveAsync(string provider, string? name, string apiKey);
        Task<bool> DeleteAsync(string serverId);
        Task<bool> ActivateAsync(string serverId);
    }

    /// <summary>域 seam 的真实实现：全部转发到 <see cref="AIConfigService"/> 实例 API。</summary>
    private sealed class AIConfigStore : ILlmKeyStore
    {
        public List<AIModelInfo> SupportedModels => Composition.AppContainer.Resolve<AIConfigService>().SupportedModels;

        public List<AIModelInfo> GetConfiguredModels() => Composition.AppContainer.Resolve<AIConfigService>().GetConfiguredModels();

        public AIConfig GetConfig() => Composition.AppContainer.Resolve<AIConfigService>().GetConfig();

        public void SaveConfig(AIConfig config) => Composition.AppContainer.Resolve<AIConfigService>().SaveConfig(config);

        public string GetApiKeyFor(string providerId) => Composition.AppContainer.Resolve<AIConfigService>().GetApiKeyFor(providerId);

        public string? GetServerKeyId(string providerId) => Composition.AppContainer.Resolve<AIConfigService>().GetServerKeyId(providerId);

        public void SetServerKeyId(string providerId, string serverId) => Composition.AppContainer.Resolve<AIConfigService>().SetServerKeyId(providerId, serverId);

        public void AddOrUpdateCustomModel(AIModelInfo model, string? apiKey) => Composition.AppContainer.Resolve<AIConfigService>().AddOrUpdateCustomModel(model, apiKey);

        public void AddOrUpdateModel(AIModelInfo model) => Composition.AppContainer.Resolve<AIConfigService>().AddOrUpdateModel(model);

        public void RemoveModel(string providerId) => Composition.AppContainer.Resolve<AIConfigService>().RemoveModel(providerId);
    }

    /// <summary>云端 seam 的真实实现：15s 超时、Bearer 账户 token、业务 code==200 视为成功（与整改前同款）。</summary>
    private sealed class LlmTokenCloud : ILlmTokenCloud
    {
        private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(15) };

        public async Task<(bool ok, string? id)> SaveAsync(string provider, string? name, string apiKey)
        {
            var body = new JObject
            {
                ["provider"] = provider,
                ["apiKey"] = apiKey,
            };
            if (!string.IsNullOrEmpty(name)) body["name"] = name;
            var (ok, data) = await PostAsync("save", body);
            string? id = data?["id"]?.ToString();
            return (ok && !string.IsNullOrEmpty(id), id);
        }

        public async Task<bool> DeleteAsync(string serverId)
            => (await PostAsync("delete", new JObject { ["id"] = serverId })).ok;

        public async Task<bool> ActivateAsync(string serverId)
            => (await PostAsync("activate", new JObject { ["id"] = serverId })).ok;

        private static async Task<(bool ok, JObject? data)> PostAsync(string path, JObject body)
        {
            try
            {
                string url = Constants.URLs.ServerBaseUrl + "/api/sidebar/ai-token/" + path;
                using var req = new HttpRequestMessage(HttpMethod.Post, url);
                req.Headers.TryAddWithoutValidation("Authorization", "Bearer " + (Host?.AppSettings.AccountToken ?? ""));
                req.Content = new StringContent(body.ToString(Newtonsoft.Json.Formatting.None), Encoding.UTF8, "application/json");
                using var resp = await HttpLog.SendAsync(Http, req);
                string json = await resp.Content.ReadAsStringAsync();
                if (JObject.Parse(json) is JObject obj && (int?)obj["code"] == 200)
                    return (true, obj["data"] as JObject);
                return (false, null);
            }
            catch
            {
                // 网络/解析失败一律当同步失败：调用方据此提示「仅保存到本机」
                return (false, null);
            }
        }
    }

    /// <summary>宿主 App（拿 AppSettings；非 WPF 宿主下为 null，此时不启用云同步）</summary>
    private static App? Host => System.Windows.Application.Current as App;

    // ==================== 依赖（构造注入，默认真实实现） ====================

    private readonly ILlmKeyStore _store;
    private readonly ILlmTokenCloud _cloud;
    private readonly Func<bool> _isCloudSyncEnabled;
    private readonly Func<bool> _hideCn;
    private readonly Func<TimeSpan, Task> _delay;

    public LlmKeysSettingsViewModel(
        ILlmKeyStore? store = null,
        ILlmTokenCloud? cloud = null,
        Func<bool>? isCloudSyncEnabled = null,
        Func<bool>? hideCn = null,
        Func<TimeSpan, Task>? delay = null)
    {
        _store = store ?? new AIConfigStore();
        _cloud = cloud ?? new LlmTokenCloud();
        _isCloudSyncEnabled = isCloudSyncEnabled
            ?? (() => Host is { } app && app.AppSettings.EnableCloudSync && !string.IsNullOrEmpty(app.AppSettings.AccountToken));
        _hideCn = hideCn ?? (() => Lang.Current == Lang.En);
        _delay = delay ?? Task.Delay;

        AddKeyCommand = new RelayCommand(() => ShowForm(null));
        EditKeyCommand = new RelayCommand(p =>
        {
            if (p is LlmKeyRowViewModel row) ShowForm(row.Id);
        });
        UseKeyCommand = new AsyncRelayCommand(p => UseAsync(p as LlmKeyRowViewModel));
        DeleteKeyCommand = new AsyncRelayCommand(p => DeleteAsync(p as LlmKeyRowViewModel));
        SaveFormCommand = new AsyncRelayCommand(SaveAsync);
        CancelFormCommand = new RelayCommand(() => IsFormVisible = false);
        OpenKeyUrlCommand = new RelayCommand(() =>
        {
            if (!string.IsNullOrEmpty(_keyUrl)) OpenUrl?.Invoke(_keyUrl);
        });
    }

    // ==================== 注入的窗口/宿主能力（由页面 code-behind 接线） ====================

    /// <summary>确认框（页面注入 ThemedMessageBox.Confirm 并补 owner）</summary>
    public Func<string, string, bool>? Confirm { get; set; }

    /// <summary>提示框，参数为（标题, 正文）</summary>
    public Action<string, string>? ShowMessage { get; set; }

    /// <summary>用系统浏览器打开官方 Key 申请地址</summary>
    public Action<string>? OpenUrl { get; set; }

    /// <summary>让 Key 输入框取焦点（旧实现开表单后 _llmKeyBox.Focus()）</summary>
    public Action? FocusApiKey { get; set; }

    // ==================== 列表状态 ====================

    /// <summary>已配置的 Key 行（保持预设顺序；英文语言下隐藏中国厂商）</summary>
    public ObservableCollection<LlmKeyRowViewModel> Keys { get; } = new();

    private string _syncHint = "";
    /// <summary>页首同步说明：登录且开云同步时说明会备份到云端，否则说明仅存本机</summary>
    public string SyncHint
    {
        get => _syncHint;
        private set => SetProperty(ref _syncHint, value);
    }

    private bool _hasEmptyText;
    /// <summary>没有任何已配置的 Key（XAML 据此显示空态提示）</summary>
    public bool HasEmptyText
    {
        get => _hasEmptyText;
        private set => SetProperty(ref _hasEmptyText, value);
    }

    // ==================== 表单状态 ====================

    private bool _isFormVisible;
    /// <summary>添加/编辑表单是否打开</summary>
    public bool IsFormVisible
    {
        get => _isFormVisible;
        private set => SetProperty(ref _isFormVisible, value);
    }

    private IReadOnlyList<LlmProviderOption> _providerOptions = Array.Empty<LlmProviderOption>();
    /// <summary>厂商下拉项（含分组标题行，标题行不可选）</summary>
    public IReadOnlyList<LlmProviderOption> ProviderOptions
    {
        get => _providerOptions;
        private set => SetProperty(ref _providerOptions, value);
    }

    private LlmProviderOption? _selectedProvider;
    /// <summary>当前选中的厂商（切换即带出接入地址/默认模型/申请地址）</summary>
    public LlmProviderOption? SelectedProvider
    {
        get => _selectedProvider;
        set
        {
            if (SetProperty(ref _selectedProvider, value)) OnProviderChanged();
        }
    }

    private string _nameText = "";
    public string NameText
    {
        get => _nameText;
        set => SetProperty(ref _nameText, value);
    }

    private string _apiKeyText = "";
    public string ApiKeyText
    {
        get => _apiKeyText;
        set => SetProperty(ref _apiKeyText, value);
    }

    private string _baseUrlText = "";
    public string BaseUrlText
    {
        get => _baseUrlText;
        set => SetProperty(ref _baseUrlText, value);
    }

    private string _modelIdText = "";
    public string ModelIdText
    {
        get => _modelIdText;
        set => SetProperty(ref _modelIdText, value);
    }

    private bool _isBaseUrlReadOnly = true;
    /// <summary>接入地址只读（预设厂商的地址不可改，自定义厂商可改）</summary>
    public bool IsBaseUrlReadOnly
    {
        get => _isBaseUrlReadOnly;
        private set => SetProperty(ref _isBaseUrlReadOnly, value);
    }

    private string _keyUrlText = "";
    private string _keyUrl = "";
    /// <summary>官方 Key 申请地址的展示文案（形如「获取地址: https://…」）</summary>
    public string KeyUrlText
    {
        get => _keyUrlText;
        private set => SetProperty(ref _keyUrlText, value);
    }

    private bool _hasKeyUrl;
    /// <summary>该厂商有官方申请地址（XAML 据此显示链接行）</summary>
    public bool HasKeyUrl
    {
        get => _hasKeyUrl;
        private set => SetProperty(ref _hasKeyUrl, value);
    }

    private string _formStatusText = "";
    /// <summary>表单状态行文案（校验失败原因 / 保存结果）</summary>
    public string FormStatusText
    {
        get => _formStatusText;
        private set => SetProperty(ref _formStatusText, value);
    }

    private bool _isFormStatusVisible;
    public bool IsFormStatusVisible
    {
        get => _isFormStatusVisible;
        private set => SetProperty(ref _isFormStatusVisible, value);
    }

    private bool _isFormStatusError;
    /// <summary>状态行是错误（XAML 据此换前景色）</summary>
    public bool IsFormStatusError
    {
        get => _isFormStatusError;
        private set => SetProperty(ref _isFormStatusError, value);
    }

    // ==================== 命令 ====================

    public RelayCommand AddKeyCommand { get; }
    public RelayCommand EditKeyCommand { get; }
    public AsyncRelayCommand UseKeyCommand { get; }
    public AsyncRelayCommand DeleteKeyCommand { get; }
    public AsyncRelayCommand SaveFormCommand { get; }
    public RelayCommand CancelFormCommand { get; }
    public RelayCommand OpenKeyUrlCommand { get; }

    // ==================== 页面生命周期 ====================

    /// <summary>切换到本页时调用：刷新同步说明与列表（表单不动）</summary>
    public void OnPageShown()
    {
        SyncHint = _isCloudSyncEnabled()
            ? Lang.T("settings.llm.pageHint")
            : Lang.T("settings.llm.localOnlyHint");
        LoadKeys();
    }

    /// <summary>重建已配置 Key 列表（保持预设顺序；英文语言下隐藏中国厂商）</summary>
    public void LoadKeys()
    {
        var config = _store.GetConfig();
        Keys.Clear();
        int shown = 0;
        foreach (var m in _store.GetConfiguredModels())
        {
            if (_hideCn() && m.Region == "cn") continue;

            string key = _store.GetApiKeyFor(m.Id);
            string prefix = key.Length >= 8 ? key[..8] : key;

            var parts = new List<string> { prefix + "••••••••" };
            bool cloudOnly = _store.GetServerKeyId(m.Id) != null;
            if (cloudOnly)
                parts.Add(Lang.T("settings.llm.cloudOnly"));
            else if (m.Id != "custom" && _isCloudSyncEnabled())
                parts.Add(Lang.T("settings.llm.notSynced"));
            bool inUse = config.SelectedModelId == m.Id;
            if (inUse) parts.Add(Lang.T("settings.llm.inUse"));

            Keys.Add(new LlmKeyRowViewModel(m.Id, m.Name, string.Join(" · ", parts), inUse));
            shown++;
        }
        HasEmptyText = shown == 0;
    }

    // ==================== 表单 ====================

    /// <summary>打开表单：providerId=null 为新增，否则编辑预填</summary>
    public void ShowForm(string? providerId)
    {
        _editingProvider = providerId;
        SetStatus(null, false);
        NameText = "";
        ApiKeyText = "";
        ModelIdText = "";

        // 重建厂商下拉（分组：中国 / 国际 / 自定义；英文语言下不展示中国厂商组）
        var options = new List<LlmProviderOption>();
        if (!_hideCn())
        {
            options.Add(LlmProviderOption.Header(Lang.T("settings.llm.regionCn")));
            foreach (var m in _store.SupportedModels)
                if (m.Region == "cn") options.Add(LlmProviderOption.Provider(m));
        }
        options.Add(LlmProviderOption.Header(Lang.T("settings.llm.regionIntl")));
        foreach (var m in _store.SupportedModels)
            if (m.Region == "intl") options.Add(LlmProviderOption.Provider(m));
        options.Add(LlmProviderOption.Header(Lang.T("common.custom")));
        var custom = _store.SupportedModels.Find(m => m.Id == "custom");
        if (custom == null)
            custom = new AIModelInfo { Id = "custom", Name = Lang.T("common.custom"), Region = "custom" };
        options.Add(LlmProviderOption.Provider(custom));

        // 重建下拉会先让双向绑定把 SelectedProvider 短暂置空回写，故先开抑制再赋值
        _suppressProviderChanged = true;
        ProviderOptions = options;

        // 选中目标厂商（编辑时预填；新增默认选中第一个可见厂商）
        // 多条目自定义（id 形如 custom-xxxx，见 #222）在下拉里对应唯一那条「自定义」项（_editingProvider 保留原条目 id）
        string target = providerId ?? (_hideCn() ? "openai" : "deepseek");
        if (providerId != null && providerId.StartsWith("custom")) target = "custom";
        SelectedProvider = options.Find(o => o.Id == target);
        _suppressProviderChanged = false;
        OnProviderChanged();

        if (providerId != null)
        {
            var model = _store.SupportedModels.Find(m => m.Id == providerId);
            if (model != null)
            {
                if (providerId.StartsWith("custom")) NameText = model.Name == Lang.T("common.custom") ? "" : model.Name;
                ApiKeyText = _store.GetApiKeyFor(providerId);
                ModelIdText = model.DefaultModelId ?? "";
            }
        }

        IsFormVisible = true;
        FocusApiKey?.Invoke();
    }

    /// <summary>厂商切换：带出默认接入地址/模型 ID/申请地址；自定义时开放接入地址编辑</summary>
    private void OnProviderChanged()
    {
        if (_suppressProviderChanged) return;

        string? id = SelectedProvider?.Id;
        // 编辑多条目自定义（custom-xxxx）时下拉选中的是「自定义」项，但取数与"是否换过厂商"都按原条目算（#222）
        string? entryId = id == "custom" && _editingProvider != null && _editingProvider.StartsWith("custom") ? _editingProvider : id;
        var model = entryId == null ? null : _store.SupportedModels.Find(m => m.Id == entryId);
        bool isCustom = id == "custom";

        // 编辑模式下切换厂商视为重新填写该厂商
        if (_editingProvider != null && entryId != _editingProvider)
        {
            NameText = "";
            ApiKeyText = "";
        }

        BaseUrlText = model?.ApiBaseUrl ?? "";
        IsBaseUrlReadOnly = !isCustom;
        if (!isCustom || _editingProvider == null || string.IsNullOrEmpty(ModelIdText))
            ModelIdText = model?.DefaultModelId ?? "";

        string keyUrl = model?.ApiKeyUrl ?? "";
        HasKeyUrl = !string.IsNullOrEmpty(keyUrl);
        _keyUrl = keyUrl;
        KeyUrlText = HasKeyUrl ? Lang.T("settings.llm.getKeyAt") + ": " + keyUrl : "";
    }

    /// <summary>表单状态行（成功/失败提示，数秒后自动隐藏；传 null 立即隐藏）</summary>
    private void SetStatus(string? text, bool isError)
    {
        if (string.IsNullOrEmpty(text))
        {
            FormStatusText = "";
            IsFormStatusVisible = false;
            return;
        }
        FormStatusText = text;
        IsFormStatusError = isError;
        IsFormStatusVisible = true;
        _ = HideStatusLaterAsync(text);
    }

    private async Task HideStatusLaterAsync(string text)
    {
        await _delay(TimeSpan.FromSeconds(4));
        if (FormStatusText == text) IsFormStatusVisible = false;
    }

    // ==================== 保存 / 使用 / 删除 ====================

    /// <summary>保存：本地落库；登录且开启云同步时同步到云端（编辑时先删旧云端记录再保存）</summary>
    public async Task SaveAsync()
    {
        string? providerId = SelectedProvider?.Id;
        if (string.IsNullOrEmpty(providerId)) return;

        string apiKey = ApiKeyText.Trim();
        string baseUrl = BaseUrlText.Trim();
        string modelId = ModelIdText.Trim();
        string name = NameText.Trim();
        bool isCustom = providerId == "custom";
        if (string.IsNullOrEmpty(apiKey)) { SetStatus(Lang.T("settings.llm.apiKeyPlaceholder"), true); return; }
        if (isCustom && (string.IsNullOrEmpty(baseUrl) || string.IsNullOrEmpty(modelId))) { SetStatus(Lang.T("settings.llm.baseUrl") + " / " + Lang.T("settings.llm.modelId"), true); return; }

        var preset = _store.SupportedModels.Find(m => m.Id == providerId);
        if (isCustom)
        {
            // 自定义厂商（#71）：持久化进 CustomModels 列表（多条目支持；编辑时沿用原 id）
            _store.AddOrUpdateCustomModel(new AIModelInfo
            {
                Id = _editingProvider != null && _editingProvider.StartsWith("custom") ? _editingProvider : "",
                Name = string.IsNullOrEmpty(name) ? Lang.T("common.custom") : name,
                ApiBaseUrl = baseUrl,
                DefaultModelId = modelId,
                Region = "custom",
            }, apiKey);
        }
        else if (preset != null && !string.IsNullOrEmpty(modelId) && modelId != preset.DefaultModelId)
        {
            // 用户改了默认模型 ID：更新定义（本机生效）
            _store.AddOrUpdateModel(new AIModelInfo
            {
                Id = preset.Id,
                Name = preset.Name,
                ApiBaseUrl = preset.ApiBaseUrl,
                DefaultModelId = modelId,
                Region = preset.Region,
                ApiKeyUrl = preset.ApiKeyUrl,
            });
        }

        // 本地保存 Key
        var config = _store.GetConfig();
        config.ApiKeys ??= new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        // 多条目自定义的 Key 写在该条目自己的 id 下，不污染通用 custom 键（见 #222）
        config.ApiKeys[_editingProvider != null && _editingProvider.StartsWith("custom") ? _editingProvider : providerId] = apiKey;
        if (string.IsNullOrEmpty(config.SelectedModelId)) config.SelectedModelId = providerId;
        _store.SaveConfig(config);

        // 云同步（自定义厂商服务端不支持，仅存本机）
        bool syncEnabled = _isCloudSyncEnabled();
        bool synced = false;
        if (syncEnabled && !isCustom)
        {
            string? oldId = _store.GetServerKeyId(providerId);
            if (oldId != null) await _cloud.DeleteAsync(oldId);
            var (ok, newId) = await _cloud.SaveAsync(providerId, name, apiKey);
            if (ok && !string.IsNullOrEmpty(newId))
            {
                _store.SetServerKeyId(providerId, newId!);
                synced = true;
            }
        }

        IsFormVisible = false;
        LoadKeys();
        // 提示键写字面量分支：i18n 静态引用检查才看得见（写成计算串会进 INFO 未引用名单）
        string result = synced ? Lang.T("settings.llm.syncedToCloud") : syncEnabled && !isCustom ? Lang.T("settings.llm.syncFailed") : Lang.T("settings.llm.savedLocal");
        ShowMessage?.Invoke(Lang.T("common.notice"), result);
    }

    /// <summary>用于 AI 对话：设为当前选中服务商；云端有记录时同时激活（供服务端代理使用）</summary>
    public async Task UseAsync(LlmKeyRowViewModel? row)
    {
        if (row == null) return;

        var config = _store.GetConfig();
        config.SelectedModelId = row.Id;
        _store.SaveConfig(config);

        string? serverId = _store.GetServerKeyId(row.Id);
        if (serverId != null) await _cloud.ActivateAsync(serverId);
        LoadKeys();
    }

    /// <summary>删除：确认后移除本地定义与 Key；有云端记录时同步删除</summary>
    public async Task DeleteAsync(LlmKeyRowViewModel? row)
    {
        if (row == null) return;

        string title = Lang.T("common.notice");
        if (Confirm is { } confirm && !confirm(Lang.T("settings.llm.deleteConfirm"), title)) return;

        string? serverId = _store.GetServerKeyId(row.Id);
        _store.RemoveModel(row.Id);
        bool cloudDeleted = serverId != null && await _cloud.DeleteAsync(serverId);
        LoadKeys();
        if (cloudDeleted) ShowMessage?.Invoke(title, Lang.T("settings.llm.deletedFromCloud"));
    }

    // ==================== 内部状态 ====================

    /// <summary>当前编辑的服务商 id；null 表示新增</summary>
    private string? _editingProvider;

    /// <summary>程序性设置 SelectedProvider 时抑制切换副作用（重建下拉后由显式调用兜底）</summary>
    private bool _suppressProviderChanged;
}

/// <summary>厂商下拉项：分组标题行（不可选）或厂商定义行。</summary>
public sealed class LlmProviderOption
{
    private LlmProviderOption() { }

    /// <summary>下拉里显示的文字</summary>
    public string Display { get; private init; } = "";

    /// <summary>分组标题行（下拉中置灰且不可选）</summary>
    public bool IsHeader { get; private init; }

    /// <summary>厂商定义（标题行为 null）</summary>
    public AIModelInfo? Model { get; private init; }

    /// <summary>厂商 id（标题行为 null）</summary>
    public string? Id => Model?.Id;

    public static LlmProviderOption Header(string text) => new() { Display = "── " + text + " ──", IsHeader = true };

    public static LlmProviderOption Provider(AIModelInfo model) => new() { Display = model.Name, Model = model };
}

/// <summary>已配置 Key 的一行：厂商名 + 掩码与状态文案，右侧编辑/删除/使用按钮。</summary>
public sealed class LlmKeyRowViewModel
{
    public LlmKeyRowViewModel(string id, string name, string subText, bool isInUse)
    {
        Id = id;
        Name = name;
        SubText = subText;
        IsInUse = isInUse;
    }

    /// <summary>厂商 id（按钮的 CommandParameter）</summary>
    public string Id { get; }

    /// <summary>厂商名</summary>
    public string Name { get; }

    /// <summary>掩码 + 云端/使用中状态（「 · 」连接）</summary>
    public string SubText { get; }

    /// <summary>当前正被 AI 对话使用（XAML 据此隐藏「使用」按钮）</summary>
    public bool IsInUse { get; }
}
