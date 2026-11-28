using SideDesk.Controls;
using SideDesk.Models;
using Xunit;

namespace SideDesk.Tests;

/// <summary>模型展示名单测（#81；2026-09-30 SVG 化：Display 只回**纯文本**，图标走 BrandIcons 矢量）。</summary>
public class ModelDisplayTests
{
    [Fact]
    public void DeepSeek_按模型ID带版本简写()
    {
        var flash = new AIModelInfo { Id = "deepseek", Name = "深度求索 (DeepSeek)", DefaultModelId = "deepseek-flash", Region = "cn" };
        Assert.Equal("DS 4.1 Flash", ModelDisplay.Display(flash));
        var pro = new AIModelInfo { Id = "deepseek", Name = "深度求索 (DeepSeek)", DefaultModelId = "deepseek-v4-pro", Region = "cn" };
        Assert.Equal("DS V4 Pro", ModelDisplay.Display(pro));
    }

    [Fact]
    public void 常见家_缩写映射_纯文本无图标前缀()
    {
        // 红线（2026-09-30）：图标一律 SVG，Display 不再拼 emoji —— 文本必须以简写开头
        Assert.Equal("Claude", ModelDisplay.Display(new AIModelInfo { Id = "anthropic", Name = "Anthropic (Claude)", DefaultModelId = "claude-sonnet-4" }));
        Assert.Equal("Gemini", ModelDisplay.Display(new AIModelInfo { Id = "google", Name = "Google Gemini", DefaultModelId = "gemini-2.0-flash" }));
        Assert.Equal("Kimi", ModelDisplay.Display(new AIModelInfo { Id = "kimi", Name = "月之暗面 (Kimi)", DefaultModelId = "moonshot-v1-8k" }));
    }

    [Fact]
    public void 自定义模型_用户起名优先_未知家回退模型ID()
    {
        var custom = new AIModelInfo { Id = "custom-ab12", Name = "我的DeepSeek", DefaultModelId = "ds-r1", Region = "custom" };
        Assert.Equal("我的DeepSeek", ModelDisplay.Display(custom));
        // 未知非自定义 provider → 模型 ID 作简写
        var unknown = new AIModelInfo { Id = "newvendor", Name = "新厂商", DefaultModelId = "nv-x1", Region = "intl" };
        Assert.Equal("nv-x1", ModelDisplay.Display(unknown));
    }

    [Fact]
    public void glm_按模型ID带版本简写_KTH网关新模型()
    {
        var m = new AIModelInfo { Id = "glm", Name = "智谱 (GLM)", DefaultModelId = "glm-5.3-flash", Region = "cn" };
        Assert.Equal("GLM 5.3 Flash", ModelDisplay.Display(m));
    }

    [Fact]
    public void 网关接入的两家_品牌矢量图标可得_未知家为null()
    {
        // WPF 元素（Path/Geometry）需要 STA
        Exception? error = null;
        var t = new System.Threading.Thread(() =>
        {
            try
            {
                Assert.NotNull(ModelDisplay.Icon(new AIModelInfo { Id = "deepseek", Name = "d", Region = "cn" }, 14));
                Assert.NotNull(ModelDisplay.Icon(new AIModelInfo { Id = "glm", Name = "g", Region = "cn" }, 14));
                Assert.Null(ModelDisplay.Icon(new AIModelInfo { Id = "newvendor", Name = "n", Region = "intl" }, 14));
            }
            catch (Exception e) { error = e; }
        });
        t.SetApartmentState(System.Threading.ApartmentState.STA);
        t.IsBackground = true;
        t.Start();
        Assert.True(t.Join(TimeSpan.FromSeconds(30)), "STA 线程未在 30s 内结束");
        if (error != null) throw error;
    }
}
