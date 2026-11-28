using System;
using System.Collections.Generic;

namespace SideDesk.Services.Modules;

/// <summary>
/// <see cref="ModuleSidecarHost"/> 的**声明类通知帧**分片：<c>commands.declare</c>（ADR-0031）与
/// <c>ui.declare</c>（模块 UI 通道）。
///
/// <para><b>为什么单独一片</b>：宿主主文件在巨类/文件行数冻结名单里（ADR-0011，只减不增），
/// 新长出来的声明处理落在这里；两者都是"模块在运行时声明自己要什么"的同族帧，聚类也自洽。</para>
/// </summary>
public partial class ModuleSidecarHost
{
    /// <summary>
    /// 模块 UI 声明：通知帧 <c>ui.declare</c>（无 id，params.json = <c>sideui/v1</c> 声明文本，**JSON**）。
    /// **后台线程触发**（帧泵）。这里只传**原始声明文本**——白名单校验与渲染是 UI 层的事
    /// （UI/Yaml/UiCardHost），服务层不反向依赖 UI（方向门禁）。
    /// 整集语义：每次声明替换该模块先前的布局。
    ///
    /// <para>声明按 **JSON** 传（JSON 是 YAML 1.2 的子集，宿主那条 YamlDotNet 校验管线原样吃下）；
    /// 旧的 <c>yaml</c> 字段仍认，兼容已在跑的模块。</para>
    /// </summary>
    public event Action<string>? UiDeclared;

    /// <summary>声明类通知帧分派（分片内唯一入口，宿主主文件的帧泵只调它一次）。</summary>
    private void HandleDeclaration(System.Text.Json.JsonElement root, string method)
    {
        if (method == "commands.declare") HandleCommandDeclaration(root);
        else HandleUiDeclaration(root);
    }

    /// <summary>commands.declare 落点：解析声明并转交订阅者（ModuleCommandRouter 接总线）。</summary>
    private void HandleCommandDeclaration(System.Text.Json.JsonElement root)
    {
        var decls = ModuleCommandDeclParser.Parse(root);
        if (decls is not { Count: > 0 })
        {
            Framework.RuntimeLog.Debug("Modules", "[sidecar] commands.declare 无有效声明（忽略）");
            return;
        }
        try { CommandsDeclared?.Invoke(decls); }
        catch (Exception ex)
        {
            Framework.RuntimeLog.Debug("Modules", $"[sidecar] CommandsDeclared 订阅者异常（不炸泵）：{ex.Message}");
        }
    }

    /// <summary>ui.declare 落点：取声明文本并转交订阅者（UI 层）。无订阅者/坏帧只记日志，不炸泵。</summary>
    private void HandleUiDeclaration(System.Text.Json.JsonElement root)
    {
        var yaml = ParseUiDeclaration(root);
        if (string.IsNullOrWhiteSpace(yaml))
        {
            Framework.RuntimeLog.Debug("Modules", "[sidecar] ui.declare 无有效声明（忽略）");
            return;
        }
        try { UiDeclared?.Invoke(yaml!); }
        catch (Exception ex)
        {
            Framework.RuntimeLog.Debug("Modules", $"[sidecar] UiDeclared 订阅者异常（不炸泵）：{ex.Message}");
        }
    }

    /// <summary>解析 ui.declare 通知帧：取 params.json（声明文本，JSON）；旧的 params.yaml 兼容。</summary>
    private static string? ParseUiDeclaration(System.Text.Json.JsonElement root)
    {
        if (!root.TryGetProperty("params", out var p) || p.ValueKind != System.Text.Json.JsonValueKind.Object)
            return null;
        foreach (var field in new[] { "json", "yaml" })
            if (p.TryGetProperty(field, out var v) && v.ValueKind == System.Text.Json.JsonValueKind.String)
                return v.GetString();
        return null;
    }
}
