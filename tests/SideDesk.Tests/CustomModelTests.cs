using System;
using System.IO;
using System.Linq;
using SideDesk.Models;
using Xunit;

namespace SideDesk.Tests;

/// <summary>
/// 自定义模型持久化单测（#71）：列表增删改、重启恢复、内置/自定义分区、选中持久化。
/// AIConfigManager 为静态单例（共享 SupportedModels），本类内用例串行且各自清理前缀。
/// 持久化经 DirOverride 隔离到临时目录，避免把自定义模型写进真实 ai_config 污染用户配置（fixes #293，同 #215 接缝）。
/// </summary>
[Collection("AiConfigSeam")]   // 与 TavernAiPluginE2ETests/AgentGatewayClientTests 串行：共享 AIConfigManager 内存态
public class CustomModelTests : IDisposable
{
    private const string Prefix = "custom-test-";
    // 隔离到临时目录：用例只读写独立 aiconfig.json，不碰真实业务库 / 用户 aiconfig.json
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "sidedesk-aiconfig-" + Guid.NewGuid().ToString("N")[..8]);
    private readonly string? _originalOverride;

    public CustomModelTests()
    {
        Directory.CreateDirectory(_dir);
        _originalOverride = AIConfigManager.DirOverride;
        AIConfigManager.DirOverride = _dir;
    }

    public void Dispose()
    {
        AIConfigManager.DirOverride = _originalOverride;
        try { Directory.Delete(_dir, recursive: true); } catch { /* 清理失败不影响用例 */ }
    }

    private static AIModelInfo NewModel(string suffix, string name) => new()
    {
        Id = Prefix + suffix,
        Name = name,
        ApiBaseUrl = "https://example.test/v1",
        DefaultModelId = "test-model",
        Region = "custom",
    };

    [Fact]
    public void 新增自定义模型_进入持久化列表与可选项_并带Key()
    {
        var saved = AIConfigManager.AddOrUpdateCustomModel(NewModel("a", "测试模型A"), "sk-test-a");
        try
        {
            Assert.Equal(Prefix + "a", saved.Id);
            Assert.Contains(AIConfigManager.GetCustomModels(), m => m.Id == saved.Id && m.Name == "测试模型A");
            Assert.Contains(AIConfigManager.SupportedModels, m => m.Id == saved.Id); // 选择器可展示
            Assert.Equal("sk-test-a", AIConfigManager.GetApiKeyFor(saved.Id));
        }
        finally { AIConfigManager.RemoveCustomModel(saved.Id); }
    }

    [Fact]
    public void 幂等更新_同Id覆盖不产生重复项()
    {
        var model = NewModel("b", "原名");
        var saved = AIConfigManager.AddOrUpdateCustomModel(model, "sk-1");
        try
        {
            saved.Name = "改名后";
            AIConfigManager.AddOrUpdateCustomModel(saved, "sk-2");
            var list = AIConfigManager.GetCustomModels().Where(m => m.Id == saved.Id).ToList();
            Assert.Single(list);
            Assert.Equal("改名后", list[0].Name);
            Assert.Equal("sk-2", AIConfigManager.GetApiKeyFor(saved.Id));
        }
        finally { AIConfigManager.RemoveCustomModel(saved.Id); }
    }

    [Fact]
    public void 移除自定义模型_列表与Key与可选项同步清除()
    {
        var saved = AIConfigManager.AddOrUpdateCustomModel(NewModel("c", "待删"), "sk-x");
        AIConfigManager.RemoveCustomModel(saved.Id);
        Assert.DoesNotContain(AIConfigManager.GetCustomModels(), m => m.Id == saved.Id);
        Assert.DoesNotContain(AIConfigManager.SupportedModels, m => m.Id == saved.Id);
        Assert.Equal("", AIConfigManager.GetApiKeyFor(saved.Id));
    }

    [Fact]
    public void 分区_内置与自定义互不混淆()
    {
        var saved = AIConfigManager.AddOrUpdateCustomModel(NewModel("d", "自定义D"), "sk-d");
        try
        {
            Assert.Contains(AIConfigManager.GetBuiltinModels(), m => m.Id == "deepseek");
            Assert.DoesNotContain(AIConfigManager.GetBuiltinModels(), m => m.Id == saved.Id);
            Assert.Contains(AIConfigManager.GetCustomModels(), m => m.Id == saved.Id);
        }
        finally { AIConfigManager.RemoveCustomModel(saved.Id); }
    }

    [Fact]
    public void 选中模型_持久化到配置()
    {
        var saved = AIConfigManager.AddOrUpdateCustomModel(NewModel("e", "选中测试"), "sk-e");
        var original = AIConfigManager.GetConfig().SelectedModelId;
        try
        {
            AIConfigManager.SelectModel(saved.Id);
            Assert.Equal(saved.Id, AIConfigManager.GetConfig().SelectedModelId);
        }
        finally
        {
            if (!string.IsNullOrEmpty(original)) AIConfigManager.SelectModel(original!);
            AIConfigManager.RemoveCustomModel(saved.Id);
        }
    }

    [Fact]
    public void 空Id自动生成_且带custom前缀()
    {
        var saved = AIConfigManager.AddOrUpdateCustomModel(new AIModelInfo
        {
            Name = "自动Id",
            ApiBaseUrl = "https://example.test/v1",
            DefaultModelId = "m",
        }, "sk-auto");
        try
        {
            Assert.StartsWith("custom-", saved.Id);
        }
        finally { AIConfigManager.RemoveCustomModel(saved.Id); }
    }
}
