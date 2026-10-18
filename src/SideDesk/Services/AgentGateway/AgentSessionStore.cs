using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace SideDesk.Services.AgentGateway;

/// <summary>会话里的一条消息（宿主侧记录，恢复时用于重绘气泡）。</summary>
public sealed record AgentSessionMessage(string Role, string Text, long At);

/// <summary>
/// 可恢复的 Agent 会话记录（#592）。<see cref="HostId"/> 是宿主/gateway 侧会话 id（每次拉起引擎都会变），
/// <see cref="EngineSessionId"/> 才是**恢复锚点**（session_init 事件里引擎自报的那个）。
/// <see cref="Title"/> 取首条用户输入，会话列表里当标签用。
/// </summary>
public sealed record AgentSessionRecord(
    string HostId,
    string Engine,
    string? EngineSessionId,
    string Title,
    long CreatedAt,
    long LastUsedAt,
    List<AgentSessionMessage> Messages);

/// <summary>
/// Agent 会话记录存储（#592）：把「引擎会话 id + 消息记录」落到应用数据目录，供会话列表与恢复使用。
/// <para>
/// 为什么落宿主侧而不是边车：记录是用户数据，家在同层（与便签/待办同处），边车另开一份必然互相说谎；
/// 边车只负责「按引擎声明拼 resume 参数」这一件事。
/// </para>
/// <para>
/// 上限（最近 <see cref="MaxSessions"/> 段 × 每段 <see cref="MaxMessagesPerSession"/> 条）是刻意留的：
/// 这是**追加型**文件，没有上限它就会成为唯一无限增长的数据。
/// </para>
/// </summary>
public static class AgentSessionStore
{
    /// <summary>测试缝隙：目录覆盖（隔离 LocalAppData；null=真实路径，见 ADR-0003）。</summary>
    internal static string? DirOverride;

    /// <summary>保留上限：超出按 LastUsedAt 淘汰最旧的。</summary>
    internal const int MaxSessions = 30;

    /// <summary>单会话消息上限：只留最近的（恢复时看到近期上下文即可）。</summary>
    internal const int MaxMessagesPerSession = 200;

    /// <summary>首条用户输入超过此长度即截断（列表标签用，不存全文——正文仍在消息列表里）。</summary>
    private const int TitleMaxChars = 40;

    private static string Dir => DirOverride
        ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SideDesk");

    private static string FilePath => Path.Combine(Dir, "agent-sessions.json");

    /// <summary>读取全部记录（按 LastUsedAt 新→旧）。文件缺失/损坏一律当空表——
    /// 这是缓存性质的数据，不值得为它阻断启动；但损坏要留痕，否则「一直看不到历史」无从归因。</summary>
    public static List<AgentSessionRecord> Load()
    {
        var path = FilePath;
        try
        {
            if (!File.Exists(path)) return new List<AgentSessionRecord>();
            var json = File.ReadAllText(path);
            var list = JsonSerializer.Deserialize<List<AgentSessionRecord>>(json) ?? new List<AgentSessionRecord>();
            return list.OrderByDescending(r => r.LastUsedAt).ToList();
        }
        catch (Exception ex)
        {
            Framework.RuntimeLog.Info("[AgentGateway] 会话记录读取失败（按空表继续）: " + ex.Message);
            return new List<AgentSessionRecord>();
        }
    }

    /// <summary>写入全部记录（调用方已裁剪或由本方法裁剪）。落盘失败同样只留痕不影响使用。</summary>
    public static void Save(IEnumerable<AgentSessionRecord> records)
    {
        var trimmed = Trim(records);
        var path = FilePath;
        try
        {
            Directory.CreateDirectory(Dir);
            File.WriteAllText(path, JsonSerializer.Serialize(trimmed));
        }
        catch (Exception ex)
        {
            Framework.RuntimeLog.Info("[AgentGateway] 会话记录写入失败（本次不持久化）: " + ex.Message);
        }
    }

    /// <summary>按 HostId 更新或插入一条（同时把 LastUsedAt 触到当前时刻）。返回裁剪后的全表。</summary>
    public static List<AgentSessionRecord> Upsert(AgentSessionRecord record)
    {
        var list = Load();
        list.RemoveAll(r => r.HostId == record.HostId);
        list.Insert(0, record with { LastUsedAt = Now() });
        var trimmed = Trim(list);
        Save(trimmed);
        return trimmed;
    }

    /// <summary>删除一条（会话记录是用户数据，允许清掉）。</summary>
    public static void Remove(string hostId)
    {
        var list = Load();
        list.RemoveAll(r => r.HostId == hostId);
        Save(list);
    }

    /// <summary>按 HostId 找一条。</summary>
    public static AgentSessionRecord? Find(string hostId) => Load().FirstOrDefault(r => r.HostId == hostId);

    /// <summary>
    /// 记一条消息（会话不存在则以该 HostId/引擎新建）。标题随首条用户输入生成。
    /// 记录逻辑放这里而不是对话框里：它是数据语义（裁剪、标题、时间戳），可以脱离 UI 直接单测。
    /// </summary>
    public static AgentSessionRecord AppendMessage(string hostId, string engine, string role, string text)
    {
        var list = Load();
        var record = list.FirstOrDefault(r => r.HostId == hostId);
        var now = Now();
        record ??= new AgentSessionRecord(hostId, engine, null, engine, now, now, new List<AgentSessionMessage>());
        record.Messages.Add(new AgentSessionMessage(role, text, now));
        var updated = record with { Title = BuildTitle(record.Engine, record.Messages) };
        Upsert(updated);
        return updated;
    }

    /// <summary>记下引擎侧会话 id（session_init 到达时）——这是**恢复锚点**，没有它这条记录恢复不了。</summary>
    public static AgentSessionRecord? SetEngineSessionId(string hostId, string engineSessionId)
    {
        var list = Load();
        var record = list.FirstOrDefault(r => r.HostId == hostId);
        if (record == null) return null;
        var updated = record with { EngineSessionId = engineSessionId };
        Upsert(updated);
        return updated;
    }

    /// <summary>时间戳统一用 Unix 毫秒（与落盘字段同单位；混用 TickCount 会让排序静默错乱）。</summary>
    internal static long Now() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    /// <summary>裁剪：会话数上限 + 每段消息数上限（都是保留最近）。纯函数，供单测直接证伪。</summary>
    internal static List<AgentSessionRecord> Trim(IEnumerable<AgentSessionRecord> records)
    {
        var kept = records
            .OrderByDescending(r => r.LastUsedAt)
            .Take(MaxSessions)
            .Select(r => r.Messages.Count <= MaxMessagesPerSession
                ? r
                : r with { Messages = r.Messages.Skip(r.Messages.Count - MaxMessagesPerSession).ToList() })
            .ToList();
        return kept;
    }

    /// <summary>会话标题：取首条用户输入，压平空白并截断；没有用户输入时用引擎名兜底（列表里不留空标签）。</summary>
    internal static string BuildTitle(string engine, IEnumerable<AgentSessionMessage> messages)
    {
        var first = messages.FirstOrDefault(m => m.Role == "user" && m.Text.Trim().Length > 0);
        if (first == null) return engine;
        var flat = string.Join(" ", first.Text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return flat.Length <= TitleMaxChars ? flat : flat[..TitleMaxChars] + "…";
    }
}
