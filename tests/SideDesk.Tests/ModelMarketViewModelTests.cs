using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using SideDesk.Framework;
using SideDesk.Models;
using SideDesk.Services.Market;
using SideDesk.ViewModels;
using Xunit;

namespace SideDesk.Tests;

/// <summary>
/// ModelMarketViewModel 单测：目录浏览、搜索/厂商/区域筛选、排序、一键应用。
/// 模型域经 <see cref="IModelMarketSeam"/> 注入替身，提示框经属性注入，完全脱离 WPF、磁盘与网络。
/// 测试宿主无语言词典，<c>Lang.T/TF</c> 回退返回键本身 —— 断言比对「同一键的调用结果」。
/// </summary>
public class ModelMarketViewModelTests
{
    private static ModelMarketCatalogEntry MakeEntry(
        string id = "m1",
        string providerId = "deepseek",
        string modelId = "deepseek-chat",
        string name = "测试模型",
        string region = "cn",
        int? ttft = 320,
        double? priceIn = 0.27)
        => new()
        {
            Id = id,
            ProviderId = providerId,
            ModelId = modelId,
            Name = name,
            Region = region,
            TtftMs = ttft,
            PriceInputPer1M = priceIn,
            Benchmarks = new List<ModelBenchmark> { new() { Name = "MMLU", Score = 88.5 } },
        };

    /// <summary>模型市场域替身：目录/厂商目录/当前选中/应用全换成记录器</summary>
    private sealed class SpySeam : IModelMarketSeam
    {
        public ModelMarketCatalog Catalog { get; set; } = new();
        public List<AIModelInfo> Providers { get; } = new()
        {
            new AIModelInfo { Id = "deepseek", Name = "深度求索", DefaultModelId = "deepseek-flash", Region = "cn" },
            new AIModelInfo { Id = "openai", Name = "OpenAI", DefaultModelId = "gpt-3.5-turbo", Region = "intl" },
        };

        public string? CurrentProviderId { get; set; }
        public string? CurrentModelOverride { get; set; }
        public bool ApplyResult { get; set; } = true;
        public List<(string ProviderId, string? ModelId)> ApplyCalls { get; } = new();
        public int LoadCalls { get; private set; }

        public Task<ModelMarketCatalog> LoadCatalogAsync(bool forceRefresh)
        {
            LoadCalls++;
            return Task.FromResult(Catalog);
        }

        public IReadOnlyList<AIModelInfo> GetBuiltinProviders() => Providers;

        public (string? ProviderId, string? ModelOverride) GetCurrentSelection()
            => (CurrentProviderId, CurrentModelOverride);

        public bool ApplyMarketModel(string providerId, string? modelId)
        {
            ApplyCalls.Add((providerId, modelId));
            CurrentProviderId = providerId;
            CurrentModelOverride = modelId;
            return ApplyResult;
        }
    }

    private static ModelMarketViewModel MakeVm(SpySeam seam) => new(seam);

    // ── 刷新 ─────────────────────────────────────────────────────────

    [Fact]
    public async Task 刷新_加载目录并映射厂商显示名()
    {
        var seam = new SpySeam();
        seam.Catalog.Models.Add(MakeEntry());
        var vm = MakeVm(seam);

        await vm.RefreshAsync();

        Assert.Single(vm.Rows);
        Assert.Equal("深度求索", vm.Rows[0].ProviderName);
        Assert.True(vm.Rows[0].CanApply);
        Assert.Equal(Lang.TF("modelMarket.catalogLoaded", 1), vm.StatusText);
        // 厂商下拉：全部 + 目录中出现的厂商
        Assert.Equal(2, vm.ProviderOptions.Count);
    }

    [Fact]
    public async Task 刷新_未知厂商_可展示但禁用应用()
    {
        var seam = new SpySeam();
        seam.Catalog.Models.Add(MakeEntry(providerId: "unknown-vendor"));
        var vm = MakeVm(seam);

        await vm.RefreshAsync();

        Assert.Single(vm.Rows);
        Assert.False(vm.Rows[0].CanApply);
        Assert.Equal("unknown-vendor", vm.Rows[0].ProviderName);
    }

    // ── 筛选与排序 ────────────────────────────────────────────────────

    [Fact]
    public async Task 搜索_按关键字过滤()
    {
        var seam = new SpySeam();
        seam.Catalog.Models.Add(MakeEntry(id: "a", name: "Alpha"));
        seam.Catalog.Models.Add(MakeEntry(id: "b", name: "Beta"));
        var vm = MakeVm(seam);
        await vm.RefreshAsync();

        vm.SearchText = "alpha";

        Assert.Single(vm.Rows);
        Assert.Equal("Alpha", vm.Rows[0].DisplayName);
    }

    [Fact]
    public async Task 区域筛选_只看国内()
    {
        var seam = new SpySeam();
        seam.Catalog.Models.Add(MakeEntry(id: "cn1", region: "cn"));
        seam.Catalog.Models.Add(MakeEntry(id: "intl1", providerId: "openai", region: "intl"));
        var vm = MakeVm(seam);
        await vm.RefreshAsync();

        vm.SelectedRegionIndex = 1; // 国内

        Assert.Single(vm.Rows);
        Assert.Equal("cn1", vm.Rows[0].Entry.Id);
    }

    [Fact]
    public async Task 厂商筛选_只看指定厂商()
    {
        var seam = new SpySeam();
        seam.Catalog.Models.Add(MakeEntry(id: "a", providerId: "deepseek"));
        seam.Catalog.Models.Add(MakeEntry(id: "b", providerId: "openai"));
        var vm = MakeVm(seam);
        await vm.RefreshAsync();

        // 下拉：0=全部，1=deepseek，2=openai
        vm.SelectedProviderIndex = 2;

        Assert.Single(vm.Rows);
        Assert.Equal("openai", vm.Rows[0].Entry.ProviderId);
    }

    [Fact]
    public async Task 排序_按首token升序()
    {
        var seam = new SpySeam();
        seam.Catalog.Models.Add(MakeEntry(id: "slow", ttft: 900));
        seam.Catalog.Models.Add(MakeEntry(id: "fast", ttft: 100));
        var vm = MakeVm(seam);
        await vm.RefreshAsync();

        vm.SelectedSortIndex = 1; // TTFT

        Assert.Equal(new[] { "fast", "slow" }, vm.Rows.Select(r => r.Entry.Id).ToArray());
    }

    // ── 一键应用 ──────────────────────────────────────────────────────

    [Fact]
    public async Task 应用_已配Key_标记使用中并提示成功()
    {
        var seam = new SpySeam { ApplyResult = true };
        seam.Catalog.Models.Add(MakeEntry());
        var vm = MakeVm(seam);
        string? shown = null;
        vm.ShowMessage = (_, msg) => shown = msg;
        await vm.RefreshAsync();

        vm.ApplyRow(vm.Rows[0]);

        Assert.Single(seam.ApplyCalls);
        Assert.Equal(("deepseek", "deepseek-chat"), seam.ApplyCalls[0]);
        Assert.True(vm.Rows[0].IsApplied);
        Assert.Equal(Lang.TF("modelMarket.applySuccess", vm.Rows[0].DisplayName), shown);
    }

    [Fact]
    public async Task 应用_未配Key_提示先去配置()
    {
        var seam = new SpySeam { ApplyResult = false };
        seam.Catalog.Models.Add(MakeEntry());
        var vm = MakeVm(seam);
        string? shown = null;
        vm.ShowMessage = (_, msg) => shown = msg;
        await vm.RefreshAsync();

        vm.ApplyRow(vm.Rows[0]);

        Assert.Equal(Lang.TF("modelMarket.applyNeedsApiKey", vm.Rows[0].ProviderName), shown);
    }

    [Fact]
    public async Task 应用_未知厂商_不触发接缝调用()
    {
        var seam = new SpySeam();
        seam.Catalog.Models.Add(MakeEntry(providerId: "unknown-vendor"));
        var vm = MakeVm(seam);
        await vm.RefreshAsync();

        vm.ApplyRow(vm.Rows[0]);

        Assert.Empty(seam.ApplyCalls);
    }

    [Fact]
    public async Task 刷新_当前选中项_标记使用中()
    {
        var seam = new SpySeam
        {
            CurrentProviderId = "deepseek",
            CurrentModelOverride = "deepseek-chat",
        };
        seam.Catalog.Models.Add(MakeEntry(id: "a", modelId: "deepseek-chat"));
        seam.Catalog.Models.Add(MakeEntry(id: "b", modelId: "deepseek-reasoner"));
        var vm = MakeVm(seam);

        await vm.RefreshAsync();

        Assert.True(vm.Rows.Single(r => r.Entry.Id == "a").IsApplied);
        Assert.False(vm.Rows.Single(r => r.Entry.Id == "b").IsApplied);
    }
}
