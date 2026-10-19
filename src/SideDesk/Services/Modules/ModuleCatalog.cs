using System;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SideDesk.Models;

namespace SideDesk.Services.Modules;

/// <summary>
/// 已装**第三方模块**的目录视图（<c>%LocalAppData%\SideDesk\modules\&lt;id&gt;\module.json</c>）。
///
/// <para>第三方模块不进仓库，能力/接管声明够不着契约生成常量——身份全在清单里，故安装期与握手期
/// 必须用**同一份判据**复检（ADR-0019 §5「静态查仓库里的、运行时查装进来的」）。</para>
///
/// <para><b>与随包模块的分工</b>：随包模块（pomodoro）的清单由静态门禁查（check-module-manifest），
/// 本类只管装进来的——两者判据同源，落点不同。</para>
///
/// <para><b>兼容老清单</b>（#767 三步走第 1 步）：目录内缺失 <c>module.json</c> 时回落 <c>plugin.json</c>；
/// 读到老清单时按 <c>mode</c>/<c>entry</c> 后缀推断 <see cref="ModuleKind"/>，并把 <c>permissions</c>
/// 数组映射到 <see cref="ModuleManifest.Capabilities"/>（若后者为空）。显式字段永远优先——只在缺失时兜底。</para>
/// </summary>
public sealed class ModuleCatalog
{
    /// <summary>测试缝隙（ADR-0003 模式：属性形态——ref 程序集剥字段）。</summary>
    internal static string? DirOverride;

    /// <summary>模块安装根目录。</summary>
    public static string ModulesDir => DirOverride ?? Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "SideDesk", "modules");

    /// <summary>
    /// 扫描已装模块（按 id 排序）。坏清单**跳过并点名**——不能因为一个坏包让整份清单空掉，
    /// 也不能把它静默当成"没装"。
    /// </summary>
    public IReadOnlyList<ModuleManifest> Scan()
    {
        var list = new List<ModuleManifest>();
        if (!Directory.Exists(ModulesDir)) return list;
        foreach (var dir in Directory.GetDirectories(ModulesDir))
        {
            var m = ReadManifest(dir);
            if (m == null)
            {
                Framework.RuntimeLog.Warn("Modules", $"[catalog] 目录无有效清单（跳过）：{dir}");
                continue;
            }
            list.Add(m);
        }
        list.Sort((a, b) => string.CompareOrdinal(a.Id, b.Id));
        return list;
    }

    /// <summary>按 id 取单个已装模块（未装 = null）。</summary>
    public static ModuleManifest? Find(string? moduleId)
    {
        if (string.IsNullOrEmpty(moduleId)) return null;
        var dirName = Services.Plugins.PluginInstallPipeline.SanitizeDirName(moduleId);
        if (string.IsNullOrEmpty(dirName)) return null;
        return ReadManifest(Path.Combine(ModulesDir, dirName));
    }

    /// <summary>
    /// 读单个模块目录的清单；缺失/坏 JSON/缺 id 返回 null。
    /// 双文件名扫描（#767）：<c>module.json</c> 优先，缺失时回落 <c>plugin.json</c>。
    /// </summary>
    public static ModuleManifest? ReadManifest(string moduleDir)
    {
        var path = Path.Combine(moduleDir, "module.json");
        var isLegacy = false;
        if (!File.Exists(path))
        {
            path = Path.Combine(moduleDir, "plugin.json");
            isLegacy = true;
        }
        if (!File.Exists(path)) return null;
        try
        {
            var text = File.ReadAllText(path);
            var m = JsonConvert.DeserializeObject<ModuleManifest>(text);
            if (m == null || string.IsNullOrWhiteSpace(m.Id)) return null;
            m.SourceDirectory = moduleDir;
            if (isLegacy) ApplyLegacyCompat(m, text);
            return m;
        }
        catch (Exception ex)
        {
            Framework.RuntimeLog.Warn("Modules", $"[catalog] 清单解析失败 {path}: {ex.Message}");
            return null;
        }
    }

    /// <summary>
    /// 老 <c>plugin.json</c> 字段兼容映射（#767 第 1 步，宿主先兼容、作者后迁移）：
    /// <list type="bullet">
    /// <item><c>kind</c> 缺失时按 <c>mode</c>/<c>entry</c> 后缀推断（<see cref="ModuleKinds.Infer"/>）</item>
    /// <item><c>capabilities</c> 为空且老清单里有 <c>permissions</c> 数组时，逐项搬过来</item>
    /// </list>
    /// 兼容失败只记 Debug 日志不阻断加载——坏老清单该走"跳过并点名"的主路径，不该在这里二次抛异常。
    /// </summary>
    private static void ApplyLegacyCompat(ModuleManifest m, string rawJson)
    {
        try
        {
            var jo = JObject.Parse(rawJson);
            if (string.IsNullOrEmpty(m.KindRaw))
            {
                var mode = jo["mode"]?.ToString();
                var inferred = ModuleKinds.Infer(mode, m.Entry);
                m.KindRaw = ModuleKinds.ToToken(inferred);
            }
            if (m.Capabilities.Count == 0 && jo["permissions"] is JArray perms)
            {
                foreach (var p in perms)
                {
                    var s = p?.ToString();
                    if (!string.IsNullOrWhiteSpace(s)) m.Capabilities.Add(s!);
                }
            }
        }
        catch (Exception ex)
        {
            Framework.RuntimeLog.Debug("Modules", $"[catalog] plugin.json 兼容映射失败（不阻断加载）：{ex.Message}");
        }
    }
}
