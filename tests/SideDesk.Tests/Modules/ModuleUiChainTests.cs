using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using SideDesk.Models;
using SideDesk.Services.Modules;
using SideDesk.UI;
using Xunit;

namespace SideDesk.Tests.Modules;

/// <summary>
/// **第三方模块的端到端链路**（#657 批 3 / Vcode 接入联调）。
///
/// <para>批 1 验过安装链路、批 2 验过声明能渲染，但两者之间**从没有人把整条链串起来跑过**——
/// 具体缺的是：「起模块进程 → 握手 → 收 <c>ui.declare</c> → 校验 → 渲染成卡 → 点动作 → 状态回传 → 重绘」。
/// 本组用例就走这条，且**经生产入口** <see cref="ModuleUiCardBuilder.Build"/>（不自己拼装配，
/// 否则验的是测试的接线而不是产品的）。</para>
///
/// <para><b>假模块为什么是 PowerShell</b>：真模块是自包含 exe，而 CI 里不能依赖别仓的构建产物；
/// 假模块走 <c>fixtures/FakeModule.ps1 -Mode ui</c>，经 <see cref="ModuleUiRuntime.HostFactory"/> 缝隙注入
/// （清单的 <c>entry</c> 表达不了"带参数启动"，故不为测试扩大产品面）。</para>
///
/// <para><b>为什么要抽 Dispatcher</b>：模块的 state 事件从帧泵线程来，渲染器切回 UI 线程用
/// <c>BeginInvoke</c>；测试线程没有消息循环，不抽队列就永远看不到重绘（AgentUiNodesTests 同因）。</para>
/// </summary>
[Collection("PomodoroServiceSeam")]   // 与进程级用例家族串行：并行时 PowerShell 冷启动会顶穿握手线
public sealed class ModuleUiChainTests : IDisposable
{
    private const string FakeId = "fakemod";

    private static string FakeModulePath =>
        Path.Combine(AppContext.BaseDirectory, "fixtures", "FakeModule.ps1");

    private readonly string _root;
    private readonly string? _dirBak;
    private readonly ModuleRuntimePool? _poolBak;
    private readonly ModuleRuntimePool _pool = new();

    public ModuleUiChainTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "moduleui-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
        _dirBak = ModuleCatalog.DirOverride;
        ModuleCatalog.DirOverride = Path.Combine(_root, "modules");
        _poolBak = ModuleRuntimePool.Override;
        ModuleRuntimePool.Override = _pool;
        // 假模块是脚本宿主：只在测试进程内换掉"按 entry 起进程"这一步
        ModuleUiRuntime.HostFactory = () => new ModuleSidecarHost(
            "powershell.exe",
            $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -File \"{FakeModulePath}\" -Mode ui");
    }

    public void Dispose()
    {
        ModuleUiRuntime.RetreatAll();
        ModuleUiRuntime.HostFactory = null;
        ModuleRuntimePool.Override = _poolBak;
        ModuleCatalog.DirOverride = _dirBak;
        _pool.Dispose();
        try { Directory.Delete(_root, recursive: true); }
        catch (IOException) { /* 静默: 临时目录清不掉不影响用例判定（下次开机由系统清） */ }
    }

    /// <summary>造一个最小合法包并导入（entry 只需**存在**——真正起什么进程由 HostFactory 决定）。</summary>
    private void InstallFakeModule()
    {
        var staging = Path.Combine(_root, "stage");
        Directory.CreateDirectory(staging);
        File.WriteAllText(Path.Combine(staging, "module.json"),
            $"{{\"id\":\"{FakeId}\",\"name\":\"FakeMod\",\"version\":\"0.0.1\",\"entry\":\"{FakeId}.exe\"}}");
        File.WriteAllText(Path.Combine(staging, FakeId + ".exe"), "not-a-real-exe");
        var zip = Path.Combine(_root, FakeId + ".zip");
        ZipFile.CreateFromDirectory(staging, zip);

        var result = new ModuleInstallService().Import(zip);
        Assert.True(result.Ok, result.ErrorKey);
    }

    private static PanelItem Card() => new() { Id = "card-" + Guid.NewGuid().ToString("N"), Type = PanelType.ModuleUi, ModuleId = FakeId };

    private static T Sta<T>(Func<T> body)
    {
        T result = default!;
        Exception? error = null;
        var t = new Thread(() =>
        {
            try { result = body(); } catch (Exception e) { error = e; }
        });
        t.SetApartmentState(ApartmentState.STA);
        t.IsBackground = true;
        t.Start();
        Assert.True(t.Join(TimeSpan.FromSeconds(90)), "STA 线程未在 90s 内结束");
        if (error != null) throw error;
        return result;
    }

    /// <summary>void 版（测试体不返回值时的入口）。</summary>
    private static void Sta(Action body) => Sta(() => { body(); return 0; });

    /// <summary>边抽 Dispatcher 队列边等条件成立（重绘经 BeginInvoke 排队，不抽就永远看不到）。</summary>
    private static bool PumpUntil(Func<bool> condition, int ms = 30000)
    {
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < ms)
        {
            if (condition()) return true;
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.Background);
            Thread.Sleep(30);
        }
        return condition();
    }

    private static IEnumerable<DependencyObject> Walk(DependencyObject root)
    {
        yield return root;
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
            foreach (var d in Walk(child))
                yield return d;
    }

    [Fact]
    public void 端到端_装上到渲染到动作回环到卸载()
    {
        InstallFakeModule();
        var item = Card();
        var manifest = ModuleCatalog.Find(FakeId);
        Assert.NotNull(manifest);

        Sta(() =>
        {
            // ① 声明到达前：显式「等待声明」，不静默空白
            var before = ModuleUiCardBuilder.Build(item, () => { });
            var tip = Assert.IsType<TextBlock>(before.Content);
            Assert.Equal(Framework.Lang.T("moduleUi.waitingDeclaration"), tip.Text);

            // ② 模块握手并发出声明 + 状态包
            var runtime = ModuleUiRuntime.ForCard(item.Id, manifest!);
            Assert.True(PumpUntil(() => runtime.Declaration != null), "模块未在 30s 内发出 ui.declare");

            // ③ 再构建：声明已到 → 走真实声明 → 白名单校验 → 渲染成卡（根是 Box → Border）
            var after = ModuleUiCardBuilder.Build(item, () => { });
            Assert.IsType<Border>(after.Content);

            var texts = Walk(after.Content).OfType<TextBlock>().ToList();
            Assert.Contains(texts, t => t.Text == "fake ready");        // {statusText} 来自状态包
            // 结构化进度：模块发的是**数组**，声明用 Repeat 铺开——两侧各自守本分
            Assert.Contains(texts, t => t.Text == "第一条");
            Assert.Contains(texts, t => t.Text == "第二条");

            // if: "{ready}" 为真 → 那个按钮在（声明里的条件节点真按状态包判了）
            var button = Walk(after.Content).OfType<Button>().Single();
            Assert.Equal(Framework.Lang.T("common.open"), button.Content);

            // ④ 点它 → 模块收到 → 经状态包回传 → 卡片重绘（整条回环的判据）
            button.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            Assert.True(PumpUntil(() => texts.Any(t => t.Text == "invoked: dsh.open value=")),
                        "动作没有回到模块，或回传的状态没驱动重绘");

            // ⑤ 卸载 → 卡片回落「未装」提示，不是空白
            ModuleUiRuntime.RetreatAll();
            Assert.True(new ModuleInstallService().Uninstall(FakeId));
            var gone = ModuleUiCardBuilder.Build(item, () => { });
            Assert.Equal(Framework.Lang.TF("moduleUi.notInstalled", FakeId), Assert.IsType<TextBlock>(gone.Content).Text);
        });
    }

    [Fact]
    public void 产物缺失_说清是产物缺失_而不是一直等声明()
    {
        InstallFakeModule();
        // 把入口文件删掉：清单还在、产物没了 —— 卡片必须说清，不能停在「等待声明」等不到头
        File.Delete(Path.Combine(ModuleCatalog.ModulesDir, FakeId, FakeId + ".exe"));
        var item = Card();

        Sta(() =>
        {
            var built = ModuleUiCardBuilder.Build(item, () => { });
            var tip = Assert.IsType<TextBlock>(built.Content);
            Assert.Equal(Framework.Lang.TF("moduleUi.notInstalled", FakeId), tip.Text);
        });
    }

    /// <summary>
    /// **带值动作**（#667）：卡片上的输入值要经运行器原样带给模块，模块据此行事。
    ///
    /// <para>这条链拆成两半验，各验各的、都不含糊：
    /// ①「UI 事件把值交到宿主手里」由 <c>AgentUiNodesTests.带值动作_值真的交到宿主手里</c> 钉住（TextBox → `TryInvoke(action, value)`）；
    /// ② 本用例钉「宿主 → 模块」这一段：值经 <see cref="ModuleUiRuntime.InvokeAsync(string, string?)"/>
    /// 变成 <c>params.value</c> 发出去，模块把收到的值经状态包回传、卡片重绘后能看见。</para>
    /// </summary>
    [Fact]
    public void 带值动作_值经运行器带给模块_并经状态包回传()
    {
        InstallFakeModule();
        var item = Card();
        var manifest = ModuleCatalog.Find(FakeId);
        Assert.NotNull(manifest);

        Sta(() =>
        {
            var runtime = ModuleUiRuntime.ForCard(item.Id, manifest!);
            _ = ModuleUiCardBuilder.Build(item, () => { });      // 触发懒激活
            Assert.True(PumpUntil(() => runtime.Declaration != null), "模块未在 30s 内发出 ui.declare");

            var built = ModuleUiCardBuilder.Build(item, () => { });
            // 结构证据：声明里那个输入框真的进了卡片——模块给了输入通道，不是只有按钮
            Assert.Single(Walk(built.Content).OfType<TextBox>());

            var texts = Walk(built.Content).OfType<TextBlock>().ToList();
            _ = runtime.InvokeAsync("dsh.ask", "你好，世界");
            var ok = PumpUntil(() => texts.Any(t => t.Text == "invoked: dsh.ask value=你好，世界"));
            Assert.True(ok, "值没有原样到模块手里（或回传的状态没驱动重绘）；实得：" +
                            string.Join(" | ", texts.Select(t => t.Text)));

            // 无值动作不受影响：params 仍是 null，模块按空值处理（既有行为零变化）
            _ = runtime.InvokeAsync("dsh.scan");
            Assert.True(PumpUntil(() => texts.Any(t => t.Text == "invoked: dsh.scan value=")),
                        "无值动作的行为变了");
        });
    }

    /// <summary>
    /// #691 回归：声明帧从**帧泵线程**到达时，render 回调必须被调度回 UI 线程、卡片自动重绘。
    ///
    /// <para>此前的掩盖法：既有用例的 render 回调是空函数（`() => { }`），在哪个线程被调都看不出异样；
    /// 本用例的回调做 DispatcherObject 亲和操作（把重建结果挂进 UI 线程拥有的容器）——
    /// 若仍被在后台线程原地调用，VerifyAccess 抛出后被「不炸泵」吞掉，容器永远是空的 → 红。
    /// 这正是真机「卡片永久停在等待声明」的最小复现。</para>
    /// </summary>
    [Fact]
    public void 声明到达_渲染回调自动回UI线程_卡片无需人工重绘()
    {
        InstallFakeModule();
        var item = Card();

        Sta(() =>
        {
            var uiThreadId = Thread.CurrentThread.ManagedThreadId;
            int? renderThreadId = null;
            var host = new ContentControl();

            void Render()
            {
                renderThreadId = Thread.CurrentThread.ManagedThreadId;
                var built = ModuleUiCardBuilder.Build(item, Render);
                host.Content = built.Content;   // DispatcherObject 亲和：跨线程到这行必抛
            }

            Render();   // 首次构建：声明未达 → 等待态

            // 声明从边车帧泵线程到达后：回调应自动跑、把真声明渲染的卡挂上
            // （Border = sideui/v1 的渲染根；TextBlock 提示态是显式降级的另一种形态）
            Assert.True(PumpUntil(() => host.Content is Border, 30000),
                "声明到达后卡片未自动重绘（render 回调没跑，或没经 UI 线程调度——#691 复发）");
            Assert.Equal(uiThreadId, renderThreadId);

            // 渲染出来的确实是声明内容（假模块状态包的 statusText），不是提示占位
            Assert.Contains(Walk((DependencyObject)host.Content!).OfType<TextBlock>(), t => t.Text == "fake ready");
        });
    }
}
