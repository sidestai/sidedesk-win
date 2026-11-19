using System;
using System.Collections.Generic;
using System.Linq;
using SideDesk.Models;
using SideDesk.ViewModels;
using Xunit;
using SideDesk.Services;

namespace SideDesk.Tests;

/// <summary>
/// 微屏窗口页两个子 VM 的单测（[UI-2] #72 Stage 4d 第十五批）：
/// <see cref="WindowStructureEditorViewModel"/>（窗口结构编辑器）与
/// <see cref="MySharesViewModel"/>（我的分享窗口）。
/// <para>
/// 整改前这两块分别是 <c>ShowWindowStructureDialog</c>（420×540 命令式窗口 + 树拖放）与
/// <c>MyShares_Click</c>（620×480 命令式窗口 + 取消分享 HTTP），都无法测试。
/// 现在：面板结构经 <see cref="IWindowsSeam"/> 深拷贝进 VM，拖放与删除是纯数据操作；
/// 分享列表与取消分享同样经 seam，文本断言用 <c>Lang.T</c> / <c>Lang.TF</c> 现算。
/// </para>
/// </summary>
public class WindowsSubViewModelsTests
{
    private static string T(string key) => SideDesk.Framework.Lang.T(key);

    private sealed class SpySeam : IWindowsSeam
    {
        public List<PanelItem> Panels { get; set; } = new();
        public Dictionary<string, string> BarIds { get; } = new();
        public bool LoggedIn { get; set; } = true;
        public bool CanShare { get; set; } = true;
        public List<string> Calls { get; } = new();
        public List<PanelItem> SavedPanels { get; } = new();
        public List<ShareRowData> MyShares { get; } = new();
        public string? LoadError { get; set; }
        public bool CancelOk { get; set; } = true;
        public string CancelError { get; set; } = "取消失败";

        public List<WindowRowData> LoadLocalRows() => new();
        public Task<List<WindowRowData>> LoadTeamRowsAsync() => Task.FromResult(new List<WindowRowData>());
        public bool HasAccountToken => LoggedIn;
        public void SetShowInTabs(string localId, bool show) { }
        public string? DockTeamBar(string serverId, string title, string? corpId) => null;
        public void DeleteWindow(string? localId, string? serverId) { }
        public string? GetWindowName(string localId) => "窗口";
        public bool IsLoggedIn => LoggedIn;
        public Task<ShareImportResult> ImportShareAsync(string input) => Task.FromResult(new ShareImportResult(true, "", false));
        public void RefreshAllMainWindows() { }

        public Task<(List<ShareRowData>? Rows, string? Error)> LoadMySharesAsync()
        {
            Calls.Add("loadShares");
            return Task.FromResult<(List<ShareRowData>?, string?)>(LoadError == null
                ? (new List<ShareRowData>(MyShares), null)
                : (null, LoadError));
        }

        public Task<(bool Ok, string Msg)> CancelShareAsync(string shareId)
        {
            Calls.Add("cancel:" + shareId);
            return Task.FromResult((CancelOk, CancelOk ? "" : CancelError));
        }

        public List<PanelItem> ClonePanels(string localId) => Panels.Select(Clone).ToList();

        public void SavePanels(string localId, List<PanelItem> panels)
        {
            Calls.Add("save:" + localId);
            SavedPanels.Clear();
            SavedPanels.AddRange(panels);
        }

        public bool CanShareBar(string localId) => CanShare;

        public string? GetBarServerId(string localId) => BarIds.TryGetValue(localId, out var id) ? id : null;

        public string PanelTypeName(PanelType type) => type switch
        {
            PanelType.StickyNotes => "便签",
            PanelType.Group => "分组",
            _ => "类型",
        };

        public string PanelDisplayName(PanelItem panel)
            => string.IsNullOrEmpty(panel.Title) ? PanelTypeName(panel.Type) : panel.Title!;

        private static PanelItem Clone(PanelItem p) => new()
        {
            Id = p.Id,
            Title = p.Title,
            Type = p.Type,
            ServerId = p.ServerId,
            ShareMode = p.ShareMode,
            AllowReShare = p.AllowReShare,
            ChildPanels = p.ChildPanels?.Select(Clone).ToList(),
        };
    }

    // ==================== 结构编辑器 ====================

    private static PanelItem Panel(string id, string? title, PanelType type = PanelType.StickyNotes, string? serverId = null,
        List<PanelItem>? children = null)
        => new() { Id = id, Title = title, Type = type, ServerId = serverId, ChildPanels = children };

    private static WindowStructureEditorViewModel Editor(SpySeam seam, string localId = "w1")
        => new(seam, localId, "窗口一");

    [Fact]
    public void 构造_按面板建树并统计()
    {
        var seam = new SpySeam
        {
            Panels =
            {
                Panel("p1", null),
                Panel("g1", "分组甲", PanelType.Group, children: new List<PanelItem> { Panel("p2", "卡片乙") }),
            },
        };

        var vm = Editor(seam);

        Assert.Equal(2, vm.Nodes.Count);
        Assert.Equal("便签", vm.Nodes[0].HeaderText);
        Assert.False(vm.Nodes[0].HasExtra);
        var group = vm.Nodes[1];
        Assert.Equal("分组甲", group.HeaderText);
        Assert.True(group.HasExtra);
        Assert.Equal(SideDesk.Framework.Lang.TF("cloudDrive.items", 1), group.ExtraText);
        Assert.True(group.IsExpanded);                  // 分组默认展开
        Assert.Single(group.Children);
        Assert.False(vm.EmptyVisible);
        Assert.Contains("窗口一", vm.SummaryText);
    }

    [Fact]
    public void 构造_自定义标题的卡片显示类型名()
    {
        var seam = new SpySeam { Panels = { Panel("p1", "我的便签") } };

        var vm = Editor(seam);

        Assert.True(vm.Nodes[0].HasExtra);
        Assert.Equal("便签", vm.Nodes[0].ExtraText);
    }

    [Fact]
    public void 空面板_置空态()
    {
        var vm = Editor(new SpySeam());

        Assert.True(vm.EmptyVisible);
        Assert.Empty(vm.Nodes);
    }

    [Fact]
    public void 拖放_移到顶层末尾()
    {
        var seam = new SpySeam { Panels = { Panel("a", "A"), Panel("b", "B"), Panel("c", "C") } };
        var vm = Editor(seam);

        bool moved = vm.MoveNode(vm.Nodes[0], null, 1.0);

        Assert.True(moved);
        vm.RebuildTree();
        Assert.Equal(new[] { "B", "C", "A" }, vm.Nodes.Select(n => n.HeaderText).ToArray());
    }

    [Fact]
    public void 拖放_已在末尾返回不变更()
    {
        var seam = new SpySeam { Panels = { Panel("a", "A"), Panel("b", "B") } };
        var vm = Editor(seam);

        Assert.False(vm.MoveNode(vm.Nodes[1], null, 1.0));
    }

    [Fact]
    public void 拖放_插到目标前后()
    {
        var seam = new SpySeam { Panels = { Panel("a", "A"), Panel("b", "B"), Panel("c", "C") } };
        var vm = Editor(seam);

        vm.MoveNode(vm.Nodes[0], vm.Nodes[1], 0.2);       // A 插到 B 前（位置不变，返回 true 但内容相同）
        vm.RebuildTree();
        Assert.Equal(new[] { "A", "B", "C" }, vm.Nodes.Select(n => n.HeaderText).ToArray());

        vm.MoveNode(vm.Nodes[2], vm.Nodes[0], 0.9);       // C 插到 A 后
        vm.RebuildTree();
        Assert.Equal(new[] { "A", "C", "B" }, vm.Nodes.Select(n => n.HeaderText).ToArray());
    }

    [Fact]
    public void 拖放_落点中部的分组时移入分组()
    {
        var seam = new SpySeam
        {
            Panels =
            {
                Panel("g1", "分组甲", PanelType.Group),
                Panel("p1", "散卡"),
            },
        };
        var vm = Editor(seam);

        bool moved = vm.MoveNode(vm.Nodes[1], vm.Nodes[0], 0.5);

        Assert.True(moved);
        vm.RebuildTree();
        Assert.Single(vm.Nodes);                          // 顶层只剩分组
        Assert.Equal("分组甲", vm.Nodes[0].HeaderText);
        Assert.Equal("散卡", vm.Nodes[0].Children.Single().HeaderText);
    }

    [Fact]
    public void 拖放_不能移入自己的子项()
    {
        var seam = new SpySeam
        {
            Panels =
            {
                Panel("g1", "分组甲", PanelType.Group, children: new List<PanelItem> { Panel("p1", "子卡") }),
            },
        };
        var vm = Editor(seam);

        var group = vm.Nodes[0];
        var child = group.Children[0];
        Assert.False(vm.MoveNode(group, child, 0.5));
    }

    [Fact]
    public void 删除_普通节点直接移除()
    {
        var seam = new SpySeam { Panels = { Panel("a", "A"), Panel("b", "B") } };
        var vm = Editor(seam);

        vm.RemoveNode(vm.Nodes[0]);

        Assert.Single(vm.Nodes);
        Assert.Equal("B", vm.Nodes[0].HeaderText);
    }

    [Fact]
    public void 删除_非空分组需确认()
    {
        var seam = new SpySeam
        {
            Panels = { Panel("g1", "分组甲", PanelType.Group, children: new List<PanelItem> { Panel("p1", "子卡") }) },
        };
        var vm = Editor(seam);
        var asked = new List<string>();
        vm.Confirm = (msg, title) => { asked.Add(msg); return false; };

        vm.RemoveNode(vm.Nodes[0]);
        Assert.Single(vm.Nodes);                          // 用户取消 → 不删
        Assert.Contains(asked, m => m.StartsWith(SideDesk.Framework.Lang.TF("settings.thisGroupContainsComponents", 1)));

        vm.Confirm = (msg, title) => true;
        vm.RemoveNode(vm.Nodes[0]);
        Assert.Empty(vm.Nodes);
    }

    [Fact]
    public void 分享_可分享时弹对话框_否则忽略()
    {
        var seam = new SpySeam
        {
            Panels = { Panel("p1", "卡片", serverId: "item-1") },
        };
        seam.BarIds["w1"] = "bar-1";
        var vm = Editor(seam);
        var shares = new List<(string Bar, string? Item, string Title)>();
        vm.ShowCreateShare = (bar, item, title) => shares.Add((bar, item, title));

        vm.ShareNode(vm.Nodes[0]);
        Assert.Single(shares);
        Assert.Equal(("bar-1", "item-1"), (shares[0].Bar, shares[0].Item));

        // 未登录 → 不可分享
        seam.LoggedIn = false;
        vm.ShareNode(vm.Nodes[0]);
        Assert.Single(shares);
    }

    [Fact]
    public void 保存_写回面板并触发保存事件()
    {
        var seam = new SpySeam { Panels = { Panel("a", "A") } };
        var vm = Editor(seam);
        int saved = 0;
        vm.Saved += () => saved++;

        vm.SaveCommand.Execute(null);

        Assert.Contains("save:w1", seam.Calls);
        Assert.Single(seam.SavedPanels);
        Assert.Equal(1, saved);
    }

    [Fact]
    public void 取消_触发取消事件()
    {
        var vm = Editor(new SpySeam());
        int cancelled = 0;
        vm.Cancelled += () => cancelled++;

        vm.CancelCommand.Execute(null);

        Assert.Equal(1, cancelled);
    }

    // ==================== 我的分享 ====================

    private static ShareRowData Share(string id, bool copy = false, string title = "窗口A")
        => new(id, title, "窗", copy ? "副本" : "引用", "CODE1", "∞", "1", "7", "2", "2026-10-03 10:00", copy);

    [Fact]
    public async System.Threading.Tasks.Task 我的分享_加载并组装显示文本()
    {
        var seam = new SpySeam();
        seam.MyShares.Add(Share("s1"));
        var vm = new MySharesViewModel(seam);

        await vm.LoadAsync();

        Assert.Single(vm.Rows);
        Assert.False(vm.StatusVisible);
        var row = vm.Rows[0];
        Assert.Contains("[窗·引用]", row.TitleText);
        Assert.Contains("CODE1", row.DetailText);
        Assert.False(row.IsCopyMode);
        Assert.True(row.CancelEnabled);
    }

    [Fact]
    public async System.Threading.Tasks.Task 我的分享_空列表显示无记录()
    {
        var vm = new MySharesViewModel(new SpySeam());

        await vm.LoadAsync();

        Assert.Empty(vm.Rows);
        Assert.True(vm.StatusVisible);
        Assert.Equal(T("settings.noShareRecords"), vm.StatusText);
    }

    [Fact]
    public async System.Threading.Tasks.Task 我的分享_失败显示错误()
    {
        var seam = new SpySeam { LoadError = "网络异常" };
        var vm = new MySharesViewModel(seam);

        await vm.LoadAsync();

        Assert.Equal("网络异常", vm.StatusText);
        Assert.True(vm.StatusVisible);
    }

    [Fact]
    public async System.Threading.Tasks.Task 取消分享_复制模式文案并移除行()
    {
        var seam = new SpySeam();
        seam.MyShares.Add(Share("s1", copy: true));
        var vm = new MySharesViewModel(seam);
        await vm.LoadAsync();
        var asks = new List<string>();
        vm.Confirm = (msg, title) => { asks.Add(msg); return true; };

        await vm.CancelAsync(vm.Rows[0]);

        Assert.Contains(asks, m => m.StartsWith(SideDesk.Framework.Lang.TF("settings.cancelShareConfirmKeepCopies", "窗口A")));
        Assert.Contains("cancel:s1", seam.Calls);
        Assert.Empty(vm.Rows);
        Assert.Equal(T("settings.noShareRecords"), vm.StatusText);
    }

    [Fact]
    public async System.Threading.Tasks.Task 取消分享_引用模式文案与失败恢复()
    {
        var seam = new SpySeam { CancelOk = false, CancelError = "服务端拒绝" };
        seam.MyShares.Add(Share("s2"));
        var vm = new MySharesViewModel(seam);
        await vm.LoadAsync();
        var asks = new List<string>();
        var alerts = new List<(string Msg, string Title)>();
        vm.Confirm = (msg, title) => { asks.Add(msg); return true; };
        vm.Alert = (msg, title, warn) => alerts.Add((msg, title));

        await vm.CancelAsync(vm.Rows[0]);

        Assert.Contains(asks, m => m.StartsWith(SideDesk.Framework.Lang.TF("settings.cancelShareConfirmClearRecords", "窗口A")));
        Assert.Contains(("服务端拒绝", T("common.error")), alerts);
        Assert.Single(vm.Rows);
        Assert.True(vm.Rows[0].CancelEnabled);            // 失败后按钮恢复可点
    }
}
