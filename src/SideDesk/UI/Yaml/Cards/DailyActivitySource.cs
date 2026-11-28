using System;
using System.Collections.Generic;
using System.Globalization;
using SideDesk.Framework;
using SideDesk.Services;

namespace SideDesk.UI.Yaml.Cards;

/// <summary>
/// 每日活跃卡片的数据源：把"取数 / 分档 / 格式化 / 文案"从 <c>NativeModePanel</c> 搬进来。
///
/// <para><b>为什么这些都归数据源而不归 YAML</b>：ADR-0017 §1 —— YAML 只描述长什么样，
/// **计算归后端**。所以"这一天的活跃度该用哪个颜色语义名""时长该显示成 1h20m 还是 80"
/// 都是这里算好了给 YAML 的（<c>color: "{day.cellColor}"</c>）。</para>
///
/// <para><b>三个视图共用一个数据源</b>，靠构造时的 <c>view</c> 分派 —— 视图分支是**字符串比较**，
/// YAML 表达不了，所以宿主按 <c>DailyActivityView</c> 选一份声明加载。</para>
///
/// <para>⚠️ 与旧实现的两处**已知差异**（有意，不是漏了）：
/// ① 字号走 token 表，而旧实现用 <c>AppSettings.FS(designSize)</c> —— 后者随"卡片字体大小"设置变，
/// 前者随主题/系统文本缩放/尺寸档位变。月度星期表头旧的是 <c>FS(9)</c>，而字号阶梯最小是 10，
/// 所以那一处**会差 1pt**；② 月度格子在旧实现里按容器宽度动态取 <c>w/7-4</c>（上限 26），
/// 这里固定 26 —— **卡片宽 ≥210px 时两者等价**（侧栏典型 240~260），窄于 210px 才会不同。</para>
/// </summary>
public sealed class DailyActivitySource : IUiDataSource
{
    private readonly string? _corpId;
    private readonly string _type;
    private readonly string _view;
    private readonly DateTime _today = DateTime.Today;
    private readonly string[] _weekNames;

    public DailyActivitySource(string? corpId, string type, string view)
    {
        _corpId = corpId;
        _type = type;
        _view = view;
        _weekNames = Lang.T("common.weekNamesCsv").Split(',');
    }

    /// <summary>集合变化由宿主的重绘驱动（<c>RenderPanels</c>），本数据源不做增量通知</summary>
    public event Action? Changed { add { } remove { } }

    public bool TryGet(string path, out object? value)
    {
        value = _view switch
        {
            "Today" => TodayValue(path),
            "Week" => WeekValue(path),
            _ => MonthValue(path)
        };
        return value != null;
    }

    private object? TodayValue(string path)
    {
        double minutes = Value(_today) ?? 0;
        int level = Level(minutes);
        return path switch
        {
            "d.title" => Lang.TF("nativePanel.sym8cc3", _today, _weekNames[(int)_today.DayOfWeek]),
            "d.cellText" => minutes > 0 ? Format(minutes) : "—",
            "d.cellColor" => LevelToken(level),
            // 有活跃度时用常量白字（格子底色是常量），否则用主题的弱化文字色
            "d.cellFg" => level > 0 ? "text.onDark" : "text.muted",
            "d.cellTip" => minutes > 0
                ? Lang.TF("nativePanel.active", _today, Format(minutes))
                : Lang.TF("nativePanel.noActivityRecords", _today),
            "d.summary" => minutes > 0
                ? Lang.TF("nativePanel.activeToday", Format(minutes))
                : Lang.T("nativePanel.noActivityRecordsToday"),
            _ => null
        };
    }

    private object? WeekValue(string path)
    {
        var start = _today.AddDays(-2);
        var end = _today.AddDays(2);
        return path switch
        {
            "d.title" => Lang.TF("nativePanel.sym8b43", start, end),
            _ => null
        };
    }

    private object? MonthValue(string path)
        // i18n 契约（2026-09-29 修）：词典的 {0:MMMM yyyy} 期望 **DateTime**；
        // 旧代码传 int 月份，.NET 对 int 不认 MMMM 就原样打印（九种语言的月标题曾显示 "MMMM 2026"）
        => path == "d.title"
            ? Lang.TF("nativePanel.sym69ad", new DateTime(_today.Year, _today.Month, 1))
            : null;

    public bool TryGetItems(string path, out IReadOnlyList<IUiDataSource> items)
    {
        items = path switch
        {
            "d.days" when _view == "Week" => WeekRows(),
            "d.cells" when _view == "Month" => MonthCells(),
            "d.weekHeader" when _view == "Month" => WeekHeader(),
            _ => (IReadOnlyList<IUiDataSource>)Array.Empty<IUiDataSource>()
        };
        return items.Count > 0;
    }

    // ---------- 本周：前后各两天，逐日一行 ----------

    private List<IUiDataSource> WeekRows()
    {
        var rows = new List<IUiDataSource>();
        for (var offset = -2; offset <= 2; offset++)
        {
            var date = _today.AddDays(offset);
            bool isToday = date == _today;
            bool isFuture = date > _today;
            double minutes = isFuture ? 0 : Value(date) ?? 0;
            int level = isFuture ? 0 : Level(minutes);

            rows.Add(new Fields(new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["label"] = isToday
                    ? Lang.TF("nativePanel.dateToday", date)
                    : string.Format(CultureInfo.InvariantCulture, "{0:M/d} {1}", date, _weekNames[(int)date.DayOfWeek]),
                ["labelColor"] = isToday ? "accent" : "text.muted",
                ["labelWeight"] = isToday ? "semibold" : "normal",
                ["cellColor"] = LevelToken(level),
                // 今天是空字符串 ⇒ 渲染器不设边框（ApplyTokenSlot 遇到空语义名直接返回）
                ["cellBorder"] = isToday ? "accent" : "",
                ["cellBorderWidth"] = isToday ? "1.5" : "0",
                ["cellOpacity"] = isFuture ? "0.4" : "1",
                ["value"] = isFuture ? "" : minutes > 0 ? Format(minutes) : Lang.T("window.noRecords"),
                ["valueOpacity"] = isFuture ? "0.4" : "1",
                ["tip"] = isFuture
                    ? Lang.TF("nativePanel.sym8c7c", date)
                    : minutes > 0
                        ? Lang.TF("nativePanel.active", date, Format(minutes))
                        : Lang.TF("nativePanel.noActivityRecords", date),
            }));
        }
        return rows;
    }

    // ---------- 本月：7 列的格子（含前导占位） ----------

    private List<IUiDataSource> WeekHeader()
    {
        var list = new List<IUiDataSource>();
        foreach (var wd in Lang.T("common.weekHeaderCharsCsv").Split(','))
            list.Add(new Fields(new Dictionary<string, object?>(StringComparer.Ordinal) { ["text"] = wd }));
        return list;
    }

    private List<IUiDataSource> MonthCells()
    {
        var first = new DateTime(_today.Year, _today.Month, 1);
        int daysInMonth = DateTime.DaysInMonth(_today.Year, _today.Month);
        int leading = ((int)first.DayOfWeek + 6) % 7;   // 周一起

        var cells = new List<IUiDataSource>();
        for (var i = 0; i < leading; i++) cells.Add(Spacer());
        for (var day = 1; day <= daysInMonth; day++)
        {
            var date = new DateTime(_today.Year, _today.Month, day);
            bool isFuture = date > _today;
            bool isToday = date == _today;
            double minutes = isFuture ? 0 : Value(date) ?? 0;

            cells.Add(new Fields(new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                // 空格子：color 为空 ⇒ 渲染器不设底色 ⇒ 与旧实现的"无尺寸无底色 Border"等价
                ["color"] = isFuture ? LevelToken(0) : LevelToken(Level(minutes)),
                ["opacity"] = isFuture ? "0.4" : "1",
                ["border"] = isToday ? "accent" : "",
                ["borderWidth"] = isToday ? "1.5" : "0",
                ["tip"] = isFuture
                    ? Lang.TF("nativePanel.sym8c7c", date)
                    : minutes > 0
                        ? Lang.TF("nativePanel.active", date, Format(minutes))
                        : Lang.TF("nativePanel.noActivityRecords", date),
            }));
        }
        return cells;
    }

    private static IUiDataSource Spacer() => new Fields(new Dictionary<string, object?>(StringComparer.Ordinal)
    {
        ["color"] = "",
        ["opacity"] = "1",
        ["border"] = "",
        ["borderWidth"] = "0",
        ["tip"] = "",
    });

    // ---------- 取数与格式化（原样搬自 NativeModePanel） ----------
    //
    // ⚠️ 这几个是 **internal static**，不是私有的：日历卡片的"近 7 天活跃小点"走的正是同一条
    // 数据管线（`NativeModePanel` 里那句注释写得很清楚）。**搬迁时差点把它们当成 DailyActivity 私有** ——
    // 删掉之后日历立刻编译不过。逻辑只留这一份，日历那边调这里；日历卡片迁过来之后那些调用自然消失。

    internal static int Level(double minutes)
    {
        if (minutes <= 0) return 0;
        if (minutes < 30) return 1;
        if (minutes < 120) return 2;
        if (minutes < 240) return 3;
        return 4;
    }

    /// <summary>活跃等级 → **颜色语义名**。0 级用主题的 border（那一档要跟随主题），1~4 是常量色阶</summary>
    internal static string LevelToken(int level) => level switch
    {
        1 => "activity.level1",
        2 => "activity.level2",
        3 => "activity.level3",
        4 => "activity.level4",
        _ => "border"
    };

    /// <summary>等级 → 真画刷（给仍走命令式的日历小点用）。键取自 token 表，不是字面量</summary>
    internal static System.Windows.Media.Brush LevelBrush(int level)
    {
        var key = UiCardHost.Registries.ResourceKey("brush", LevelToken(level));
        // 变量键 —— 不是 FindResource("字面量")，所以不新增主题耦合计数
        var found = key == null ? null : System.Windows.Application.Current?.TryFindResource(key);
        return found as System.Windows.Media.Brush ?? System.Windows.Media.Brushes.Transparent;
    }

    /// <summary>取数统一入口：screen=本地屏幕使用分钟，其他类型=服务端独立数据（缓存未命中返回 null）</summary>
    internal static double? MinutesFor(string? corpId, string type, DateTime date) => type == "screen"
        ? SideDesk.Services.WindowUsageStats.GetActiveMinutesForDate(date)
        : Composition.AppContainer.Resolve<DailyActivityService>().TryGetCachedValue(corpId, type, date);

    internal static string Format(string type, double minutes) => type == "screen"
        ? SideDesk.Services.WindowUsageStats.FormatDuration(TimeSpan.FromMinutes(minutes), showSeconds: false)
        : minutes.ToString("0.##", CultureInfo.InvariantCulture);

    private double? Value(DateTime date) => MinutesFor(_corpId, _type, date);

    private string Format(double minutes) => Format(_type, minutes);

    /// <summary>一个"按字段名取值"的项（本周的一行、本月的一格、表头的一个字）</summary>
    private sealed class Fields : IUiDataSource
    {
        private readonly Dictionary<string, object?> _v;
        public Fields(Dictionary<string, object?> v) => _v = v;
        public event Action? Changed { add { } remove { } }
        public bool TryGet(string path, out object? value) => _v.TryGetValue(path, out value);
    }
}
