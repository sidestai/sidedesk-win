using System.Collections.Generic;
using System.Text.Json;

namespace SideDesk.Services.Modules;

/// <summary>
/// `commands.declare` 通知帧的解析（ADR-0031）：`params.commands = [{name, description?, paramsSchema?}]`。
///
/// <para>**从 `ModuleSidecarHost` 抽出**（#774）：那个类是冻结巨类（ADR-0011 只减不增），
/// 而这段是完整职责（纯解析、无状态、一处调用）。ADR-0011 要的是"先拆职责再加东西"，
/// 不是"加完再想办法把行数藏进 partial"。</para>
///
/// <para>宽松解析：坏条目跳过（缺 name / 形态非法），全坏返回 null——声明校验的终判在
/// `CommandBus.Declare`（name_invalid 只记审计），本类不越权替它判。</para>
/// </summary>
internal static class ModuleCommandDeclParser
{
    /// <summary>解析 `commands.declare` 帧；非法/缺失返回 null。</summary>
    public static List<ModuleCommandDecl>? Parse(JsonElement root)
    {
        if (!root.TryGetProperty("params", out var p) || p.ValueKind != JsonValueKind.Object
            || !p.TryGetProperty("commands", out var cmds) || cmds.ValueKind != JsonValueKind.Array)
            return null;

        List<ModuleCommandDecl>? decls = null;
        foreach (var c in cmds.EnumerateArray())
        {
            if (c.ValueKind != JsonValueKind.Object
                || !c.TryGetProperty("name", out var n) || n.ValueKind != JsonValueKind.String)
                continue;
            decls ??= new List<ModuleCommandDecl>();
            decls.Add(new ModuleCommandDecl(
                n.GetString()!,
                c.TryGetProperty("description", out var d) && d.ValueKind == JsonValueKind.String
                    ? d.GetString()! : "",
                c.TryGetProperty("paramsSchema", out var s) && s.ValueKind == JsonValueKind.Object
                    ? s.Clone() : null));
        }
        return decls;
    }
}
