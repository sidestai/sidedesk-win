using System;
using System.IO;
using SideDesk.Models;
using SideDesk.Services.Plugins;

namespace SideDesk.Services.Modules;

/// <summary>
/// 第三方模块的本地 **zip 导入 / 卸载**（#657 批 1）。落点与身份约定：
/// <c>%LocalAppData%\SideDesk\modules\&lt;id&gt;\</c>，包根含 <c>module.json</c> + entry 产物。
///
/// <para><b>判据不另写一份</b>：安全解压（zip slip / zip bomb）与「取最浅清单」复用
/// <see cref="PluginInstallPipeline"/> 的同一份实现——两处各写一份必然漂移（ADR-0019 §5）。</para>
///
/// <para><b>授权不在这里做</b>：导入只落盘与校验形态；能力授权是安装期授权 UI 的事
/// （ADR-0019 §2 第一时刻），第三方模块缺省 <c>undecided</c> = 运行时恒拒（fail-closed）。</para>
/// </summary>
public sealed class ModuleInstallService
{
    /// <summary>导入结果（<c>Ok=false</c> 时 <see cref="ErrorKey"/> 为 i18n 键，<see cref="Detail"/> 为可选附加信息）。</summary>
    public readonly record struct ImportResult(bool Ok, ModuleManifest? Manifest, string ErrorKey, string? Detail = null);

    /// <summary>模块包的清单文件名（zip 内定位与安装后定位共用，不各写一份）。</summary>
    public const string ManifestFileName = "module.json";

    /// <summary>
    /// 从本地 zip 导入模块。**幂等覆盖**：同 id 已装则整目录替换（版本降级由调用方按
    /// <see cref="ModuleManifest.Version"/> 决定是否拦）。
    /// </summary>
    public ImportResult Import(string zipPath)
    {
        if (!File.Exists(zipPath)) return new(false, null, "modules.import.noFile", zipPath);

        var text = PluginInstallPipeline.PeekManifestText(zipPath, ManifestFileName);
        if (text == null) return new(false, null, "modules.import.noManifest");

        ModuleManifest? manifest;
        try { manifest = Newtonsoft.Json.JsonConvert.DeserializeObject<ModuleManifest>(text); }
        catch (Exception ex)
        {
            Framework.RuntimeLog.Warn("Modules", $"[install] 清单解析失败：{ex.Message}");
            return new(false, null, "modules.import.badManifest", ex.Message);
        }

        if (manifest == null || string.IsNullOrWhiteSpace(manifest.Id))
            return new(false, null, "modules.import.badManifest");
        if (string.IsNullOrWhiteSpace(manifest.Entry))
            return new(false, null, "modules.import.noEntry");

        var dirName = PluginInstallPipeline.SanitizeDirName(manifest.Id);
        if (string.IsNullOrEmpty(dirName)) return new(false, null, "modules.import.badId", manifest.Id);

        var tmp = Path.Combine(Path.GetTempPath(), "sidesk-module-" + Guid.NewGuid().ToString("N"));
        try
        {
            PluginInstallPipeline.SafeExtractZip(zipPath, tmp, "模块包");
            var root = FindModuleRoot(tmp);
            if (root == null) return new(false, null, "modules.import.noManifest");

            // 形态校验**做完再落盘**：失败的导入不得在模块目录留下半个模块
            // （否则清单页会多出一个"装不上的幽灵"——#657 非破坏性验收抓到过）
            if (!File.Exists(Path.Combine(root, manifest.Entry)))
                return new(false, null, "modules.import.entryMissing", manifest.Entry);

            Directory.CreateDirectory(ModuleCatalog.ModulesDir);
            var dest = Path.Combine(ModuleCatalog.ModulesDir, dirName);
            if (Directory.Exists(dest))
            {
                // 覆盖安装（同 id 重装/升级）：旧目录连同**旧授权记账**一起作废——
                // 授权是给某一份代码的，换了代码就得重新授权；否则升级即静默继承旧授权
                Directory.Delete(dest, true);
                ModuleAuthorizationStore.Remove(manifest.Id);
            }
            PluginInstallPipeline.MoveDirectory(root, dest);

            var installed = ModuleCatalog.ReadManifest(dest);
            if (installed == null) return new(false, null, "modules.import.badManifest");

            Framework.RuntimeLog.Info("Modules",
                $"[install] 模块已装：{installed.Id} {installed.Version} → {dest}");
            return new(true, installed, "");
        }
        catch (Exception ex)
        {
            Framework.RuntimeLog.Warn("Modules", $"[install] 导入失败：{ex.Message}");
            return new(false, null, "modules.import.failed", ex.Message);
        }
        finally
        {
            try { if (Directory.Exists(tmp)) Directory.Delete(tmp, true); }
            catch (Exception ex) { Framework.RuntimeLog.Debug("Modules", $"[install] 临时目录清理失败：{ex.Message}"); }
        }
    }

    /// <summary>卸载：删模块目录 + 抹除其授权记账（授权不跟着残留，否则重装即继承）。</summary>
    public bool Uninstall(string moduleId)
    {
        var dirName = PluginInstallPipeline.SanitizeDirName(moduleId);
        if (string.IsNullOrEmpty(dirName)) return false;
        var dir = Path.Combine(ModuleCatalog.ModulesDir, dirName);
        if (!Directory.Exists(dir)) return false;
        try
        {
            Directory.Delete(dir, true);
            ModuleAuthorizationStore.Remove(moduleId);
            Framework.RuntimeLog.Info("Modules", $"[install] 模块已卸：{moduleId}（含授权记账）");
            return true;
        }
        catch (Exception ex)
        {
            Framework.RuntimeLog.Warn("Modules", $"[install] 卸载失败 {moduleId}: {ex.Message}");
            return false;
        }
    }

    /// <summary>定位解压目录中的模块根（含 module.json 的目录），兼容带一层根文件夹的 zip。</summary>
    private static string? FindModuleRoot(string dir)
    {
        if (File.Exists(Path.Combine(dir, ManifestFileName))) return dir;
        foreach (var sub in Directory.GetDirectories(dir))
            if (File.Exists(Path.Combine(sub, ManifestFileName))) return sub;
        return null;
    }
}
