namespace SideDesk.Services.Voice;

/// <summary>
/// 一次注入的编辑计划：<see cref="Backspaces"/> 个退格，然后输入 <see cref="ToType"/>。
/// <see cref="TooLarge"/> 为真表示回改幅度超出上限，调用方应降级为松手粘贴而不是硬退。
/// </summary>
/// <param name="Backspaces">要按几次退格（UTF-16 码元数，已避开代理对中间）</param>
/// <param name="ToType">退格后要输入的文本</param>
/// <param name="TooLarge">回改超限（Backspaces 大于调用方给的上限）</param>
public readonly record struct TextEditPlan(int Backspaces, string ToType, bool TooLarge);

/// <summary>
/// 文本编辑计划器（ADR-0014）：给定"已注入文本"与"目标文本"，算出最小的回退重打方案。
///
/// <para><b>只做"最长公共前缀 + 尾部整体重打"，不做编辑距离</b>：退格数因此可预测、可封顶，
/// 且能穷举单测。编辑距离会让退格散落在中间，而目标应用里"光标在哪"我们是不知道的——
/// 只能保证"从头到尾这段是我们刚打进去的"。这条约束是整套注入方案能成立的前提。</para>
///
/// <para>纯函数、无 IO、无副作用。</para>
/// </summary>
public static class TextEditPlanner
{
    /// <summary>
    /// 计算编辑计划。
    /// </summary>
    /// <param name="injected">当前已注入到目标应用的文本（我们自己的账本）</param>
    /// <param name="target">希望目标应用最终呈现的文本</param>
    /// <param name="maxRetract">允许的最大退格数（超出即 TooLarge）</param>
    public static TextEditPlan Compute(string injected, string target, int maxRetract)
    {
        injected ??= "";
        target ??= "";
        if (maxRetract < 0) maxRetract = 0;

        int prefix = CommonPrefixLength(injected, target);

        // 退格不能停在代理对中间——那会删掉半个字符，目标应用会显示成乱码方块
        prefix = SafeSplit(injected, prefix);

        int backspaces = injected.Length - prefix;
        var toType = target.Substring(prefix);
        return new TextEditPlan(backspaces, toType, backspaces > maxRetract);
    }

    private static int CommonPrefixLength(string a, string b)
    {
        int n = a.Length < b.Length ? a.Length : b.Length;
        int i = 0;
        while (i < n && a[i] == b[i]) i++;
        return i;
    }

    /// <summary>把切点从代理对中间挪开（回退到该代理对的起点之前）。</summary>
    private static int SafeSplit(string s, int index)
    {
        if (index <= 0 || index >= s.Length) return index;
        // 切点落在低位代理上 ⇒ 前一字符是高位代理 ⇒ 整个码点都要退掉
        if (char.IsLowSurrogate(s[index])) index--;
        return index;
    }
}
