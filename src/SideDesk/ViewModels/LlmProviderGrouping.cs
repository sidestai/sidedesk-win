using System.Collections.Generic;
using SideDesk.Framework;
using SideDesk.Models;

namespace SideDesk.ViewModels;

/// <summary>
/// 大模型设置页厂商下拉的分组构建（中国 / 国际 / 中转 / 自定义；英文语言下不展示中国厂商组）。
/// 从 <see cref="LlmKeysSettingsViewModel"/> 抽出（#674 加中转分组时）：该 VM 在巨类冻结基线里
/// （ADR-0011 只减不增），分组表这种**会长**的数据不该住在冻结文件里。
/// </summary>
internal static class LlmProviderGrouping
{
    /// <summary>按 Region 分组构建下拉项；custom 兜底条目永远在末位（表里没有时补一条）。</summary>
    public static List<LlmProviderOption> Build(List<AIModelInfo> models, bool hideCn)
    {
        var options = new List<LlmProviderOption>();
        if (!hideCn)
        {
            options.Add(LlmProviderOption.Header(Lang.T("settings.llm.regionCn")));
            foreach (var m in models)
                if (m.Region == "cn") options.Add(LlmProviderOption.Provider(m));
        }
        options.Add(LlmProviderOption.Header(Lang.T("settings.llm.regionIntl")));
        foreach (var m in models)
            if (m.Region == "intl") options.Add(LlmProviderOption.Provider(m));
        options.Add(LlmProviderOption.Header(Lang.T("settings.llm.regionRelay")));
        foreach (var m in models)
            if (m.Region == "relay") options.Add(LlmProviderOption.Provider(m));
        options.Add(LlmProviderOption.Header(Lang.T("common.custom")));
        var custom = models.Find(m => m.Id == "custom")
                 ?? new AIModelInfo { Id = "custom", Name = Lang.T("common.custom"), Region = "custom" };
        options.Add(LlmProviderOption.Provider(custom));
        return options;
    }
}

/// <summary>厂商下拉项：分组标题行（不可选）或厂商定义行。</summary>
public sealed class LlmProviderOption
{
    private LlmProviderOption() { }

    /// <summary>下拉里显示的文字</summary>
    public string Display { get; private init; } = "";

    /// <summary>分组标题行（下拉中置灰且不可选）</summary>
    public bool IsHeader { get; private init; }

    /// <summary>厂商定义（标题行为 null）</summary>
    public AIModelInfo? Model { get; private init; }

    /// <summary>厂商 id（标题行为 null）</summary>
    public string? Id => Model?.Id;

    public static LlmProviderOption Header(string text) => new() { Display = "── " + text + " ──", IsHeader = true };

    public static LlmProviderOption Provider(AIModelInfo model) => new() { Display = model.Name, Model = model };
}
