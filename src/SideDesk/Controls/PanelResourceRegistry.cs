using SideDesk.Framework;

namespace SideDesk.Controls;

/// <summary>
/// 卡片自持资源（如 WebView2 节点）的释放登记，按卡片 Id 分桶（#883）：
/// 全量重绘前统一释放，单卡定向刷新前只释放被重建的那张卡。
/// 生产者是卡片分片（经宿主 TrackPanelDisposable 转发），归属为登记时正在构建的卡。
/// </summary>
internal sealed class PanelResourceRegistry
{
    private readonly Dictionary<string, List<Action>> _byPanel = new();

    /// <summary>正在构建的卡片 Id（宿主在 CreatePanelWidget 入口赋值）；未归属的登记进空键桶，随全量释放。</summary>
    public string? BuildingPanelId { get; set; }

    /// <summary>登记一个释放动作，归属当前正在构建的卡。</summary>
    public void Track(Action dispose)
    {
        var key = BuildingPanelId ?? "";
        if (!_byPanel.TryGetValue(key, out var list)) { list = new List<Action>(); _byPanel[key] = list; }
        list.Add(dispose);
    }

    /// <summary>释放指定卡片名下的登记（定向刷新前调用）；无登记则空操作。</summary>
    public void DisposePanel(string panelId)
    {
        if (_byPanel.Remove(panelId, out var list)) RunAll(list);
    }

    /// <summary>释放全部登记（全量重绘前调用）。</summary>
    public void DisposeAll()
    {
        foreach (var list in _byPanel.Values) RunAll(list);
        _byPanel.Clear();
    }

    private static void RunAll(List<Action> list)
    {
        foreach (var dispose in list)
        {
            try { dispose(); }
            catch (Exception ex) { RuntimeLog.Debug($"[NativeModePanel] failed to dispose card resource: {ex.Message}"); }
        }
    }
}