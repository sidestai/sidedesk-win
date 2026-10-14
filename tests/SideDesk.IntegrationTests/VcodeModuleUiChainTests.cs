using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Input;
using System.Windows.Threading;
using SideDesk.Models;
using SideDesk.Services.Modules;
using SideDesk.UI;
using Xunit;

namespace SideDesk.IntegrationTests;

/// <summary>
/// **真 Vcode 模块的 UI 互动链路联调**（#657 批 3 的真品版，产物载体见 #689；假模块版是
/// SideDesk.Tests 的 <c>ModuleUiChainTests</c>）。
///
/// <para>分工：假模块版钉链路**形状**（单测档可跑、不依赖别仓产物）；本用例钉**真模块**的接入面——
/// Rust 产的 <c>vcode.exe</c> 走完「zip 导入 → 握手 → 真声明渲染 → 输入框回车（dsh.ask）→
/// ACP 回合 → 状态回传 → 网页产物」，顺带对拍 Vcode 的两份数据文件（<c>card.sideui.json</c>
/// 声明 / <c>engine.json</c> 引擎规格）在真宿主下的行为。本工程禁并行
/// （<c>IntegrationAssemblyInfo</c>），进程族天然串行。</para>
///
/// <para><b>引擎替身为什么是 PowerShell</b>：Vcode 纳管的引擎是 ACP 进程（缺省 <c>dsh --profile acp</c>），
/// CI/本机没有 DSH；其行为按 Vcode 仓 <c>tools/fake-acp-agent.py</c> 移植成
/// <c>fixtures/FakeVcodeAcpAgent.ps1</c>（Wine 下子进程须是 Windows 形态，与假侧车成例一致）。
/// 「换引擎 = 换数据」在此被再次证明：包里 <c>engine.json</c> 指向测试启动器，Rust 一行没改。</para>
///
 /// <para><b>产物前置</b>：真 <c>vcode.exe</c> 由 Vcode 子模块交叉编译
/// （<c>cargo build --release --target x86_64-pc-windows-gnu</c>）；CI 集成档有前置步骤把它放进
/// <c>dist/vcode-e2e/</c>（见 verify.yml），本机联调自建后放同一位置（或 <c>VCODE_E2E_PKG</c> 覆盖）。
/// 缺产物即红并写明构建命令（同 PluginModuleE2ETests 的 ExePath 成例）。</para>
/// </summary>
[Trait("Category", "Integration")]
public sealed class VcodeModuleUiChainTests : IDisposable
{
    private const string ModuleId = "vcode";
    private const string Prompt = "制作一个简单网页";

    private readonly string _root;
    private readonly string? _dirBak;
    private readonly ModuleRuntimePool? _poolBak;
    private readonly ModuleRuntimePool _pool = new();
    private readonly string _workDir;
    private readonly string _engineDir;

    public VcodeModuleUiChainTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "vcode-ui-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
        _dirBak = ModuleCatalog.DirOverride;
        ModuleCatalog.DirOverride = Path.Combine(_root, "modules");
        _poolBak = ModuleRuntimePool.Override;
        ModuleRuntimePool.Override = _pool;

        // 引擎替身的启动器：Vcode 经 engine.json 的 launcher 名在 PATH 里找它（cmd /C …）
        _engineDir = Path.Combine(_root, "engine-bin");
        Directory.CreateDirectory(_engineDir);
        _workDir = Path.Combine(_root, "work");
        Directory.CreateDirectory(_workDir);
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

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "SideDesk.slnx")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        return dir!.FullName;
    }

    /// <summary>真模块包目录：<c>VCODE_E2E_PKG</c> 环境变量优先，缺省 <c>&lt;repo&gt;/dist/vcode-e2e/</c>。</summary>
    private static string PackageDir()
    {
        var dir = Environment.GetEnvironmentVariable("VCODE_E2E_PKG")
                  ?? Path.Combine(RepoRoot(), "dist", "vcode-e2e");
        Assert.True(File.Exists(Path.Combine(dir, "vcode.exe")),
            $"vcode.exe 不存在：{dir}（先 `git submodule update --init Vcode` 后在 Vcode 目录 " +
            "`cargo build --release --target x86_64-pc-windows-gnu`，把 vcode.exe / module.json / " +
            "card.sideui.json 放进该目录）");
        Assert.True(File.Exists(Path.Combine(dir, "module.json")), $"module.json 不存在：{dir}");
        Assert.True(File.Exists(Path.Combine(dir, "card.sideui.json")), $"card.sideui.json 不存在：{dir}");
        return dir;
    }

    /// <summary>
    /// 装包前的测试引擎接线：启动器 <c>fake-engine.cmd</c> 进 PATH、
    /// <c>engine.json</c>（指向该启动器）进包、工作目录环境变量给产物落点。
    /// </summary>
    private void PrepareEngineSide()
    {
        var script = Path.Combine(AppContext.BaseDirectory, "fixtures", "FakeVcodeAcpAgent.ps1");
        Assert.True(File.Exists(script), $"引擎替身脚本不存在：{script}");
        var launcher = Path.Combine(_engineDir, "fake-engine.cmd");
        File.WriteAllText(launcher,
            "@echo off\r\n" +
            $"powershell.exe -NoProfile -NonInteractive -ExecutionPolicy Bypass -File \"{script}\" %*\r\n");

        var path = Environment.GetEnvironmentVariable("PATH") ?? "";
        Environment.SetEnvironmentVariable("PATH", _engineDir + Path.PathSeparator + path);
        Environment.SetEnvironmentVariable("VCODE_FAKE_WORKDIR", _workDir);
    }

    /// <summary>把真模块包整理成 zip（补一份指向替身引擎的 engine.json——换引擎=换数据）并走生产导入入口。</summary>
    private void ImportRealModule()
    {
        var src = PackageDir();
        var staging = Path.Combine(_root, "stage");
        Directory.CreateDirectory(staging);
        foreach (var file in Directory.GetFiles(src))
            File.Copy(file, Path.Combine(staging, Path.GetFileName(file)), overwrite: true);
        File.WriteAllText(Path.Combine(staging, "engine.json"),
            """
            {
              "launcher": "fake-engine.cmd",
              "profile": "acp",
              "capabilities": [
                { "id": "session", "title": "多轮会话" },
                { "id": "stream", "title": "流式进度" }
              ]
            }
            """);

        var zip = Path.Combine(_root, "vcode.zip");
        ZipFile.CreateFromDirectory(staging, zip);

        var result = new ModuleInstallService().Import(zip);
        Assert.True(result.Ok, $"真模块导入失败：{result.ErrorKey} {result.Detail}");
        Assert.Equal(ModuleId, result.Manifest!.Id);
        Assert.False(string.IsNullOrWhiteSpace(result.Manifest.Version));
    }

    private static PanelItem Card() => new()
    {
        Id = "card-" + Guid.NewGuid().ToString("N"),
        Type = PanelType.ModuleUi,
        ModuleId = ModuleId
    };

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
        Assert.True(t.Join(TimeSpan.FromSeconds(180)), "STA 线程未在 180s 内结束");
        if (error != null) throw error;
        return result;
    }

    private static void Sta(Action body) => Sta(() => { body(); return 0; });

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

    private static System.Collections.Generic.IEnumerable<DependencyObject> Walk(DependencyObject root)
    {
        yield return root;
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
            foreach (var d in Walk(child))
                yield return d;
    }

    private static string[] Texts(DependencyObject content) =>
        Walk(content).OfType<TextBlock>().Select(t => t.Text ?? "").ToArray();

    /// <summary>在输入框里打字按回车——走真实 KeyDown 路径（UiTextBoxNode 的 submit 派发），不是直调 InvokeAsync。</summary>
    private static void TypeAndSubmit(TextBox box, string text)
    {
        box.Text = text;
        using var src = new HwndSource(new HwndSourceParameters("vcode-e2e-input") { Width = 1, Height = 1 });
        var args = new KeyEventArgs(Keyboard.PrimaryDevice, src, Environment.TickCount, Key.Enter)
        {
            RoutedEvent = UIElement.KeyDownEvent
        };
        box.RaiseEvent(args);
    }

    [Fact]
    public void 真模块_导入_渲染_对话回合_网页产物()
    {
        PrepareEngineSide();
        ImportRealModule();
        var item = Card();

        Sta(() =>
        {
            // ① 声明到达前：显式「等待声明」，不静默空白
            var before = ModuleUiCardBuilder.Build(item, () => { });
            Assert.IsType<TextBlock>(before.Content);

            // ② 真模块握手并发出 ui.declare（真 card.sideui.json）
            var runtime = ModuleUiRuntime.ForCard(item.Id, ModuleCatalog.Find(ModuleId)!);
            Assert.True(PumpUntil(() => runtime.Declaration != null, 60000), "真模块未在 60s 内发出 ui.declare");

            // ③ 真声明过白名单校验并渲染成卡（根是 Box → Border），输入框与状态行都在
            var after = ModuleUiCardBuilder.Build(item, () => { });
            Assert.IsType<Border>(after.Content);
            var box = Walk(after.Content).OfType<TextBox>().Single();
            Assert.True(PumpUntil(() => Texts(after.Content).Any(t => t.Length > 0), 30000), "开屏状态行未回传");

            // 引擎规格来自包里 engine.json（非缺省）：能力清单与 engineDefault 都如实标出
            Assert.True(PumpUntil(() => runtime.TryGetState("engineDefault", out _), 30000), "开屏 state 未到");
            Assert.True(runtime.TryGetState("engineDefault", out var engineDefault));
            Assert.Equal("false", engineDefault?.ToString());
            Assert.Contains(Texts(after.Content), t => t == "多轮会话");
            Assert.Contains(Texts(after.Content), t => t == "流式进度");

            // ④ UI 互动：输入框打「制作一个简单网页」回车 → dsh.ask（params.value）→ ACP 回合
            TypeAndSubmit(box, Prompt);

            // ⑤ 进度经 state 流回卡片：回合以 done 收口
            Assert.True(PumpUntil(
                () => runtime.TryGetState("acpState", out var s) && s?.ToString() == "done", 90000),
                "对话回合未在 90s 内收口（acpState=done）");

            // ⑥ 回合产物：替身引擎按提示词把网页写出来了（顺手拷出临时目录，联调取证可直接引用）
            var page = Path.Combine(_workDir, "index.html");
            Assert.True(File.Exists(page), $"引擎未产出网页：{page}");
            var html = File.ReadAllText(page);
            Assert.Contains("简单网页", html);
            Assert.Contains(Prompt, html);
            var outDir = Path.Combine(RepoRoot(), "dist", "vcode-e2e-dialogue");
            Directory.CreateDirectory(outDir);
            File.Copy(page, Path.Combine(outDir, "index.html"), overwrite: true);

            // ⑦ 卡片上看得见回传：消息/工具/权限应答都进了真声明的 Repeat
            Assert.True(PumpUntil(() =>
            {
                var texts = Texts(after.Content);
                return texts.Any(t => t.Contains("网页已生成")) && texts.Any(t => t.Contains("p-reject"));
            }, 30000), "回合结果没有回到卡片（messages/tools 未重绘）");
            var finalTexts = Texts(after.Content);
            Assert.Contains(finalTexts, t => t.Contains("先规划"));        // thought 消息
            Assert.Contains(finalTexts, t => t == "生成 index.html");      // tools 行
            Assert.DoesNotContain(finalTexts, t => t.Contains("p-always")); // 绝不替用户写持久授权

            // ⑧ 卸载 → 卡片回落「未装」提示，不是空白
            ModuleUiRuntime.RetreatAll();
            Assert.True(new ModuleInstallService().Uninstall(ModuleId));
            var gone = ModuleUiCardBuilder.Build(item, () => { });
            Assert.Equal(Framework.Lang.TF("moduleUi.notInstalled", ModuleId),
                Assert.IsType<TextBlock>(gone.Content).Text);
        });
    }
}
