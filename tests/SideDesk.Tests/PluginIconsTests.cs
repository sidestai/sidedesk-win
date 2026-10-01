using System.IO;
using SideDesk.Services.Plugins;
using Xunit;

namespace SideDesk.Tests
{
    /// <summary>
    /// 插件 icon 解析助手（issue #200）。三组：
    /// <list type="bullet">
    /// <item><b>分类</b>——svg 文件 → SvgFile；emoji 文本 → Text（存量不回归）；空值/文件缺失/路径越界 → Default（绝不泄漏路径文字）；</item>
    /// <item><b>标题规则</b>——SVG/缺省只显示插件名，emoji 维持原拼接；</item>
    /// <item><b>SVG 提取</b>——path/circle/rect 最小图元集；无可识别图元/文件损坏返回 null 回退缺省。</item>
    /// </list>
    /// </summary>
    public class PluginIconsTests
    {
        private static string TempDir()
        {
            var dir = Path.Combine(Path.GetTempPath(), "sidesk-tests-icon-" + Path.GetRandomFileName());
            Directory.CreateDirectory(dir);
            return dir;
        }

        // ---------- 分类 ----------

        [Fact]
        public void 空值与缺省_走内置缺省图形()
        {
            Assert.Equal(PluginIcons.IconKind.Default, PluginIcons.Resolve(null, null).Kind);
            Assert.Equal(PluginIcons.IconKind.Default, PluginIcons.Resolve("", null).Kind);
            Assert.Equal(PluginIcons.IconKind.Default, PluginIcons.Resolve("  ", @"C:\x").Kind);
        }

        [Fact]
        public void 非路径文本_按存量emoji处理()
        {
            var r = PluginIcons.Resolve("⏰", null);
            Assert.Equal(PluginIcons.IconKind.Text, r.Kind);
            Assert.Equal("⏰", r.Text);
        }

        [Fact]
        public void svg文件存在_SvgFile()
        {
            var dir = TempDir();
            try
            {
                File.WriteAllText(Path.Combine(dir, "icon.svg"), "<svg><path d='M0 0h10v10H0z'/></svg>");
                var r = PluginIcons.Resolve("icon.svg", dir);
                Assert.Equal(PluginIcons.IconKind.SvgFile, r.Kind);
                Assert.True(File.Exists(r.SvgPath));
            }
            finally { Directory.Delete(dir, true); }
        }

        [Fact]
        public void svg文件缺失_回退缺省不显示路径()
        {
            var r = PluginIcons.Resolve("missing.svg", TempDir());
            Assert.Equal(PluginIcons.IconKind.Default, r.Kind);
            Assert.DoesNotContain(".svg", r.Text);
        }

        [Fact]
        public void svg路径越界_回退缺省()
        {
            var dir = TempDir();
            try
            {
                var r = PluginIcons.Resolve(@"..\evil.svg", dir);
                Assert.Equal(PluginIcons.IconKind.Default, r.Kind);
            }
            finally { Directory.Delete(dir, true); }
        }

        [Fact]
        public void 位图路径本期不支持_回退缺省不显示路径()
        {
            // 像路径的值绝不进 Text 形态——否则菜单里显示 "icon.png" 字样
            var r = PluginIcons.Resolve("icon.png", null);
            Assert.Equal(PluginIcons.IconKind.Default, r.Kind);
            Assert.Equal("", r.Text);
        }

        // ---------- 标题规则 ----------

        [Fact]
        public void 标题_emoji维持原拼接_svg与缺省只显示插件名()
        {
            var dir = TempDir();
            try
            {
                File.WriteAllText(Path.Combine(dir, "icon.svg"), "<svg><path d='M0 0h10v10H0z'/></svg>");

                var emoji = new PluginConfig { Name = "时钟", Icon = "⏰" };
                Assert.Equal("⏰ 时钟", PluginIcons.Title(emoji));

                var svg = new PluginConfig { Name = "酒馆", Icon = "icon.svg", SourceDirectory = dir };
                Assert.Equal("酒馆", PluginIcons.Title(svg));

                var none = new PluginConfig { Name = "无名", Icon = "" };
                Assert.Equal("无名", PluginIcons.Title(none));
            }
            finally { Directory.Delete(dir, true); }
        }

        // ---------- SVG 提取 ----------

        [Fact]
        public void svg提取_path_circle_rect三种图元()
        {
            var dir = TempDir();
            try
            {
                var file = Path.Combine(dir, "icon.svg");
                File.WriteAllText(file,
                    "<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 48 48\">" +
                    "<path d=\"M12 18h20v16a6 6 0 0 1-6 6h-8a6 6 0 0 1-6-6V18z\"/>" +
                    "<circle cx=\"17\" cy=\"13\" r=\"4.5\"/>" +
                    "<rect x=\"2\" y=\"2\" width=\"4\" height=\"4\"/></svg>");
                var group = PluginIcons.ParseSvg(file);
                Assert.NotNull(group);
                Assert.Equal(3, group!.Children.Count);
            }
            finally { Directory.Delete(dir, true); }
        }

        [Fact]
        public void svg提取_无图元或损坏文件_返回null()
        {
            var dir = TempDir();
            try
            {
                var empty = Path.Combine(dir, "empty.svg");
                File.WriteAllText(empty, "<svg></svg>");
                Assert.Null(PluginIcons.ParseSvg(empty));

                var broken = Path.Combine(dir, "broken.svg");
                File.WriteAllText(broken, "this is not xml at all");
                Assert.Null(PluginIcons.ParseSvg(broken));

                Assert.Null(PluginIcons.ParseSvg(Path.Combine(dir, "not-there.svg")));
            }
            finally { Directory.Delete(dir, true); }
        }

        [Fact]
        public void svg提取_属性顺序无关_带命名空间前缀也认()
        {
            var dir = TempDir();
            try
            {
                var file = Path.Combine(dir, "icon.svg");
                File.WriteAllText(file,
                    "<svg><sodipodi:path cy='0' d='M0 0h8v8H0z' cx='0'/></svg>");
                var group = PluginIcons.ParseSvg(file);
                Assert.NotNull(group);
                Assert.Single(group!.Children);
            }
            finally { Directory.Delete(dir, true); }
        }
    }
}
