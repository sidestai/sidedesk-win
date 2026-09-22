using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Windows.Threading;

namespace SideDesk.Services;

/// <summary>
/// 场景预热（分级懒加载的 Tier 1 落地，#87 性能整改）：
///
/// 资源加载分三级，判断标准是"代价 × 命中率"：
/// - **Tier 0 启动必须**：不用就没有界面（设置、语言词典、窗口配置…）——`App.OnStartup` 同步加载。
///   启动实测 3.0-4.2s，这一级要克制：加东西直接拖慢每次启动
/// - **Tier 1 场景预热**：进入某场景几乎必用、且首次代价高（几百毫秒~秒级）——**本类负责**：
///   场景出现时在空闲优先级预热，把成本挪到用户还在看别处的时候
/// - **Tier 2 按需**：可能永不用，或体积巨大（mermaid 8.4MB、语音模型 240MB）——真用到才加载，**永不预热**
///
/// 反例（不该预热的）：语音模型（不录音的用户白付 240MB）、mermaid（九成便签没有流程图）、
/// 任何 WebView2 页面（用户可能根本不打开那个窗口）。
/// 正例：便签预览宿主（模型初始化实测 629-1046ms，而看过便签列表就很可能点开一条）。
///
/// 用法：功能侧在场景可见处 <see cref="TriggerScene"/>；预热动作自身必须幂等、可失败（失败只记日志，
/// 不抛给调用方——预热失败只是回到"首次使用时再付成本"，不该影响功能）。
/// </summary>
public static class UiWarmup
{
    private static readonly Dictionary<string, Func<Task>> Scenes = new(StringComparer.Ordinal);
    private static readonly HashSet<string> Started = new(StringComparer.Ordinal);
    private static readonly object Lock = new();

    /// <summary>已登记的预热场景（键 → 最近一次预热耗时 ms；未执行为 -1）。供排障与单测观察。</summary>
    public static IReadOnlyDictionary<string, long> LastCost
    {
        get { lock (Lock) { return new Dictionary<string, long>(_cost, StringComparer.Ordinal); } }
    }

    private static readonly Dictionary<string, long> _cost = new(StringComparer.Ordinal);

    /// <summary>
    /// 登记一个场景预热动作（同一键重复登记以最后一次为准）。
    /// 登记与触发分离：登记方知道"怎么预热"，触发方只需要知道"到这个场景了"。
    /// </summary>
    public static void RegisterScene(string key, Func<Task> warm)
    {
        lock (Lock)
        {
            Scenes[key] = warm;
            if (!_cost.ContainsKey(key)) _cost[key] = -1;
        }
    }

    /// <summary>幂等闸门：未登记 → false；首次触发 → true；重复触发 → false。抽出来便于单测。</summary>
    internal static bool TryBegin(string key)
    {
        lock (Lock)
        {
            if (!Scenes.ContainsKey(key)) return false;   // 没人登记（该场景的功能未启用）→ 静默跳过
            return Started.Add(key);                      // 已预热/正在预热 → false
        }
    }

    /// <summary>
    /// 触发场景预热：**幂等**（同一键只真正执行一次）、**非阻塞**（排到 Background 优先级，
    /// 不抢首帧与用户操作）、**不抛异常**（失败只记日志）。
    /// </summary>
    public static void TriggerScene(string key, Dispatcher? dispatcher = null)
    {
        if (!TryBegin(key)) return;   // 未登记 / 已预热过 → 直接返回（幂等闸门，单测覆盖）

        var d = dispatcher ?? System.Windows.Application.Current?.Dispatcher;
        if (d == null) return;

        d.BeginInvoke(DispatcherPriority.Background, new Action(async () =>
        {
            try
            {
                var sw = System.Diagnostics.Stopwatch.StartNew();
                await Scenes[key]();
                sw.Stop();
                lock (Lock) { _cost[key] = sw.ElapsedMilliseconds; }
                Framework.RuntimeLog.Info("Warmup", $"场景预热 {key} 完成，耗时 {sw.ElapsedMilliseconds}ms");
            }
            catch (Exception ex)
            {
                // 预热失败不影响功能：真正用到时会按老路再付一次成本
                Framework.RuntimeLog.Warn("Warmup", $"场景预热 {key} 失败（不影响功能，首次使用时将重付成本）: {ex.Message}");
            }
        }));
    }
}
