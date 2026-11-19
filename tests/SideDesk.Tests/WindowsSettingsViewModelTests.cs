using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using SideDesk.Models;
using SideDesk.ViewModels;
using Xunit;
using SideDesk.Services;

namespace SideDesk.Tests;

/// <summary>
/// WindowsSettingsViewModel（设置-微屏窗口页）单测（[UI-2] #72 Stage 4d 第十五批）。
/// <para>
/// 整改前这些流程在 <c>SettingsWindow.xaml.cs</c> 的「微屏窗口管理」区里：列表靠命令式建行 UI
/// （无法测试）、显示开关与 ⋯ 菜单各自订阅事件、导入与我的分享是命令式搭窗，零测试覆盖。
/// 现在窗口读写与 HTTP 流程经 <see cref="IWindowsSeam"/> 注入替身；输入框、行菜单、
/// 结构编辑器、我的分享窗口、分享对话框经属性注入。文本断言用 <c>Lang.T</c> / <c>Lang.TF</c> 现算。
/// </para>
/// </summary>
public class WindowsSettingsViewModelTests
{
    private static string T(string key) => SideDesk.Framework.Lang.T(key);

    /// <summary>微屏窗口页宿主替身</summary>
    private sealed class SpySeam : IWindowsSeam
    {
        public List<WindowRowData> LocalRows { get; } = new();
        public List<WindowRowData> TeamRows { get; } = new();
        public List<string> Calls { get; } = new();
        public ShareImportResult ImportResult { get; set; } = new(true, "导入成功", true);
        public Dictionary<string, string> Names { get; } = new();
        public bool LoggedIn { get; set; } = true;
        public List<string> BarServerIds { get; } = new();

        public List<WindowRowData> LoadLocalRows()
        {
            Calls.Add("loadLocal");
            return LocalRows;
        }

        public Task<List<WindowRowData>> LoadTeamRowsAsync()
        {
            Calls.Add("loadTeam");
            // 可控挂起：用于模拟构造 + OnPageShown 双触发的重叠刷新（默认同步完成）
            if (TeamRowTasks != null && TeamRowTasks.Count > 0)
                return TeamRowTasks.Dequeue().Task;
            return Task.FromResult(TeamRows);
        }

        /// <summary>非空时按调用顺序 dequeue 一个挂起任务，测试据此控制两次刷新的完成时序</summary>
        public Queue<TaskCompletionSource<List<WindowRowData>>>? TeamRowTasks { get; set; }

        public bool HasAccountToken => LoggedIn;

        public void SetShowInTabs(string localId, bool show) => Calls.Add($"show:{localId}:{show}");

        public string? DockTeamBarResult { get; set; } = "docked-1";
        public string? DockTeamBar(string serverId, string title, string? corpId)
        {
            Calls.Add($"dock:{serverId}:{corpId}");
            return DockTeamBarResult;
        }

        public void DeleteWindow(string? localId, string? serverId) => Calls.Add($"delete:{localId}:{serverId}");

        public string? GetWindowName(string localId) => Names.TryGetValue(localId, out var n) ? n : null;

        public bool IsLoggedIn => LoggedIn;

        public Task<ShareImportResult> ImportShareAsync(string input)
        {
            Calls.Add("import:" + input);
            return Task.FromResult(ImportResult);
        }

        public void RefreshAllMainWindows() => Calls.Add("refreshMain");

        public Task<(List<ShareRowData>? Rows, string? Error)> LoadMySharesAsync()
            => Task.FromResult<(List<ShareRowData>?, string?)>((new List<ShareRowData>(), null));

        public Task<(bool Ok, string Msg)> CancelShareAsync(string shareId) => Task.FromResult((true, ""));

        public List<PanelItem> ClonePanels(string localId) => new();

        public void SavePanels(string localId, List<PanelItem> panels) => Calls.Add("savePanels:" + localId);

        public bool CanShareBar(string localId) => true;

        public string? GetBarServerId(string localId) => BarServerIds.Count > 0 ? BarServerIds[0] : null;

        public string PanelTypeName(PanelType type) => "类型";

        public string PanelDisplayName(PanelItem panel) => "面板";
    }

    private sealed class Fixture
    {
        public SpySeam Seam { get; } = new();
        public List<(string Msg, string Title)> Alerts { get; } = new();
        public List<(string Msg, string Title)> Confirms { get; } = new();
        public bool ConfirmResult { get; set; } = true;
        public string? ShareCodeInput { get; set; }
        public List<string> OpenedEditors { get; } = new();
        public int MySharesOpens { get; private set; }
        public List<(string Bar, string? Item, string Title)> Shares { get; } = new();

        public WindowsSettingsViewModel Build()
        {
            var vm = new WindowsSettingsViewModel(Seam)
            {
                Alert = (msg, title, warn) => Alerts.Add((msg, title)),
                Confirm = (msg, title) => { Confirms.Add((msg, title)); return ConfirmResult; },
                RequestShareCode = () => ShareCodeInput,
                OpenStructureEditor = id => OpenedEditors.Add(id),
                OpenMyShares = () => MySharesOpens++,
                ShowCreateShare = (bar, item, title) => Shares.Add((bar, item, title)),
            };
            return vm;
        }

        public void AddLocal(string id, string name, string? serverId = null, bool showInTabs = true)
            => Seam.LocalRows.Add(new WindowRowData("1", name, "原生", "3", id, serverId, "personal", showInTabs, true));

        public void AddTeam(string name, bool canEdit = false, bool canDelete = false, string? localId = null, bool showInTabs = false)
            => Seam.TeamRows.Add(new WindowRowData("1", name, canEdit ? "可编辑" : "只读", "-", localId, "bar-1", "team", showInTabs, true)
                { CorpId = "corp-1", CanEdit = canEdit, CanDelete = canDelete });
    }

    [Fact]
    public async Task 加载_本地与团队行并置位可见性()
    {
        var f = new Fixture();
        f.AddLocal("w1", "窗口一");
        f.AddTeam("团队窗口");
        var vm = f.Build();

        await vm.RefreshAsync();

        Assert.Single(vm.LocalRows);
        Assert.Single(vm.TeamRows);
        Assert.True(vm.HasLocalRows);
        Assert.True(vm.HasTeamRows);
        Assert.False(vm.NoRowsVisible);
    }

    [Fact]
    public async Task 只有团队行时_本地区块隐藏()
    {
        var f = new Fixture();
        f.AddTeam("团队窗口");
        var vm = f.Build();

        await vm.RefreshAsync();

        Assert.False(vm.HasLocalRows);
        Assert.True(vm.HasTeamRows);
        Assert.False(vm.NoRowsVisible);
    }

    [Fact]
    public async Task 都为空时_空态可见()
    {
        var f = new Fixture();
        var vm = f.Build();

        await vm.RefreshAsync();

        Assert.True(vm.NoRowsVisible);
    }

    [Fact]
    public async Task 显示开关_写回宿主()
    {
        var f = new Fixture();
        f.AddLocal("w1", "窗口一", showInTabs: false);
        var vm = f.Build();
        await vm.RefreshAsync();

        vm.LocalRows[0].ShowInTabs = true;

        Assert.Contains("show:w1:True", f.Seam.Calls);
    }

    [Fact]
    public async Task 行_分享与开关可用性判定()
    {
        var f = new Fixture();
        f.AddLocal("w1", "已同步窗口", serverId: "bar-1");
        f.AddLocal("w2", "未同步窗口");
        f.AddTeam("团队窗口");
        var vm = f.Build();
        await vm.RefreshAsync();

        Assert.True(vm.LocalRows[0].CanShare);
        Assert.False(vm.LocalRows[1].CanShare);      // 未同步到服务端
        Assert.True(vm.LocalRows[0].ToggleEnabled);
        Assert.False(vm.TeamRows[0].CanShare);       // 未 dock 团队窗口不提供分享
        Assert.True(vm.TeamRows[0].ToggleEnabled);   // 只读只门控内容编辑，不门控显示
        Assert.False(vm.TeamRows[0].IsLocal);
    }

    [Fact]
    public async Task 显示开关_未dock团队行触发显式dock并回写本地Id()
    {
        var f = new Fixture();
        f.AddTeam("团队窗口");                 // 未 dock：LocalId=null
        var vm = f.Build();
        await vm.RefreshAsync();

        vm.TeamRows[0].ShowInTabs = true;

        Assert.Contains("dock:bar-1:corp-1", f.Seam.Calls);
        Assert.Equal("docked-1", vm.TeamRows[0].LocalId);
        Assert.True(vm.TeamRows[0].IsLocal);
        Assert.True(vm.TeamRows[0].ShowInTabs);
    }

    [Fact]
    public async Task 显示开关_dock失败则回退开关()
    {
        var f = new Fixture();
        f.Seam.DockTeamBarResult = null;       // dock 失败
        f.AddTeam("团队窗口");
        var vm = f.Build();
        await vm.RefreshAsync();

        vm.TeamRows[0].ShowInTabs = true;

        Assert.False(vm.TeamRows[0].ShowInTabs);   // 回退，避免「已勾选但实际未显示」的假状态
        Assert.Null(vm.TeamRows[0].LocalId);
        Assert.False(vm.TeamRows[0].IsLocal);
    }

    [Fact]
    public async Task 显示开关_已dock团队行走本地写回不再dock()
    {
        var f = new Fixture();
        f.AddTeam("团队窗口", localId: "w-team", showInTabs: false);  // 已 dock
        var vm = f.Build();
        await vm.RefreshAsync();

        vm.TeamRows[0].ShowInTabs = true;

        Assert.Contains("show:w-team:True", f.Seam.Calls);
        Assert.DoesNotContain(f.Seam.Calls, c => c.StartsWith("dock:"));
    }

    [Fact]
    public async Task 团队行_只读门控编辑删除_显示恒可用()
    {
        var f = new Fixture();
        f.AddTeam("只读团队", canEdit: false, canDelete: false);
        f.AddTeam("可编辑团队", canEdit: true, canDelete: true, localId: "w-team2");
        var vm = f.Build();
        await vm.RefreshAsync();

        // 只读未 dock：显示可用，编辑/删除/分享均不可（权限 false 或 IsLocal=false）
        Assert.True(vm.TeamRows[0].ToggleEnabled);
        Assert.False(vm.TeamRows[0].CanEdit);
        Assert.False(vm.TeamRows[0].CanDelete);
        Assert.True(vm.TeamRows[0].IsTeam);
        Assert.False(vm.TeamRows[0].CanShare);

        // 可编辑已 dock：编辑/删除按服务端权限放开，显示可用
        Assert.True(vm.TeamRows[1].CanEdit);
        Assert.True(vm.TeamRows[1].CanDelete);
        Assert.True(vm.TeamRows[1].IsLocal);
        Assert.True(vm.TeamRows[1].ToggleEnabled);
    }

    [Fact]
    public async Task 编辑_只读已dock团队行不触发()
    {
        var f = new Fixture();
        f.AddTeam("只读团队", canEdit: false, localId: "w-team");
        f.Seam.Names["w-team"] = "只读团队";
        var vm = f.Build();
        await vm.RefreshAsync();

        vm.EditWindow(vm.TeamRows[0]);

        Assert.Empty(f.OpenedEditors);   // 只读门控编辑（即便已 dock 有本地配置）
    }

    [Fact]
    public async Task 并发刷新_旧世代结果被丢弃_不叠加重复团队行()
    {
        var f = new Fixture();
        // 构造 + OnPageShown 双触发：两次刷新的团队 fetch 都挂起，模拟重叠
        var tcsA = new TaskCompletionSource<List<WindowRowData>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var tcsB = new TaskCompletionSource<List<WindowRowData>>(TaskCreationOptions.RunContinuationsAsynchronously);
        f.Seam.TeamRowTasks = new Queue<TaskCompletionSource<List<WindowRowData>>>();
        f.Seam.TeamRowTasks.Enqueue(tcsA);
        f.Seam.TeamRowTasks.Enqueue(tcsB);

        // 旧世代 fetch 回的是未 dock 状态（显示 OFF）；新世代回的是已 dock 状态（显示 ON）
        var rowOld = new WindowRowData("1", "常用", "只读", "-", null, "bar-1", "team", false, true)
            { CorpId = "corp-1", CanEdit = false, CanDelete = false };
        var rowNew = new WindowRowData("1", "常用", "只读", "3", "w-team", "bar-1", "team", true, true)
            { CorpId = "corp-1", CanEdit = false, CanDelete = false };

        var vm = f.Build();                 // ctor 触发刷新 A（gen=1，消费 tcsA，挂起）
        var refreshB = vm.RefreshAsync();   // 刷新 B（gen=2，消费 tcsB，挂起）

        tcsA.SetResult(new List<WindowRowData> { rowOld });   // 旧世代先回：必须被丢弃
        tcsB.SetResult(new List<WindowRowData> { rowNew });   // 新世代后回：唯一生效
        await refreshB;

        Assert.Single(vm.TeamRows);                  // 不叠加成两行（修复前为 2）
        Assert.Equal("常用", vm.TeamRows[0].Name);
        Assert.Equal("1", vm.TeamRows[0].Index);
        Assert.True(vm.TeamRows[0].ShowInTabs);      // 保留最后一次（已 dock）状态，而非旧世代 OFF
        Assert.Equal("w-team", vm.TeamRows[0].LocalId);
    }

    [Fact]
    public async Task 导入_取消输入则不请求()
    {
        var f = new Fixture();
        f.ShareCodeInput = null;
        var vm = f.Build();

        await vm.ImportAsync();

        Assert.DoesNotContain(f.Seam.Calls, c => c.StartsWith("import:"));
    }

    [Fact]
    public async Task 导入_成功后提示并刷新列表()
    {
        var f = new Fixture();
        f.ShareCodeInput = "  https://x/s/abc123  ";
        f.Seam.ImportResult = new ShareImportResult(true, "已添加", true);
        var vm = f.Build();

        await vm.ImportAsync();

        Assert.Contains("import:https://x/s/abc123", f.Seam.Calls);
        Assert.Contains(("已添加", T("common.importSucceeded")), f.Alerts);
        Assert.Contains(f.Seam.Calls, c => c == "loadLocal");   // 结果 Added → 刷新
    }

    [Fact]
    public async Task 导入_失败时提示且不刷新()
    {
        var f = new Fixture();
        f.ShareCodeInput = "bad";
        f.Seam.ImportResult = new ShareImportResult(false, "短码无效", false);
        var vm = f.Build();
        int before = f.Seam.Calls.Count(c => c == "loadLocal");

        await vm.ImportAsync();

        Assert.Contains(("短码无效", T("common.error")), f.Alerts);
        Assert.Equal(before, f.Seam.Calls.Count(c => c == "loadLocal"));
    }

    [Fact]
    public async Task 编辑_本地窗口打开编辑器_不存在则提示()
    {
        var f = new Fixture();
        f.AddLocal("w1", "窗口一");
        f.Seam.Names["w1"] = "窗口一";
        f.AddLocal("w2", "已删窗口");
        var vm = f.Build();
        await vm.RefreshAsync();

        vm.EditWindow(vm.LocalRows[0]);
        Assert.Single(f.OpenedEditors);
        Assert.Equal("w1", f.OpenedEditors[0]);

        vm.EditWindow(vm.LocalRows[1]);              // 名称查不到 → 提示
        Assert.Single(f.OpenedEditors);
        Assert.Contains((T("settings.noLocalConfigurationFound"), T("common.notice")), f.Alerts);
    }

    [Fact]
    public async Task 编辑_团队行不触发()
    {
        var f = new Fixture();
        f.AddTeam("团队窗口");
        var vm = f.Build();
        await vm.RefreshAsync();

        vm.EditWindow(vm.TeamRows[0]);

        Assert.Empty(f.OpenedEditors);
    }

    [Fact]
    public async Task 分享_仅同步过的本地窗口可触发()
    {
        var f = new Fixture();
        f.AddLocal("w1", "已同步", serverId: "bar-9");
        f.AddLocal("w2", "未同步");
        var vm = f.Build();
        await vm.RefreshAsync();

        vm.ShareWindow(vm.LocalRows[0]);
        vm.ShareWindow(vm.LocalRows[1]);

        Assert.Single(f.Shares);
        Assert.Equal("bar-9", f.Shares[0].Bar);
        Assert.Null(f.Shares[0].Item);
        Assert.Equal(T("settings.createShare"), f.Shares[0].Title);
    }

    [Fact]
    public async Task 删除_确认后调用并刷新_取消则不调用()
    {
        var f = new Fixture();
        f.AddLocal("w1", "窗口一", serverId: "bar-1");
        var vm = f.Build();
        await vm.RefreshAsync();

        f.ConfirmResult = false;
        await vm.DeleteWindowAsync(vm.LocalRows[0]);
        Assert.DoesNotContain(f.Seam.Calls, c => c.StartsWith("delete:"));

        f.ConfirmResult = true;
        await vm.DeleteWindowAsync(vm.LocalRows[0]);
        Assert.Contains("delete:w1:bar-1", f.Seam.Calls);
    }

    [Fact]
    public void 子窗口工厂_复用同一宿主能力()
    {
        var f = new Fixture();
        f.Seam.Names["w1"] = "窗口一";
        var vm = f.Build();

        var editor = vm.CreateStructureEditor("w1");
        Assert.NotNull(editor);
        Assert.Contains("窗口一", editor.TitleText);

        var myShares = vm.CreateMyShares();
        Assert.NotNull(myShares);
    }

    [Fact]
    public void 我的分享入口_触发注入()
    {
        var f = new Fixture();
        var vm = f.Build();

        vm.MySharesCommand.Execute(null);

        Assert.Equal(1, f.MySharesOpens);
    }
}
