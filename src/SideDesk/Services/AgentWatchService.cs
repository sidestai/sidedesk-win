using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace SideDesk.Services;

/// <summary>外部 AI 编程工具的会话运行状态。</summary>
public enum AgentSessionStatus
{
    /// <summary>任务正在执行（hook 活动事件，或尾部消息处于工具调用进行中且近期有活动）。</summary>
    Running,
    /// <summary>会话存在但长时间无活动、回合未收尾（待处理）。</summary>
    Idle,
    /// <summary>回合已收尾（jsonl TurnEnded 或 hook Stop/QueryEnd/SessionEnd）= 已完成。</summary>
    Completed,
    /// <summary>所属平台应用进程未启动。</summary>
    AppOffline
}

/// <summary>外部 AI 编程工具的一条会话（任务）快照。</summary>
public sealed class AgentSession
{
    /// <summary>平台显示名（如 Qoder CN）。</summary>
    public string Platform = "";
    /// <summary>平台稳定标识（如 qoder-cn，hook 覆盖按它定位）。</summary>
    public string PlatformId = "";
    /// <summary>会话唯一标识（平台内的会话 id）。</summary>
    public string SessionId = "";
    /// <summary>会话标题（首条用户消息摘要）。</summary>
    public string Title = "";
    /// <summary>项目显示名（项目路径末段）。</summary>
    public string ProjectName = "";
    /// <summary>项目完整路径（行点击打开目录用）。</summary>
    public string ProjectPath = "";
    /// <summary>运行状态。</summary>
    public AgentSessionStatus Status;
    /// <summary>最近活动时间（本地时间）。</summary>
    public DateTime LastActivity;
}

/// <summary>外部 AI 编程工具的一个项目聚合（#877）：同平台同项目路径的会话归一行，卡片按项目展示。</summary>
public sealed class AgentProject
{
    /// <summary>平台显示名（如 Qoder CN）。</summary>
    public string Platform = "";
    /// <summary>平台稳定标识。</summary>
    public string PlatformId = "";
    /// <summary>项目显示名：默认项目路径末段；末段为纯时间戳时优先取最近会话标题（ai-title，#877）。</summary>
    public string ProjectName = "";
    /// <summary>项目完整路径（行点击打开目录、跟踪键组成）。</summary>
    public string ProjectPath = "";
    /// <summary>运行中的会话数（运行态徽标数字）。</summary>
    public int RunningCount;
    /// <summary>已完成的会话数（完成态徽标数字）。</summary>
    public int CompletedCount;
    /// <summary>该项目会话总数。</summary>
    public int TotalCount;
    /// <summary>最近活动时间（取所属会话最大值）。</summary>
    public DateTime LastActivity;
    /// <summary>聚合状态：有运行中→运行中；否则有已完成→已完成；全离线→离线；否则空闲。</summary>
    public AgentSessionStatus Status;
    /// <summary>徽标数字：运行态取运行数，完成态取完成数，其余为 0（运行数）。</summary>
    public int BadgeCount => Status == AgentSessionStatus.Completed ? CompletedCount : RunningCount;
}

/// <summary>平台检测信息（供 Hook 管理器界面展示）。</summary>
/// <param name="Id">稳定标识。</param>
/// <param name="DisplayName">显示名。</param>
/// <param name="IsInstalled">本机是否已安装该产品。</param>
/// <param name="HookInstalled">是否已安装本工具的 Hook。</param>
/// <param name="HookSupported">是否支持一键安装 Hook。</param>
public sealed record AgentPlatformInfo(string Id, string DisplayName, bool IsInstalled, bool HookInstalled, bool HookSupported);

/// <summary>
/// 外部 AI 编程工具会话监视服务（#877，进程级单例）：混合架构 ——
/// **hook 推送**负责实时状态（各平台 Hook 把事件 POST 到内置 HTTP 服务的 /agent-event，
/// 经 <see cref="ApplyHookEvent"/> 写入状态覆盖），**jsonl 轮询**负责会话发现/标题/兜底。
/// 快照有变化时经 <see cref="Changed"/> 广播（后台线程触发，UI 侧需自行切回 Dispatcher）。
///
/// <para><b>按需轮询</b>：首个订阅者出现才起定时器（3 秒），最后一个订阅者退订即停 ——
/// 没有 AGENT 卡片时零开销。状态覆盖与轮询的对账：hook 事件时间 ≥ jsonl 更新时间时覆盖生效，
/// 否则以更新的 jsonl 为准（防陈旧覆盖 lingering）。</para>
/// </summary>
public sealed class AgentWatchService : IDisposable
{
    private const int IntervalMs = 3000;
    private const int TotalLimit = 60;
    private static readonly TimeSpan OverrideTtl = TimeSpan.FromHours(1);

    private readonly IReadOnlyList<AgentPlatform> _platforms;
    private readonly object _gate = new();
    private Timer? _timer;
    private Action? _changed;
    private int _scanning; // Interlocked 防重入：上一轮未回来则放弃本轮
    private int _hooksSynced; // 存量 Hook 对齐只跑一次（#899）：首个 hook 推送触发，后台执行

    // hook 实时状态覆盖：key=(平台id, 会话id)，value=(状态, 事件时间)
    private readonly Dictionary<(string, string), (AgentSessionStatus Status, DateTime Time)> _overrides = new();

    /// <summary>最近一次快照（运行中在前，其余按最近活动倒序）。</summary>
    public IReadOnlyList<AgentSession> Sessions { get; private set; } = Array.Empty<AgentSession>();

    /// <summary>最近一次全量扫描（同序但不截断）；项目聚合与管理面全量取数的来源。</summary>
    public IReadOnlyList<AgentSession> AllSessions { get; private set; } = Array.Empty<AgentSession>();

    /// <summary>最近一次全量项目聚合（运行中在前，其余按最近活动倒序，不截断）；管理面按平台列全量项目用。</summary>
    public IReadOnlyList<AgentProject> AllProjects { get; private set; } = Array.Empty<AgentProject>();

    /// <summary>项目跟踪键（平台id:项目路径）：管理面勾选集合与卡片过滤共用的稳定标识。</summary>
    public static string ProjectKey(AgentProject p) => $"{p.PlatformId}:{p.ProjectPath}";

    /// <summary>
    /// 卡片应显示的项目：<paramref name="tracked"/> 为 null（未配置）时给全部项目（存量卡片显示全部）；
    /// 否则只给勾选者，保持运行中在前的排序。
    /// </summary>
    public IReadOnlyList<AgentProject> ProjectsForCard(IReadOnlyList<string>? tracked)
    {
        if (tracked == null) return AllProjects.Take(TotalLimit).ToList();
        var set = new HashSet<string>(tracked);
        return AllProjects.Where(p => set.Contains(ProjectKey(p))).Take(TotalLimit).ToList();
    }

    /// <summary>由组合根构造（<see cref="Composition.AppBootstrap"/>）；平台清单数据驱动（随包+用户覆盖 JSON），测试可注入替身平台。</summary>
    internal AgentWatchService(IEnumerable<AgentPlatform>? platforms = null)
    {
        _platforms = (platforms ?? AgentPlatformCatalog.Load()).ToList();
    }

    /// <summary>检测到的平台清单（含未安装者，界面据此渲染安装按钮）。</summary>
    public IReadOnlyList<AgentPlatformInfo> Platforms
    {
        get
        {
            var list = new List<AgentPlatformInfo>();
            foreach (var p in _platforms)
            {
                bool installed = p.IsInstalled;
                list.Add(new AgentPlatformInfo(p.Id, p.DisplayName, installed,
                    installed && p.HookSupported && p.HookInstalled, p.HookSupported));
            }
            return list;
        }
    }

    /// <summary>为指定平台安装 Hook（合并写入其 settings.json，保留其余键）。</summary>
    public bool InstallHook(string platformId)
        => _platforms.FirstOrDefault(p => p.Id == platformId)?.InstallHook() ?? false;

    /// <summary>卸载指定平台的 Hook（仅移除本工具标记的条目）。</summary>
    public bool UninstallHook(string platformId)
        => _platforms.FirstOrDefault(p => p.Id == platformId)?.UninstallHook() ?? false;

    /// <summary>对所有已安装 Hook 的平台做存量事件对齐（#899）：清掉旧版本残留的已移除事件订阅。
    /// 各平台内部已捕获异常并跳过未安装者；无变化不写盘。</summary>
    public void SyncInstalledHooks()
    {
        foreach (var p in _platforms) p.SyncHookEvents();
    }

    /// <summary>
    /// 接收 hook 推送（HTTP /agent-event 调用）：按事件名映射运行态写入覆盖，并立即触发一次扫描对账。
    /// 收尾类事件（Stop/QueryEnd/SessionEnd）→ 已完成；其余活动类事件 → 运行中。
    /// </summary>
    public void ApplyHookEvent(string platformId, string sessionId, string eventName)
    {
        if (string.IsNullOrEmpty(platformId) || string.IsNullOrEmpty(sessionId)) return;
        // 存量自愈（#899）：升级前安装的 Hook 仍带已移除事件（PreToolUse 等）的标记条目，
        // 会持续推送冗余事件；收到首个推送时后台对齐一次磁盘清单（不阻塞 HTTP 响应线程）。
        if (Interlocked.Exchange(ref _hooksSynced, 1) == 0)
            Task.Run(SyncInstalledHooks);
        var status = eventName is "Stop" or "QueryEnd" or "SessionEnd"
            ? AgentSessionStatus.Completed
            : AgentSessionStatus.Running;
        lock (_gate)
        {
            _overrides[(platformId, sessionId)] = (status, DateTime.Now);
        }
        ScanOnce();
    }

    /// <summary>快照变化事件：首个订阅者触发立即扫描并起轮询，最后一个退订者停止轮询。</summary>
    public event Action? Changed
    {
        add
        {
            lock (_gate)
            {
                bool first = _changed == null;
                _changed += value;
                if (first)
                {
                    ScanOnce();
                    _timer ??= new Timer(_ => ScanOnce(), null, IntervalMs, IntervalMs);
                }
            }
        }
        remove
        {
            lock (_gate)
            {
                _changed -= value;
                if (_changed == null)
                {
                    _timer?.Dispose();
                    _timer = null;
                }
            }
        }
    }

    private void ScanOnce()
    {
        if (Interlocked.Exchange(ref _scanning, 1) == 1) return;
        try
        {
            var all = new List<AgentSession>();
            foreach (var p in _platforms)
            {
                try { all.AddRange(p.Scan()); }
                catch (Exception ex)
                {
                    Framework.RuntimeLog.Warn("agent.watch", $"平台 {p.DisplayName} 扫描失败：{ex.Message}");
                }
            }

            var now = DateTime.Now;
            lock (_gate)
            {
                // 对账：jsonl 比 hook 更新则丢弃覆盖；过期覆盖清理
                foreach (var s in all)
                {
                    var key = (s.PlatformId, s.SessionId);
                    if (!_overrides.TryGetValue(key, out var ov)) continue;
                    if (s.Status == AgentSessionStatus.AppOffline) { _overrides.Remove(key); continue; }
                    if (ov.Time >= s.LastActivity) s.Status = ov.Status;
                    else _overrides.Remove(key);
                }
                foreach (var key in _overrides.Where(kv => now - kv.Value.Time > OverrideTtl).Select(kv => kv.Key).ToList())
                    _overrides.Remove(key);
            }

            var ordered = all
                .OrderByDescending(s => s.Status == AgentSessionStatus.Running)
                .ThenByDescending(s => s.LastActivity)
                .ToList();
            AllSessions = ordered;
            AllProjects = Aggregate(ordered);
            var snapshot = ordered.Take(TotalLimit).ToList();

            if (SameSnapshot(Sessions, snapshot)) return;
            Sessions = snapshot;
            _changed?.Invoke();
        }
        catch (Exception ex)
        {
            Framework.RuntimeLog.Warn("agent.watch", $"会话轮询失败：{ex.Message}");
        }
        finally { Interlocked.Exchange(ref _scanning, 0); }
    }

    /// <summary>按（平台id, 项目路径）把会话聚合成项目；运行中在前、其次已完成，其余按最近活动倒序。</summary>
    private static IReadOnlyList<AgentProject> Aggregate(IReadOnlyList<AgentSession> sessions)
    {
        var groups = new Dictionary<string, List<AgentSession>>();
        foreach (var s in sessions)
        {
            string key = $"{s.PlatformId}:{s.ProjectPath}";
            if (!groups.TryGetValue(key, out var list))
            {
                list = new List<AgentSession>();
                groups[key] = list;
            }
            list.Add(s);
        }

        var projects = new List<AgentProject>();
        foreach (var list in groups.Values)
        {
            var first = list[0];
            int running = list.Count(s => s.Status == AgentSessionStatus.Running);
            int completed = list.Count(s => s.Status == AgentSessionStatus.Completed);
            int offline = list.Count(s => s.Status == AgentSessionStatus.AppOffline);
            projects.Add(new AgentProject
            {
                Platform = first.Platform,
                PlatformId = first.PlatformId,
                ProjectName = ProjectDisplayName(list),
                ProjectPath = first.ProjectPath,
                RunningCount = running,
                CompletedCount = completed,
                TotalCount = list.Count,
                LastActivity = list.Max(s => s.LastActivity),
                Status = running > 0 ? AgentSessionStatus.Running
                    : completed > 0 ? AgentSessionStatus.Completed
                    : offline == list.Count ? AgentSessionStatus.AppOffline
                    : AgentSessionStatus.Idle
            });
        }
        return projects
            .OrderByDescending(p => p.RunningCount > 0)
            .ThenByDescending(p => p.CompletedCount > 0)
            .ThenByDescending(p => p.LastActivity)
            .ToList();
    }

    /// <summary>
    /// 项目显示名（#877）：文件夹名是纯时间戳（如 WorkBuddy 工作区 2026-11-13-21-30-25）时，
    /// 优先取组内最近一条有标题会话的标题（ai-title）；否则保留文件夹名（Qoder/Claude 的真实项目名）。
    /// 组已按「运行中→最近活动」排序，故首个非空标题即最近会话标题。跟踪键用 ProjectPath，不受显示名影响。
    /// </summary>
    private static string ProjectDisplayName(List<AgentSession> ordered)
    {
        string folder = ordered[0].ProjectName;
        if (!IsTimestampName(folder)) return folder;
        foreach (var s in ordered)
            if (s.Title.Length > 0) return s.Title;
        return folder;
    }

    /// <summary>纯时间戳目录名判定：只含数字与日期分隔符且数字位 ≥ 8（YYYYMMDD），避免误伤普通数字目录。</summary>
    private static bool IsTimestampName(string name)
    {
        if (name.Length == 0) return false;
        int digits = 0;
        foreach (char c in name)
        {
            if (c >= '0' && c <= '9') { digits++; continue; }
            if (c is '-' or '_' or '.' or ':' or ' ' or 'T' or 't') continue;
            return false;
        }
        return digits >= 8;
    }

    private static bool SameSnapshot(IReadOnlyList<AgentSession> a, IReadOnlyList<AgentSession> b)
    {
        if (a.Count != b.Count) return false;
        for (int i = 0; i < a.Count; i++)
        {
            if (a[i].Platform != b[i].Platform || a[i].SessionId != b[i].SessionId
                || a[i].Status != b[i].Status || a[i].Title != b[i].Title
                || a[i].LastActivity != b[i].LastActivity)
                return false;
        }
        return true;
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _timer?.Dispose();
            _timer = null;
            _changed = null;
        }
    }
}