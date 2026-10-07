using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SideDesk.Services.Plugins;
using Xunit;

namespace SideDesk.Tests;

/// <summary>
/// 插件清单通用守卫（#197）：遍历仓库 plugins/*/plugin.json <b>全量受检</b>，新增插件自动纳入、无需改测试。
/// 语义依据 #200 定调（PluginConfig.Icon 注释 + docs/html-plugin-spec.md）：
/// - icon 推荐包内 .svg 相对路径（宿主矢量渲染随主题填色）；存量 emoji 允许但不新增（红线 #10）；
///   空值/缺失时宿主渲染内置矢量拼图；
/// - permissions 当前唯一有效 token 是 "ai"（HtmlPluginAiBridge），拼写错误直接拦；
/// - apiVersion 只有 1（宿主对未知版本拒绝加载）；
/// - html 模式的 moduleHtml/settingsHtml 指到的文件必须真实存在（加载时校验会拒缺文件包）。
/// </summary>
public class PluginManifestTests
{
    /// <summary>存量 emoji 文本徽标白名单（2026-10 定格，不新增）：新插件图标一律走包内 SVG 路径</summary>
    private static readonly string[] LegacyEmojiIcons = { "⏰", "👋", "🌐", "🧹" };

    /// <summary>宿主当前支持的权限 token（与 HtmlPluginAiBridge.HasPermission 同源，扩权时同步）</summary>
    private static readonly string[] KnownPermissions = { "ai", "commands" };

    private const int SupportedApiVersion = 1;

    private static string PluginsRoot()
    {
        // 以 SideDesk.slnx 为锚定位仓库根（与 DshSidecarTests.ExePath 同法，避免 climbing 撞上 bin 内同名目录）
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        for (var i = 0; i < 8 && dir != null; i++, dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "SideDesk.slnx")))
            {
                var root = Path.Combine(dir.FullName, "plugins");
                Assert.True(Directory.Exists(root), "仓库根 plugins/ 不存在");
                return root;
            }
        }
        throw new InvalidOperationException("未找到仓库根（SideDesk.slnx，从测试目录向上 8 层内）");
    }

    private static List<(string Dir, PluginConfig Config)> LoadAll()
    {
        var root = PluginsRoot();
        var list = new List<(string, PluginConfig)>();
        foreach (var sub in Directory.GetDirectories(root).OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
        {
            var manifest = Path.Combine(sub, "plugin.json");
            if (!File.Exists(manifest)) continue;   // 无清单的目录（缓存/产物）跳过
            var text = File.ReadAllText(manifest);
            list.Add((sub, JsonConvert.DeserializeObject<PluginConfig>(text)!));
        }
        Assert.True(list.Count > 0, "plugins/ 下没有任何 plugin.json——守卫空转（仓库布局变了？）");
        return list;
    }

    [Fact]
    public void manifest_身份字段齐全且id全库唯一()
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (dir, cfg) in LoadAll())
        {
            var name = Path.GetFileName(dir);
            Assert.False(string.IsNullOrWhiteSpace(cfg.Id), $"{name}: id 缺失");
            Assert.True(seen.Add(cfg.Id), $"{name}: id '{cfg.Id}' 与其他插件重复（id 是加载/授权命名空间，ADR-0019）");
            Assert.False(string.IsNullOrWhiteSpace(cfg.Name), $"{name}: name 缺失");
            Assert.False(string.IsNullOrWhiteSpace(cfg.Version), $"{name}: version 缺失");
        }
    }

    [Fact]
    public void manifest_模式与apiVersion合法()
    {
        foreach (var (dir, cfg) in LoadAll())
        {
            var name = Path.GetFileName(dir);
            Assert.True(cfg.Mode is "native" or "html", $"{name}: mode='{cfg.Mode}' 非法（只支持 native/html）");
            Assert.Equal(SupportedApiVersion, cfg.ApiVersion);
            if (cfg.Mode == "native")
            {
                Assert.False(string.IsNullOrWhiteSpace(cfg.Entry), $"{name}: native 模式缺 entry");
                Assert.False(string.IsNullOrWhiteSpace(cfg.PluginClass), $"{name}: native 模式缺 pluginClass");
            }
            else
            {
                Assert.False(string.IsNullOrWhiteSpace(cfg.ModuleHtml), $"{name}: html 模式缺 moduleHtml");
            }
        }
    }

    [Fact]
    public void manifest_html模式引用的页面文件真实存在()
    {
        foreach (var (dir, cfg) in LoadAll())
        {
            if (cfg.Mode != "html") continue;
            var name = Path.GetFileName(dir);
            Assert.True(File.Exists(Path.Combine(dir, cfg.ModuleHtml!)), $"{name}: moduleHtml '{cfg.ModuleHtml}' 不存在");
            if (!string.IsNullOrWhiteSpace(cfg.SettingsHtml))
                Assert.True(File.Exists(Path.Combine(dir, cfg.SettingsHtml)), $"{name}: settingsHtml '{cfg.SettingsHtml}' 不存在");
        }
    }

    [Fact]
    public void manifest_图标_SVG路径必须存在_emoji仅存量白名单()
    {
        foreach (var (dir, cfg) in LoadAll())
        {
            var name = Path.GetFileName(dir);
            var icon = cfg.Icon?.Trim() ?? "";
            if (icon == "") continue;   // 空 = 宿主渲染内置矢量拼图，合法

            if (icon.Contains('/') || icon.Contains('.') || icon.Contains('\\'))
            {
                // 路径形态：必须真实存在（#200：宿主矢量渲染）
                Assert.True(File.Exists(Path.Combine(dir, icon.Replace('/', Path.DirectorySeparatorChar))),
                    $"{name}: icon=\"{icon}\" 指向的文件不存在");
            }
            else
            {
                // 文本徽标形态：仅存量 emoji 白名单放行，不新增（红线 #10 / #200 定调）
                Assert.True(LegacyEmojiIcons.Contains(icon),
                    $"新插件 {name} 的 icon=\"{icon}\" 是新 emoji——红线 #10 禁止；请改用包内 SVG 相对路径");
            }
        }
    }

    [Fact]
    public void manifest_权限全部为宿主已知token()
    {
        foreach (var (dir, cfg) in LoadAll())
        {
            var name = Path.GetFileName(dir);
            foreach (var p in cfg.Permissions)
                Assert.True(KnownPermissions.Contains(p),
                    $"{name}: permissions 含未知 token \"{p}\"——宿主只认 [{string.Join(", ", KnownPermissions)}]，拼写错误会让授权永远拒绝");
        }
    }
}
