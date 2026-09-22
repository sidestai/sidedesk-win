using System;
using System.Collections.Generic;
using Newtonsoft.Json;
using SideDesk.Models;
using SideDesk.Services;
using Xunit;

namespace SideDesk.Tests
{
    /// <summary>第三批模型序列化：AdvancedItemConfig ToJson/TryParse + AIConfig + DataDashboard + ThemeManager JSON 模型</summary>
    public class ModelsBatch3Tests
    {
        private static T Roundtrip<T>(T obj)
        {
            var json = JsonConvert.SerializeObject(obj, Formatting.Indented);
            return JsonConvert.DeserializeObject<T>(json)!;
        }

        // ---------- AdvancedItemConfig.ToJson / TryParse ----------

        [Fact]
        public void AdvancedItemConfig_ToJson_TryParse_Roundtrip()
        {
            var config = new AdvancedItemConfig
            {
                ActionType = "url",
                Description = "测试高级配置",
                Url = "https://example.com",
            };
            var json = config.ToJson();
            var parsed = AdvancedItemConfig.TryParse(json);
            Assert.NotNull(parsed);
            Assert.Equal(config.ActionType, parsed!.ActionType);
            Assert.Equal(config.Description, parsed.Description);
            Assert.Equal(config.Url, parsed.Url);
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("not valid json {{{")]
        public void AdvancedItemConfig_TryParse_Invalid_ReturnsNull(string? json)
            => Assert.Null(AdvancedItemConfig.TryParse(json));

        // ---------- AIConfig / AIModelInfo ----------

        [Fact]
        public void AIModelInfo_Roundtrip()
        {
            var model = new AIModelInfo
            {
                Id = "gpt-4",
                Name = "GPT-4",
                ApiBaseUrl = "https://api.openai.com",
                DefaultModelId = "gpt-4-turbo",
            };
            var result = Roundtrip(model);
            Assert.Equal(model.Id, result.Id);
            Assert.Equal(model.Name, result.Name);
            Assert.Equal(model.ApiBaseUrl, result.ApiBaseUrl);
        }

        // ---------- DataDashboard 模型 ----------

        [Fact]
        public void DataDashboardItem_Roundtrip()
        {
            var item = new DataDashboardItem
            {
                Label = "CPU 监控",
                TargetUrl = "https://api.example.com/metrics",
                RefreshIntervalSeconds = 30,
            };
            var result = Roundtrip(item);
            Assert.Equal(item.Label, result.Label);
            Assert.Equal(item.RefreshIntervalSeconds, result.RefreshIntervalSeconds);
        }

        [Fact]
        public void VariableSet_Roundtrip()
        {
            var vs = new VariableSet
            {
                VarKey = "test.counter",
                Op = "SUM",
                SourceKeys = new List<string> { "key1", "key2" },
            };
            var result = Roundtrip(vs);
            Assert.Equal(vs.VarKey, result.VarKey);
            Assert.Equal(2, result.SourceKeys.Count);
            Assert.Equal("SUM", result.Op);
        }

        // ---------- ThemeManager JSON 模型 ----------

        [Fact]
        public void JsonTheme_Roundtrip()
        {
            var theme = new ThemeManager.JsonTheme
            {
                Name = "TestTheme",
                Version = 1,
                Color = new ThemeManager.JsonThemeColor
                {
                    Background = "#FF161616",
                    TextPrimary = "#FFFFFFFF",
                    Accent = "#FF3B82F6",
                },
                Font = new ThemeManager.JsonThemeFont { Size = 14 },
                Layout = new ThemeManager.JsonThemeLayout { CornerRadius = 8 },
            };
            var result = Roundtrip(theme);
            Assert.Equal(theme.Name, result.Name);
            Assert.Equal(theme.Color.Background, result.Color.Background);
            Assert.Equal(theme.Color.Accent, result.Color.Accent);
            Assert.Equal(theme.Font.Size, result.Font.Size);
        }

        [Fact]
        public void JsonThemeColor_DefaultOpacity()
        {
            var color = new ThemeManager.JsonThemeColor();
            Assert.Equal(1.0, color.BackgroundOpacity); // 默认不透明
        }

        // ---------- QuickGroup ----------

        [Fact]
        public void QuickGroup_Facade_DelegatesToPanelItem()
        {
            var panel = new PanelItem { Id = "panel-1", Type = PanelType.QuickGroup };
            var group = new QuickGroup(panel);
            Assert.Equal("panel-1", group.Id);
            Assert.Same(panel, group.Panel);
        }

        // ---------- BrowserProfileManager.FormatSize ----------

        [Theory]
        [InlineData(0L, "0 B")]
        [InlineData(1024L, "1.0 KB")]
        [InlineData(1048576L, "1.0 MB")]
        [InlineData(1073741824L, "1.00 GB")]
        public void BrowserProfile_FormatSize(long bytes, string expected)
            => Assert.Equal(expected, BrowserProfileManager.FormatSize(bytes));
    }
}
