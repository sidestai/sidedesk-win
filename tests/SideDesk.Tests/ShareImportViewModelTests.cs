using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using SideDesk.Framework;
using SideDesk.ViewModels;
using Xunit;

namespace SideDesk.Tests;

/// <summary>
/// ShareImportViewModel 单测（[UI-2] #72 Stage 4c）：导入分享对话框迁 MVVM 后的行为契约。
/// <para>
/// 查询与导入两个注入点全换成替身，故完全脱离 WPF、网络与 MainWindow 的配置/dock 状态。
/// 测试宿主无语言词典，<c>Lang.T/TF</c> 回退返回键本身 —— 断言因此比对「同一键的调用结果」，
/// 验证的是分支选择而非译文（译文由 check-i18n 门禁保障）。
/// </para>
/// </summary>
public class ShareImportViewModelTests
{
    private static SharePreviewInfo MakePreview(
        string shareLevel = "bar", string shareMode = "copy", string barTitle = "我的微屏",
        string itemType = "", string itemTitle = "", int itemCount = 0)
        => new(shareLevel, shareMode, barTitle, itemType, itemTitle, itemCount);

    /// <summary>外部依赖替身：查询与导入两个注入点全换成可断言的记录器</summary>
    private sealed class Spy
    {
        public List<string> LookedUp { get; } = new();
        public List<(string Code, string Level)> Imported { get; } = new();
        public List<(string Title, string Text)> Messages { get; } = new();

        /// <summary>查询替身；为 null 时返回一条默认的窗口级预览</summary>
        public Func<string, Task<SharePreviewInfo>>? PreviewOverride { get; set; }

        /// <summary>导入替身；为 null 时只记录不做事</summary>
        public Func<string, string, Task>? ImportOverride { get; set; }

        public ShareImportViewModel Build()
        {
            var vm = new ShareImportViewModel(
                (code, level) => ImportOverride is null ? Record(code, level) : ImportOverride(code, level),
                code => PreviewOverride is null ? Task.FromResult(MakePreview()) : PreviewOverride(code));
            vm.ShowMessage = (title, text) => Messages.Add((title, text));
            return vm;
        }

        /// <summary>换查询替身：记录短码后返回预设预览</summary>
        public void ReturnPreview(SharePreviewInfo preview)
        {
            PreviewOverride = code =>
            {
                LookedUp.Add(code);
                return Task.FromResult(preview);
            };
        }

        /// <summary>换查询替身：记录短码后抛异常</summary>
        public void ThrowOnLookup(Exception ex)
        {
            PreviewOverride = code =>
            {
                LookedUp.Add(code);
                throw ex;
            };
        }

        private Task Record(string code, string level)
        {
            Imported.Add((code, level));
            return Task.CompletedTask;
        }
    }

    /// <summary>走完「查询成功」这一步，返回可直接断言导入行为的 VM</summary>
    private static async Task<ShareImportViewModel> QueriedAsync(Spy spy, SharePreviewInfo preview, string input = "ABCD12")
    {
        spy.ReturnPreview(preview);
        var vm = spy.Build();
        vm.ShareCode = input;
        await vm.QueryAsync();
        return vm;
    }

    // ===== 短码抠取 =====

    [Fact]
    public async Task 查询_输入为空_不发起请求也不报错()
    {
        var spy = new Spy();
        var vm = spy.Build();
        vm.ShareCode = "   ";

        await vm.QueryAsync();

        Assert.Empty(spy.LookedUp);
        Assert.Empty(spy.Messages);
        Assert.False(vm.HasPreview);
    }

    [Fact]
    public async Task 查询_短码原样查询并去掉首尾空白()
    {
        var spy = new Spy();
        var vm = await QueriedAsync(spy, MakePreview(), input: "  ABCD12  ");

        Assert.Equal("ABCD12", Assert.Single(spy.LookedUp));
    }

    [Fact]
    public async Task 查询_分享链接抠出短码_去掉尾斜杠()
    {
        var spy = new Spy();
        var vm = await QueriedAsync(spy, MakePreview(), input: "https://example.com/s/XY99Z/");

        Assert.Equal("XY99Z", Assert.Single(spy.LookedUp));
        Assert.True(vm.HasPreview);
    }

    // ===== 预览填充 =====

    [Fact]
    public async Task 预览_初始不可见_查询成功后可见()
    {
        var spy = new Spy();
        spy.ReturnPreview(MakePreview());
        var vm = spy.Build();
        Assert.False(vm.HasPreview);   // 初始：查询前不占位

        vm.ShareCode = "ABCD12";
        await vm.QueryAsync();

        Assert.True(vm.HasPreview);
    }

    [Fact]
    public async Task 预览_窗口级用窗口标题与模块数()
    {
        var spy = new Spy();
        var vm = await QueriedAsync(spy, MakePreview(shareLevel: "bar", barTitle: "工作台", itemCount: 3));

        Assert.Equal("工作台", vm.PreviewTitle);
        Assert.Equal(Lang.TF("nativePanel.typeWindowModulesIn", 3), vm.PreviewTypeText);
    }

    [Fact]
    public async Task 预览_条目级用条目标题与所属窗口()
    {
        var spy = new Spy();
        var vm = await QueriedAsync(spy, MakePreview(
            shareLevel: "item", barTitle: "工作台", itemType: "sticky", itemTitle: "待办清单"));

        Assert.Equal("待办清单", vm.PreviewTitle);
        Assert.Equal(Lang.TF("nativePanel.typeModuleWindow", "sticky", "工作台"), vm.PreviewTypeText);
    }

    [Fact]
    public async Task 预览_条目级无标题时回落类型()
    {
        var spy = new Spy();
        var vm = await QueriedAsync(spy, MakePreview(
            shareLevel: "item", barTitle: "工作台", itemType: "sticky", itemTitle: ""));

        Assert.Equal("sticky", vm.PreviewTitle);
    }

    [Fact]
    public async Task 预览_模式行区分副本与引用()
    {
        var copy = await QueriedAsync(new Spy(), MakePreview(shareMode: "copy"));
        Assert.Equal(Lang.TF("nativePanel.shareMode", Lang.T("settings.shareModeCopyHint")), copy.PreviewModeText);

        var reference = await QueriedAsync(new Spy(), MakePreview(shareMode: "reference"));
        Assert.Equal(Lang.TF("nativePanel.shareMode", Lang.T("nativePanel.referenceLiveDataHint")), reference.PreviewModeText);
    }

    // ===== 查询失败 =====

    [Fact]
    public async Task 查询_服务端回报失败_用服务端消息且不显示预览()
    {
        var spy = new Spy();
        spy.ThrowOnLookup(new ShareQueryFailedException("分享已过期"));
        var vm = spy.Build();
        vm.ShareCode = "ABCD12";

        await vm.QueryAsync();

        var (title, text) = Assert.Single(spy.Messages);
        Assert.Equal(Lang.T("screenTime.queryFailed"), title);
        Assert.Equal("分享已过期", text);
        Assert.False(vm.HasPreview);
    }

    [Fact]
    public async Task 查询_网络异常_套查询失败模板()
    {
        var spy = new Spy();
        spy.ThrowOnLookup(new InvalidOperationException("boom"));
        var vm = spy.Build();
        vm.ShareCode = "ABCD12";

        await vm.QueryAsync();

        var (title, text) = Assert.Single(spy.Messages);
        Assert.Equal(Lang.T("common.error"), title);
        Assert.Equal(Lang.TF("nativePanel.queryFailed", "boom"), text);
        Assert.False(vm.HasPreview);
    }

    [Fact]
    public async Task 查询失败_清掉上一次的预览与导入资格()
    {
        var spy = new Spy();
        var vm = await QueriedAsync(spy, MakePreview());
        Assert.True(vm.ImportCommand.CanExecute(null));

        spy.ThrowOnLookup(new InvalidOperationException("boom"));
        await vm.QueryAsync();

        Assert.False(vm.HasPreview);
        Assert.False(vm.ImportCommand.CanExecute(null));
    }

    [Fact]
    public async Task 查询_按钮文案切到查询中_结束后复位()
    {
        var spy = new Spy();
        ShareImportViewModel? vm = null;
        string? during = null;
        spy.PreviewOverride = _ =>
        {
            during = vm!.QueryButtonText;
            return Task.FromResult(MakePreview());
        };
        vm = spy.Build();
        vm.ShareCode = "ABCD12";

        Assert.Equal(Lang.T("common.query"), vm.QueryButtonText);
        await vm.QueryAsync();

        Assert.Equal(Lang.T("nativePanel.querying"), during);
        Assert.Equal(Lang.T("common.query"), vm.QueryButtonText);
    }

    // ===== 导入 =====

    [Fact]
    public async Task 导入_未查询成功时不动作()
    {
        var spy = new Spy();
        var vm = spy.Build();

        await vm.ImportAsync();

        Assert.Empty(spy.Imported);
        Assert.False(vm.ImportCommand.CanExecute(null));
    }

    [Fact]
    public async Task 导入_把缓存短码与分享级别交给执行器()
    {
        var spy = new Spy();
        var vm = await QueriedAsync(spy, MakePreview(shareLevel: "item"), input: "https://example.com/s/XY99Z");

        await vm.ImportAsync();

        Assert.Equal(("XY99Z", "item"), Assert.Single(spy.Imported));
    }

    [Fact]
    public async Task 导入_按钮文案切到导入中_结束后复位()
    {
        var spy = new Spy();
        ShareImportViewModel? vm = null;
        string? during = null;
        spy.ImportOverride = (_, _) =>
        {
            during = vm!.ImportButtonText;
            return Task.CompletedTask;
        };
        vm = await QueriedAsync(spy, MakePreview());

        Assert.Equal(Lang.T("nativePanel.confirmImport"), vm.ImportButtonText);
        await vm.ImportAsync();

        Assert.Equal(Lang.T("nativePanel.importing"), during);
        Assert.Equal(Lang.T("nativePanel.confirmImport"), vm.ImportButtonText);
    }

    [Fact]
    public void 导入_执行器抛异常_命令兜住不逃逸()
    {
        bool reached = false;
        var spy = new Spy
        {
            ImportOverride = (_, _) =>
            {
                reached = true;
                throw new InvalidOperationException("boom");
            },
        };
        var vm = spy.Build();
        vm.ShareCode = "ABCD12";
        vm.QueryAsync().GetAwaiter().GetResult();

        // async void 执行路径：异常必须被 AsyncRelayCommand 兜住（原实现的 async void 会逃逸成未处理异常）
        vm.ImportCommand.Execute(null);

        Assert.True(reached);
        // 异常路径同样走 finally，文案不留「导入中」
        Assert.Equal(Lang.T("nativePanel.confirmImport"), vm.ImportButtonText);
    }
}
