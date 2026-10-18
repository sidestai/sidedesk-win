using System;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json;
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

    /// <summary>读单个模块目录的清单；缺失/坏 JSON/缺 id 返回 null。</summary>
    public static ModuleManifest? ReadManifest(string moduleDir)
    {
        var path = Path.Combine(moduleDir, "module.json");
        if (!File.Exists(path)) return null;
        try
        {
            var m = JsonConvert.DeserializeObject<ModuleManifest>(File.ReadAllText(path));
            if (m == null || string.IsNullOrWhiteSpace(m.Id)) return null;
            m.SourceDirectory = moduleDir;
            return m;
        }
        catch (Exception ex)
        {
            Framework.RuntimeLog.Warn("Modules", $"[catalog] 清单解析失败 {path}: {ex.Message}");
            return null;
        }
    }
}
