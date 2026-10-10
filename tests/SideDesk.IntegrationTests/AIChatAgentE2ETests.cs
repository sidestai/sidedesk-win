using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using SideDesk.Services;
using SideDesk.Services.AgentGateway;
using Xunit;

namespace SideDesk.IntegrationTests;

/// <summary>
/// AIChatDialog Agent 模式 E2E（#363 三缺口修复：引擎记忆回选 / 回合中取消钮 / 回合统计状态栏）。
/// <para>
/// 基建形态（与 <see cref="StickyNotePreviewE2ETests"/> 同族的「零打扰」路线）：
/// <list type="bullet">
/// <item><b>不创建可见窗口、不模拟鼠标键盘</b>：AttachHostForTest 注入未显示宿主（仅为 SSE 回调的
/// Dispatcher 收口），BuildContent 离屏构建控件树——不切换用户焦点、不遮挡屏幕；</item>
/// <item><b>gateway 换 FakeAgentGateway</b>：进程内 HttpListener 占 127.0.0.1:{gateway.port}，
/// AgentGatewayClient 的探活/建会话/SSE 订阅/prompt/释放走真实 HTTP 链路，
/// 只把 claude CLI 子进程换成脚本化行为（complete：两帧流式 + done 统计；stall：流式后挂住待取消）；</item>
/// <item><b>不碰用户生产数据</b>：引擎记忆走 fake IGeneralSeam，AIConfigService.DirOverride
/// 指向临时目录（fixes #215 的既有隔离机制），全程不读写真实 app-settings.json / aiconfig.json。</item>
/// </list>
/// 前置条件：本机 19701（或 tuning 配置的 gateway 端口）空闲——开发机上需先停手动起的边车。
/// </para>
[Trait("Category", "Integration")]
public class AIChatAgentE2ETests
{
    private const string AgentTag = "__agent__:claude";

    // ---------------------------------------------------------------- 常驻 STA 泵线程

    private static readonly object Gate = new();
    private static Dispatcher? _sta;

    /// <summary>取（并按需启动）常驻 STA 泵线程的 Dispatcher；SSE 回调经 RunOnUi→Dispatcher.Invoke 回到这里执行。</summary>
    private static Dispatcher StaDispatcher()
    {
        if (_sta is not null) return _sta;
        lock (Gate)
        {
            if (_sta is not null) return _sta;
            using var ready = new ManualResetEventSlim(false);
            Dispatcher? created = null;
            var th = new Thread(() =>
            {
                created = Dispatcher.CurrentDispatcher;
                ready.Set();
                Dispatcher.Run();
            })
            { IsBackground = true, Name = "AIChatAgentE2E-STA" };
            th.SetApartmentState(ApartmentState.STA);
            th.Start();
            if (!ready.Wait(TimeSpan.FromSeconds(10)))
                throw new InvalidOperationException("STA 泵线程未在 10s 内就绪");
            _sta = created ?? throw new InvalidOperationException("STA 泵线程未取得 Dispatcher");
            return _sta;
        }
    }

    /// <summary>把异步测试体派发到泵线程执行，测试线程上等完成（异常原样上抛）。</summary>
    private static T RunOnSta<T>(Func<Task<T>> body)
    {
        var task = StaDispatcher().InvokeAsync(body).Task.Unwrap();
        Assert.True(task.Wait(TimeSpan.FromSeconds(120)), "STA 测试体未在 120s 内完成");
        return task.Result;
    }

    private static void EnsureThemeResources()
    {
        if (Application.Current is null) _ = new SideDesk.App();
        var merged = Application.Current!.Resources.MergedDictionaries;
        if (merged.Count > 0) return;
        foreach (var name in new[] { "Converters", "Typography", "Controls", "Styles", "DarkTheme" })
        {
            merged.Add(new ResourceDictionary
            {
                Source = new Uri($"pack://application:,,,/SideDesk;component/Themes/{name}.xaml", UriKind.Absolute),
            });
        }
    }

    private static void Realize(FrameworkElement element)
    {
        element.Measure(new Size(500, 800));
        element.Arrange(new Rect(0, 0, 500, 800));
        element.UpdateLayout();
    }

    private static async Task WaitUntil(Func<bool> condition, string what, int timeoutMs = 15000)
    {
        var sw = Stopwatch.StartNew();
        while (!condition())
        {
            await Task.Delay(50);
            if (sw.ElapsedMilliseconds > timeoutMs)
                throw new TimeoutException($"等待超时: {what}");
        }
    }

    // ---------------------------------------------------------------- 用例

    /// <summary>
    /// Agent 模式完整旅程（单用例单窗口：WebView2/窗口在 testhost 里的二次生命周期会原生崩溃——
    /// 剖分实证两轮必崩、单轮稳定，故全部场景串在一个旅程里，窗口只建一次只关一次）：
    /// 引擎探测挂载 → 记忆回选 → 显式切离清记忆 → 回合中取消（含 DELETE 释放）→ 回合统计 → 多轮复用会话
    /// → 释放后从会话列表恢复（带 resume 锚点重开 + 重绘历史，见 #592）。
    /// </summary>
    [Fact]
    public void Agent模式完整旅程()
    {
        RunOnSta(async () =>
        {
            using var env = Env.New(agentEngineMemory: "claude");

            // —— 1. 引擎探测：下拉挂载 agent 项（恒在 web 项之后）——
            await env.Dialog.RefreshAgentEnginesAsync();
            var tags = env.Dialog.ModelComboForTest!.Items.Cast<ComboBoxItem>().Select(i => i.Tag as string).ToList();
            // 诊断带上假网关的实收请求（#584）：空清单的真因是「19701 被别的监听者占了」，
            // 而不是被测代码坏了——把它写成断言消息，下一次就不用再从头查一遍
            var diag = tags.Contains(AgentTag) ? "" : "；" + await env.DiagnoseAsync();
            Assert.True(tags.Contains(AgentTag),
                $"下拉里没有 agent 项：宿主拿到的引擎清单为空。假网关收到的请求：{env.Gateway.RequestLogText}{diag}");
            Assert.True(tags.IndexOf(AgentTag) > tags.IndexOf("__web__"), "agent 项应在 web 项之后");

            // —— 2. 记忆回选：打开即选中上次引擎，幂等不清记忆 ——
            var selected = env.Dialog.ModelComboForTest!.SelectedItem as ComboBoxItem;
            Assert.NotNull(selected);
            Assert.Equal(AgentTag, selected!.Tag);
            Assert.Equal("claude", env.Seam.AgentEngineId);
            Assert.Equal(0, env.Seam.SaveCount);

            // —— 3. 显式切离（网页版）：清除引擎记忆 ——
            var combo = env.Dialog.ModelComboForTest!;
            var webItem = combo.Items.Cast<ComboBoxItem>().Single(i => (string?)i.Tag == "__web__");
            combo.SelectedItem = webItem;
            Assert.Equal("", env.Seam.AgentEngineId);

            // —— 4. 重新显式选择引擎（回选记忆重建）——
            var agentItem = combo.Items.Cast<ComboBoxItem>().Single(i => (string?)i.Tag == AgentTag);
            combo.SelectedItem = agentItem;
            Assert.Equal("claude", env.Seam.AgentEngineId);

            // —— 5. 回合中取消：发送钮变取消，取消后终结会话（边车收到 DELETE）——
            env.Gateway.Mode = "stall";   // 流式一帧后挂住，回合不结束
            Assert.True(await env.Dialog.AgentSendCoreAsync("从 1 数到 200"));
            // 流式气泡无前缀是既有语义（assistant 由左右对齐/底色区分，前缀只给非流式整条消息）
            await WaitUntil(() => env.Dialog.ChatTextsForTest.Any(t => t == "1"), "流式气泡出现");
            Assert.Equal(Framework.Lang.T("common.cancel"), env.Dialog.SendButtonTextForTest);
            Assert.True(env.Dialog.SendBtnEnabledForTest);
            Assert.False(env.Dialog.InputEnabledForTest);
            Assert.True(env.Dialog.IsProcessingForTest);
            env.Dialog.CancelAgentTurn();   // 等价于点击取消钮（sendBtn.Click 的取消分流）
            Assert.Equal(Framework.Lang.T("common.send"), env.Dialog.SendButtonTextForTest);
            Assert.True(env.Dialog.InputEnabledForTest);
            Assert.False(env.Dialog.IsProcessingForTest);
            Assert.Contains(Framework.Lang.T("aiChat.agentCancelled"), env.Dialog.ChatTextsForTest);
            await WaitUntil(() => env.Gateway.DeleteCalls >= 1, "DELETE /sessions 到达 fake gateway");

            // —— 6. 取消后新消息懒建新会话：完整回合 + 状态栏统计 ——
            env.Gateway.Mode = "complete";
            Assert.True(await env.Dialog.AgentSendCoreAsync("只回复两个字：你好"));
            await WaitUntil(() => !env.Dialog.IsProcessingForTest, "done 终态复位输入区");
            Assert.Equal(Framework.Lang.TF("aiChat.agentTurnDone", "2.5", 1), env.Dialog.StatusTextForTest);
            Assert.Contains(env.Dialog.ChatTextsForTest, t => t.Contains("你好"));
            Assert.Equal(2, env.Gateway.CreateCalls);   // 取消终结了第一会话，此轮懒建第二个

            // —— 7. 多轮复用：第二条消息不再建会话 ——
            Assert.True(await env.Dialog.AgentSendCoreAsync("第二轮"));
            await WaitUntil(() => !env.Dialog.IsProcessingForTest, "第二轮 done");
            Assert.Equal(2, env.Gateway.CreateCalls);
            Assert.Equal(3, env.Gateway.PromptCalls);
            Assert.Contains("第二轮", env.Gateway.Prompts[^1]);

            // —— 8. 释放会话（切网页版再切回，#592）：记录留档，恢复锚点已随 session_init 落下 ——
            combo.SelectedItem = webItem;   // SwitchToWebMode → CleanupAgentSession → DELETE /sessions/{id}
            await WaitUntil(() => env.Gateway.DeleteCalls >= 2, "切离触发会话释放");
            combo.SelectedItem = agentItem;   // 回到 Agent 模式（引擎记忆重建）

            // —— 9. 会话列表：可恢复的记录给按钮，不可恢复的只列文本 ——
            env.Dialog.AgentSessionsBtnForTest!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var bar = env.Dialog.AgentSessionBarForTest;
            Assert.NotNull(bar);
            var resumeBtn = Assert.Single(((StackPanel)bar!.Child).Children.OfType<Button>());
            Assert.Contains("claude", Assert.IsType<string>(resumeBtn.Content));

            // —— 10. 点恢复：带 resume 锚点重开会话（边车必须收到该锚点）并重绘历史 ——
            var createsBefore = env.Gateway.CreateCalls;
            resumeBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await WaitUntil(() => env.Gateway.CreateCalls == createsBefore + 1, "恢复触发建会话");
            Assert.Equal("e2e-engine-sid", env.Gateway.Resumes[^1]);
            Assert.Null(env.Dialog.AgentSessionBarForTest);   // 点了即撤条（不留悬挂 UI）
            Assert.Contains(env.Dialog.ChatTextsForTest, t => t.Contains("第二轮"));   // 历史重绘

            // —— 11. 恢复后继续一轮：落在恢复出来的那个会话上，不再新建 ——
            var promptsBefore = env.Gateway.PromptCalls;
            Assert.True(await env.Dialog.AgentSendCoreAsync("接着上一轮"));
            await WaitUntil(() => !env.Dialog.IsProcessingForTest, "恢复后回合 done");
            Assert.Equal(createsBefore + 1, env.Gateway.CreateCalls);
            Assert.Equal(promptsBefore + 1, env.Gateway.PromptCalls);
            Assert.Contains("接着上一轮", env.Gateway.Prompts[^1]);

            // —— 12. 权限确认（#575）：边车上抛 permission_request → 确认条 → 选项回传 ——
            // 修复前这一路是静默丢弃：界面上没有任何入口，引擎一直等应答，回合永不结束。
            // （排在恢复旅程之后：Mode=permission 会让本回合挂在 permission_request 上等应答，
            //   答完即终态；放在前面会把这套 Mode 泄漏给后续步骤。）
            env.Gateway.Mode = "permission";
            Assert.True(await env.Dialog.AgentSendCoreAsync("把结果写进文件"));
            await WaitUntil(() => env.Dialog.AgentPermissionBarForTest != null, "权限确认条出现");
            Assert.NotNull(FindBarButton(env.Dialog, Framework.Lang.T("aiChat.agentPermissionReject")));
            ClickBarButton(env.Dialog, "允许一次");
            // 一次请求只答一次：点下即撤条，不留可按动的悬挂 UI
            Assert.Null(env.Dialog.AgentPermissionBarForTest);
            await WaitUntil(() => env.Gateway.PermissionCalls >= 1, "POST /sessions/:id/permission 到达 fake gateway");
            Assert.Equal(("r1", "allow"), env.Gateway.PermissionAnswers[^1]);
            await WaitUntil(() => !env.Dialog.IsProcessingForTest, "权限应答后回合终态");
            return 0;
        });
    }

    /// <summary>在确认条里按文案找按钮（逻辑树递归；找不到返回 null）。</summary>
    private static Button? FindBarButton(AIChatDialog dialog, string content)
    {
        Button? Walk(DependencyObject node)
        {
            foreach (var child in LogicalTreeHelper.GetChildren(node).OfType<DependencyObject>())
            {
                if (child is Button b && b.Content as string == content) return b;
                var found = Walk(child);
                if (found != null) return found;
            }
            return null;
        }
        var bar = dialog.AgentPermissionBarForTest;
        return bar == null ? null : Walk(bar.RootForTest);
    }

    /// <summary>真按钮点击路径（RaiseEvent Click——处理器就订阅在它上面），不走 internal 方法抄近道。</summary>
    private static void ClickBarButton(AIChatDialog dialog, string content)
    {
        var btn = FindBarButton(dialog, content)
            ?? throw new InvalidOperationException($"权限确认条上没有按钮：{content}");
        btn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }

    // ---------------------------------------------------------------- 测试环境装配

    /// <summary>每用例一套：fake gateway + fake seam + 隔离目录 + 离屏对话框。</summary>
    private sealed class Env : IDisposable
    {
        public FakeAgentGateway Gateway { get; }
        public FakeSeam Seam { get; }
        public AIChatDialog Dialog { get; }
        private readonly Window _host;
        private readonly AIConfigService _aiConfig;
        private readonly string? _dirOverride;
        private readonly string? _prevDirOverride;
        private readonly string? _prevStoreOverride;
        private readonly string? _savedPath;

        private Env(FakeAgentGateway gateway, FakeSeam seam, AIChatDialog dialog, Window host,
            AIConfigService aiConfig, string dirOverride, string? savedPath)
        {
            Gateway = gateway;
            Seam = seam;
            Dialog = dialog;
            _host = host;
            _aiConfig = aiConfig;
            _dirOverride = dirOverride;
            _prevDirOverride = aiConfig.DirOverride;
            _savedPath = savedPath;
            aiConfig.DirOverride = dirOverride;
            // 会话记录是**另一条**落盘缝隙（家在同层，不归 AIConfigService）：不隔离它，
            // 本用例就会往真实 LocalAppData\SideDesk\agent-sessions.json 里写用户数据。
            _prevStoreOverride = AgentSessionStore.DirOverride;
            AgentSessionStore.DirOverride = dirOverride;
        }

        /// <summary>
        /// 把 node.exe 从 PATH 里摘掉（#584）。为什么必须摘：宿主 <c>EnsureSidecarAsync</c> 的探活是
        /// <c>HealthAsync(600ms)</c>——Wine 下这次**冷**探活一旦超预算，宿主就按设计**自己拉起真网关**
        /// （`node server.ts --port 19701`）；而 Wine 的 http.sys 容忍同一前缀被两个进程双重注册，于是
        /// 假网关与真边车各占一个请求队列、请求被两者分摊——表现为「同一端口时通时断、失败点每次不同」
        /// （实测：探活被拒 → 2s 内失败在第 1 步；探活侥幸命中 → 走到第 5 步才因 SSE 连不上超时）。
        /// Windows 的 build-test 作业 PATH 里没有 node，宿主根本起不来真边车，所以只有 Wine 会花。
        /// 摘掉之后宿主无路可走，19701 只可能是假网关的。
        /// </summary>
        private static string? HideNodeFromPath()
        {
            var saved = Environment.GetEnvironmentVariable("PATH");
            var kept = (saved ?? "")
                .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Where(dir => !dir.Contains("node", StringComparison.OrdinalIgnoreCase));
            Environment.SetEnvironmentVariable("PATH", string.Join(';', kept));
            return saved;
        }

        public static Env New(string? agentEngineMemory = null)
        {
            var savedPath = HideNodeFromPath();
            var port = Framework.Tuning.Int("gateway", "port", 19701);
            // 假网关先于 App 建：App 启动期间就可能探活/派发
            var gateway = new FakeAgentGateway(port);
            EnsureThemeResources();
            var dir = Path.Combine(Path.GetTempPath(), "sd-aichat-e2e-" + Guid.NewGuid().ToString("N"));
            // AIConfigService 走 AppContainer（对话框内部即这么取）：注册工厂后解析实例再隔离目录
            Composition.AppContainer.Register(() => new AIConfigService());
            var aiConfig = Composition.AppContainer.Resolve<AIConfigService>();
            var seam = new FakeSeam { AgentEngineId = agentEngineMemory ?? "" };
            var dialog = new AIChatDialog { AgentSeam = seam };
            // 深离屏宿主：真实 Show（控件树走完整布局/销毁路径，避免 WebView2 控件终结器在
            // 非 UI 线程清理导致 testhost 原生崩溃）+ ShowActivated=false 不抢用户焦点
            //（与生产侧预热、StickyNotePreviewE2ETests 同手法）
            var host = new Window
            {
                WindowStyle = WindowStyle.None,
                ShowInTaskbar = false,
                ShowActivated = false,
                Left = -32000, Top = -32000,
                Width = 500, Height = 800,
            };
            host.Show();
            dialog.AttachHostForTest(host);
            dialog.BuildContent();   // 内部把内容树挂到 host.Content
            return new Env(gateway, seam, dialog, host, aiConfig, dir, savedPath);
        }

        /// <summary>失败诊断（#584）：宿主探活失败后，从测试侧再直连一次假网关——用来区分
        /// 「端口已经没人听」（假身被顶掉/未注册）与「端口活着但宿主自己的 client 看不到它」。</summary>
        public async Task<string> DiagnoseAsync()
        {
            var port = Framework.Tuning.Int("gateway", "port", 19701);
            var listening = Gateway.IsListening;
            try
            {
                using var c = new System.Net.Http.HttpClient { Timeout = TimeSpan.FromSeconds(5) };
                using var r = await c.GetAsync($"http://127.0.0.1:{port}/health");
                return $"测试侧直连 = {(int)r.StatusCode}，假身 IsListening={listening}";
            }
            catch (Exception ex)
            {
                return $"测试侧直连也失败 = {ex.GetType().Name}: {ex.Message}，假身 IsListening={listening}";
            }
        }

        public void Dispose()
        {
            Gateway.Dispose();
            try { _host.Close(); } catch { }
            _aiConfig.DirOverride = _prevDirOverride;
            AgentSessionStore.DirOverride = _prevStoreOverride;
            Environment.SetEnvironmentVariable("PATH", _savedPath);
            if (_dirOverride != null)
            {
                try { Directory.Delete(_dirOverride, recursive: true); } catch { }
            }
        }
    }
}

/// <summary>IGeneralSeam 的内存 fake：引擎记忆 / AI 模式的读写与保存计数，不落盘。</summary>
internal sealed class FakeSeam : IGeneralSeam
{
    public string AgentEngineId { get; set; } = "";
    public string AiMode { get; set; } = "client";
    public int SaveCount { get; private set; }

    public bool EnablePerVirtualDesktop { get; set; }
    public bool ForceSoftwareRendering { get; set; }
    public string AiChatMode { get => AiMode; set => AiMode = value; }
    public string AgentEngine { get => AgentEngineId; set => AgentEngineId = value; }
    public string Language { get; set; } = "auto";
    public bool FloatingContextEnabled { get; set; }
    public void Save() => SaveCount++;
    public bool IsVirtualDesktopAvailable => false;
    public Guid CurrentDesktopId => Guid.Empty;
    public IReadOnlyList<DesktopOption> Desktops => Array.Empty<DesktopOption>();
    public IReadOnlyList<MonitorDockState> LoadMonitors() => Array.Empty<MonitorDockState>();
    public void ApplyLayout(int monitorIndex, string layout) { }
    public void ApplyPanelWidth(int monitorIndex, bool left, int width) { }
    public void ApplyHoverEnabled(int monitorIndex, bool left, bool enabled) { }
    public void ApplyHoverWidth(int monitorIndex, bool left, int width) { }
    public string McpStatusText() => "";
    public Task<(bool ok, string msg)> DownloadMcpPresetAsync() => Task.FromResult((true, ""));
    public void ApplyLanguage(string tag) { }
    public void NotifyFloatingContextChanged(bool enabled) { }
}

/// <summary>
/// 进程内 gateway 假身（#584 起改用**原始 TcpListener**，不走 http.sys）。
/// <para>
/// 为什么不用 <see cref="System.Net.HttpListener"/>：Wine 的 http.sys 会在宿主启动那段
/// （`new App()` 与窗口 Show 之间）把**全部** HttpListener 的监听套接字一起关掉——实测同一
/// 前缀的 19193 与 19701 同时从 `ss` 里消失，而 .NET 侧仍报 `IsListening=True`、此后客户端
/// 一律 `ECONNREFUSED`（连事后新建的监听也连不上，wineserver PID 未变故不是它重启）。
/// 原始套接字住在测试进程自己身上，同一批探针（窗口 Show、前缀注册冲突、多监听者）下毫发无伤。
/// </para>
/// 只实现 AgentGatewayClient 会话链路用到的端点，HTTP/1.1 + `Connection: close`（不做 keep-alive）。
/// Mode=complete：prompt → text_delta×2 → done{seconds:2.5,turns:1}；
/// Mode=stall：prompt → text_delta×1 后挂住（等 DELETE 取消）；
/// Mode=permission：prompt → text_delta×1 → permission_request 后挂住（等 POST /permission 才续流）。
/// </summary>
internal sealed class FakeAgentGateway : IDisposable
{
    private readonly TcpListener _listener;
    private readonly object _gate = new();
    private StreamWriter? _sse;                 // 当前 SSE 订阅连接的写入端
    private TcpClient? _sseClient;              // 该连接本体（关闭时一并释放）
    private readonly List<string> _frames = new();   // 事件全量缓冲：订阅晚到时回放（对齐真实 gateway 语义）

    public string Mode = "complete";
    public int HealthCalls, CreateCalls, PromptCalls, DeleteCalls, PermissionCalls;
    public bool IsListening => _listener.Server.IsBound;
    public List<string> Prompts { get; } = new();

    /// <summary>收到的权限应答 (requestId, optionId)；optionId=null 表示用户拒绝。</summary>
    public List<(string? RequestId, string? OptionId)> PermissionAnswers { get; } = new();

    /// <summary>每次 POST /sessions 带的 resume 锚点（引擎侧会话 id），按到达序；null = 该次是新建而非恢复。</summary>
    public List<string?> Resumes { get; } = new();

    /// <summary>实收请求轨迹（诊断用）。空轨迹 = 宿主根本没连到本假身——与「被测代码坏了」是两回事。</summary>
    public List<string> RequestLog { get; } = new();

    public string RequestLogText
    {
        get { lock (_gate) { return RequestLog.Count == 0 ? "(0 条：宿主根本没连到假网关)" : string.Join(", ", RequestLog); } }
    }

    public FakeAgentGateway(int port)
    {
        _listener = new TcpListener(IPAddress.Loopback, port);
        try
        {
            _listener.Start();
        }
        catch (SocketException ex)
        {
            throw new InvalidOperationException(
                $"fake gateway 无法监听 127.0.0.1:{port}（本机可能有真边车在跑，先停掉再跑本用例）: {ex.Message}");
        }
        _ = Task.Run(LoopAsync);
    }

    private async Task LoopAsync()
    {
        while (true)
        {
            TcpClient client;
            try { client = await _listener.AcceptTcpClientAsync(); }
            catch { break; }   // Dispose
            _ = Task.Run(() => HandleAsync(client));
        }
    }

    private async Task HandleAsync(TcpClient client)
    {
        var keepOpenForSse = false;
        try
        {
            client.NoDelay = true;
            var stream = client.GetStream();
            var request = await ReadRequestAsync(stream);
            if (request == null) { client.Close(); return; }
            var (method, path, body) = request.Value;
            lock (_gate) RequestLog.Add(method + " " + path);
            keepOpenForSse = await DispatchAsync(method, path, body, stream, client);
        }
        catch { /* 客户端断开（取消/释放会话）：正常路径 */ }
        finally { if (!keepOpenForSse) { try { client.Close(); } catch { } } }
    }

    /// <summary>读一条请求（请求行 + 头 + Content-Length 指定的正文）。连接已关返回 null。</summary>
    private static async Task<(string Method, string Path, string Body)?> ReadRequestAsync(NetworkStream stream)
    {
        var head = new MemoryStream();
        var buf = new byte[1];
        while (true)
        {
            var n = await stream.ReadAsync(buf);
            if (n == 0) return null;
            head.WriteByte(buf[0]);
            if (head.Length >= 4)
            {
                var a = head.GetBuffer();
                var len = (int)head.Length;
                if (a[len - 4] == (byte)'\r' && a[len - 3] == (byte)'\n' && a[len - 2] == (byte)'\r' && a[len - 1] == (byte)'\n') break;
            }
            if (head.Length > 64 * 1024) return null;   // 防御：头部异常大
        }
        var headText = Encoding.UTF8.GetString(head.ToArray());
        var lines = headText.Split("\r\n");
        var parts = lines[0].Split(' ');
        if (parts.Length < 2) return null;
        var contentLength = 0;
        foreach (var line in lines)
        {
            var idx = line.IndexOf(':');
            if (idx <= 0) continue;
            if (line.Substring(0, idx).Trim().Equals("Content-Length", StringComparison.OrdinalIgnoreCase))
                int.TryParse(line.Substring(idx + 1).Trim(), out contentLength);
        }
        var body = "";
        if (contentLength > 0)
        {
            var bodyBuf = new byte[contentLength];
            var read = 0;
            while (read < contentLength)
            {
                var n = await stream.ReadAsync(bodyBuf.AsMemory(read, contentLength - read));
                if (n == 0) break;
                read += n;
            }
            body = Encoding.UTF8.GetString(bodyBuf, 0, read);
        }
        return (parts[0], parts[1], body);
    }

    /// <summary>分发到各端点；返回 true 表示这条连接要留给 SSE 继续持有。</summary>
    private async Task<bool> DispatchAsync(string method, string path, string body, NetworkStream stream, TcpClient client)
    {
        if (method == "GET" && path == "/health")
        {
            Interlocked.Increment(ref HealthCalls);
            await WriteJsonAsync(stream, """{"ok":true,"agents":["claude"],"sessionEngines":[{"id":"claude","displayName":"Claude Code","resume":true}]}""");
            return false;
        }
        if (method == "POST" && path == "/sessions")
        {
            Interlocked.Increment(ref CreateCalls);
            // 新会话没有历史（真实 gateway 的 /events 回放是**按会话**隔离的）：不清会把上一会话的
            // 帧（尤其 session_init / cancelled）重放给新订阅者，把宿主 UI 提前复位——#584 实测踩到。
            lock (_gate)
            {
                _frames.Clear();
                Resumes.Add(ExtractJsonString(body, "resume"));   // #592：恢复请求必须带引擎侧会话 id
            }
            await WriteJsonAsync(stream, """{"sessionId":"e2e-s1","engine":"claude"}""");
            return false;
        }
        var m = Regex.Match(path, @"^/sessions/([\w-]+)/(prompt|events|permission)$");
        if (m.Success && method == "POST" && m.Groups[2].Value == "prompt")
        {
            var text = ExtractJsonString(body, "text") ?? "";
            lock (_gate) Prompts.Add(text);
            Interlocked.Increment(ref PromptCalls);
            await WriteJsonAsync(stream, """{"ok":true}""");
            // prompt 受理后向 SSE 订阅者推流（真实链路里由 agent 子进程产生）
            if (Mode == "complete")
            {
                await SendSseAsync("""{"kind":"text_delta","arg":"\u4f60"}""");
                await SendSseAsync("""{"kind":"text_delta","arg":"\u597d"}""");
                await SendSseAsync("""{"kind":"done","arg":"\u4f60\u597d","seconds":2.5,"turns":1}""");
            }
            else if (Mode == "permission")
            {
                // 对齐真实 dsh/ACP 语义：上抛权限请求后**挂住**，等宿主 POST /permission 才续流
                await SendSseAsync("""{"kind":"text_delta","arg":"\u9700\u8981\u6388\u6743"}""");
                await SendSseAsync("""{"kind":"permission_request","arg":"write_file","requestId":"r1","options":[{"optionId":"allow","kind":"allow_once","name":"\u5141\u8bb8\u4e00\u6b21"},{"optionId":"deny","kind":"reject_once","name":"\u62d2\u7edd"}]}""");
            }
            else
            {
                await SendSseAsync("""{"kind":"text_delta","arg":"1"}""");
            }
            return false;
        }
        if (m.Success && method == "POST" && m.Groups[2].Value == "permission")
        {
            var rid = ExtractJsonString(body, "requestId");
            var oid = ExtractJsonString(body, "optionId");
            lock (_gate) PermissionAnswers.Add((rid, oid));
            Interlocked.Increment(ref PermissionCalls);
            await WriteJsonAsync(stream, """{"ok":true}""");
            // 应答到达 = 放行：续流式 + 终态
            await SendSseAsync("""{"kind":"text_delta","arg":"\u5df2\u6388\u6743"}""");
            await SendSseAsync("""{"kind":"done","arg":"\u5df2\u6388\u6743","seconds":1.0,"turns":1}""");
            return false;
        }
        if (m.Success && method == "GET" && m.Groups[2].Value == "events")
        {
            await WriteSseHeadersAsync(stream);
            string[] replay;
            lock (_gate)
            {
                _sse?.Dispose();
                _sseClient = client;
                _sse = new StreamWriter(stream, new UTF8Encoding(false)) { AutoFlush = true };
                if (_frames.Count == 0) _frames.Add("""{"kind":"session_init","arg":"e2e-engine-sid"}""");
                replay = _frames.ToArray();   // 订阅前已产生的事件全量回放
            }
            foreach (var frame in replay)
            {
                await _sse.WriteAsync("data: " + frame + "\n\n");
            }
            await _sse.FlushAsync();
            return true;   // 连接留给 SSE，由 CloseSse/Dispose 关闭
        }
        // 释放会话：路径是 /sessions/{id}（没有第三段），正则要单独一条
        if (method == "DELETE" && Regex.IsMatch(path, @"^/sessions/[\w-]+$"))
        {
            Interlocked.Increment(ref DeleteCalls);
            await SendSseAsync("""{"kind":"cancelled"}""");
            CloseSse();
            await WriteJsonAsync(stream, """{"ok":true}""");
            return false;
        }
        await WriteJsonAsync(stream, """{"error":"not_found"}""", 404);
        return false;
    }

    private static async Task WriteJsonAsync(NetworkStream stream, string json, int status = 200)
    {
        var payload = Encoding.UTF8.GetBytes(json);
        var head = Encoding.ASCII.GetBytes(
            $"HTTP/1.1 {status} {(status == 200 ? "OK" : "Not Found")}\r\nContent-Type: application/json; charset=utf-8\r\n" +
            $"Content-Length: {payload.Length}\r\nConnection: close\r\n\r\n");
        await stream.WriteAsync(head);
        await stream.WriteAsync(payload);
        await stream.FlushAsync();
    }

    private static async Task WriteSseHeadersAsync(NetworkStream stream)
    {
        var head = Encoding.ASCII.GetBytes(
            "HTTP/1.1 200 OK\r\nContent-Type: text/event-stream; charset=utf-8\r\nCache-Control: no-cache\r\n\r\n");
        await stream.WriteAsync(head);
        await stream.FlushAsync();
    }

    /// <summary>从 JSON 正文取字符串字段（走 System.Text.Json：客户端把中文序列化成 \uXXXX 转义，
    /// 自己手搓取值会把转义原样带出来）。</summary>
    private static string? ExtractJsonString(string json, string key)
    {
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty(key, out var v) && v.ValueKind == System.Text.Json.JsonValueKind.String)
                return v.GetString();
        }
        catch { /* 坏 JSON：视为没有该字段 */ }
        return null;
    }

    /// <summary>事件入缓冲并向当前 SSE 订阅连接写一帧（无订阅者时只入缓冲，订阅建立时回放）。</summary>
    private async Task SendSseAsync(string frame)
    {
        StreamWriter? writer;
        lock (_gate)
        {
            _frames.Add(frame);
            writer = _sse;
        }
        if (writer == null) return;
        try
        {
            await writer.WriteAsync("data: " + frame + "\n\n");
            await writer.FlushAsync();
        }
        catch { /* 订阅方已断（取消路径先断订阅）：忽略 */ }
    }

    private void CloseSse()
    {
        lock (_gate)
        {
            try { _sse?.Dispose(); } catch { }
            _sse = null;
            try { _sseClient?.Close(); } catch { }
            _sseClient = null;
        }
    }

    public void Dispose()
    {
        CloseSse();
        try { _listener.Stop(); } catch { }
    }
}
