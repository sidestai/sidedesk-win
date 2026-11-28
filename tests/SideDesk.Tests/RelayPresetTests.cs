using System;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using SideDesk.Composition;
using SideDesk.Models;
using SideDesk.Services;
using SideDesk.Services.AgentGateway;
using Xunit;

namespace SideDesk.Tests;

/// <summary>
/// 内置中转预设（#674）：BuiltinCatalog 的 Region=relay 条目（「微屏中转」）。
/// 覆盖：预设形状与网关判据（#507 模型级展开）、配 Key 后进入已配置列表、
/// Agent 网关 chat 下发对未知 provider 凭 baseUrl+生效模型放行（边车 chat.ts:69）。
/// 下发用例操作 AppContainer 内的共享 AIConfigService，随 AiConfigSeam 串行（fixes #215 同接缝）。
/// </summary>
[Collection("AiConfigSeam")]
public class RelayPresetTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "sidedesk-relay-" + Guid.NewGuid().ToString("N")[..8]);

    static RelayPresetTests() => AppContainer.Register(() => new AIConfigService());

    public RelayPresetTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { /* 清理失败不影响用例 */ }
    }

    [Fact]
    public void 内置目录含中转预设_形状与网关判据成立()
    {
        var svc = new AIConfigService { DirOverride = _dir };
        var relay = svc.SupportedModels.Single(m => m.Id == "kth-relay");
        Assert.Equal("relay", relay.Region);
        Assert.Equal("https://gateway.bigjing.com", relay.ApiBaseUrl);
        // 边车对未知 provider 要求 model 非空才放行——默认模型必须内置非空
        Assert.False(string.IsNullOrEmpty(relay.DefaultModelId));

        // #507 模型级展开：relay 与 custom 网关都展开
        Assert.True(Controls.VoiceModelPicker.IsGateway(relay));
        Assert.False(Controls.VoiceModelPicker.IsGateway(new AIModelInfo { Id = "x", Region = "cn", ApiBaseUrl = "https://x" }));

        // #676 产品定调：内置预设只剩中转（直连厂商已下线，走自定义）
        Assert.DoesNotContain(svc.SupportedModels, m => m.Id == "deepseek");
        Assert.Equal(new[] { "kth-relay" }, svc.GetBuiltinModels().Select(m => m.Id).ToArray());

        // 模型市场可选到（GetBuiltinModels 含 relay，二期市场条目的 providerId 落点）
        Assert.Contains(svc.GetBuiltinModels(), m => m.Id == "kth-relay");
    }

    [Fact]
    public void 直连厂商下线迁移_改键转自定义且幂等()
    {
        var migDir = Path.Combine(Path.GetTempPath(), "sidedesk-relay-mig-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(migDir);
        try
        {
            // 旧版配置（单 Key 形态，选中 deepseek）：先经 MigrateLegacyKey 入 ApiKeys，再被 #676 迁移改键
            var legacy = new AIConfig { SelectedModelId = "deepseek", ApiKey = "sk-legacy-ds" };
            File.WriteAllText(Path.Combine(migDir, "aiconfig.json"), JsonConvert.SerializeObject(legacy));
            var svc = new AIConfigService { DirOverride = migDir };
            var cfg = svc.GetConfig();

            Assert.Equal("custom-deepseek", cfg.SelectedModelId);
            Assert.Equal("sk-legacy-ds", svc.GetApiKeyFor("custom-deepseek"));
            Assert.Equal("", svc.GetApiKeyFor("deepseek"));
            var migrated = svc.SupportedModels.Find(m => m.Id == "custom-deepseek");
            Assert.NotNull(migrated);
            Assert.Equal("custom", migrated!.Region);   // RestoreCustomModels 统一落 Region
            Assert.Equal("https://api.deepseek.com", migrated.ApiBaseUrl);
            Assert.Equal("deepseek-flash", migrated.DefaultModelId);
            // 迁移条目按自定义网关展开模型级列表（#507 判据）
            Assert.True(Controls.VoiceModelPicker.IsGateway(migrated));

            // 幂等：重载不重复迁移、条目与 Key 不丢
            var svc2 = new AIConfigService { DirOverride = migDir };
            _ = svc2.GetConfig();
            Assert.Single(svc2.GetCustomModels().FindAll(m => m.Id == "custom-deepseek"));
            Assert.Equal("sk-legacy-ds", svc2.GetApiKeyFor("custom-deepseek"));
        }
        finally { try { Directory.Delete(migDir, recursive: true); } catch { /* 清理失败不影响用例 */ }
        }
    }

    [Fact]
    public void 配Key后进入已配置列表()
    {
        var svc = new AIConfigService { DirOverride = _dir };
        var cfg = svc.GetConfig();
        cfg.ApiKeys = new System.Collections.Generic.Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["kth-relay"] = "mrkop-test"
        };
        svc.SaveConfig(cfg);
        Assert.Contains(svc.GetConfiguredModels(), m => m.Id == "kth-relay");
    }

    [Fact]
    public void 市场应用中转模型_有Key生效_无Key提示先配()
    {
        // 无 Key：应用失败（市场行「请先配置 API Key」提示的来源），但选中已切到该行
        var svc = new AIConfigService { DirOverride = _dir };
        Assert.False(svc.ApplyMarketModel("kth-relay", "glm-5.3-flash"));
        Assert.Equal("kth-relay", svc.GetConfig().SelectedModelId);
        Assert.Equal("glm-5.3-flash", svc.GetConfig().CustomModelId);

        // 有 Key：应用成功（Key 已在）；应用默认款时模型覆盖清空（ApplyMarketModel 既有语义）
        var cfg = svc.GetConfig();
        cfg.ApiKeys = new System.Collections.Generic.Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["kth-relay"] = "mrkop-test"
        };
        svc.SaveConfig(cfg);
        Assert.True(svc.ApplyMarketModel("kth-relay", "glm-5.3"));
        Assert.Equal(string.Empty, svc.GetConfig().CustomModelId);
    }

    [Fact]
    public void 中转下发_带baseUrl与生效模型_模型级选中优先()
    {        var ai = AppContainer.Resolve<AIConfigService>();
        ai.DirOverride = _dir;
        try
        {
            // 厂商级默认：model 取 DefaultModelId
            ai.SaveConfig(new AIConfig
            {
                SelectedModelId = "kth-relay",
                CustomModelId = "",
                ApiKeys = new System.Collections.Generic.Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                {
                    ["kth-relay"] = "mrkop-test"
                }
            });
            var (_, env, chat) = AgentGatewayClient.BuildDispatchPayload("测试中转下发");
            Assert.Null(env);
            Assert.NotNull(chat);
            Assert.Equal("kth-relay", chat!["provider"]);
            Assert.Equal("https://gateway.bigjing.com", chat["baseUrl"]);
            Assert.Equal(ai.SupportedModels.Find(m => m.Id == "kth-relay")!.DefaultModelId, (string)chat["model"]!);

            // 模型级选中（#507）：CustomModelId 非空优先于厂商默认
            var cfg = ai.GetConfig();
            cfg.CustomModelId = "glm-5.3-flash";
            ai.SaveConfig(cfg);
            var (_, _, chat2) = AgentGatewayClient.BuildDispatchPayload("测试中转下发");
            Assert.Equal("glm-5.3-flash", (string)chat2!["model"]!);
        }
        finally
        {
            ai.DirOverride = null; // 回真实存储：setter 清内存缓存，后续用例不受隔离目录影响
        }
    }
}
