using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace SideDesk.Services;

/// <summary>
/// 平台描述符（#877）：一行 JSON 定义一个 AI 编程平台的可数据化部分——
/// 标识/显示名/配置目录/hook 配置目录/进程名/是否支持 Hook/扫描格式/projects 子目录/settings 文件名/hook 事件/handler 模板。
/// 转录解析逻辑不可数据化，由 <see cref="ScanFormat"/> 在已注册扫描器间选择（jsonl/workbuddy/none）。
/// </summary>
internal sealed class AgentPlatformDescriptor
{
    public string Id = "";
    public string DisplayName = "";
    public string ConfigDir = "";
    /// <summary>hook settings 所在目录（缺省回退 ConfigDir）：WorkBuddy 扫描 ~/.workbuddy 但 hook 须写 ~/.codebuddy。</summary>
    public string HookConfigDir = "";
    public string[] ProcessNames = Array.Empty<string>();
    public bool HookSupported = true;
    public string ScanFormat = "jsonl";
    public string ProjectsSubDir = "projects";
    public string SettingsFile = "settings.json";
    public string[]? HookEvents;
    public JObject? Handler;

    /// <summary>从 JSON 对象解析；缺 id 视为非法条目返回 null（加载器跳过）。</summary>
    public static AgentPlatformDescriptor? Parse(JObject o)
    {
        var id = o.Value<string>("id");
        if (string.IsNullOrWhiteSpace(id)) return null;
        return new AgentPlatformDescriptor
        {
            Id = id!,
            DisplayName = o.Value<string>("displayName") ?? id!,
            ConfigDir = o.Value<string>("configDir") ?? "",
            HookConfigDir = o.Value<string>("hookConfigDir") ?? "",
            ProcessNames = o["processNames"]?.Values<string>().OfType<string>().ToArray() ?? Array.Empty<string>(),
            HookSupported = o.Value<bool?>("hookSupported") ?? true,
            ScanFormat = o.Value<string>("scanFormat") ?? "jsonl",
            ProjectsSubDir = o.Value<string>("projectsSubDir") ?? "projects",
            SettingsFile = o.Value<string>("settingsFile") ?? "settings.json",
            HookEvents = o["hookEvents"]?.Values<string>().OfType<string>().ToArray(),
            Handler = o["handler"] as JObject
        };
    }
}

/// <summary>
/// 数据驱动平台（#877）：从 <see cref="AgentPlatformDescriptor"/> 取全部可数据化行为，
/// 替掉硬编码子类。Hook 安装/卸载/备份/保全密钥仍走基类 <see cref="AgentPlatform"/>，本类只提供 handler 模板与扫描格式。
/// </summary>
internal sealed class JsonAgentPlatform : AgentPlatform
{
    private static readonly string UserProfile =
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    private readonly AgentPlatformDescriptor _d;
    public JsonAgentPlatform(AgentPlatformDescriptor d) => _d = d;

    public override string Id => _d.Id;
    public override string DisplayName => _d.DisplayName;
    protected override string ConfigDir => ExpandPath(_d.ConfigDir);
    protected override string[] ProcessNames => _d.ProcessNames;
    public override bool HookSupported => _d.HookSupported;
    protected override string ProjectsDir => Path.Combine(ConfigDir, _d.ProjectsSubDir);
    // hook settings 目录可与扫描目录分离（WorkBuddy 扫 ~/.workbuddy、hook 写 ~/.codebuddy）；缺省回退扫描目录
    protected override string SettingsPath => Path.Combine(HookDir, _d.SettingsFile);
    private string HookDir => ExpandPath(string.IsNullOrEmpty(_d.HookConfigDir) ? _d.ConfigDir : _d.HookConfigDir);
    protected override IReadOnlyList<string> HookEvents => _d.HookEvents ?? base.HookEvents;

    public override IReadOnlyList<AgentSession> Scan() => _d.ScanFormat switch
    {
        "none" => Array.Empty<AgentSession>(),
        "workbuddy" => JsonlSessionScanner.Scan(ProjectsDir, ProcessNames, Id, DisplayName, TranscriptFormat.WorkBuddyJsonl),
        _ => JsonlSessionScanner.Scan(ProjectsDir, ProcessNames, Id, DisplayName, TranscriptFormat.ClaudeJsonl)
    };

    /// <summary>克隆 handler 模板并把 {url} 占位替换为真实回调地址；强制 name=Marker（卸载/查重靠它）。</summary>
    protected override JObject BuildHandler(string url)
    {
        if (_d.Handler is not JObject template)
            throw new NotSupportedException($"{DisplayName} 未声明 hook handler 模板");
        var handler = (JObject)template.DeepClone();
        SubstituteUrl(handler, url);
        handler["name"] = Marker;
        return handler;
    }

    /// <summary>~ 展开为用户目录，再展开 %ENV% 环境变量（配置目录以数据表达，不写死路径）。</summary>
    private static string ExpandPath(string p)
    {
        if (string.IsNullOrEmpty(p)) return "";
        if (p.StartsWith("~"))
            p = Path.Combine(UserProfile, p.TrimStart('~').TrimStart('/', '\\'));
        return Environment.ExpandEnvironmentVariables(p);
    }

    private static void SubstituteUrl(JToken token, string url)
    {
        if (token is JValue v && v.Type == JTokenType.String)
            v.Value = ((string)v.Value!).Replace("{url}", url);
        else if (token is JContainer c)
            foreach (var child in c.Children()) SubstituteUrl(child, url);
    }
}

/// <summary>
/// 平台清单加载器（#877）：随包默认 resources/agent-platforms.json + 用户覆盖
/// %LocalAppData%/SideDesk/agent-platforms.json，按 id 合并（用户覆盖同名、追加新增），
/// 让用户改 JSON 即可增删平台而无需重装。读取/解析失败只记日志降级，绝不抛崩界面。
/// </summary>
internal static class AgentPlatformCatalog
{
    /// <summary>生产入口：随包默认在前、用户覆盖在后（后者按 id 覆盖/追加）。</summary>
    public static IReadOnlyList<AgentPlatform> Load()
    {
        var docs = new List<string>();
        var bundled = ReadText(Path.Combine(AppContext.BaseDirectory, "resources", "agent-platforms.json"));
        if (bundled != null) docs.Add(bundled);
        var user = ReadText(Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SideDesk", "agent-platforms.json"));
        if (user != null) docs.Add(user);
        return FromJson(docs.ToArray());
    }

    /// <summary>合并 seam（单测注入合成清单）：按文档顺序解析 platforms，后出现的同 id 覆盖先出现的。</summary>
    internal static IReadOnlyList<AgentPlatform> FromJson(params string[] documents)
    {
        var list = new List<AgentPlatformDescriptor>();
        var index = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var doc in documents)
            MergeInto(list, index, ParseDescriptors(doc));
        return list.Select(d => new JsonAgentPlatform(d)).ToList();
    }

    private static void MergeInto(List<AgentPlatformDescriptor> list, Dictionary<string, int> index,
        IEnumerable<AgentPlatformDescriptor> incoming)
    {
        foreach (var d in incoming)
        {
            if (index.TryGetValue(d.Id, out var i)) list[i] = d;
            else { index[d.Id] = list.Count; list.Add(d); }
        }
    }

    private static List<AgentPlatformDescriptor> ParseDescriptors(string json)
    {
        var result = new List<AgentPlatformDescriptor>();
        try
        {
            if (JObject.Parse(json)["platforms"] is not JArray arr) return result;
            foreach (var item in arr.OfType<JObject>())
            {
                var d = AgentPlatformDescriptor.Parse(item);
                if (d != null) result.Add(d);
            }
        }
        catch (Exception ex)
        {
            Framework.RuntimeLog.Warn("agent.watch", $"平台清单解析失败：{ex.Message}");
        }
        return result;
    }

    private static string? ReadText(string path)
    {
        try { return File.Exists(path) ? File.ReadAllText(path) : null; }
        catch (Exception ex)
        {
            Framework.RuntimeLog.Warn("agent.watch", $"平台清单读取失败 {path}：{ex.Message}");
            return null;
        }
    }
}