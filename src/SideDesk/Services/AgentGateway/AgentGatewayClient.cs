using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace SideDesk.Services.AgentGateway;

/// <summary>
/// Agent 网关边车客户端（#65）：拉起 gateway/（Node+TS ≥7，零运行时依赖，node 24 原生跑 .ts）
/// 子进程并经 HTTP+SSE 通信。路由与三通道（ACP/MCP/CLI）调用逻辑的唯一事实源在边车
/// （gateway/src/registry.ts 等），本类只负责：进程生命周期 / 探活 / 任务下发 / SSE 事件接收 /
/// 人话通知映射（NotificationService）。
/// 语音桥：LooksLikeTask 为本地廉价前缀检查（前缀清单与边车同读 tuning.json router.taskPrefixes，
/// ADR-0013 后不再各写一份硬编码），命中才下发不粘贴。
/// 契约（事件 kind / SSE 前缀 / chat 提供商）：GatewayContract.cs 由 gateway/tools/gen-contract.ts
/// 从 TS 侧生成，CI 校验漂移——本文件不再出现这些字符串字面量。
/// </summary>
public static partial class AgentGatewayClient
{
    /// <summary>边车端口（tuning.json gateway.port）。**快照**而非逐次读取：HttpClient 基址与
    /// spawn 参数必须永远是同一个值——逐次读 Tuning 会在会话中途改配置时出现
    /// "探活旧端口 / 拉起到新端口"的错配（ADR-0013）。改端口重启生效，与边车端口必填制一致。</summary>
    private static readonly int Port = Framework.Tuning.Int("gateway", "port", 19701);

    /// <summary>边车事件（与 gateway/src/channels/cli.ts 的 AgentEvent 一一对应）。</summary>
    public sealed record AgentEvent(string Kind, string? Arg, double? Seconds, int Turns = 0);

    /// <summary>/dispatch 响应携带的路由决策（供"已路由到 X"通知）。</summary>
    public sealed record DispatchDecision(string AgentId, string DisplayName, string ChannelKind);

    private static readonly HttpClient Http = new()
    {
        BaseAddress = new Uri($"http://127.0.0.1:{Port}"),
        Timeout = TimeSpan.FromSeconds(10),
    };
    private static Process? _sidecar;
    private static readonly SemaphoreSlim _ensureGate = new(1, 1);
    private static int _ensureFailed; // 环境不支持（无 node 等）时本进程内不再反复尝试

    // 与边车同源的本地检查：两侧都读 tuning.json 的 router.taskPrefixes（ADR-0013 单源），
    // 决定语音文本"路由下发"还是"照常粘贴"；必须廉价（此刻边车可能未启动）
    private static string[] TaskPrefixes =>
        Framework.Tuning.Strings("router", "taskPrefixes", new[] { "任务 ", "任务:", "任务：" });

    /// <summary>语音文本是否携带任务前缀。</summary>
    public static bool LooksLikeTask(string? text)
    {
        var t = (text ?? "").TrimStart();
        return TaskPrefixes.Any(p => t.StartsWith(p, StringComparison.OrdinalIgnoreCase));
    }

    // ---------- 任务级 API Key 临时注入（#67） ----------

    /// <summary>
    /// 剥离任务开头的 provider 方括号令牌：`[deepseek] 修复bug` → (deepseek, 修复bug)。
    /// 无令牌返回 (null, 原文)。令牌须紧跟"任务"前缀之后（语音链路先剥前缀再至此）。
    /// </summary>
    internal static (string? Provider, string Task) ExtractProviderToken(string taskText)
    {
        var m = System.Text.RegularExpressions.Regex.Match(taskText.TrimStart(), @"^\[([A-Za-z0-9_-]{1,32})\]\s*");
        return m.Success
            ? (m.Groups[1].Value.ToLowerInvariant(), taskText.TrimStart()[m.Length..].Trim())
            : (null, taskText.Trim());
    }

    /// <summary>
    /// provider → 注入子进程的环境变量映射（纯函数）。deepseek 特化三套通路：
    /// DEEPSEEK_API_KEY（原生）+ ANTHROPIC_BASE_URL/AUTH_TOKEN（Anthropic 兼容端点，claude CLI 官方 env）
    /// + OPENAI_BASE_URL/API_KEY（OpenAI 兼容，codex 等）。未知 provider 回退 {ID大写}_API_KEY。
    /// </summary>
    internal static System.Collections.Generic.Dictionary<string, string> BuildProviderEnv(string providerId, string apiKey)
    {
        var env = new System.Collections.Generic.Dictionary<string, string>();
        switch (providerId)
        {
            case "deepseek":
                env["DEEPSEEK_API_KEY"] = apiKey;
                env["ANTHROPIC_BASE_URL"] = "https://api.deepseek.com/anthropic";
                env["ANTHROPIC_AUTH_TOKEN"] = apiKey;
                env["ANTHROPIC_MODEL"] = "deepseek-flash"; // V4.1-Flash 现行 ID（deepseek-chat 已退役）
                env["OPENAI_BASE_URL"] = "https://api.deepseek.com/v1";
                env["OPENAI_API_KEY"] = apiKey;
                break;
            case "openai":
                env["OPENAI_API_KEY"] = apiKey;
                break;
            case "anthropic":
                env["ANTHROPIC_API_KEY"] = apiKey;
                break;
            case "google":
                env["GEMINI_API_KEY"] = apiKey;
                env["GOOGLE_API_KEY"] = apiKey;
                break;
            case "qwen":
                env["DASHSCOPE_API_KEY"] = apiKey;
                break;
            case "glm":
                env["ZHIPUAI_API_KEY"] = apiKey;
                env["GLM_API_KEY"] = apiKey;
                break;
            case "kimi":
                env["MOONSHOT_API_KEY"] = apiKey;
                break;
            case "groq":
                env["GROQ_API_KEY"] = apiKey;
                break;
            case "xai":
                env["XAI_API_KEY"] = apiKey;
                break;
            case "mistral":
                env["MISTRAL_API_KEY"] = apiKey;
                break;
            default:
                env[providerId.ToUpperInvariant() + "_API_KEY"] = apiKey;
                break;
        }
        return env;
    }

    /// <summary>
    /// 组装任务的下发载荷（#69 双路径）：剥离 provider 令牌后——
    /// env：仅显式点名 provider 时构建（agent 路径的进程环境注入，会把 claude CLI 指向该 provider）；
    /// chat：chat 路径的 API 凭据（默认 provider deepseek，本地密钥库无 key 则为 null）。
    /// 密钥仅在 127.0.0.1 请求体内短暂经过；模型名由边车提供商表决定（deepseek → deepseek-flash）。
    /// </summary>
    internal static (string TaskText, System.Collections.Generic.Dictionary<string, string>? Env,
        System.Collections.Generic.Dictionary<string, object?>? Chat) BuildDispatchPayload(string rawTaskText)
    {
        var (provider, task) = ExtractProviderToken(rawTaskText);

        // agent 路径：仅显式点名时注入（避免默认把 claude CLI 重定向到第三方端点）
        System.Collections.Generic.Dictionary<string, string>? env = null;
        if (provider != null)
        {
            var key = Composition.AppContainer.Resolve<AIConfigService>().GetApiKeyFor(provider);
            if (!string.IsNullOrEmpty(key)) env = BuildProviderEnv(provider, key);
            else Framework.RuntimeLog.Info("[AgentGateway] provider " + provider + " has no local key, dispatch without env");
        }

        // chat 路径：用语音面板当前选中的模型（#71）；显式 [provider] 令牌优先。
        // 内置模型只传 provider+key（模型/基址以网关提供商表为准，避免宿主预设过期值覆盖）；
        // 自定义网关（Region=custom）与中转预设（Region=relay，#674）传 baseUrl+model——
        // 边车提供商表不认识它们，须凭这两项放行（chat.ts:69）。
        var cfg = Composition.AppContainer.Resolve<AIConfigService>().GetConfig();
        var chatProvider = provider ?? cfg.SelectedModelId ?? "deepseek";
        var chatKey = Composition.AppContainer.Resolve<AIConfigService>().GetApiKeyFor(chatProvider);
        System.Collections.Generic.Dictionary<string, object?>? chat = null;
        if (!string.IsNullOrEmpty(chatKey))
        {
            chat = new System.Collections.Generic.Dictionary<string, object?> { ["provider"] = chatProvider, ["apiKey"] = chatKey };
            var def = Composition.AppContainer.Resolve<AIConfigService>().SupportedModels.Find(m => m.Id == chatProvider);
            var isGateway = def != null && (def.Region is "custom" or "relay" || chatProvider.StartsWith("custom", StringComparison.OrdinalIgnoreCase));
            if (isGateway && def != null)
            {
                if (!string.IsNullOrEmpty(def.ApiBaseUrl)) chat["baseUrl"] = def.ApiBaseUrl;
                // 模型取当前生效值（CustomModelId 非空优先，#507「全部 chat 路径」的口径）：
                // 边车对未知 provider 要求 model 非空才放行，且用户模型级选中的正是要用的那个
                var effectiveModel = Composition.AppContainer.Resolve<AIConfigService>().GetEffectiveModelId(def);
                if (!string.IsNullOrEmpty(effectiveModel)) chat["model"] = effectiveModel;
            }
        }
        return (task, env, chat);
    }

    /// <summary>最近一次 /dispatch 的分类来源摘要（#432 诊断面）：如 "jev(conf=0.82,jev)"。</summary>
    public static string? LastClassify { get; private set; }

    /// <summary>最近一次 /dispatch 实际入段的键清单（逗号分隔，#432 诊断面）。</summary>
    public static string? LastSections { get; private set; }

    /// <summary>网关 LLM 调用观测（#432）：GET /llm-calls?n= → 原始 JSON（含提供商/用量/延迟）。
    /// 仅做客户端封装，UI 呈现留待诊断页（issue 明示「至少先接进 C# 客户端」）。</summary>
    public static async Task<string?> FetchLlmCallsAsync(int n = 20, CancellationToken ct = default)
    {
        try
        {
            using var resp = await Http.GetAsync($"/llm-calls?n={n}", ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return null;
            return await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Framework.RuntimeLog.Warn("AgentGateway", $"[#432] 拉取 llm-calls 失败: {ex.Message}");
            return null;
        }
    }

    private static async Task<bool> HealthAsync(int timeoutMs = 600)
    {
        try
        {
            using var cts = new CancellationTokenSource(timeoutMs);
            using var resp = await Http.GetAsync("/health", cts.Token);
            return resp.IsSuccessStatusCode;
        }
        catch (Exception ex)
        {
            // 静默吞掉的失败会让「边车没起」与「边车起了但连不上」外观相同——#584 排查时
            // 正因为没有这行，才只能靠外部抓包与进程快照倒推。探活本身廉价，失败必留痕。
            Framework.RuntimeLog.Info($"[AgentGateway] 探活失败（{timeoutMs}ms 预算）: {ex.GetType().Name}: {ex.Message}");
            return false;
        }
    }

    /// <summary>确保边车在跑：探活 → 失败则拉起（node 解析复用 EnvScanService 的 PATH 扫描）→ 轮询探活。</summary>
    public static async Task<bool> EnsureSidecarAsync()
    {
        if (await HealthAsync()) return true;
        if (Interlocked.CompareExchange(ref _ensureFailed, 0, 0) != 0) return false;
        await _ensureGate.WaitAsync();
        try
        {
            if (await HealthAsync()) return true;
            var node = ResolveNode();
            var serverTs = FindServerTs();
            if (node == null || serverTs == null)
            {
                Framework.RuntimeLog.Info("[AgentGateway] sidecar not startable: node=" + (node != null) + " server=" + (serverTs != null));
                Interlocked.Exchange(ref _ensureFailed, 1);
                return false;
            }
            var psi = new ProcessStartInfo
            {
                FileName = node,
                Arguments = $"\"{serverTs}\" --port {Port}",
                UseShellExecute = false,
                CreateNoWindow = true,
                WorkingDirectory = Path.GetDirectoryName(serverTs)!,
            };
            // 数据层目录注入（#78）：边车与宿主读同一份 prompts/tuning.json，两侧参数保持一致
            psi.Environment["SD_RESOURCES_DIR"] = Framework.Tuning.ResourcesDir;
            // 分类链顶两级端点（#433）：此前仅边车进程环境变量可达，宿主从不注入——分类链 ①②级对终端用户实际不可用。
            // tuning.json 配置（热改），空值不注入=维持现状；注入后边车 jev.ts/openjev.ts 自行启用。
            var jev = Framework.Tuning.String("classify", "jevEndpoints.jev", "");
            if (!string.IsNullOrWhiteSpace(jev)) psi.Environment["JEV_ENDPOINT"] = jev;
            var openjev = Framework.Tuning.String("classify", "jevEndpoints.openjev", "");
            if (!string.IsNullOrWhiteSpace(openjev)) psi.Environment["OPENJEV_ENDPOINT"] = openjev;
            // 双保险之一：kill-on-close 作业兜底（宿主崩溃/被杀时内核回收边车及其子进程）；
            // 之二是 OnExit 的显式 Shutdown
            _sidecar = Process.Start(psi) ?? throw new InvalidOperationException("node 进程启动失败");
            SidecarReaper.Attach(_sidecar);
            for (var i = 0; i < 20; i++) // 最长 ~6s 等探活
            {
                await Task.Delay(300);
                if (await HealthAsync(1500)) return true;
            }
            // 超时必须清场（体检 bug：此前既不杀进程也不置失败位，下次 Start 覆盖句柄 →
            // 反复失败可堆出多个 node 孤儿）。不置永久失败闩：超时可能是冷启动慢，允许下次重试
            Framework.RuntimeLog.Info("[AgentGateway] sidecar health timeout, killing orphan");
            KillSidecar();
            return false;
        }
        finally { _ensureGate.Release(); }
    }

    /// <summary>杀掉并清空边车句柄（超时清场 / 退出回收共用）。</summary>
    private static void KillSidecar()
    {
        var p = Interlocked.Exchange(ref _sidecar, null);
        if (p == null) return;
        try { if (!p.HasExited) p.Kill(entireProcessTree: true); } catch { /* 已退出/权限不足：忽略 */ }
        try { p.Dispose(); } catch { }
    }

    /// <summary>应用退出时显式回收边车（App.OnExit 调用；kill-on-close 作业是崩溃路径的兜底，双保险）。</summary>
    public static void Shutdown() => KillSidecar();

    private static string? ResolveNode()
    {
        var pathDirs = (Environment.GetEnvironmentVariable("PATH") ?? "")
            .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return EnvScanService.ResolveOnPath(pathDirs, new[] { "node.exe", "node" });
    }

    /// <summary>定位边车入口：输出目录 gateway/（csproj Content 复制）→ 仓库根 gateway/（开发态兜底）。</summary>
    private static string? FindServerTs()
    {
        var candidates = new[]
        {
            Path.Combine(AppContext.BaseDirectory, "gateway", "src", "server.ts"),
            Path.Combine(FindRepoRoot(), "gateway", "src", "server.ts"),
        };
        return candidates.FirstOrDefault(File.Exists);
    }

    private static string FindRepoRoot()
    {
        var dir = AppContext.BaseDirectory;
        while (dir != null && !File.Exists(Path.Combine(dir, "SideDesk.slnx")))
            dir = Directory.GetParent(dir)?.FullName;
        return dir ?? AppContext.BaseDirectory;
    }

    /// <summary>
    /// 下发任务并订阅进度（#80：返回路由模式 "paste"/"chat"/"agent"；失败 null）：事件经 onEvent 上抛并同步映射为人话通知（routed/started/done/failed/cancelled）。
    /// 边车不可用/无可用 agent 返回 null 并已给出失败通知。
    /// </summary>
    public static async Task<string?> DispatchAsync(string rawText, Action<AgentEvent>? onEvent = null,
        CancellationToken ct = default)
    {
        try
        {
            if (!await EnsureSidecarAsync())
            {
                Notify(Framework.Lang.T("agent.task.gatewayUnavailable"), null);
                return null;
            }

            // 下发（#67/#69：[provider] 令牌 → 本地密钥 → agent 进程 env 注入 + chat API 凭据）
            var (taskText, injectEnv, chatCfg) = BuildDispatchPayload(rawText);
            string jobId; string mode; DispatchDecision? decision = null;
            var dispatchBody = new System.Collections.Generic.Dictionary<string, object?> { ["text"] = taskText };
            if (injectEnv != null) dispatchBody["env"] = injectEnv;
            if (chatCfg != null) dispatchBody["chat"] = chatCfg;
            using (var content = new StringContent(
                JsonSerializer.Serialize(dispatchBody), Encoding.UTF8, "application/json"))
            using (var resp = await Http.PostAsync("/dispatch", content, ct))
            {
                resp.EnsureSuccessStatusCode();
                using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
                var root = doc.RootElement;
                jobId = root.GetProperty("jobId").GetString()!;
                // 模式由边车分类决定（#69）：chat 路径没有 agent 决策（decision=null），不可据此判失败
                mode = root.TryGetProperty("mode", out var m) ? m.GetString() ?? "agent" : "agent";
                if (root.TryGetProperty("decision", out var d) && d.ValueKind == JsonValueKind.Object)
                    decision = new DispatchDecision(
                        d.GetProperty("agentId").GetString() ?? "",
                        d.GetProperty("displayName").GetString() ?? "",
                        d.GetProperty("channelKind").GetString() ?? "");
                // #432：classify/sections 此前被整体丢弃（与 #69 可观测意图脱节）——留存供诊断面消费并入日志
                if (root.TryGetProperty("classify", out var cls) && cls.ValueKind == JsonValueKind.Object)
                {
                    var src = cls.TryGetProperty("source", out var sv) ? sv.GetString() ?? "?" : "?";
                    var conf = cls.TryGetProperty("confidence", out var cv) && cv.TryGetDouble(out var cd) ? cd.ToString("0.00") : "?";
                    var gated = cls.TryGetProperty("jevGated", out var gv) && gv.ValueKind == JsonValueKind.True;
                    LastClassify = $"{src}(conf={conf}{(gated ? ",jev" : "")})";
                }
                if (root.TryGetProperty("sections", out var secs) && secs.ValueKind == JsonValueKind.Array)
                    LastSections = string.Join(",", secs.EnumerateArray().Select(x => x.GetString()));
                Framework.RuntimeLog.Info("AgentGateway", $"dispatch: mode={mode} classify={LastClassify ?? "-"} sections=[{LastSections ?? ""}]");
            }
            // 普通听写（#80 三分类）：不订阅、不通知——宿主拿到 "paste" 后照常粘贴/复制
            if (mode == "paste") return "paste";
            if (mode == "agent" && decision == null)
            {
                NotifyNoAgent();
                return null;
            }
            if (mode == "chat")
            {
                // chat：路由到本地选中的模型（#71 选择器）
                var chatProviderId = chatCfg != null && chatCfg.TryGetValue("provider", out var pv) && pv is string ps && ps.Length > 0
                    ? ps : "deepseek";
                var chatModelName = Composition.AppContainer.Resolve<AIConfigService>().SupportedModels
                    .Find(x => x.Id == chatProviderId)?.Name ?? chatProviderId;
                Notify(Framework.Lang.TF("agent.task.routed", chatModelName, "CHAT"), "route");
            }
            else
            {
                Notify(Framework.Lang.TF("agent.task.routed", decision!.DisplayName, decision.ChannelKind.ToUpperInvariant()), "route");
            }

            // SSE 订阅：帧前缀与事件 kind 名单都来自 GatewayContract（TS 侧生成，ADR-0013）
            AgentEvent? terminal = null;   // 终态记账（ADR-0018 缺口②/§7）
            string? endPayload = null;     // 终帧 event:end 的 result JSON（chat 答案全文，#431）
            using var sse = await Http.GetAsync($"/jobs/{jobId}", HttpCompletionOption.ResponseHeadersRead, ct);
            using var stream = await sse.Content.ReadAsStreamAsync(ct);
            using var reader = new StreamReader(stream, Encoding.UTF8);
            // 不用 EndOfStream 判定（CA2024：异步方法中它会同步阻塞等待数据）；ReadLineAsync 返回 null 即流结束
            while (true)
            {
                var line = await reader.ReadLineAsync(ct);
                if (line == null) break;
                if (!line.StartsWith(GatewayContract.SseDataPrefix)) continue;
                var payload = line[GatewayContract.SseDataPrefix.Length..].Trim();
                AgentEvent? ev = null;
                try
                {
                    var e = JsonDocument.Parse(payload).RootElement;
                    var kind = e.TryGetProperty("kind", out var k) ? k.GetString() : null;
                    if (kind == null) endPayload = payload;   // 终帧 result 无 kind（#431：此前被丢弃）
                    if (kind != null && GatewayContract.AgentEventKinds.Contains(kind))
                        ev = new AgentEvent(kind,
                            e.TryGetProperty("arg", out var a) ? a.GetString() : null,
                            e.TryGetProperty("seconds", out var s) && s.TryGetDouble(out var sec) ? sec : null,
                            e.TryGetProperty("turns", out var t) && t.TryGetInt32(out var tn) ? tn : 0);
                }
                catch { /* 非事件行忽略 */ }
                if (ev == null) continue;
                onEvent?.Invoke(ev);
                NotifyEvent(ev, jobId);
                if (ev.Kind is "done" or "failed" or "cancelled") terminal = ev;
            }

            // chat 答案可见面（#431）：语音提问经分类链走 LLM 后，答案全文在终帧 result——
            // 此前只报「任务完成 (Xs)」，用户永远看不到答案。此处接进通知正文（截长防刷屏）。
            if (terminal?.Kind == "done" && mode == "chat" && endPayload != null)
            {
                try
                {
                    var r = JsonDocument.Parse(endPayload).RootElement;
                    if (r.TryGetProperty("ok", out var okEl) && okEl.GetBoolean()
                        && r.TryGetProperty("result", out var ansEl) && ansEl.GetString() is { Length: > 0 } answer)
                        NotifyBody(Framework.Lang.T("agent.chatAnswerTitle"),
                            answer.Length > 300 ? answer[..300] + "…" : answer);
                }
                catch { } // 静默: 终帧非预期形状时答案缺位但不影响任务记账（done 通知已发，同 Notify 容错口径）
            }

            // 终态记账（ADR-0018 缺口②/§7 收口）：未达终态 = 边车半路死亡/流被掐 ——
            // 边界失败（调用方回落粘贴），绝不当成功
            var outcome = ClassifyOutcome(terminal);
            if (!outcome.Completed)
            {
                Framework.RuntimeLog.Info($"[AgentGateway] dispatch 未达终态: {outcome.Reason}");
                Notify(Framework.Lang.TF("agent.task.failed", outcome.Reason), null);
                return null;
            }
            return mode;
        }
        catch (Exception ex)
        {
            Framework.RuntimeLog.Info("[AgentGateway] dispatch error: " + ex.Message);
            Notify(Framework.Lang.TF("agent.task.failed", ex.Message), null);
            return null;
        }
    }

    /// <summary>
    /// 终态记账分类（ADR-0018 缺口②/§7 收口）：done = 达成；**cancelled = 用户主动停止，
    /// 也算正常收束**（语音链路不触发回落粘贴——尊重用户意图）；failed = 失败；
    /// **null（流结束没收到任何终态帧）= 边界失败** ——「流关闭即成功」是本类的历史缺陷
    /// （边车半路死亡被当成任务成功），模块侧已在 ModuleSidecarHost 机制化免疫
    /// （硬规则 2），这里补齐 gateway 侧同一课。
    /// </summary>
    internal static (bool Completed, string Reason) ClassifyOutcome(AgentEvent? terminal) => terminal switch
    {
        null => (false, "SSE 流结束未收到终态事件（done/failed/cancelled）"),
        { Kind: "done" } => (true, "done"),
        { Kind: "cancelled" } => (true, "cancelled"),
        { Kind: "failed" } => (false, "failed"),
        _ => (false, $"未知终态 {terminal!.Kind}"),
    };

    /// <summary>事件 → 人话通知：routed/started 简报；thinking/tool 折叠为进度更新（GroupId 复用同一条）；done/failed/cancelled 终态。</summary>
    private static void NotifyEvent(AgentEvent ev, string jobId)
    {
        switch (ev.Kind)
        {
            // 运行期通知（started/tool）挂「取消任务」按钮（#435）：点击 → 宿主 DELETE /jobs/:id → 边车杀通道
            case "started":
                Notify(Framework.Lang.T("agent.task.started"), "task", jobId);
                break;
            case "tool":
                Notify(Framework.Lang.TF("agent.task.tool", ev.Arg ?? ""), "task", jobId);
                break;
            case "thinking":
                // 文本块只在无更具体信息时有价值：v1 折叠不弹（避免刷屏），进 onEvent 由调用方决定展示
                break;
            case "done":
                Notify(Framework.Lang.TF("agent.task.done", ev.Seconds ?? 0), null);
                break;
            case "failed":
                Notify(Framework.Lang.TF("agent.task.failed", ev.Arg ?? "-"), null);
                break;
            case "cancelled":
                Notify(Framework.Lang.T("agent.task.cancelled"), null);
                break;
        }
    }

    /// <summary>
    /// noAgent 通知（#164 / ADR-0024）：正文写出**将要执行的具体命令**，按钮即确认。
    /// 找不到 npm 时不给按钮（装不了就是装不了），改为直说原因——不为"看起来有办法"而给一个点了必然失败的按钮。
    /// </summary>
    private static void NotifyNoAgent()
    {
        var npm = AgentCliInstaller.FindNpm();
        var command = npm == null ? null : AgentCliInstaller.BuildCommandLine(npm);
        try
        {
            Composition.AppContainer.Resolve<NotificationService>().Enqueue(new Models.NotificationPayload
            {
                Title = Framework.Lang.T("agent.task.noAgent"),
                Body = command == null
                    ? Framework.Lang.T("agent.install.noNpm")
                    : Framework.Lang.TF("agent.install.body", command),
                Timeout = 20,   // 带按钮的通知要留够读与点的时间
                Buttons = command == null ? null : new List<Models.NotificationAction>
                {
                    new()
                    {
                        Type = "install_agent_cli",
                        Label = Framework.Lang.T("agent.install.claude"),
                    },
                },
            });
        }
        catch { /* 通知层异常不影响任务执行 */ }
    }

    private static void Notify(string title, string? groupId, string? cancelJobId = null)
    {
        try
        {
            Composition.AppContainer.Resolve<NotificationService>().Enqueue(new Models.NotificationPayload
            {
                Title = title,
                GroupId = groupId,
                Timeout = groupId == null ? 8 : 15,
                Buttons = cancelJobId == null ? null : new System.Collections.Generic.List<Models.NotificationAction>
                {
                    new()
                    {
                        Type = "cancel_job",
                        Label = Framework.Lang.T("agent.task.cancel"),
                        Payload = new System.Collections.Generic.Dictionary<string, object> { ["jobId"] = cancelJobId },
                    },
                },
            });
        }
        catch { /* 通知层异常不影响任务执行 */ }
    }

    /// <summary>带正文通知（chat 答案可见面，#431）：Title+Body 双行，Timeout 同 route/task 档。</summary>
    private static void NotifyBody(string title, string body)
    {
        try
        {
            Composition.AppContainer.Resolve<NotificationService>().Enqueue(new Models.NotificationPayload
            {
                Title = title,
                Body = body,
                Timeout = 15,
            });
        }
        catch { } // 静默: 通知层异常不影响任务执行（与 Notify 同款容错，#431）
    }

    /// <summary>取消一次性任务（#435）：DELETE /jobs/:id → 边车中止通道子进程并推 cancelled 终帧。</summary>
    public static async Task<bool> CancelAsync(string jobId, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(jobId)) return false;
        try
        {
            using var resp = await Http.DeleteAsync($"/jobs/{jobId}", ct).ConfigureAwait(false);
            return resp.IsSuccessStatusCode;
        }
        catch (Exception ex)
        {
            Framework.RuntimeLog.Warn("AgentGateway", $"[#435] 取消任务失败: {ex.Message}");
            return false;
        }
    }
}
