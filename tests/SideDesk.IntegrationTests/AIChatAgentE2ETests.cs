using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using SideDesk.Services;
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
    /// 引擎探测挂载 → 记忆回选 → 显式切离清记忆 → 回合中取消（含 DELETE 释放）→ 回合统计 → 多轮复用会话。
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
            Assert.Contains(AgentTag, tags);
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

            // —— 8. 权限确认（#575）：边车上抛 permission_request → 确认条 → 选项回传 ——
            // 修复前这一路是静默丢弃：界面上没有任何入口，引擎一直等应答，回合永不结束。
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
        return bar == null ? null : Walk(bar);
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

        private Env(FakeAgentGateway gateway, FakeSeam seam, AIChatDialog dialog, Window host,
            AIConfigService aiConfig, string dirOverride)
        {
            Gateway = gateway;
            Seam = seam;
            Dialog = dialog;
            _host = host;
            _aiConfig = aiConfig;
            _dirOverride = dirOverride;
            _prevDirOverride = aiConfig.DirOverride;
            aiConfig.DirOverride = dirOverride;
        }

        public static Env New(string? agentEngineMemory = null)
        {
            EnsureThemeResources();
            var gateway = new FakeAgentGateway(Framework.Tuning.Int("gateway", "port", 19701));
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
            return new Env(gateway, seam, dialog, host, aiConfig, dir);
        }

        public void Dispose()
        {
            Gateway.Dispose();
            try { _host.Close(); } catch { }
            _aiConfig.DirOverride = _prevDirOverride;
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
/// 进程内 gateway 假身（HttpListener）：实现 AgentGatewayClient 会话链路用到的全部端点。
/// Mode=complete：prompt → text_delta×2 → done{seconds:2.5,turns:1}；
/// Mode=stall：prompt → text_delta×1 后挂住（等 DELETE 取消）；
/// Mode=permission：prompt → text_delta×1 → permission_request 后挂住（等 POST /permission 才续流）。
/// </summary>
internal sealed class FakeAgentGateway : IDisposable
{
    private readonly HttpListener _listener;
    private readonly object _gate = new();
    private StreamWriter? _sse;
    private readonly List<string> _frames = new();   // 事件全量缓冲：订阅晚到时回放（对齐真实 gateway 语义）

    public string Mode = "complete";
    public int HealthCalls, CreateCalls, PromptCalls, DeleteCalls, PermissionCalls;
    public List<string> Prompts { get; } = new();

    /// <summary>收到的权限应答 (requestId, optionId)；optionId=null 表示用户拒绝。</summary>
    public List<(string? RequestId, string? OptionId)> PermissionAnswers { get; } = new();

    public FakeAgentGateway(int port)
    {
        _listener = new HttpListener();
        _listener.Prefixes.Add($"http://127.0.0.1:{port}/");
        try
        {
            _listener.Start();
        }
        catch (HttpListenerException ex)
        {
            throw new InvalidOperationException(
                $"fake gateway 无法监听 127.0.0.1:{port}（本机可能有真边车在跑，先停掉再跑本用例）: {ex.Message}");
        }
        _ = Task.Run(LoopAsync);
    }

    private async Task LoopAsync()
    {
        while (_listener.IsListening)
        {
            HttpListenerContext ctx;
            try { ctx = await _listener.GetContextAsync(); }
            catch { break; }   // Dispose
            _ = Task.Run(() => HandleAsync(ctx));
        }
    }

    private async Task HandleAsync(HttpListenerContext ctx)
    {
        var req = ctx.Request;
        var res = ctx.Response;
        try
        {
            if (req.Url!.AbsolutePath == "/health" && req.HttpMethod == "GET")
            {
                Interlocked.Increment(ref HealthCalls);
                await WriteJsonAsync(res, """{"ok":true,"agents":["claude"],"sessionEngines":[{"id":"claude","displayName":"Claude Code"}]}""");
                return;
            }
            if (req.Url.AbsolutePath == "/sessions")
            {
                Interlocked.Increment(ref CreateCalls);
                await WriteJsonAsync(res, """{"sessionId":"e2e-s1","engine":"claude"}""");
                return;
            }
            var m = System.Text.RegularExpressions.Regex.Match(req.Url.AbsolutePath, @"^/sessions/([\w-]+)/(prompt|events)$");
            if (m.Success && req.HttpMethod == "POST" && m.Groups[2].Value == "prompt")
            {
                using var reader = new StreamReader(req.InputStream, Encoding.UTF8);
                using var doc = System.Text.Json.JsonDocument.Parse(await reader.ReadToEndAsync());
                var text = doc.RootElement.GetProperty("text").GetString() ?? "";
                lock (_gate) Prompts.Add(text);
                Interlocked.Increment(ref PromptCalls);
                await WriteJsonAsync(res, """{"ok":true}""");
                // prompt 受理后向 SSE 订阅者推流（真实链路里由 claude 子进程产生）
                if (Mode == "complete")
                {
                    await SendSseAsync("""{"kind":"text_delta","arg":"你"}""");
                    await SendSseAsync("""{"kind":"text_delta","arg":"好"}""");
                    await SendSseAsync("""{"kind":"done","arg":"你好","seconds":2.5,"turns":1}""");
                }
                else if (Mode == "permission")
                {
                    // 对齐真实 dsh/ACP 语义：上抛权限请求后**挂住**，等宿主 POST /permission 才续流
                    await SendSseAsync("""{"kind":"text_delta","arg":"需要授权"}""");
                    await SendSseAsync("""{"kind":"permission_request","arg":"write_file","requestId":"r1","options":[{"optionId":"allow","kind":"allow_once","name":"允许一次"},{"optionId":"deny","kind":"reject_once","name":"拒绝"}]}""");
                }
                else
                {
                    await SendSseAsync("""{"kind":"text_delta","arg":"1"}""");
                }
                return;
            }
            var mp = System.Text.RegularExpressions.Regex.Match(req.Url.AbsolutePath, @"^/sessions/([\w-]+)/permission$");
            if (mp.Success && req.HttpMethod == "POST")
            {
                using var preader = new StreamReader(req.InputStream, Encoding.UTF8);
                using var pdoc = System.Text.Json.JsonDocument.Parse(await preader.ReadToEndAsync());
                var rid = pdoc.RootElement.TryGetProperty("requestId", out var r) ? r.GetString() : null;
                var oid = pdoc.RootElement.TryGetProperty("optionId", out var o)
                    && o.ValueKind != System.Text.Json.JsonValueKind.Null ? o.GetString() : null;
                lock (_gate) PermissionAnswers.Add((rid, oid));
                Interlocked.Increment(ref PermissionCalls);
                // 应答到达 = 放行：续流式 + 终态（真实适配器收到应答后继续该回合）
                await SendSseAsync("""{"kind":"text_delta","arg":"已授权"}""");
                await SendSseAsync("""{"kind":"done","arg":"已授权","seconds":1.0,"turns":1}""");
                await WriteJsonAsync(res, """{"ok":true}""");
                return;
            }
            if (m.Success && req.HttpMethod == "GET" && m.Groups[2].Value == "events")
            {
                res.ContentType = "text/event-stream; charset=utf-8";
                res.Headers["Cache-Control"] = "no-cache";
                var writer = new StreamWriter(res.OutputStream, new UTF8Encoding(false)) { AutoFlush = true };
                string[] replay;
                lock (_gate)
                {
                    _sse = writer;
                    if (_frames.Count == 0) _frames.Add("""{"kind":"session_init","arg":"e2e-engine-sid"}""");
                    replay = _frames.ToArray();   // 订阅前已产生的事件全量回放
                }
                foreach (var frame in replay)
                {
                    await writer.WriteAsync("data: " + frame + "\n\n");
                }
                await writer.FlushAsync();
                return;   // 连接保持开，由 Dispose/取消方关闭
            }
            var md = System.Text.RegularExpressions.Regex.Match(req.Url.AbsolutePath, @"^/sessions/([\w-]+)$");
            if (md.Success && req.HttpMethod == "DELETE")
            {
                Interlocked.Increment(ref DeleteCalls);
                await SendSseAsync("""{"kind":"cancelled"}""");
                CloseSse();
                await WriteJsonAsync(res, """{"ok":true}""");
                return;
            }
            res.StatusCode = 404;
            res.Close();
        }
        catch
        {
            try { res.Close(); } catch { }
        }
    }

    private static async Task WriteJsonAsync(HttpListenerResponse res, string json)
    {
        res.ContentType = "application/json";
        var bytes = Encoding.UTF8.GetBytes(json);
        res.ContentLength64 = bytes.Length;
        await res.OutputStream.WriteAsync(bytes);
        res.Close();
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
            try { _sse?.BaseStream.Close(); } catch { }
            _sse = null;
        }
    }

    public void Dispose()
    {
        CloseSse();
        try { _listener.Stop(); } catch { }
        try { _listener.Close(); } catch { }
    }
}
