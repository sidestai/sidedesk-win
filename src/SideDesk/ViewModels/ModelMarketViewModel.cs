using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using SideDesk.Framework;
using SideDesk.Models;
using SideDesk.Services.Market;

namespace SideDesk.ViewModels;

/// <summary>
/// 模型市场行视图模型：语义属性驱动 UI（不暴露颜色）。
/// 指标/价格/跑分文本在此组装（含 i18n 标签），XAML 只做展示。
/// </summary>
public sealed class ModelMarketRowViewModel : ViewModelBase
{
    private bool _isBusy;
    private bool _isApplied;

    public ModelMarketRowViewModel(ModelMarketCatalogEntry entry, AIModelInfo? provider, bool isApplied)
    {
        Entry = entry;
        // provider 为 null 表示清单里的 providerId 未命中内置厂商目录（可展示，禁用一键应用）
        ProviderName = provider?.Name ?? entry.ProviderId;
        CanApply = provider != null;
        _isApplied = isApplied;

        DisplayName = entry.DisplayName;
        Description = entry.DisplayDescription;
        Meta = string.IsNullOrEmpty(entry.ModelId) ? entry.ProviderId : entry.ProviderId + "  |  " + entry.ModelId;

        MetricsText = BuildMetricsText(entry);
        PriceText = BuildPriceText(entry);
        BenchmarkText = BuildBenchmarkText(entry);
        UpdatedText = string.IsNullOrEmpty(entry.UpdatedAt) ? "" : Lang.TF("modelMarket.updatedAt", entry.UpdatedAt);
    }

    public ModelMarketCatalogEntry Entry { get; }
    public string ProviderName { get; }

    public string DisplayName { get; }
    public string Description { get; }
    public string Meta { get; }
    public bool HasDescription => !string.IsNullOrEmpty(Description);

    /// <summary>性能行：首 token / 吞吐 / 上下文（全部缺失时为空串）</summary>
    public string MetricsText { get; }
    public bool HasMetrics => !string.IsNullOrEmpty(MetricsText);

    /// <summary>价格行：输入 / 输出（每百万 token）</summary>
    public string PriceText { get; }
    public bool HasPrice => !string.IsNullOrEmpty(PriceText);

    /// <summary>跑分行：前 2 项 + 余项计数</summary>
    public string BenchmarkText { get; }
    public bool HasBenchmark => !string.IsNullOrEmpty(BenchmarkText);

    /// <summary>数据更新日期行</summary>
    public string UpdatedText { get; }
    public bool HasUpdated => !string.IsNullOrEmpty(UpdatedText);

    /// <summary>厂商在内置目录中才可一键应用</summary>
    public bool CanApply { get; }

    /// <summary>是否为当前生效的厂商 + 模型覆盖组合</summary>
    public bool IsApplied
    {
        get => _isApplied;
        set
        {
            if (!SetProperty(ref _isApplied, value)) return;
            OnPropertyChanged(nameof(ActionText));
        }
    }

    /// <summary>主按钮文案：使用该模型 / 使用中</summary>
    public string ActionText => IsApplied ? Lang.T("settings.llm.inUse") : Lang.T("modelMarket.apply");

    /// <summary>应用进行中</summary>
    public bool IsBusy
    {
        get => _isBusy;
        set => SetProperty(ref _isBusy, value);
    }

    private static string BuildMetricsText(ModelMarketCatalogEntry e)
    {
        var parts = new List<string>();
        if (e.TtftMs != null)
            parts.Add(Lang.T("modelMarket.ttftLabel") + " " + e.TtftMs.Value + " ms");
        if (e.TokensPerSec != null)
            parts.Add(Lang.T("modelMarket.throughputLabel") + " " + FormatNumber(e.TokensPerSec.Value) + " tok/s");
        if (e.ContextWindow != null)
            parts.Add(Lang.T("modelMarket.contextLabel") + " " + FormatContext(e.ContextWindow.Value));
        return string.Join(" · ", parts);
    }

    private static string BuildPriceText(ModelMarketCatalogEntry e)
    {
        if (e.PriceInputPer1M == null && e.PriceOutputPer1M == null) return "";
        var symbol = e.Currency switch
        {
            "USD" => "$",
            "CNY" => "¥",
            var c => c + " ",
        };
        var input = e.PriceInputPer1M != null ? symbol + FormatNumber(e.PriceInputPer1M.Value) : "—";
        var output = e.PriceOutputPer1M != null ? symbol + FormatNumber(e.PriceOutputPer1M.Value) : "—";
        return Lang.T("modelMarket.priceLabel") + " " + input + " / " + output
            + " " + Lang.T("modelMarket.perMillionTokens");
    }

    private static string BuildBenchmarkText(ModelMarketCatalogEntry e)
    {
        if (e.Benchmarks.Count == 0) return "";
        var top = e.Benchmarks.OrderByDescending(b => b.Score).Take(2)
            .Select(b => b.Name + " " + FormatNumber(b.Score));
        var text = Lang.T("modelMarket.benchmarkLabel") + " " + string.Join(" · ", top);
        if (e.Benchmarks.Count > 2)
            text += " " + Lang.TF("modelMarket.moreBenchmarks", e.Benchmarks.Count);
        return text;
    }

    private static string FormatNumber(double v) =>
        v.ToString(v == Math.Floor(v) ? "0" : "0.##", CultureInfo.InvariantCulture);

    private static string FormatContext(long tokens) =>
        tokens >= 1000
            ? (tokens / 1000.0).ToString("0.#", CultureInfo.InvariantCulture) + "K"
            : tokens.ToString(CultureInfo.InvariantCulture);
}

/// <summary>
/// 模型市场接缝：主 VM 不直接摸 ModelMarketService / AIConfigService，
/// 单测替换替身即可验证浏览/筛选/排序/应用分支。
/// </summary>
public interface IModelMarketSeam
{
    Task<ModelMarketCatalog> LoadCatalogAsync(bool forceRefresh);
    /// <summary>内置厂商目录（解析 providerId → 显示名/默认模型/可应用性）</summary>
    IReadOnlyList<AIModelInfo> GetBuiltinProviders();
    /// <summary>当前生效的厂商 id 与模型覆盖（覆盖为空表示用厂商默认模型）</summary>
    (string? ProviderId, string? ModelOverride) GetCurrentSelection();
    /// <summary>应用选中模型；返回厂商是否已配 API Key</summary>
    bool ApplyMarketModel(string providerId, string? modelId);
}

/// <summary>模型市场接缝真实实现</summary>
public sealed class ModelMarketSeam : IModelMarketSeam
{
    public Task<ModelMarketCatalog> LoadCatalogAsync(bool forceRefresh) =>
        Composition.AppContainer.Resolve<ModelMarketService>().LoadCatalogAsync(forceRefresh);

    public IReadOnlyList<AIModelInfo> GetBuiltinProviders() =>
        Composition.AppContainer.Resolve<Services.AIConfigService>().GetBuiltinModels();

    public (string? ProviderId, string? ModelOverride) GetCurrentSelection()
    {
        var cfg = Composition.AppContainer.Resolve<Services.AIConfigService>().GetConfig();
        var overrideId = string.IsNullOrEmpty(cfg.CustomModelId) ? null : cfg.CustomModelId;
        return (cfg.SelectedModelId, overrideId);
    }

    public bool ApplyMarketModel(string providerId, string? modelId) =>
        Composition.AppContainer.Resolve<Services.AIConfigService>().ApplyMarketModel(providerId, modelId);
}

/// <summary>
/// 模型市场 ViewModel：目录浏览 + 搜索/厂商/区域筛选 + 排序 + 一键应用。
/// 提示框由 code-behind 注入，保持本类可单测。
/// </summary>
public sealed class ModelMarketViewModel : ViewModelBase
{
    private readonly IModelMarketSeam _seam;
    private string _searchText = "";
    private string _statusText = "";
    private bool _isRefreshing;
    private int _selectedProviderIndex;
    private int _selectedRegionIndex;
    private int _selectedSortIndex;

    public ModelMarketViewModel(IModelMarketSeam? seam = null)
    {
        _seam = seam ?? new ModelMarketSeam();
        RefreshCommand = new AsyncRelayCommand(() => RefreshAsync(true));
        ApplyCommand = new RelayCommand(p => ApplyRow(p as ModelMarketRowViewModel));

        RegionOptions.Add(Lang.T("modelMarket.filterAllRegions"));
        RegionOptions.Add(Lang.T("modelMarket.regionCn"));
        RegionOptions.Add(Lang.T("modelMarket.regionIntl"));

        SortOptions.Add(Lang.T("modelMarket.sortDefault"));
        SortOptions.Add(Lang.T("modelMarket.sortTtft"));
        SortOptions.Add(Lang.T("modelMarket.sortThroughput"));
        SortOptions.Add(Lang.T("modelMarket.sortPriceInput"));
        SortOptions.Add(Lang.T("modelMarket.sortPriceOutput"));
        SortOptions.Add(Lang.T("modelMarket.sortBenchmark"));
        SortOptions.Add(Lang.T("common.name"));
    }

    // ==================== 注入回调 ====================

    /// <summary>提示框</summary>
    public Action<string, string>? ShowMessage { get; set; }

    // ==================== 绑定属性 ====================

    public ObservableCollection<ModelMarketRowViewModel> Rows { get; } = new();

    /// <summary>厂商筛选项（首项「全部厂商」，刷新目录后重建）</summary>
    public ObservableCollection<string> ProviderOptions { get; } = new();

    /// <summary>区域筛选项：全部 / 国内 / 国际</summary>
    public ObservableCollection<string> RegionOptions { get; } = new();

    /// <summary>排序项（与 ModelSortKey 枚举同序）</summary>
    public ObservableCollection<string> SortOptions { get; } = new();

    public string SearchText
    {
        get => _searchText;
        set
        {
            if (!SetProperty(ref _searchText, value)) return;
            ApplyFilterAndSort();
        }
    }

    public int SelectedProviderIndex
    {
        get => _selectedProviderIndex;
        set
        {
            if (!SetProperty(ref _selectedProviderIndex, value)) return;
            ApplyFilterAndSort();
        }
    }

    public int SelectedRegionIndex
    {
        get => _selectedRegionIndex;
        set
        {
            if (!SetProperty(ref _selectedRegionIndex, value)) return;
            ApplyFilterAndSort();
        }
    }

    public int SelectedSortIndex
    {
        get => _selectedSortIndex;
        set
        {
            if (!SetProperty(ref _selectedSortIndex, value)) return;
            ApplyFilterAndSort();
        }
    }

    public string StatusText
    {
        get => _statusText;
        set => SetProperty(ref _statusText, value);
    }

    public bool IsRefreshing
    {
        get => _isRefreshing;
        set => SetProperty(ref _isRefreshing, value);
    }

    public bool HasRows => Rows.Count > 0;

    // ==================== 命令 ====================

    public AsyncRelayCommand RefreshCommand { get; }
    public RelayCommand ApplyCommand { get; }

    // ==================== 流程 ====================

    private List<ModelMarketCatalogEntry> _allEntries = new();
    private List<AIModelInfo> _providers = new();

    /// <summary>加载/刷新目录并重建列表</summary>
    public async Task RefreshAsync(bool force = false)
    {
        if (IsRefreshing) return;
        IsRefreshing = true;
        StatusText = Lang.T("modelMarket.loading");
        try
        {
            var catalog = await _seam.LoadCatalogAsync(force);
            _providers = _seam.GetBuiltinProviders().ToList();
            _allEntries = catalog.Models;

            RebuildProviderOptions();
            UpdateRows();
            StatusText = Lang.TF("modelMarket.catalogLoaded", Rows.Count);
        }
        catch (Exception ex)
        {
            StatusText = Lang.TF("modelMarket.catalogLoadFailed", ex.Message);
        }
        finally
        {
            IsRefreshing = false;
            OnPropertyChanged(nameof(HasRows));
        }
    }

    /// <summary>厂商筛选下拉：首项固定「全部厂商」，其余按目录出现顺序</summary>
    private void RebuildProviderOptions()
    {
        var selected = SelectedProviderIndex > 0 && SelectedProviderIndex <= ProviderOptions.Count - 1
            ? ProviderIdAt(SelectedProviderIndex)
            : null;

        ProviderOptions.Clear();
        ProviderOptions.Add(Lang.T("modelMarket.filterAllProviders"));
        foreach (var p in _allEntries
            .Select(e => e.ProviderId)
            .Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var info = _providers.FirstOrDefault(x => x.Id == p);
            ProviderOptions.Add(info?.Name ?? p);
        }

        // 刷新后尽量保留原选中厂商
        if (selected != null)
        {
            var idx = _allEntries
                .Select(e => e.ProviderId)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList()
                .FindIndex(id => id == selected);
            _selectedProviderIndex = idx >= 0 ? idx + 1 : 0;
            OnPropertyChanged(nameof(SelectedProviderIndex));
        }
        else
        {
            _selectedProviderIndex = 0;
            OnPropertyChanged(nameof(SelectedProviderIndex));
        }
    }

    /// <summary>下拉索引 → 厂商 id（0 = 全部，返回 null）</summary>
    private string? ProviderIdAt(int index)
    {
        if (index <= 0) return null;
        var ids = _allEntries.Select(e => e.ProviderId).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        return index - 1 < ids.Count ? ids[index - 1] : null;
    }

    private static readonly ModelSortKey[] SortKeys =
    {
        ModelSortKey.Default, ModelSortKey.Ttft, ModelSortKey.Throughput,
        ModelSortKey.PriceInput, ModelSortKey.PriceOutput, ModelSortKey.Benchmark, ModelSortKey.Name,
    };

    private void UpdateRows()
    {
        var (providerId, modelOverride) = _seam.GetCurrentSelection();
        var defaultModels = _providers
            .Where(p => !string.IsNullOrEmpty(p.Id))
            .ToDictionary(p => p.Id, p => p.DefaultModelId, StringComparer.OrdinalIgnoreCase);

        Rows.Clear();
        foreach (var entry in CurrentView())
        {
            var isApplied = entry.ProviderId == providerId
                && EffectiveModel(entry, modelOverride, defaultModels) == entry.ModelId;
            Rows.Add(new ModelMarketRowViewModel(entry, FindProvider(entry.ProviderId), isApplied));
        }
        OnPropertyChanged(nameof(HasRows));
    }

    /// <summary>生效模型 = 覆盖非空 ? 覆盖 : 厂商默认模型（与宿主全链路同语义）</summary>
    private static string EffectiveModel(
        ModelMarketCatalogEntry entry, string? modelOverride, Dictionary<string, string> defaultModels)
    {
        if (!string.IsNullOrEmpty(modelOverride)) return modelOverride!;
        return defaultModels.TryGetValue(entry.ProviderId, out var def) ? def : "";
    }

    private AIModelInfo? FindProvider(string providerId) =>
        _providers.FirstOrDefault(p => p.Id == providerId);

    /// <summary>当前筛选 + 排序后的条目视图（全走数据层纯函数）</summary>
    private List<ModelMarketCatalogEntry> CurrentView()
    {
        IEnumerable<ModelMarketCatalogEntry> q = ModelMarketCatalog.Filter(_allEntries, SearchText);

        var providerId = ProviderIdAt(SelectedProviderIndex);
        if (providerId != null)
            q = q.Where(e => e.ProviderId == providerId);

        // 区域下拉：0=全部 1=cn 2=intl
        var region = SelectedRegionIndex switch { 1 => "cn", 2 => "intl", _ => "" };
        if (!string.IsNullOrEmpty(region))
            q = q.Where(e => e.Region == region);

        var sortKey = SelectedSortIndex >= 0 && SelectedSortIndex < SortKeys.Length
            ? SortKeys[SelectedSortIndex]
            : ModelSortKey.Default;
        return ModelMarketCatalog.Sort(q.ToList(), sortKey);
    }

    private void ApplyFilterAndSort() => UpdateRows();

    /// <summary>一键应用：切换厂商 + 写模型覆盖；未配 Key 时提示去设置页</summary>
    public void ApplyRow(ModelMarketRowViewModel? row)
    {
        if (row == null || row.IsBusy || !row.CanApply || row.IsApplied) return;

        row.IsBusy = true;
        try
        {
            var configured = _seam.ApplyMarketModel(
                row.Entry.ProviderId,
                string.IsNullOrEmpty(row.Entry.ModelId) ? null : row.Entry.ModelId);

            UpdateRows();
            if (configured)
            {
                StatusText = Lang.TF("modelMarket.applySuccess", row.DisplayName);
                ShowMessage?.Invoke(Lang.T("modelMarket.apply"),
                    Lang.TF("modelMarket.applySuccess", row.DisplayName));
            }
            else
            {
                StatusText = Lang.TF("modelMarket.applyNeedsApiKey", row.ProviderName);
                ShowMessage?.Invoke(Lang.T("modelMarket.apply"),
                    Lang.TF("modelMarket.applyNeedsApiKey", row.ProviderName));
            }
        }
        finally
        {
            row.IsBusy = false;
        }
    }
}
