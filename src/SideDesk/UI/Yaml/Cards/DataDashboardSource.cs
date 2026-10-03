using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;
using SideDesk.Services;

namespace SideDesk.UI.Yaml.Cards;

/// <summary>
/// 数据看板卡片的数据源：把 <c>NativeModePanel</c> 的取数 / 值格式化 / 订阅搬进来。
///
/// <para><b>为什么订阅在这里</b>：旧实现逐项 <c>StartDashboardItemRefresh</c> 订阅
/// <c>DataPollingService.DataUpdated</c> 并**直写 valueBlock.Text**（定向更新，避免全量重绘导致
/// 浏览器面板 reload）。迁移后走统一的重求值模型：这里收到更新就触发 <see cref="Changed"/>，
/// 渲染器重跑绑定 —— 只 set 属性、不重建树，定向性等价，而订阅生命周期归 <see cref="Dispose"/>。</para>
///
/// <para><b>用户样式数据经绑定直通</b>：数据项的字号/颜色是用户在样式对话框里配的任意值
/// （int / 颜色串）。语义名查不到时渲染器按用户数据回落（数值/BrushConverter）——
/// 那是运行时数据不是声明字面量，ADR-0017 §4 管不着它。</para>
/// </summary>
public sealed class DataDashboardSource : IUiDataSource, IDisposable
{
    /// <summary>值格式占位符：{0} / {变量} 代表本项的值；{变量名} 引用其它数据项</summary>
    private static readonly Regex FmtPlaceholder = new(@"\{([^{}]+)\}", RegexOptions.Compiled);

    private readonly IReadOnlyList<Models.DataDashboardItem> _items;
    private readonly int _columns;
    private readonly Action<string, string> _onUpdated;
    private bool _disposed;

    public DataDashboardSource(IReadOnlyList<Models.DataDashboardItem> items, int columns)
    {
        _items = items;
        _columns = Math.Clamp(columns, 1, 4);
        _onUpdated = (_, _) => Changed?.Invoke();
        Composition.AppContainer.Resolve<DataPollingService>().DataUpdated += _onUpdated;
    }

    /// <summary>数据更新通知。**可能在后台线程触发** —— 渲染器已负责切回 UI 线程</summary>
    public event Action? Changed;

    /// <summary>集合是否为空（空态分支用，与 <see cref="HasItems"/> 互补）</summary>
    public bool Empty => _items.Count == 0;

    public bool TryGet(string path, out object? value)
    {
        switch (path)
        {
            case "d.hasItems": value = ToStr(!_items.Count.Equals(0)); return true;
            case "d.noItems": value = ToStr(_items.Count == 0); return true;
            case "d.columns": value = _columns.ToString(CultureInfo.InvariantCulture); return true;
            default:
                value = null;
                return false;
        }
    }

    private static string ToStr(bool b) => b ? "true" : "false";

    public bool TryGetItems(string path, out IReadOnlyList<IUiDataSource> items)
    {
        if (path != "d.items") { items = Array.Empty<IUiDataSource>(); return false; }
        var list = new List<IUiDataSource>();
        foreach (var it in _items) list.Add(new ItemFields(it));
        items = list;
        return list.Count > 0;
    }

    /// <summary>一个数据项的字段视图（声明里 {item.xxx} 的来源）</summary>
    private sealed class ItemFields : IUiDataSource
    {
        private readonly Models.DataDashboardItem _it;
        public ItemFields(Models.DataDashboardItem it) => _it = it;
        public event Action? Changed { add { } remove { } }

        public bool TryGet(string path, out object? value)
        {
            switch (path)
            {
                // ---- 标签 ----
                case "label": value = _it.Label; return true;
                // 字号：**一律数值直通**（旧实现就是裸 int，没走 FS() 缩放管线 —— 保真优先）。
                // 渲染器按"用户数据回落"直接设数值，不经 token 缩放。
                case "labelSize": value = (_it.LabelFontSize > 0 ? _it.LabelFontSize : 11).ToString(CultureInfo.InvariantCulture); return true;
                case "labelBold": value = _it.LabelBold ? "bold" : "normal"; return true;
                case "labelColor": value = ColorOrDefault(_it.LabelColor, "text.secondary"); return true;
                // ---- 值 ----
                case "value": value = FormatDashValue(ResolveDisplay(_it), _it.ValueFormat); return true;
                case "valueSize": value = (_it.ValueFontSize > 0 ? _it.ValueFontSize : 16).ToString(CultureInfo.InvariantCulture); return true;
                case "valueBold": value = _it.ValueBold ? "bold" : "normal"; return true;
                case "valueColor": value = ColorOrDefault(_it.ValueColor, "text.main"); return true;
                // ---- 对齐（Center/Right/其它=Left）----
                case "align": value = _it.HorizontalAlignment switch { "Center" => "center", "Right" => "right", _ => "left" }; return true;
                default: value = null; return false;
            }
        }

        private static string ColorOrDefault(string? userColor, string fallbackSemantic) =>
            string.IsNullOrEmpty(userColor) ? fallbackSemantic : userColor!;
    }

    // ---------- 值格式化（原样搬自 NativeModePanel，internal static 以便单测） ----------

    /// <summary>引用项（RefVarKey 非空）取被引用数据项作为实际展示数据源</summary>
    internal static Models.DataDashboardItem ResolveDisplay(Models.DataDashboardItem it)
    {
        if (string.IsNullOrEmpty(it.RefVarKey)) return it;
        var source = Composition.AppContainer.Resolve<DataPollingService>().FindItemByVarKey(it.RefVarKey);
        return source ?? it;
    }

    /// <summary>
    /// 按格式渲染值文本：{0} 或「变量」代表本项的值；{变量名}（如 {qoder.count}）替换为对应变量的当前值；
    /// 无任何占位符时格式作前缀；留空格式直接显示值。
    /// </summary>
    internal static string FormatDashValue(Models.DataDashboardItem item, string? format)
    {
        var v = string.IsNullOrEmpty(item.Value) ? "--" : item.Value!;
        if (string.IsNullOrWhiteSpace(format)) return v;
        var fmt = format!;
        if (!fmt.Contains('{')) return fmt + v;
        return FmtPlaceholder.Replace(fmt, m =>
        {
            var key = m.Groups[1].Value.Trim();
            if (key is "0" or "变量") return v;
            var src = Composition.AppContainer.Resolve<DataPollingService>().FindItemByVarKey(key);
            return string.IsNullOrEmpty(src?.Value) ? "--" : src!.Value;
        });
    }

    /// <summary>格式是否引用了其他变量（引用时任意数据更新都需重算文本）</summary>
    internal static bool FormatHasVarReference(string? format)
    {
        if (string.IsNullOrWhiteSpace(format) || !format.Contains('{')) return false;
        foreach (Match m in FmtPlaceholder.Matches(format))
        {
            var key = m.Groups[1].Value.Trim();
            if (key is not ("0" or "变量")) return true;
        }
        return false;
    }

    /// <summary>
    /// 定向刷新（样式编辑后调用）：数据对象已被对话框就地改过，触发重求值即可 ——
    /// 只 set 属性不重建树，等价于旧实现的 ApplyDashboardItemStyle 定向更新
    /// （避免 RenderPanels 全量重建导致浏览器面板 reload、闪烁）。
    /// </summary>
    public void Refresh() => Changed?.Invoke();

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Composition.AppContainer.Resolve<DataPollingService>().DataUpdated -= _onUpdated;
        Changed = null;
    }
}
