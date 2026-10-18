using System;
using System.IO;
using System.Linq;
using SideDesk.Models;
using SideDesk.Services;
using Xunit;

namespace SideDesk.Tests;

/// <summary>
/// 自定义模型持久化单测（#71）：列表增删改、重启恢复、内置/自定义分区、选中持久化。
/// AIConfigService 为实例服务，本类内每例用独立实例 + DirOverride 隔离到临时目录，
/// 避免把自定义模型写进真实 ai_config 污染用户配置（fixes #293，同 #215 接缝）。
/// </summary>
public class CustomModelTests : IDisposable
{
    private const string Prefix = "custom-test-";
    // 隔离到临时目录：用例只读写独立 aiconfig.json，不碰真实业务库 / 用户 aiconfig.json
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "sidedesk-aiconfig-" + Guid.NewGuid().ToString("N")[..8]);
    private readonly AIConfigService _svc;

    public CustomModelTests()
    {
        Directory.CreateDirectory(_dir);
        _svc = new AIConfigService { DirOverride = _dir };
    }

    public void Dispose()
    {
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
        var saved = _svc.AddOrUpdateCustomModel(NewModel("a", "测试模型A"), "sk-test-a");
        try
        {
            Assert.Equal(Prefix + "a", saved.Id);
            Assert.Contains(_svc.GetCustomModels(), m => m.Id == saved.Id && m.Name == "测试模型A");
            Assert.Contains(_svc.SupportedModels, m => m.Id == saved.Id); // 选择器可展示
            Assert.Equal("sk-test-a", _svc.GetApiKeyFor(saved.Id));
        }
        finally { _svc.RemoveCustomModel(saved.Id); }
    }

    [Fact]
    public void 幂等更新_同Id覆盖不产生重复项()
    {
        var model = NewModel("b", "原名");
        var saved = _svc.AddOrUpdateCustomModel(model, "sk-1");
        try
        {
            saved.Name = "改名后";
            _svc.AddOrUpdateCustomModel(saved, "sk-2");
            var list = _svc.GetCustomModels().Where(m => m.Id == saved.Id).ToList();
            Assert.Single(list);
            Assert.Equal("改名后", list[0].Name);
            Assert.Equal("sk-2", _svc.GetApiKeyFor(saved.Id));
        }
        finally { _svc.RemoveCustomModel(saved.Id); }
    }

    [Fact]
    public void 移除自定义模型_列表与Key与可选项同步清除()
    {
        var saved = _svc.AddOrUpdateCustomModel(NewModel("c", "待删"), "sk-x");
        _svc.RemoveCustomModel(saved.Id);
        Assert.DoesNotContain(_svc.GetCustomModels(), m => m.Id == saved.Id);
        Assert.DoesNotContain(_svc.SupportedModels, m => m.Id == saved.Id);
        Assert.Equal("", _svc.GetApiKeyFor(saved.Id));
    }

    [Fact]
    public void 分区_内置与自定义互不混淆()
    {
        var saved = _svc.AddOrUpdateCustomModel(NewModel("d", "自定义D"), "sk-d");
        try
        {
            Assert.Contains(_svc.GetBuiltinModels(), m => m.Id == "kth-relay");   // #676 起内置预设仅剩中转
            Assert.DoesNotContain(_svc.GetBuiltinModels(), m => m.Id == saved.Id);
            Assert.Contains(_svc.GetCustomModels(), m => m.Id == saved.Id);
        }
        finally { _svc.RemoveCustomModel(saved.Id); }
    }

    [Fact]
    public void 选中模型_持久化到配置()
    {
        var saved = _svc.AddOrUpdateCustomModel(NewModel("e", "选中测试"), "sk-e");
        var original = _svc.GetConfig().SelectedModelId;
        try
        {
            _svc.SelectModel(saved.Id);
            Assert.Equal(saved.Id, _svc.GetConfig().SelectedModelId);
        }
        finally
        {
            if (!string.IsNullOrEmpty(original)) _svc.SelectModel(original!);
            _svc.RemoveCustomModel(saved.Id);
        }
    }

    [Fact]
    public void 空Id自动生成_且带custom前缀()
    {
        var saved = _svc.AddOrUpdateCustomModel(new AIModelInfo
        {
            Name = "自动Id",
            ApiBaseUrl = "https://example.test/v1",
            DefaultModelId = "m",
        }, "sk-auto");
        try
        {
            Assert.StartsWith("custom-", saved.Id);
        }
        finally { _svc.RemoveCustomModel(saved.Id); }
    }
}
