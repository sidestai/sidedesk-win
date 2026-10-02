using System;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SideDesk.Services.Plugins;
using Xunit;

namespace SideDesk.Tests
{
    /// <summary>
    /// 酒馆 AI 游戏插件的包契约守卫（issue #187）：manifest 声明 ↔ 宿主桥要求逐项对上，
    /// 防止"改了桥、忘了包"的静默漂移。重点三件事：
    /// 1) permissions 含 "ai"——缺了它 aiChat 直接 permissionDenied，游戏不可用；
    /// 2) moduleHtml/settingsHtml 引用的文件真实存在——加载时校验会拒绝缺文件包；
    /// 3) 图标约定（#200 定调）：icon 推荐包内 SVG 相对路径；存量 emoji 允许但不新增（红线 #10）。
    ///    插件通用守卫（PluginManifestTests，#197）已全量覆盖 plugins/*，本类只留酒馆特有契约。
    /// </summary>
    public class TavernAiPluginManifestTests
    {
        private static string PluginDirectory()
        {
            // 从测试输出目录向上找仓库根（plugins/TavernAI 所在层），最多 8 层
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            for (var i = 0; i < 8 && dir != null; i++, dir = dir.Parent)
            {
                var candidate = Path.Combine(dir.FullName, "plugins", "TavernAI");
                if (File.Exists(Path.Combine(candidate, "plugin.json"))) return candidate;
            }
            throw new InvalidOperationException("未找到 plugins/TavernAI（从测试目录向上 8 层内）");
        }

        private static (PluginConfig Config, JObject Raw, string Dir) Load()
        {
            var dir = PluginDirectory();
            var raw = JObject.Parse(File.ReadAllText(Path.Combine(dir, "plugin.json")));
            var config = JsonConvert.DeserializeObject<PluginConfig>(File.ReadAllText(Path.Combine(dir, "plugin.json")))!;
            return (config, raw, dir);
        }

        [Fact]
        public void manifest_基本身份字段齐全()
        {
            var (config, raw, _) = Load();
            Assert.Equal("tavern-ai-game", config.Id);
            Assert.Equal("html", config.Mode);
            Assert.Equal(1, config.ApiVersion);
            Assert.False(string.IsNullOrWhiteSpace(config.Name));
            Assert.False(string.IsNullOrWhiteSpace(config.Version));
        }

        [Fact]
        public void manifest_声明ai权限_否则宿主桥默认拒绝()
        {
            var (config, _, _) = Load();
            Assert.True(HtmlPluginAiBridge.HasPermission(config),
                "plugin.json permissions 必须含 \"ai\"，否则 aiChat 一律 permissionDenied");
        }

        [Fact]
        public void manifest_引用的页面文件真实存在()
        {
            var (config, _, dir) = Load();
            Assert.False(string.IsNullOrWhiteSpace(config.ModuleHtml));
            Assert.True(File.Exists(Path.Combine(dir, config.ModuleHtml!)), $"{config.ModuleHtml} 不存在");
            Assert.False(string.IsNullOrWhiteSpace(config.SettingsHtml));
            Assert.True(File.Exists(Path.Combine(dir, config.SettingsHtml!)), $"{config.SettingsHtml} 不存在");
            Assert.True(File.Exists(Path.Combine(dir, "assets", "icon.svg")), "assets/icon.svg 不存在");
        }

        [Fact]
        public void manifest_图标若为路径则文件必须存在_推荐SVG()
        {
            var (_, raw, dir) = Load();
            var icon = raw.Value<string?>("icon");
            if (string.IsNullOrWhiteSpace(icon)) return; // 省略 = 宿主渲染内置矢量拼图，合法（#200）
            Assert.True(File.Exists(Path.Combine(dir, icon.Replace('/', Path.DirectorySeparatorChar))),
                $"icon=\"{icon}\" 指向的文件不存在；icon 推荐包内 SVG 相对路径（#200），emoji 文本徽标仅存量允许");
        }

        [Fact]
        public void 模块页_走宿主桥apiChat_不出现直连外部API()
        {
            // CSP connect-src 'self' 会阻断外链请求；AI 必须经 window.sideDesk 桥代理
            var (_, _, dir) = Load();
            var module = File.ReadAllText(Path.Combine(dir, "module.html"));
            Assert.Contains("sideDesk.call('aiChat'", module, StringComparison.Ordinal);
            Assert.DoesNotContain("api.deepseek.com", module, StringComparison.Ordinal);
            Assert.DoesNotContain("fetch(", module, StringComparison.Ordinal);
            Assert.DoesNotContain("XMLHttpRequest", module, StringComparison.Ordinal);
        }
    }
}
