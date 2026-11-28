using System;
using SideDesk.Framework;
using SideDesk.Services;
using Xunit;

namespace SideDesk.Tests
{
    /// <summary>环境适应层（issue #48）：尺寸档位纯函数 + 文本缩放解析 + 动效时长助手</summary>
    public class AdaptiveTests
    {
        // ---------- 尺寸档位（L2：容器宽度 → 密度档） ----------

        [Theory]
        [InlineData(0, 1.0)]     // 零宽仅浮动：展开后保持标准密度
        [InlineData(85, 0.92)]    // 极窄（<90 紧凑档）
        [InlineData(89, 0.92)]
        [InlineData(90, 1.0)]     // 档界：90 起为标准
        [InlineData(105, 1.0)]    // 历史默认宽度 = 标准档（外观零变化）
        [InlineData(159, 1.0)]
        [InlineData(160, 1.08)]   // 档界：160 起为宽松
        [InlineData(200, 1.08)]
        public void ComputeTierScale_档界(int width, double expected)
            => Assert.Equal(expected, ThemeManager.ComputeTierScale(width));

        // ---------- 文本缩放（L1.3：注册表 100~225 → 1.0~2.25） ----------

        [Theory]
        [InlineData("150", 1.5)]
        [InlineData("100", 1.0)]
        [InlineData("225", 2.25)]
        [InlineData("250", 2.25)]  // 越界钳位
        [InlineData("80", 1.0)]    // 低于 100 钳为 1.0
        [InlineData("0", 1.0)]     // 非法值
        [InlineData("abc", 1.0)]
        [InlineData("", 1.0)]
        [InlineData(null, 1.0)]
        public void ReadTextScaleFactor_解析与钳位(string? raw, double expected)
            => Assert.Equal(expected, SystemPreferences.ReadTextScaleFactor(raw));

        // ---------- 动效时长（L1.2：减少动效 → 0） ----------

        [Fact]
        public void Motion_正常时长_返回给定毫秒()
        {
            // 环境未开启减少动效时（本测试机默认），Fade 返回给定值
            if (SystemPreferences.ReduceMotion) return;
            Assert.Equal(TimeSpan.FromMilliseconds(250), Motion.Fade(250).TimeSpan);
        }
    }
}
