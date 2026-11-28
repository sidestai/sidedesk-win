using System;

namespace SideDesk.Services.Plugins;

/// <summary>
/// 宽松语义化版本比较（插件/宿主版本场景）：按 '.' 分段取前 3 段数字（缺段=0），
/// 忽略 -pre/+build 后缀；非数字段按 0 处理。不做完整 SemVer 2.0——插件版本场景够用。
/// </summary>
public static class PluginVersion
{
    /// <summary>比较两个版本号，返回 -1（a&lt;b）/ 0（相等）/ 1（a&gt;b）</summary>
    public static int Compare(string? a, string? b)
    {
        var pa = Parse(a);
        var pb = Parse(b);
        for (var i = 0; i < 3; i++)
        {
            if (pa[i] != pb[i]) return pa[i] < pb[i] ? -1 : 1;
        }
        return 0;
    }

    /// <summary>candidate 是否比 current 更新</summary>
    public static bool IsNewer(string? candidate, string? current) => Compare(candidate, current) > 0;

    /// <summary>解析为三段数字（[major, minor, patch]），缺段=0，忽略预发布/构建后缀</summary>
    private static int[] Parse(string? version)
    {
        var result = new[] { 0, 0, 0 };
        if (string.IsNullOrWhiteSpace(version)) return result;

        // 截断 -pre / +build 后缀
        var core = version.AsSpan();
        var cut = core.IndexOfAny('-', '+');
        if (cut >= 0) core = core[..cut];

        var segments = core.ToString().Split('.');
        for (var i = 0; i < Math.Min(3, segments.Length); i++)
        {
            result[i] = int.TryParse(segments[i], out var n) ? n : 0;
        }
        return result;
    }
}
