using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using SideDesk.Framework;
using SideDesk.Models;
using SideDesk.Services;

namespace SideDesk.ViewModels;

/// <summary>
/// 窗口结构编辑器（[UI-2] #72 Stage 4d 第十五批）：树状展示某微屏的全部卡片与分组，
/// 支持拖拽排序、右键删除、卡片级分享，保存后写回并刷新主窗口。
/// <para>
/// 整改前这是 <c>SettingsWindow.xaml.cs</c> 的 <c>ShowWindowStructureDialog</c>：一个命令式搭出来的
/// 420×540 窗口（约 198 行，含 TreeView 拖放事件与递归建节点），零测试覆盖。
/// 现在窗口壳在 <c>Views/WindowStructureEditorWindow.xaml</c>，树与拖放逻辑在本 VM；
/// 面板数据经 <see cref="IWindowsSeam"/> 深拷贝进 VM，编辑在副本上进行，保存才写回。
/// </para>
/// </summary>
public sealed class WindowStructureEditorViewModel : ViewModelBase
{
    private readonly IWindowsSeam _seam;
    private readonly string _localId;
    private readonly string _windowName;
    private List<PanelItem> _panels;

    public WindowStructureEditorViewModel(IWindowsSeam seam, string localId, string windowName)
    {
        _seam = seam;
        _localId = localId;
        _windowName = windowName;

        SaveCommand = new RelayCommand(Save);
        CancelCommand = new RelayCommand(() => Cancelled?.Invoke());
        DeleteNodeCommand = new RelayCommand(p =>
        {
            if (p is WindowTreeNodeViewModel node) RemoveNode(node);
        });
        ShareNodeCommand = new RelayCommand(p =>
        {
            if (p is WindowTreeNodeViewModel node) ShareNode(node);
        });

        _panels = _seam.ClonePanels(localId);
        RebuildTree();
    }

    // ==================== 注入的宿主能力（由窗口 code-behind 接线） ====================

    /// <summary>确认框（分组非空时删除要确认）</summary>
    public Func<string, string, bool> Confirm { get; set; } = (msg, title) => true;

    /// <summary>弹出分享对话框（barServerId, itemServerId, 标题）</summary>
    public Action<string, string?, string> ShowCreateShare { get; set; } = (bar, item, title) => { };

    /// <summary>保存成功（窗口据此关闭）</summary>
    public event Action? Saved;

    /// <summary>取消（窗口据此关闭）</summary>
    public event Action? Cancelled;

    // ==================== 展示 ====================

    /// <summary>窗口标题（「窗口结构 - 名称」）</summary>
    public string TitleText => Lang.TF("settings.windowStructure", _windowName);

    /// <summary>顶部统计信息</summary>
    private string _summaryText = "";
    public string SummaryText
    {
        get => _summaryText;
        private set => SetProperty(ref _summaryText, value);
    }

    /// <summary>树根节点</summary>
    public ObservableCollection<WindowTreeNodeViewModel> Nodes { get; } = new();

    private bool _emptyVisible;
    /// <summary>空态提示可见（该窗口没有任何组件）</summary>
    public bool EmptyVisible
    {
        get => _emptyVisible;
        private set => SetProperty(ref _emptyVisible, value);
    }

    // ==================== 命令 ====================

    /// <summary>保存并写回</summary>
    public RelayCommand SaveCommand { get; }

    /// <summary>取消（丢弃编辑）</summary>
    public RelayCommand CancelCommand { get; }

    /// <summary>右键删除节点（参数为节点 VM）</summary>
    public RelayCommand DeleteNodeCommand { get; }

    /// <summary>右键分享节点（参数为节点 VM）</summary>
    public RelayCommand ShareNodeCommand { get; }

    // ==================== 树操作 ====================

    /// <summary>按当前面板数据重建树</summary>
    public void RebuildTree()
    {
        Nodes.Clear();
        foreach (var p in _panels)
            Nodes.Add(BuildNode(p));
        EmptyVisible = _panels.Count == 0;
        SummaryText = Lang.TF("settings.windowItemsSummary", _windowName, _panels.Count, CountPanelsRecursive(_panels));
    }

    private WindowTreeNodeViewModel BuildNode(PanelItem panel)
    {
        var node = new WindowTreeNodeViewModel(panel, _seam.PanelDisplayName(panel), ExtraOf(panel));
        if (panel.ChildPanels != null)
            foreach (var c in panel.ChildPanels)
                node.Children.Add(BuildNode(c));
        return node;
    }

    /// <summary>附加信息（分组显示子项数量；自定义标题的卡片显示类型名）</summary>
    private string? ExtraOf(PanelItem panel)
    {
        if (panel.Type == PanelType.Group)
            return Lang.TF("cloudDrive.items", panel.ChildPanels?.Count ?? 0);
        if (!string.IsNullOrEmpty(panel.Title))
            return _seam.PanelTypeName(panel.Type);
        return null;
    }

    /// <summary>节点是否可分享（登录 + 窗口与卡片均已同步 + 引用导入的卡片需允许再分享）</summary>
    public bool CanShareNode(WindowTreeNodeViewModel node)
        => _seam.IsLoggedIn
           && !string.IsNullOrEmpty(node.ServerId)
           && _seam.CanShareBar(_localId)
           && (node.Model.ShareMode != "reference" || node.Model.AllowReShare);

    /// <summary>分享某节点（卡片级分享；不可分享时直接返回）</summary>
    public void ShareNode(WindowTreeNodeViewModel node)
    {
        if (!CanShareNode(node)) return;
        string? barServerId = _seam.GetBarServerId(_localId);
        if (string.IsNullOrEmpty(barServerId) || string.IsNullOrEmpty(node.ServerId)) return;
        ShowCreateShare(barServerId, node.ServerId, Lang.T("nativePanel.shareModule"));
    }

    /// <summary>删除节点（分组非空需确认）</summary>
    public void RemoveNode(WindowTreeNodeViewModel node)
    {
        if (node.Model.Type == PanelType.Group && (node.Model.ChildPanels?.Count ?? 0) > 0)
        {
            if (!Confirm(Lang.TF("settings.thisGroupContainsComponents", node.Model.ChildPanels!.Count),
                    Lang.T("cloudDrive.confirmDeletion")))
                return;
        }
        FindContainingList(_panels, node.Model)?.Remove(node.Model);
        RebuildTree();
    }

    /// <summary>
    /// 执行拖放移动：把 dragged 移到 target 的前/后或分组内（target 为 null 表示移到顶层末尾）。
    /// <paramref name="fraction"/> 为落点在目标项高度的比例（分组中部 0.3~0.7 视为移入分组）。
    /// 返回是否发生变更（页面据此决定是否重建树）。
    /// </summary>
    public bool MoveNode(WindowTreeNodeViewModel? dragged, WindowTreeNodeViewModel? target, double fraction)
    {
        if (dragged == null) return false;
        return PerformDrop(_panels, dragged.Model, target?.Model, fraction);
    }

    // ---------- 面板树纯逻辑（与整改前逐行对齐） ----------

    private static bool PerformDrop(List<PanelItem> root, PanelItem dragged, PanelItem? target, double fraction)
    {
        // 空白区域 → 移到顶层末尾
        if (target == null)
        {
            var src = FindContainingList(root, dragged);
            if (src == null) return false;
            if (src == root && root.IndexOf(dragged) == root.Count - 1) return false; // 已在末尾
            src.Remove(dragged);
            root.Add(dragged);
            return true;
        }

        if (dragged == target) return false;
        if (IsDescendant(dragged, target)) return false; // 不能移入自己的子项

        var sourceList = FindContainingList(root, dragged);
        if (sourceList == null) return false;

        // 中间区域且目标是分组 → 移入分组内
        if (target.Type == PanelType.Group && fraction > 0.3 && fraction < 0.7)
        {
            target.ChildPanels ??= new List<PanelItem>();
            sourceList.Remove(dragged);
            target.ChildPanels.Add(dragged);
            target.IsExpanded = true;
            return true;
        }

        // 上部/下部 → 插入到目标的前面/后面
        var targetList = FindContainingList(root, target);
        if (targetList == null) return false;

        sourceList.Remove(dragged);
        int targetIdx = targetList.IndexOf(target);
        if (targetIdx < 0) return false;

        int insertIdx = fraction <= 0.3 ? targetIdx : targetIdx + 1;
        if (insertIdx > targetList.Count) insertIdx = targetList.Count;
        targetList.Insert(insertIdx, dragged);
        return true;
    }

    /// <summary>查找直接包含 target 的面板列表（顶层或某分组的 ChildPanels），未找到返回 null</summary>
    private static List<PanelItem>? FindContainingList(List<PanelItem> panels, PanelItem target)
    {
        if (panels.Contains(target)) return panels;
        foreach (var p in panels)
        {
            if (p.ChildPanels == null) continue;
            var found = FindContainingList(p.ChildPanels, target);
            if (found != null) return found;
        }
        return null;
    }

    /// <summary>判断 potentialDescendant 是否为 ancestor 的后代（防止拖入自身子级造成环）</summary>
    private static bool IsDescendant(PanelItem ancestor, PanelItem potentialDescendant)
    {
        if (ancestor.ChildPanels == null) return false;
        foreach (var c in ancestor.ChildPanels)
        {
            if (c == potentialDescendant) return true;
            if (IsDescendant(c, potentialDescendant)) return true;
        }
        return false;
    }

    /// <summary>递归统计面板总数（含分组内子面板）</summary>
    private static int CountPanelsRecursive(List<PanelItem> panels)
    {
        int count = 0;
        foreach (var p in panels)
        {
            count++;
            if (p.ChildPanels != null)
                count += CountPanelsRecursive(p.ChildPanels);
        }
        return count;
    }

    /// <summary>保存：写回配置并刷新主窗口，随后触发关闭</summary>
    private void Save()
    {
        _seam.SavePanels(_localId, _panels);
        Saved?.Invoke();
    }
}

/// <summary>结构树的一个节点（卡片或分组），子节点用 <see cref="Children"/> 承载</summary>
public sealed class WindowTreeNodeViewModel : ViewModelBase
{
    public WindowTreeNodeViewModel(PanelItem model, string headerText, string? extraText)
    {
        Model = model;
        HeaderText = headerText;
        ExtraText = extraText;
        IsExpanded = model.Type == PanelType.Group;
    }

    /// <summary>底层面板（删除 / 拖放 / 分享都要整条）</summary>
    public PanelItem Model { get; }

    /// <summary>节点显示名</summary>
    public string HeaderText { get; }

    /// <summary>附加信息（分组子项数 / 自定义标题卡片的类型名）</summary>
    public string? ExtraText { get; }

    /// <summary>是否有附加信息</summary>
    public bool HasExtra => !string.IsNullOrEmpty(ExtraText);

    /// <summary>卡片是否已同步到服务端（分享前置）</summary>
    public string? ServerId => Model.ServerId;

    /// <summary>是否分组（分组默认展开）</summary>
    public bool IsGroup => Model.Type == PanelType.Group;

    private bool _isExpanded;
    public bool IsExpanded
    {
        get => _isExpanded;
        set => SetProperty(ref _isExpanded, value);
    }

    /// <summary>子节点（分组内的卡片）</summary>
    public ObservableCollection<WindowTreeNodeViewModel> Children { get; } = new();

    private bool _isSelected;
    /// <summary>TreeView 当前选中项（TwoWay）</summary>
    public bool IsSelected
    {
        get => _isSelected;
        set => SetProperty(ref _isSelected, value);
    }
}
