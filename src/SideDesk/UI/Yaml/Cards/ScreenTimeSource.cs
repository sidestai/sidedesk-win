using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using SideDesk.Models;
using SideDesk.UI.Yaml.Nodes;
using SideDesk.Services;

namespace SideDesk.UI.Yaml.Cards;

/// <summary>一行数据的字段视图基类（按字段名取值的标量字典）。</summary>
public class FieldsSource : IUiDataSource
{
    private readonly Dictionary<string, object?> _v;
    public FieldsSource(Dictionary<string, object?> v) => _v = v;
    public event Action? Changed { add { } remove { } }
    public bool TryGet(string path, out object? value) => _v.TryGetValue(path, out value);
}

/// <summary>
/// 屏幕时长卡片的数据源（四视图共用，构造时给定 view，与 DailyActivitySource 同构）：
/// 聚合/文案/比例/颜色语义全部在此算好 —— YAML 不做运算（ADR-0017 §1）。
///
/// <para>文本格式逐字搬自旧实现（时长 FormatDuration 随 compact 省秒；紧凑模式是宿主的
/// SizeChanged 面板状态，构造时传入）。分类颜色是**语义名**（constant 段，随包常量）——
/// 与 WindowUsagePanel 的同名表保持一致是既有约定，那边的副本属存量重复，未在本轮扩大。</para>
/// </summary>
public sealed class ScreenTimeSource : IUiDataSource
{
    /// <summary>分类 → 颜色语义名（与旧 ScreenTimeCategoryColors 表逐项对应）</summary>
    internal static readonly Dictionary<string, string> CategorySemantic = new()
    {
        ["教育"] = "cat.education",
        ["学习"] = "cat.study",
        ["工作"] = "cat.work",
        ["娱乐"] = "cat.fun",
        ["生活"] = "cat.life",
        ["交友"] = "cat.social",
        ["未分类"] = "cat.uncategorized",
    };

    internal static string CategoryColor(string cat) =>
        CategorySemantic.TryGetValue(cat, out var s) ? s : "cat.uncategorized";

    private readonly string _view;
    private readonly bool _compact;

    // ===== 测试/验收缝隙（ADR-0003 模式）：WindowUsageStats 读真实采集数据，
    // 无注入则 harness/测试看不到任何行（空态）。覆盖点只在这三个读点。 =====
    // ⚠️ 必须是**属性**而不是字段：ref 程序集（obj/**/refint，IVT 消费者编译时引用的正是它）
    // 会剥离字段、保留属性签名 —— 写成字段时 harness 编译报 CS0117「成员不存在」，
    // 全清重建也无济于事（这不是缓存问题，是 ref assembly 的取舍规则）。
    internal static Func<IReadOnlyList<AppRow>>? AppsOverride { get; set; }
    internal static Func<IReadOnlyList<RecentRow>>? RecentOverride { get; set; }

    /// <summary>与 WindowUsageStats 的返回形状对齐的最小投影（避免测试构造其完整类型）</summary>
    internal sealed record AppRow(string ProcessName, TimeSpan TotalDuration);
    internal sealed record RecentRow(DateTime Timestamp, TimeSpan Duration, string ProcessName, string Title, string Url);

    private static IReadOnlyList<AppRow> Apps() =>
        AppsOverride?.Invoke()
        ?? WindowUsageStats.GetAppUsageSummary()
            .Select(a => new AppRow(a.ProcessName, a.TotalDuration)).ToList();

    private static IReadOnlyList<RecentRow> Recent() =>
        RecentOverride?.Invoke()
        ?? WindowUsageStats.GetRecentRecords(20)
            .Select(r => new RecentRow(r.Timestamp, r.Duration, r.ProcessName, r.Title ?? "", r.Url ?? "")).ToList();

    public ScreenTimeSource(string view, bool compact)
    {
        _view = view;
        _compact = compact;
    }

    /// <summary>数据变化由宿主的全量重建（RenderPanels）驱动，本源不做增量通知</summary>
    public event Action? Changed { add { } remove { } }

    public bool TryGet(string path, out object? value)
    {
        switch (path)
        {
            case "st.empty": value = BoolStr(RowsCount() == 0); return true;
            case "st.hasRows": value = BoolStr(RowsCount() > 0); return true;
            case "st.slices":
                value = Aggregate().OrderByDescending(x => x.Value)
                    .Select(kv => new PieSliceData(kv.Value, ColorOf(CategoryColor(kv.Key))))
                    .ToList();
                return true;
            default:
                value = null;
                return false;
        }
    }

    public bool TryGetItems(string path, out IReadOnlyList<IUiDataSource> items)
    {
        items = (path, _view) switch
        {
            ("st.apps", "List") => AppRows(),
            ("st.legend", "Pie") => LegendRows(),
            ("st.cats", "Category") => CategoryRows(),
            ("st.recent", "Window") => RecentRows(),
            _ => (IReadOnlyList<IUiDataSource>)Array.Empty<IUiDataSource>()
        };
        return items.Count > 0;
    }

    private int RowsCount() => _view switch
    {
        "List" => Apps().Count,
        "Pie" or "Category" => Aggregate().Count,
        "Window" => Recent().Count,
        _ => 0
    };

    // ---------- List：按应用排行 ----------

    private List<IUiDataSource> AppRows()
    {
        var summary = Apps();
        if (summary.Count == 0) return new List<IUiDataSource>();
        double max = summary.Max(x => x.TotalDuration.TotalSeconds);
        var rows = new List<IUiDataSource>();
        foreach (var app in summary.Take(15))
        {
            double sec = app.TotalDuration.TotalSeconds;
            rows.Add(new FieldsSource(new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["name"] = app.ProcessName,
                ["duration"] = WindowUsageStats.FormatDuration(app.TotalDuration, !_compact),
                ["ratio"] = (max > 0 ? sec / max * 100 : 0).ToString("0.#", CultureInfo.InvariantCulture),
            }));
        }
        return rows;
    }

    // ---------- Pie：聚合 + 图例 ----------

    private Dictionary<string, double> Aggregate()
    {
        var result = new Dictionary<string, double>(StringComparer.Ordinal);
        var summary = Apps();
        double uncategorized = 0;
        foreach (var app in summary)
        {
            double sec = app.TotalDuration.TotalSeconds;
            string cat = ProgramCategoryManager.GetCategory(app.ProcessName);
            if (cat == "忽略") continue;
            if (string.IsNullOrEmpty(cat)) { uncategorized += sec; continue; }
            result[cat] = (result.TryGetValue(cat, out var v) ? v : 0) + sec;
        }
        if (uncategorized > 0) result["未分类"] = uncategorized;
        return result;
    }

    private List<IUiDataSource> LegendRows()
    {
        var agg = Aggregate();
        double total = agg.Values.Sum();
        var rows = new List<IUiDataSource>();
        foreach (var kv in agg.OrderByDescending(x => x.Value))
        {
            double ratio = total > 0 ? kv.Value / total : 0;
            rows.Add(new FieldsSource(new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["text"] = $"{ProgramCategoryManager.GetDisplayName(kv.Key)}  {ratio:P0}  " +
                           WindowUsageStats.FormatDuration(TimeSpan.FromSeconds(kv.Value), !_compact),
                ["color"] = CategoryColor(kv.Key),
            }));
        }
        return rows;
    }

    // ---------- Category：按分类聚合 ----------

    private List<IUiDataSource> CategoryRows()
    {
        var agg = Aggregate();
        double total = agg.Values.Sum();
        var rows = new List<IUiDataSource>();
        foreach (var kv in agg.OrderByDescending(x => x.Value))
        {
            double ratio = total > 0 ? kv.Value / total : 0;
            rows.Add(new FieldsSource(new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["name"] = $"{ProgramCategoryManager.GetDisplayName(kv.Key)}  {ratio:P0}",
                ["duration"] = WindowUsageStats.FormatDuration(TimeSpan.FromSeconds(kv.Value), !_compact),
                ["ratio"] = (ratio * 100).ToString("0.#", CultureInfo.InvariantCulture),
                ["color"] = CategoryColor(kv.Key),
            }));
        }
        return rows;
    }

    // ---------- Window：最近窗口记录 ----------

    private List<IUiDataSource> RecentRows()
    {
        var rows = new List<IUiDataSource>();
        foreach (var rec in Recent())
        {
            string sub = !string.IsNullOrEmpty(rec.Url) ? rec.Url : rec.Title ?? "";
            rows.Add(new FieldsSource(new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["time"] = rec.Timestamp.ToString("HH:mm"),
                ["duration"] = WindowUsageStats.FormatDuration(rec.Duration, !_compact),
                ["name"] = rec.ProcessName,
                ["sub"] = sub,
                ["hasSub"] = BoolStr(!string.IsNullOrEmpty(sub)),
            }));
        }
        return rows;
    }

    private static string BoolStr(bool b) => b ? "true" : "false";

    private static System.Windows.Media.Color ColorOf(string semantic)
    {
        var key = UiCardHost.Registries.ResourceKey("brush", semantic);
        return key != null && System.Windows.Application.Current?.TryFindResource(key) is System.Windows.Media.SolidColorBrush b
            ? b.Color
            : System.Windows.Media.Brushes.Gray.Color;   // 未分类兜底，与旧实现的 (130,130,130) 同值（具名色）
    }
}
