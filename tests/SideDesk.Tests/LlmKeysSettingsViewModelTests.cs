using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using SideDesk.Framework;
using SideDesk.Models;
using SideDesk.ViewModels;
using Xunit;

namespace SideDesk.Tests;

/// <summary>
/// LlmKeysSettingsViewModel / LlmKeyRowViewModel 单测（[UI-2] #72 Stage 4d 第三批）：
/// 设置-大模型页迁 MVVM 后的行为契约。
/// <para>
/// 整改前这一段是 <c>SettingsWindow.LlmKeys.cs</c> 的 626 行命令式实现——建控件、直接读
/// <c>AIConfigManager</c> 静态状态、内联云端 token 接口全耦合在窗口里，零测试覆盖。
/// 现在域经 <see cref="LlmKeysSettingsViewModel.ILlmKeyStore"/>、云端经
/// <see cref="LlmKeysSettingsViewModel.ILlmTokenCloud"/> 注入替身，登录态/语言/延时/确认框/
/// 提示框/打开链接/取焦点经构造参数或属性注入，因此完全脱离 WPF、磁盘与网络。
/// 测试宿主无语言词典，<c>Lang.T</c> 回退返回键本身 —— 断言比对「同一键的调用结果」。
/// </para>
/// </summary>
public class LlmKeysSettingsViewModelTests
{
    private const string DeepSeekKey = "sk-abcdefgh1234";
    private const string OpenAiKey = "sk-openai-zzzz";

    /// <summary>大模型配置域替身：模型表、配置、服务端 id 全在内存里</summary>
    private sealed class SpyStore : LlmKeysSettingsViewModel.ILlmKeyStore
    {
        public List<AIModelInfo> Models { get; } = new();

        public AIConfig Config { get; set; } = new();

        /// <summary>SaveConfig 调用次数（断言「不落库」用）</summary>
        public int SaveCalls { get; private set; }

        public Dictionary<string, string> ServerIds { get; } = new();

        public List<AIModelInfo> CustomUpserts { get; } = new();

        public List<AIModelInfo> ModelUpserts { get; } = new();

        public List<string> Removed { get; } = new();

        public List<AIModelInfo> SupportedModels => Models;

        public List<AIModelInfo> GetConfiguredModels()
        {
            var keys = Config.ApiKeys;
            if (keys == null) return new List<AIModelInfo>();
            return Models.FindAll(m => keys.TryGetValue(m.Id, out var k) && !string.IsNullOrEmpty(k));
        }

        public AIConfig GetConfig() => Config;

        public void SaveConfig(AIConfig config)
        {
            Config = config;
            SaveCalls++;
        }

        public string GetApiKeyFor(string providerId)
            => Config.ApiKeys != null && Config.ApiKeys.TryGetValue(providerId, out var key) ? key : "";

        public string? GetServerKeyId(string providerId)
            => ServerIds.TryGetValue(providerId, out var id) ? id : null;

        public void SetServerKeyId(string providerId, string serverId) => ServerIds[providerId] = serverId;

        public void AddOrUpdateCustomModel(AIModelInfo model, string? apiKey)
        {
            // 真实实现：id 为空时分配新 id；已在表里则就地更新（多条目支持）
            if (string.IsNullOrEmpty(model.Id)) model.Id = "custom" + (CustomUpserts.Count + 1);
            CustomUpserts.Add(model);
            Models.RemoveAll(m => m.Id == model.Id);
            Models.Add(model);
            if (!string.IsNullOrEmpty(apiKey))
            {
                Config.ApiKeys ??= new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                Config.ApiKeys[model.Id] = apiKey!;
            }
        }

        public void AddOrUpdateModel(AIModelInfo model)
        {
            ModelUpserts.Add(model);
            Models.RemoveAll(m => m.Id == model.Id);
            Models.Add(model);
        }

        public void RemoveModel(string providerId)
        {
            Removed.Add(providerId);
            Config.ApiKeys?.Remove(providerId);
            ServerIds.Remove(providerId);
        }
    }

    /// <summary>云端 token 接口替身：只记录调用，不联网</summary>
    private sealed class SpyCloud : LlmKeysSettingsViewModel.ILlmTokenCloud
    {
        public List<(string Provider, string? Name, string ApiKey)> Saved { get; } = new();

        public List<string> Deleted { get; } = new();

        public List<string> Activated { get; } = new();

        public (bool ok, string? id) SaveResult { get; set; } = (true, "srv-1");

        public bool DeleteResult { get; set; } = true;

        public bool ActivateResult { get; set; } = true;

        public Task<(bool ok, string? id)> SaveAsync(string provider, string? name, string apiKey)
        {
            Saved.Add((provider, name, apiKey));
            return Task.FromResult(SaveResult);
        }

        public Task<bool> DeleteAsync(string serverId)
        {
            Deleted.Add(serverId);
            return Task.FromResult(DeleteResult);
        }

        public Task<bool> ActivateAsync(string serverId)
        {
            Activated.Add(serverId);
            return Task.FromResult(ActivateResult);
        }
    }

    /// <summary>装配好的测试夹具：三个厂商（中国/国际/自定义）+ 可配置的登录态与语言</summary>
    private sealed class Fixture
    {
        public SpyStore Store { get; } = new();

        public SpyCloud Cloud { get; } = new();

        public List<TimeSpan> Delays { get; } = new();

        public List<(string Title, string Message)> Messages { get; } = new();

        public List<(string Message, string Title)> Confirms { get; } = new();

        public List<string> OpenedUrls { get; } = new();

        public int FocusCalls { get; private set; }

        public bool ConfirmResult { get; set; } = true;

        public bool SyncEnabled { get; set; }

        public bool HideCn { get; set; }

        public Fixture()
        {
            Store.Models.Add(new AIModelInfo
            {
                Id = "deepseek",
                Name = "DeepSeek",
                ApiBaseUrl = "https://api.deepseek.com",
                DefaultModelId = "deepseek-chat",
                Region = "cn",
                ApiKeyUrl = "https://platform.deepseek.com/api_keys",
            });
            Store.Models.Add(new AIModelInfo
            {
                Id = "openai",
                Name = "OpenAI",
                ApiBaseUrl = "https://api.openai.com/v1",
                DefaultModelId = "gpt-4o",
                Region = "intl",
                ApiKeyUrl = "https://platform.openai.com/api-keys",
            });
            Store.Models.Add(new AIModelInfo
            {
                Id = "custom",
                Name = Lang.T("common.custom"),
                Region = "custom",
            });
        }

        /// <summary>配好一个厂商的 Key（并可选写服务端 id）</summary>
        public void Configure(string providerId, string apiKey, string? serverId = null)
        {
            Store.Config.ApiKeys ??= new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            Store.Config.ApiKeys[providerId] = apiKey;
            if (serverId != null) Store.ServerIds[providerId] = serverId;
        }

        public LlmKeysSettingsViewModel Build(Func<TimeSpan, Task>? delay = null) => new(
            Store,
            Cloud,
            isCloudSyncEnabled: () => SyncEnabled,
            hideCn: () => HideCn,
            delay: delay ?? (t => { Delays.Add(t); return Task.CompletedTask; }))
        {
            Confirm = (message, title) =>
            {
                Confirms.Add((message, title));
                return ConfirmResult;
            },
            ShowMessage = (title, message) => Messages.Add((title, message)),
            OpenUrl = url => OpenedUrls.Add(url),
            FocusApiKey = () => FocusCalls++,
        };
    }

    [Fact]
    public void 进入页面_未开云同步_提示仅存本机并列出已配置键()
    {
        var f = new Fixture();
        f.Configure("deepseek", DeepSeekKey);
        var vm = f.Build();

        vm.OnPageShown();

        Assert.Equal(Lang.T("settings.llm.localOnlyHint"), vm.SyncHint);
        Assert.Single(vm.Keys);
        Assert.Equal("deepseek", vm.Keys[0].Id);
        Assert.False(vm.HasEmptyText);
    }

    [Fact]
    public void 进入页面_开了云同步_提示会备份到云端_且无配置时给空态()
    {
        var f = new Fixture { SyncEnabled = true };
        var vm = f.Build();

        vm.OnPageShown();

        Assert.Equal(Lang.T("settings.llm.pageHint"), vm.SyncHint);
        Assert.Empty(vm.Keys);
        Assert.True(vm.HasEmptyText);
    }

    [Fact]
    public void 行文案_掩码与云端状态_使用中打标()
    {
        var f = new Fixture { SyncEnabled = true };
        f.Configure("deepseek", DeepSeekKey, serverId: "srv-9");
        f.Configure("openai", OpenAiKey);
        f.Store.Config.SelectedModelId = "deepseek";
        var vm = f.Build();

        vm.OnPageShown();

        var deepseek = vm.Keys[0];
        Assert.Equal("DeepSeek", deepseek.Name);
        Assert.StartsWith("sk-abcde••••••••", deepseek.SubText);
        Assert.Contains(Lang.T("settings.llm.cloudOnly"), deepseek.SubText);
        Assert.Contains(Lang.T("settings.llm.inUse"), deepseek.SubText);
        Assert.True(deepseek.IsInUse);

        var openai = vm.Keys[1];
        Assert.Contains(Lang.T("settings.llm.notSynced"), openai.SubText);
        Assert.DoesNotContain(Lang.T("settings.llm.cloudOnly"), openai.SubText);
        Assert.False(openai.IsInUse);
    }

    [Fact]
    public void 进入页面_英文语言_隐藏中国厂商()
    {
        var f = new Fixture { HideCn = true };
        f.Configure("deepseek", DeepSeekKey);
        f.Configure("openai", OpenAiKey);
        var vm = f.Build();

        vm.OnPageShown();

        Assert.Single(vm.Keys);
        Assert.Equal("openai", vm.Keys[0].Id);
    }

    [Fact]
    public void 新增表单_默认选中首个可见厂商_带出地址与申请链接_并让Key框取焦点()
    {
        var f = new Fixture();
        var vm = f.Build();

        vm.ShowForm(null);

        Assert.True(vm.IsFormVisible);
        Assert.Equal("deepseek", vm.SelectedProvider?.Id);
        Assert.Equal("https://api.deepseek.com", vm.BaseUrlText);
        Assert.True(vm.IsBaseUrlReadOnly);
        Assert.Equal("deepseek-chat", vm.ModelIdText);
        Assert.True(vm.HasKeyUrl);
        Assert.Equal(Lang.T("settings.llm.getKeyAt") + ": https://platform.deepseek.com/api_keys", vm.KeyUrlText);
        Assert.Equal(1, f.FocusCalls);

        // 下拉首项是中国厂商分组标题，末项是自定义厂商
        Assert.True(vm.ProviderOptions[0].IsHeader);
        Assert.Equal(Lang.T("settings.llm.regionCn"), vm.ProviderOptions[0].Display.Replace("── ", "").Replace(" ──", ""));
        Assert.Equal("custom", vm.ProviderOptions[^1].Id);
        Assert.False(vm.ProviderOptions[^1].IsHeader);
    }

    [Fact]
    public void 英文语言下新增表单_默认选中国际厂商且不给中国厂商分组()
    {
        var f = new Fixture { HideCn = true };
        var vm = f.Build();

        vm.ShowForm(null);

        Assert.Equal("openai", vm.SelectedProvider?.Id);
        Assert.DoesNotContain(vm.ProviderOptions, o => o.Id == "deepseek");
        Assert.DoesNotContain(vm.ProviderOptions, o => o.Display.Contains(Lang.T("settings.llm.regionCn")));
    }

    [Fact]
    public void 表单_切到自定义厂商_接入地址可编辑且清空()
    {
        var f = new Fixture();
        var vm = f.Build();
        vm.ShowForm(null);

        vm.SelectedProvider = vm.ProviderOptions.First(o => o.Id == "custom");

        Assert.False(vm.IsBaseUrlReadOnly);
        Assert.Equal("", vm.BaseUrlText);
        Assert.Equal("", vm.ModelIdText);
        Assert.False(vm.HasKeyUrl);
    }

    [Fact]
    public void 中转预设_下拉有中转分组_选中带出地址且只读_无申请链接()
    {
        var f = new Fixture();
        f.Store.Models.Add(new AIModelInfo
        {
            Id = "kth-relay",
            Name = "微屏中转",
            ApiBaseUrl = "https://gateway.bigjing.com",
            DefaultModelId = "glm-5.3",
            Region = "relay",
        });
        var vm = f.Build();

        vm.ShowForm(null);
        vm.SelectedProvider = vm.ProviderOptions.First(o => o.Id == "kth-relay");

        // 分组标题出现在下拉里（国际与自定义之间）
        Assert.Contains(vm.ProviderOptions, o => o.IsHeader && o.Display.Contains(Lang.T("settings.llm.regionRelay")));
        // 按内置厂商语义：地址只读、无公开申请页（引导链接隐藏）
        Assert.True(vm.IsBaseUrlReadOnly);
        Assert.Equal("https://gateway.bigjing.com", vm.BaseUrlText);
        Assert.Equal("glm-5.3", vm.ModelIdText);
        Assert.False(vm.HasKeyUrl);
    }

    [Fact]
    public void 中转预设_配Key后列入已配置键()
    {
        var f = new Fixture();
        f.Store.Models.Add(new AIModelInfo
        {
            Id = "kth-relay",
            Name = "微屏中转",
            ApiBaseUrl = "https://gateway.bigjing.com",
            DefaultModelId = "glm-5.3",
            Region = "relay",
        });
        f.Configure("kth-relay", "mrkop-test");
        var vm = f.Build();

        vm.LoadKeys();

        Assert.Contains(vm.Keys, k => k.Id == "kth-relay");
    }

    [Fact]
    public void 编辑表单_预填已有Key_切厂商则清空已填内容()
    {
        var f = new Fixture();
        f.Configure("deepseek", DeepSeekKey);
        f.Configure("openai", OpenAiKey);
        var vm = f.Build();

        vm.ShowForm("deepseek");
        Assert.Equal(DeepSeekKey, vm.ApiKeyText);

        vm.SelectedProvider = vm.ProviderOptions.First(o => o.Id == "openai");

        Assert.Equal("", vm.ApiKeyText);
        Assert.Equal("", vm.NameText);
        Assert.Equal("https://api.openai.com/v1", vm.BaseUrlText);
    }

    [Fact]
    public void 编辑多条目自定义厂商行_选中自定义项且名称与接入地址预填()
    {
        // #222 之前：厂商下拉只有一个 Tag="custom" 的项，「custom-xxxx」这类多条目自定义模型
        // 编辑时选不中 —— 名称栏为空、接入地址为空且只读、保存早退。本用例钉住修复后的行为。
        var f = new Fixture();
        f.Configure("custom-9ac0e9d9", "sk-custom-1");
        f.Store.Models.Insert(2, new AIModelInfo
        {
            Id = "custom-9ac0e9d9",
            Name = "我的中转",
            ApiBaseUrl = "https://relay.example.com/v1",
            DefaultModelId = "m1",
            Region = "custom",
        });
        var vm = f.Build();

        vm.ShowForm("custom-9ac0e9d9");

        Assert.Equal("custom", vm.SelectedProvider?.Id);              // 选中下拉里唯一那条「自定义」项
        Assert.Equal("我的中转", vm.NameText);                         // 名称按自定义前缀预填
        Assert.Equal("sk-custom-1", vm.ApiKeyText);
        Assert.Equal("m1", vm.ModelIdText);
        Assert.Equal("https://relay.example.com/v1", vm.BaseUrlText); // 接入地址来自该条目本身
        Assert.False(vm.IsBaseUrlReadOnly);                           // 自定义厂商 → 接入地址可编辑
    }

    [Fact]
    public async Task 保存_编辑多条目自定义_沿用原id且Key写在该条目下()
    {
        // #222：编辑多条目自定义后保存必须复用原条目 id（不新增条目），Key 也不该落到通用 custom 键上
        var f = new Fixture();
        f.Configure("custom-9ac0e9d9", "sk-old");
        f.Store.Models.Insert(2, new AIModelInfo
        {
            Id = "custom-9ac0e9d9",
            Name = "我的中转",
            ApiBaseUrl = "https://relay.example.com/v1",
            DefaultModelId = "m1",
            Region = "custom",
        });
        var vm = f.Build();
        vm.ShowForm("custom-9ac0e9d9");
        vm.ApiKeyText = "sk-new";

        await vm.SaveAsync();

        var saved = Assert.Single(f.Store.CustomUpserts);
        Assert.Equal("custom-9ac0e9d9", saved.Id);
        Assert.Equal("我的中转", saved.Name);
        Assert.Equal("sk-new", f.Store.Config.ApiKeys!["custom-9ac0e9d9"]);
        Assert.False(f.Store.Config.ApiKeys!.ContainsKey("custom"));   // 不再污染通用 custom 键
    }

    [Fact]
    public async Task 保存_缺Key_报错且不落库()
    {
        var f = new Fixture();
        var vm = f.Build();
        vm.ShowForm(null);

        await vm.SaveAsync();

        Assert.Equal(Lang.T("settings.llm.apiKeyPlaceholder"), vm.FormStatusText);
        Assert.True(vm.IsFormStatusError);
        Assert.True(vm.IsFormVisible);
        Assert.Equal(0, f.Store.SaveCalls);
        Assert.Empty(f.Messages);
    }

    [Fact]
    public async Task 保存_自定义厂商缺接入地址或模型ID_一并报错()
    {
        var f = new Fixture();
        var vm = f.Build();
        vm.ShowForm(null);
        vm.SelectedProvider = vm.ProviderOptions.First(o => o.Id == "custom");
        vm.ApiKeyText = "sk-custom";

        await vm.SaveAsync();

        Assert.Contains(Lang.T("settings.llm.baseUrl"), vm.FormStatusText);
        Assert.Contains(Lang.T("settings.llm.modelId"), vm.FormStatusText);
        Assert.Equal(0, f.Store.SaveCalls);
        Assert.Empty(f.Store.CustomUpserts);
    }

    [Fact]
    public async Task 保存_预设厂商_落库并设为当前模型_未登录不发云端()
    {
        var f = new Fixture();
        var vm = f.Build();
        vm.OnPageShown();
        vm.ShowForm(null);
        vm.ApiKeyText = "sk-new-key";

        await vm.SaveAsync();

        Assert.Equal("sk-new-key", f.Store.Config.ApiKeys!["deepseek"]);
        Assert.Equal("deepseek", f.Store.Config.SelectedModelId);
        Assert.Empty(f.Cloud.Saved);
        Assert.Empty(f.Store.ModelUpserts);
        Assert.False(vm.IsFormVisible);
        Assert.Single(vm.Keys);
        Assert.True(vm.Keys[0].IsInUse);
        Assert.Equal(Lang.T("settings.llm.savedLocal"), f.Messages[^1].Message);
        Assert.Equal(Lang.T("common.notice"), f.Messages[^1].Title);
    }

    [Fact]
    public async Task 保存_登录且开云同步_写回服务端id并提示已同步()
    {
        var f = new Fixture { SyncEnabled = true };
        var vm = f.Build();
        vm.ShowForm(null);
        vm.NameText = "主力";
        vm.ApiKeyText = "sk-new-key";

        await vm.SaveAsync();

        Assert.Equal(("deepseek", "主力", "sk-new-key"), Assert.Single(f.Cloud.Saved));
        Assert.Equal("srv-1", f.Store.ServerIds["deepseek"]);
        Assert.Equal(Lang.T("settings.llm.syncedToCloud"), f.Messages[^1].Message);
        Assert.Contains(Lang.T("settings.llm.cloudOnly"), vm.Keys[0].SubText);
    }

    [Fact]
    public async Task 保存_云同步失败_仍落库但提示仅存本机()
    {
        var f = new Fixture { SyncEnabled = true };
        f.Cloud.SaveResult = (false, null);
        var vm = f.Build();
        vm.ShowForm(null);
        vm.ApiKeyText = "sk-new-key";

        await vm.SaveAsync();

        Assert.Equal("sk-new-key", f.Store.Config.ApiKeys!["deepseek"]);
        Assert.Empty(f.Store.ServerIds);
        Assert.Equal(Lang.T("settings.llm.syncFailed"), f.Messages[^1].Message);
    }

    [Fact]
    public async Task 保存_编辑已有云端记录_先删旧再存新()
    {
        var f = new Fixture { SyncEnabled = true };
        f.Configure("deepseek", DeepSeekKey, serverId: "srv-old");
        var vm = f.Build();
        vm.ShowForm("deepseek");
        vm.ApiKeyText = "sk-rotated";

        await vm.SaveAsync();

        Assert.Equal(new[] { "srv-old" }, f.Cloud.Deleted);
        Assert.Equal("srv-1", f.Store.ServerIds["deepseek"]);
    }

    [Fact]
    public async Task 保存_自定义厂商_走本地新增且不碰云端()
    {
        var f = new Fixture { SyncEnabled = true };
        var vm = f.Build();
        vm.ShowForm(null);
        vm.SelectedProvider = vm.ProviderOptions.First(o => o.Id == "custom");
        vm.NameText = "我的中转";
        vm.ApiKeyText = "sk-custom";
        vm.BaseUrlText = "https://relay.example.com/v1";
        vm.ModelIdText = "m1";

        await vm.SaveAsync();

        var saved = Assert.Single(f.Store.CustomUpserts);
        Assert.Equal("我的中转", saved.Name);
        Assert.Equal("https://relay.example.com/v1", saved.ApiBaseUrl);
        Assert.Equal("m1", saved.DefaultModelId);
        Assert.Equal("custom", saved.Region);
        Assert.Equal("sk-custom", f.Store.Config.ApiKeys!["custom"]);
        Assert.Empty(f.Cloud.Saved);
        Assert.Equal(Lang.T("settings.llm.savedLocal"), f.Messages[^1].Message);
    }

    [Fact]
    public async Task 保存_预设厂商改了模型ID_更新模型定义()
    {
        var f = new Fixture();
        var vm = f.Build();
        vm.ShowForm(null);
        vm.ApiKeyText = "sk-new-key";
        vm.ModelIdText = "deepseek-reasoner";

        await vm.SaveAsync();

        var updated = Assert.Single(f.Store.ModelUpserts);
        Assert.Equal("deepseek", updated.Id);
        Assert.Equal("deepseek-reasoner", updated.DefaultModelId);
        Assert.Equal("https://api.deepseek.com", updated.ApiBaseUrl);
    }

    [Fact]
    public async Task 使用_设为当前模型并激活云端token()
    {
        var f = new Fixture();
        f.Configure("deepseek", DeepSeekKey, serverId: "srv-7");
        var vm = f.Build();
        vm.OnPageShown();

        await vm.UseAsync(vm.Keys[0]);

        Assert.Equal("deepseek", f.Store.Config.SelectedModelId);
        Assert.Equal(new[] { "srv-7" }, f.Cloud.Activated);
        Assert.True(vm.Keys[0].IsInUse);
    }

    [Fact]
    public async Task 使用_本地Key无云端记录_不发激活请求()
    {
        var f = new Fixture();
        f.Configure("deepseek", DeepSeekKey);
        var vm = f.Build();
        vm.OnPageShown();

        await vm.UseAsync(vm.Keys[0]);

        Assert.Equal("deepseek", f.Store.Config.SelectedModelId);
        Assert.Empty(f.Cloud.Activated);
    }

    [Fact]
    public async Task 删除_确认后移除并删云端记录()
    {
        var f = new Fixture();
        f.Configure("deepseek", DeepSeekKey, serverId: "srv-3");
        var vm = f.Build();
        vm.OnPageShown();

        await vm.DeleteAsync(vm.Keys[0]);

        Assert.Equal(Lang.T("settings.llm.deleteConfirm"), f.Confirms[0].Message);
        Assert.Equal(Lang.T("common.notice"), f.Confirms[0].Title);
        Assert.Equal(new[] { "deepseek" }, f.Store.Removed);
        Assert.Equal(new[] { "srv-3" }, f.Cloud.Deleted);
        Assert.Equal(Lang.T("settings.llm.deletedFromCloud"), f.Messages[^1].Message);
        Assert.Empty(vm.Keys);
        Assert.True(vm.HasEmptyText);
    }

    [Fact]
    public async Task 删除_用户取消_不动数据()
    {
        var f = new Fixture { ConfirmResult = false };
        f.Configure("deepseek", DeepSeekKey, serverId: "srv-3");
        var vm = f.Build();
        vm.OnPageShown();

        await vm.DeleteAsync(vm.Keys[0]);

        Assert.Single(f.Confirms);
        Assert.Empty(f.Store.Removed);
        Assert.Empty(f.Cloud.Deleted);
        Assert.Empty(f.Messages);
        Assert.Single(vm.Keys);
    }

    [Fact]
    public async Task 删除_云端删不掉_不提示已从云端删除()
    {
        var f = new Fixture();
        f.Configure("deepseek", DeepSeekKey, serverId: "srv-3");
        f.Cloud.DeleteResult = false;
        var vm = f.Build();
        vm.OnPageShown();

        await vm.DeleteAsync(vm.Keys[0]);

        Assert.Equal(new[] { "deepseek" }, f.Store.Removed);
        Assert.Empty(f.Messages);
    }

    [Fact]
    public async Task 表单状态行_满四秒后自动隐藏()
    {
        var f = new Fixture();
        var requested = new List<TimeSpan>();
        var tcs = new TaskCompletionSource();
        var vm = f.Build(delay: t =>
        {
            requested.Add(t);
            return tcs.Task;
        });
        vm.ShowForm(null);

        await vm.SaveAsync();

        Assert.Equal(TimeSpan.FromSeconds(4), Assert.Single(requested));
        Assert.True(vm.IsFormStatusVisible);

        tcs.SetResult();
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (vm.IsFormStatusVisible && sw.ElapsedMilliseconds < 2000) await Task.Delay(10);
        Assert.False(vm.IsFormStatusVisible);
    }

    [Fact]
    public void 申请地址命令_把当前厂商的地址交给注入的钩子()
    {
        var f = new Fixture();
        var vm = f.Build();
        vm.ShowForm(null);

        vm.OpenKeyUrlCommand.Execute(null);

        Assert.Equal(new[] { "https://platform.deepseek.com/api_keys" }, f.OpenedUrls);
    }

    [Fact]
    public void 取消命令_收起表单()
    {
        var f = new Fixture();
        var vm = f.Build();
        vm.ShowForm(null);

        vm.CancelFormCommand.Execute(null);

        Assert.False(vm.IsFormVisible);
    }

    [Fact]
    public void 行命令_参数不是行模型时安静返回()
    {
        var f = new Fixture();
        f.Configure("deepseek", DeepSeekKey, serverId: "srv-3");
        var vm = f.Build();
        vm.OnPageShown();

        vm.EditKeyCommand.Execute(null);
        vm.DeleteKeyCommand.Execute(null);
        vm.UseKeyCommand.Execute(null);

        Assert.False(vm.IsFormVisible);
        Assert.Empty(f.Store.Removed);
        Assert.Empty(f.Cloud.Deleted);
    }

    [Fact]
    public void 新增命令_打开空表单()
    {
        var f = new Fixture();
        var vm = f.Build();

        vm.AddKeyCommand.Execute(null);

        Assert.True(vm.IsFormVisible);
        Assert.Equal("", vm.ApiKeyText);
        Assert.Equal("deepseek", vm.SelectedProvider?.Id);
    }
}
