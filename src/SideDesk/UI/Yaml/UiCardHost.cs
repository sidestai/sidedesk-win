using System;
using System.IO;

namespace SideDesk.UI.Yaml;

/// <summary>
/// 卡片的**运行期入口**：定位 → 载入 → 校验 → 渲染。宿主（目前是 <c>NativeModePanel</c>）
/// 只调这里，不直接碰 <see cref="UiRenderer"/> 或文件路径。
///
/// <para><b>三条纪律</b>：</para>
/// <list type="bullet">
/// <item>**校验先于渲染，且是同一份实现** —— 仓库内的卡片走 CI 门禁（快道 + 权威道），
/// 装进来的第三方卡片走这里。两处共用 <see cref="UiDocumentValidator"/> 与同一份注册表（ADR-0017 §2）。</item>
/// <item>**失败不抛** —— 一张坏卡片应该退化成"没有这张卡"，而不是让整个面板树崩掉。
/// 失败原因经 <paramref name="reason"/> 交给调用方，调用方据此走回退路径。</item>
/// <item>**失败必有日志且点名** —— 静默回退会让"卡片用 YAML 渲染"与"回退到命令式"看起来一模一样。</item>
/// </list>
/// </summary>
public static class UiCardHost
{

    private static UiRegistries? _registries;
    private static readonly object Lock = new();

    /// <summary>注册表（进程内单例）。与 CI 门禁读的是**同一批文件**。</summary>
    public static UiRegistries Registries
    {
        get
        {
            lock (Lock)
            {
                _registries ??= UiRegistries.Load(UiResourceDir);
                return _registries;
            }
        }
    }

    private static string UiResourceDir => Path.Combine(AppContext.BaseDirectory, "resources", "ui");

    /// <summary>卡片声明所在目录</summary>
    public static string CardsDir => Path.Combine(UiResourceDir, "cards");

    /// <summary>
    /// 载入并校验一张卡片。校验不过返回 <c>null</c>（原因进 <paramref name="reason"/>）。
    /// 供测试直接调用。
    /// </summary>
    public static UiDocument? LoadCard(string id, out string? reason)
    {
        reason = null;
        var path = Path.Combine(CardsDir, id + ".yaml");
        if (!File.Exists(path)) { reason = $"卡片声明不存在：{path}"; Log(reason); return null; }

        string text;
        try { text = File.ReadAllText(path); }
        catch (Exception ex) { reason = $"读取失败：{ex.Message}"; Log($"{id}: {reason}"); return null; }

        var errs = UiDocumentValidator.Validate(text, Registries, id);
        if (errs.Count > 0)
        {
            reason = "校验未通过（" + errs.Count + " 项）：" + string.Join(" | ", errs);
            Log($"{id}: {reason}");
            return null;
        }

        var doc = UiDocumentLoader.Load(text, id, out var loadErrs);
        if (doc == null)
        {
            reason = "加载失败：" + string.Join(" | ", loadErrs);
            Log($"{id}: {reason}");
        }
        return doc;
    }

    /// <summary>
    /// 构建一张卡片。返回 <c>null</c> 表示调用方应**回退**（声明缺失/不合法/渲染异常）。
    /// </summary>
    public static UiCardView? Build(string id, IUiDataSource? data, IUiActionHost? actions, out string? reason)
    {
        var doc = LoadCard(id, out reason);
        if (doc == null) return null;

        try { return UiRenderer.Build(doc, Registries, data, actions); }
        catch (Exception ex)
        {
            reason = $"渲染失败：{ex.Message}";
            Log($"{id}: {reason}");
            return null;
        }
    }

    /// <summary>
    /// 从**声明文本**载入并校验（外部来源：模块侧车经 <c>ui.declare</c> 下发的 <c>sideui/v1</c>）。
    /// 与 <see cref="LoadCard"/> 走同一份校验器与注册表——外部声明是**不可信输入**，不得绕开白名单。
    /// </summary>
    public static UiDocument? LoadFromText(string yamlText, string source, out string? reason)
    {
        reason = null;
        var errs = UiDocumentValidator.Validate(yamlText, Registries, source);
        if (errs.Count > 0)
        {
            reason = "校验未通过（" + errs.Count + " 项）：" + string.Join(" | ", errs);
            Log($"{source}: {reason}");
            return null;
        }
        var doc = UiDocumentLoader.Load(yamlText, source, out var loadErrs);
        if (doc == null)
        {
            reason = "加载失败：" + string.Join(" | ", loadErrs);
            Log($"{source}: {reason}");
        }
        return doc;
    }

    /// <summary>按已载入的文档构建卡片（外部声明的渲染入口，校验已在 <see cref="LoadFromText"/> 做过）。</summary>
    public static UiCardView? BuildDocument(UiDocument doc, IUiDataSource? data, IUiActionHost? actions, out string? reason)
    {
        reason = null;
        try { return UiRenderer.Build(doc, Registries, data, actions); }
        catch (Exception ex)
        {
            reason = $"渲染失败：{ex.Message}";
            Log($"{doc.Source}: {reason}");
            return null;
        }
    }

    /// <summary>卡片声明的标题槽位（<c>@key</c> 或 <c>{path}</c>）解析成人话</summary>
    public static string ResolveTitle(UiDocument doc, IUiDataSource? data)
    {
        var t = doc.Title;
        if (t.Length >= 2 && t[0] == '{' && t[^1] == '}')
        {
            var path = t[1..^1];
            return data != null && data.TryGet(path, out var v) ? v?.ToString() ?? "" : "";
        }
        return t.Length >= 1 && t[0] == '@' ? Framework.Lang.T(t[1..]) : t;
    }

    private static void Log(string message) => Framework.RuntimeLog.Debug("ui.yaml", message);
}
