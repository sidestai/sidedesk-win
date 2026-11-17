using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using Newtonsoft.Json.Linq;

namespace SideDesk.Services;

/// <summary>
/// AI 编程平台抽象（#877，可插拔）：每个平台负责自己的「安装检测 / 会话扫描 / Hook 安装卸载」。
/// 会话扫描共用 <see cref="JsonlSessionScanner"/>（Qoder CN 与 Claude Code 同款 jsonl 转录格式）；
/// Hook 安装策略各平台不同（Qoder 原生 http 型、Claude command+curl 型、Codex 暂不支持）。
/// 具体平台为 internal，对外只经 <see cref="AgentWatchService"/> 暴露 <see cref="AgentPlatformInfo"/>。
/// </summary>
internal abstract class AgentPlatform
{
    /// <summary>平台稳定标识（hook URL 的 platform 参数、会话的 Platform 字段）。</summary>
    public abstract string Id { get; }

    /// <summary>显示名。</summary>
    public abstract string DisplayName { get; }

    /// <summary>用户级配置目录（如 ~/.qoder-cn）。</summary>
    protected abstract string ConfigDir { get; }

    /// <summary>进程名清单（用于存活判定）；为空表示不做进程判定（如 Claude 跑在 node 里无法可靠识别）。</summary>
    protected virtual string[] ProcessNames => Array.Empty<string>();

    /// <summary>是否支持一键安装 Hook（Codex 的 notify 机制不同，暂不支持）。</summary>
    public virtual bool HookSupported => true;

    /// <summary>是否已安装（配置目录存在）。</summary>
    public virtual bool IsInstalled => Directory.Exists(ConfigDir);

    /// <summary>会话转录目录。</summary>
    protected virtual string ProjectsDir => Path.Combine(ConfigDir, "projects");

    /// <summary>本平台 settings.json 路径。</summary>
    protected string SettingsPath => Path.Combine(ConfigDir, "settings.json");

    /// <summary>扫描近期会话（后台线程调用）。</summary>
    public virtual IReadOnlyList<AgentSession> Scan()
        => JsonlSessionScanner.Scan(ProjectsDir, ProcessNames, Id, DisplayName);

    /// <summary>是否已安装本产品的 SideDesk Hook（配置损坏/不可读时降级为 false，绝不抛崩界面）。</summary>
    public bool HookInstalled
    {
        get
        {
            try { return HasMarkerHook(LoadSettings()); }
            catch (Exception ex)
            {
                Framework.RuntimeLog.Warn("agent.watch", $"{DisplayName} Hook 状态读取失败：{ex.Message}");
                return false;
            }
        }
    }

    /// <summary>安装 Hook（合并写入 settings.json，保留其余键）；不支持或失败返回 false。</summary>
    public bool InstallHook()
    {
        if (!HookSupported || !IsInstalled) return false;
        try
        {
            var settings = LoadSettings() ?? new JObject();
            BackupOnce();
            var hooks = StripMarker(settings["hooks"] as JObject ?? new JObject());
            string url = HookUrl();
            foreach (var ev in HookEvents)
            {
                var arr = hooks[ev] as JArray ?? new JArray();
                arr.Add(new JObject { ["hooks"] = new JArray { BuildHandler(url) } });
                hooks[ev] = arr;
            }
            settings["hooks"] = hooks;
            SaveSettings(settings);
            return true;
        }
        catch (Exception ex)
        {
            Framework.RuntimeLog.Warn("agent.watch", $"{DisplayName} Hook 安装失败：{ex.Message}");
            return false;
        }
    }

    /// <summary>卸载 Hook（仅移除带本工具标记的条目，保留其余配置）。</summary>
    public bool UninstallHook()
    {
        if (!IsInstalled) return false;
        try
        {
            var settings = LoadSettings();
            if (settings == null) return false;
            if (settings["hooks"] is not JObject hooks) return false;
            var cleaned = StripMarker(hooks);
            if (cleaned.Count == 0) settings.Remove("hooks");
            else settings["hooks"] = cleaned;
            SaveSettings(settings);
            return true;
        }
        catch (Exception ex)
        {
            Framework.RuntimeLog.Warn("agent.watch", $"{DisplayName} Hook 卸载失败：{ex.Message}");
            return false;
        }
    }

    /// <summary>注册的事件：活动类→运行中，收尾类→已完成（映射在 AgentWatchService.ApplyHookEvent）。</summary>
    protected static readonly string[] HookEvents =
        { "UserPromptSubmit", "PreToolUse", "PostToolUse", "Stop", "SessionStart", "SessionEnd", "QueryEnd" };

    /// <summary>本工具 Hook 条目的识别标记（安装/卸载/查重都靠它）。</summary>
    protected const string Marker = "sidedesk-agent-watch";

    /// <summary>构造单个 hook 处理器（各平台覆写：http 型 / command 型）。</summary>
    protected abstract JObject BuildHandler(string url);

    /// <summary>hook 回调 URL（带 platform 参数，端口取内置 HTTP 服务实际端口）。</summary>
    private string HookUrl()
    {
        int port = HttpServerService.DefaultPort;
        try
        {
            var http = Composition.AppContainer.Resolve<HttpServerService>();
            if (http.CurrentPort > 0) port = http.CurrentPort;
        }
        catch { } // 静默: 服务未登记时用默认端口
        return $"http://127.0.0.1:{port}/agent-event?platform={Id}";
    }

    private JObject? LoadSettings()
    {
        if (!File.Exists(SettingsPath)) return null;
        var text = File.ReadAllText(SettingsPath);
        if (string.IsNullOrWhiteSpace(text)) return new JObject();
        return JObject.Parse(text); // 含注释等非法 JSON 时抛异常→安装中止，绝不损坏原文件
    }

    private void SaveSettings(JObject settings)
        => File.WriteAllText(SettingsPath, settings.ToString(Newtonsoft.Json.Formatting.Indented));

    private void BackupOnce()
    {
        var bak = SettingsPath + ".sidedesk-bak";
        if (File.Exists(SettingsPath) && !File.Exists(bak))
            File.Copy(SettingsPath, bak);
    }

    /// <summary>移除所有含本工具标记的 hook 定义；事件数组清空则删该事件键。</summary>
    private static JObject StripMarker(JObject hooks)
    {
        var result = new JObject();
        foreach (var prop in hooks.Properties())
        {
            if (prop.Value is not JArray arr) { result[prop.Name] = prop.Value; continue; }
            var kept = new JArray();
            foreach (var def in arr)
            {
                if (def is JObject d && ContainsMarker(d)) continue;
                kept.Add(def);
            }
            if (kept.Count > 0) result[prop.Name] = kept;
        }
        return result;
    }

    private static bool ContainsMarker(JObject definition)
    {
        if (definition["hooks"] is not JArray handlers) return false;
        return handlers.OfType<JObject>().Any(h => h.Value<string>("name") == Marker);
    }

    private static bool HasMarkerHook(JObject? settings)
    {
        if (settings?["hooks"] is not JObject hooks) return false;
        foreach (var prop in hooks.Properties())
            if (prop.Value is JArray arr && arr.OfType<JObject>().Any(ContainsMarker))
                return true;
        return false;
    }
}

/// <summary>Qoder CN：原生支持 http 型 hook，直接 POST 事件 JSON 到 SideDesk。</summary>
internal sealed class QoderPlatform : AgentPlatform
{
    public override string Id => "qoder-cn";
    public override string DisplayName => "Qoder CN";
    protected override string ConfigDir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".qoder-cn");
    protected override string[] ProcessNames => new[] { "Qoder CN" };

    protected override JObject BuildHandler(string url) => new()
    {
        ["type"] = "http",
        ["url"] = url,
        ["name"] = Marker,
        ["async"] = true,
        ["timeout"] = 5
    };
}

/// <summary>
/// Claude Code：hook 仅支持 command 型，用系统自带 curl 把 stdin 的事件 JSON 转发到 SideDesk。
/// 与 Qoder 共用 jsonl 转录格式与事件名。进程跑在 node 里无法可靠识别，故不做进程存活判定。
/// </summary>
internal sealed class ClaudePlatform : AgentPlatform
{
    public override string Id => "claude";
    public override string DisplayName => "Claude Code";
    protected override string ConfigDir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude");

    protected override JObject BuildHandler(string url) => new()
    {
        ["type"] = "command",
        ["command"] = $"curl -s -X POST -H \"Content-Type: application/json\" --data-binary @- {url}",
        ["name"] = Marker,
        ["async"] = true,
        ["timeout"] = 5
    };
}

/// <summary>Codex：仅检测安装（config.toml 的 notify 机制与 jsonl 格式均不同），暂不支持扫描与 Hook 安装。</summary>
internal sealed class CodexPlatform : AgentPlatform
{
    public override string Id => "codex";
    public override string DisplayName => "Codex";
    protected override string ConfigDir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".codex");
    public override bool HookSupported => false;
    public override bool IsInstalled => Directory.Exists(ConfigDir);
    public override IReadOnlyList<AgentSession> Scan() => Array.Empty<AgentSession>();
    protected override JObject BuildHandler(string url) => throw new NotSupportedException();
}

/// <summary>
/// jsonl 会话转录扫描器（Qoder CN / Claude Code 共用）：扫 <c>projects/&lt;slug&gt;/*.jsonl</c>，
/// 头部取标题/项目路径，尾部取回合收尾状态，结合进程存活与更新时间判定运行态。
/// 解析按（长度, 修改时间）缓存，未变化的文件不重复读盘。
/// </summary>
internal static class JsonlSessionScanner
{
    private const int RecentDays = 7;
    private const int PerProjectLimit = 8;
    private static readonly TimeSpan StaleAfter = TimeSpan.FromMinutes(15);

    // 缓存跨平台共享：key=文件路径
    private static Dictionary<string, (long Len, DateTime Mtime, string Title, string Cwd, bool TurnEnded)> _cache = new();
    private static readonly object _cacheGate = new();

    public static IReadOnlyList<AgentSession> Scan(string projectsDir, string[] processNames, string platformId, string platformName)
    {
        var result = new List<AgentSession>();
        if (!Directory.Exists(projectsDir)) return result;

        bool appAlive = IsAppAlive(processNames);
        bool checkProcess = processNames.Length > 0;
        var cutoff = DateTime.Now.AddDays(-RecentDays);
        var nextCache = new Dictionary<string, (long, DateTime, string, string, bool)>();

        foreach (var projDir in Directory.EnumerateDirectories(projectsDir))
        {
            List<string> files;
            try
            {
                files = RecentFiles(projDir, cutoff);
            }
            catch (Exception ex)
            {
                Framework.RuntimeLog.Warn("agent.watch", $"项目目录枚举失败 {projDir}：{ex.Message}");
                continue;
            }

            foreach (var file in files)
            {
                var s = ParseSession(file, Path.GetFileName(projDir), appAlive, checkProcess, platformId, platformName, nextCache);
                if (s != null) result.Add(s);
            }
        }

        lock (_cacheGate)
        {
            // 合并各平台缓存：保留本轮未触及的旧条目（其他平台的文件），更新本轮条目
            foreach (var kv in nextCache) _cache[kv.Key] = kv.Value;
        }
        return result;
    }

    /// <summary>取某项目目录下近期修改的 jsonl（按修改时间倒序，限量）；物化在循环体外，避免每迭代分配。</summary>
    private static List<string> RecentFiles(string projDir, DateTime cutoff)
        => Directory.EnumerateFiles(projDir, "*.jsonl")
            .Where(f => File.GetLastWriteTime(f) >= cutoff)
            .OrderByDescending(File.GetLastWriteTime)
            .Take(PerProjectLimit)
            .ToList();

    private static bool IsAppAlive(string[] processNames)
    {
        if (processNames.Length == 0) return true;
        try
        {
            foreach (var name in processNames)
            {
                var procs = Process.GetProcessesByName(name);
                bool alive = procs.Length > 0;
                foreach (var p in procs) p.Dispose();
                if (alive) return true;
            }
            return false;
        }
        catch { return false; } // 静默: 进程查询失败按未存活处理
    }

    private static AgentSession? ParseSession(string file, string projSlug, bool appAlive, bool checkProcess,
        string platformId, string platformName,
        Dictionary<string, (long Len, DateTime Mtime, string Title, string Cwd, bool TurnEnded)> nextCache)
    {
        try
        {
            var info = new FileInfo(file);
            var mtime = info.LastWriteTime;
            long len = info.Length;
            if (len == 0) return null;

            (long Len, DateTime Mtime, string Title, string Cwd, bool TurnEnded) hit;
            lock (_cacheGate) { _cache.TryGetValue(file, out hit); }
            if (hit.Len != len || hit.Mtime != mtime)
            {
                var (title, cwd, turnEnded) = ParseJsonl(file, len);
                hit = (len, mtime, title, cwd, turnEnded);
            }
            nextCache[file] = hit;

            var status = checkProcess && !appAlive ? AgentSessionStatus.AppOffline
                : hit.TurnEnded ? AgentSessionStatus.Completed
                : DateTime.Now - mtime > StaleAfter ? AgentSessionStatus.Idle
                : AgentSessionStatus.Running;

            string projectPath = hit.Cwd.Length > 0 ? hit.Cwd : projSlug;
            string projectName = hit.Cwd.Length > 0
                ? hit.Cwd.TrimEnd('\\', '/').Split('\\', '/').LastOrDefault() ?? projSlug
                : projSlug;

            return new AgentSession
            {
                Platform = platformName,
                PlatformId = platformId,
                SessionId = Path.GetFileNameWithoutExtension(file),
                Title = hit.Title,
                ProjectName = projectName,
                ProjectPath = projectPath,
                Status = status,
                LastActivity = mtime
            };
        }
        catch (Exception ex)
        {
            Framework.RuntimeLog.Warn("agent.watch", $"会话解析失败 {file}：{ex.Message}");
            return null;
        }
    }

    private static (string Title, string Cwd, bool TurnEnded) ParseJsonl(string file, long len)
    {
        using var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);

        var head = ReadChunk(fs, 0, (int)Math.Min(len, 32 * 1024));
        var (title, cwd) = ScanHead(head);

        long tailStart = Math.Max(0, len - 64 * 1024);
        var tail = ReadChunk(fs, tailStart, (int)(len - tailStart));
        var (tailCwd, turnEnded) = ScanTail(tail, tailStart > 0);
        if (cwd.Length == 0) cwd = tailCwd;

        return (title, cwd, turnEnded);
    }

    /// <summary>头部：取首个用户消息作标题、首个 cwd 作项目路径（两者齐备即止）。</summary>
    private static (string Title, string Cwd) ScanHead(string head)
    {
        string title = "", cwd = "";
        foreach (var obj in EnumerateLines(head, skipFirstPartial: false))
        {
            if (cwd.Length == 0) TryReadCwd(obj, ref cwd);
            if (title.Length == 0 && obj.TryGetProperty("type", out var t) && t.GetString() == "user"
                && obj.TryGetProperty("message", out var msg))
                title = ExtractUserText(msg);
            if (title.Length > 0 && cwd.Length > 0) break;
        }
        return (title, cwd);
    }

    /// <summary>尾部：倒序找最后一条 user/assistant，判定回合是否收尾（assistant 且 stop_reason=end_turn）。</summary>
    private static (string Cwd, bool TurnEnded) ScanTail(string tail, bool skipFirstPartial)
    {
        string cwd = "";
        bool turnEnded = true;
        foreach (var obj in EnumerateLines(tail, skipFirstPartial).Reverse())
        {
            if (!obj.TryGetProperty("type", out var t)) continue;
            string type = t.GetString() ?? "";
            if (type != "user" && type != "assistant") continue;
            if (!obj.TryGetProperty("message", out var msg)) continue;

            if (cwd.Length == 0) TryReadCwd(obj, ref cwd);
            turnEnded = type == "assistant"
                && msg.TryGetProperty("stop_reason", out var sr) && sr.GetString() == "end_turn";
            break;
        }
        return (cwd, turnEnded);
    }

    private static void TryReadCwd(JsonElement obj, ref string cwd)
    {
        if (obj.TryGetProperty("cwd", out var el) && el.ValueKind == JsonValueKind.String)
            cwd = el.GetString() ?? "";
    }

    private static string ReadChunk(FileStream fs, long start, int count)
    {
        var buf = new byte[count];
        fs.Seek(start, SeekOrigin.Begin);
        int read = 0;
        while (read < count)
        {
            int n = fs.Read(buf, read, count - read);
            if (n <= 0) break;
            read += n;
        }
        return System.Text.Encoding.UTF8.GetString(buf, 0, read);
    }

    private static IEnumerable<JsonElement> EnumerateLines(string text, bool skipFirstPartial)
    {
        var lines = text.Split('\n');
        for (int i = skipFirstPartial ? 1 : 0; i < lines.Length; i++)
        {
            var line = lines[i].Trim();
            if (line.Length == 0) continue;
            JsonElement obj;
            try { obj = JsonDocument.Parse(line).RootElement; }
            catch { continue; } // 静默: 非法 JSON 行跳过
            if (obj.ValueKind == JsonValueKind.Object) yield return obj;
        }
    }

    private static string ExtractUserText(JsonElement msg)
    {
        if (!msg.TryGetProperty("content", out var content)) return "";
        string text = "";
        if (content.ValueKind == JsonValueKind.String) text = content.GetString() ?? "";
        else if (content.ValueKind == JsonValueKind.Array)
        {
            foreach (var block in content.EnumerateArray())
            {
                if (block.TryGetProperty("type", out var bt) && bt.GetString() == "text"
                    && block.TryGetProperty("text", out var tx))
                { text = tx.GetString() ?? ""; break; }
            }
        }

        foreach (var rawLine in text.Split('\n'))
        {
            var line = rawLine.Trim();
            if (line.Length == 0 || line.StartsWith('<')) continue;
            return line.Length <= 60 ? line : line[..60] + "…";
        }
        return "";
    }
}