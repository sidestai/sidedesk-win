using System;
using System.Collections.Generic;
using System.Text;

namespace SideDesk.Services.Voice;

/// <summary>整理结果：<see cref="RemovedCount"/> 是**被删掉的字符数**（标点规整不计入，避免把"改标点"报成"去水词"）。</summary>
/// <param name="Text">整理后的文本</param>
/// <param name="RemovedCount">被删除的口头语字符数</param>
public readonly record struct SpeechPolishResult(string Text, int RemovedCount)
{
    /// <summary>本次整理是否真的动了文本</summary>
    public bool Changed => RemovedCount > 0;
}

/// <summary>
/// 整理文字的词典与开关（ADR-0014）。三层词表**职责不同，不可混用**：
///
/// <list type="bullet">
/// <item><see cref="Interjections"/>：**句首单字语气词**，会被逐个剥掉。只放"单独出现时必是水词、
/// 且不可能作为词首"的字——「额」故意不收（额度）、「啊/呀/嘛」故意不收（句末语气词承载语气，删了像改人说话）。</item>
/// <item><see cref="FillerPhrases"/>：**多字水词**，只在"整个分句就是它"或"连续重复"时才动。
/// 因此「那个项目」「这个方案」这类实义用法**永远不会被误伤**。</item>
/// <item><see cref="RepeatCollapseWords"/>：**可折叠的叠字词**，连续重复 ≥2 次时并成一次
/// （「我我我」→「我」）。刻意用白名单而不是"任意叠字都折叠"——后者会把「谢谢」「刚刚」「慢慢」改成
/// 「谢」「刚」「慢」，那是在改用户说的话，不是去水词。</item>
/// </list>
///
/// <para>词表可由 <c>tuning.json</c> 的 <c>voice.polish</c> 段覆盖（改文件即生效，见 <c>Framework.Tuning</c>）。</para>
/// </summary>
public sealed class SpeechPolishOptions
{
    /// <summary>句首单字语气词（默认表只收"不可能是词首"的字）</summary>
    public IReadOnlyCollection<string> Interjections { get; init; } = Array.Empty<string>();

    /// <summary>多字水词：整分句即它、或连续重复时删除</summary>
    public IReadOnlyCollection<string> FillerPhrases { get; init; } = Array.Empty<string>();

    /// <summary>连续重复即折叠成一次的叠字词</summary>
    public IReadOnlyCollection<string> RepeatCollapseWords { get; init; } = Array.Empty<string>();

    /// <summary>是否折叠标点与中日韩字符间的空格（不改字，只规整书写形式）</summary>
    public bool NormalizePunctuation { get; init; } = true;

    /// <summary>
    /// 默认句首语气词。只收"单字出现即水词、且不做词首"的字：嗯 呃 唔 诶 欸 哎 唉 哦 噢 喔 呀 啊。
    /// 有意不收：「额」（额度、额外）、「吧/呢/嘛」（句末语气词承载语气，删了像改人说话）。
    /// </summary>
    public static readonly string[] DefaultInterjections =
        { "嗯", "呃", "唔", "诶", "欸", "哎", "唉", "哦", "噢", "喔", "呀", "啊" };

    /// <summary>默认多字水词（只在整分句即它 / 连续重复时删，故不会误伤「那个项目」）</summary>
    public static readonly string[] DefaultFillerPhrases =
        { "那个", "这个", "就是说", "也就是说", "然后呢", "所以呢", "怎么说呢", "那个什么" };

    /// <summary>默认叠字折叠白名单（刻意不含「谢谢/刚刚/慢慢/常常」等正常叠词）</summary>
    public static readonly string[] DefaultRepeatCollapseWords =
        { "我", "你", "他", "她", "它", "我们", "你们", "他们", "这个", "那个", "就是", "然后", "所以", "但是", "因为" };

    /// <summary>
    /// 共享默认实例（词表不可变，可安全跨线程复用）。
    /// **必须声明在三张默认词表之后**——C# 静态字段初始化按文本顺序执行，写在前面会读到 null。
    /// </summary>
    public static readonly SpeechPolishOptions Default = new()
    {
        Interjections = DefaultInterjections,
        FillerPhrases = DefaultFillerPhrases,
        RepeatCollapseWords = DefaultRepeatCollapseWords,
    };

    /// <summary>
    /// 从 <c>tuning.json</c> 的 <c>voice.polish</c> 段读取词表覆盖，**缺失或空数组都回落到内置默认**。
    ///
    /// <para>空数组按"没配"处理而不是"清空词表"：tuning.json 里留着空的 <c>[]</c> 是给用户的扩展点，
    /// 若把空数组当成"用户不想去水词"，那么任何人无意间删掉一个词都会静默废掉整个默认词典。</para>
    /// </summary>
    public static SpeechPolishOptions FromTuning()
    {
        var interjections = Framework.Tuning.Strings("voice.polish", "interjections", DefaultInterjections);
        var fillers = Framework.Tuning.Strings("voice.polish", "fillerPhrases", DefaultFillerPhrases);
        var repeats = Framework.Tuning.Strings("voice.polish", "repeatCollapseWords", DefaultRepeatCollapseWords);

        return new SpeechPolishOptions
        {
            Interjections = interjections.Length > 0 ? interjections : DefaultInterjections,
            FillerPhrases = fillers.Length > 0 ? fillers : DefaultFillerPhrases,
            RepeatCollapseWords = repeats.Length > 0 ? repeats : DefaultRepeatCollapseWords,
        };
    }
}

/// <summary>
/// 整理文字（ADR-0014，对标微信 PC「整理文字」）：去掉口头语与结巴重复，规整标点。
///
/// <para><b>纯函数、无 IO、无副作用</b>——LLM 润色是另一层（<see cref="VoicePolishLlmClient"/>），
/// 本类永远可用、永远不联网，是"整理"功能的兜底。LLM 未配置密钥时必须静默走这一层。</para>
///
/// <para><b>保守优先于激进</b>：整理文字最大的风险不是"没删干净"，而是把用户的实义词删掉——
/// 那会让用户觉得"它改我说话"，比不去水词糟糕得多。所以本实现的所有删除动作都必须有
/// **结构性依据**（处于句首 / 整分句即水词 / 连续重复），而不是"看到这两个字就删"。
/// 这条取舍有代价：ASR 若把「嗯那个我觉得」连成一串不带标点，只有「嗯」会被去掉。这是知情的边界。</para>
///
/// <para><b>只处理分句结构</b>：以标点与空白切分分句，删除动作都发生在分句内部或其首尾，
/// 不做跨分句的重排——保持文本顺序即保持用户的原话。</para>
/// </summary>
public static class SpeechTextPolisher
{
    /// <summary>整理文本（用默认词典）。</summary>
    public static SpeechPolishResult Polish(string? raw) => Polish(raw, null);

    /// <summary>整理文本（指定词典）。</summary>
    public static SpeechPolishResult Polish(string? raw, SpeechPolishOptions? options)
    {
        options ??= SpeechPolishOptions.Default;
        var text = raw ?? "";
        if (text.Length == 0) return new SpeechPolishResult("", 0);

        var interjections = BuildSet(options.Interjections, 1, 2);
        var fillers = BuildSet(options.FillerPhrases, 2, 8);
        var repeatWords = BuildSet(options.RepeatCollapseWords, 1, 4);

        var sb = new StringBuilder(text.Length);
        int removed = 0;
        int i = 0;
        while (i < text.Length)
        {
            if (IsBoundary(text[i]))
            {
                sb.Append(text[i]);
                i++;
                continue;
            }

            int end = i;
            while (end < text.Length && !IsBoundary(text[end])) end++;
            var clause = text.Substring(i, end - i);
            i = end;

            removed += StripClause(clause, ref sb, interjections, fillers, repeatWords);
        }

        var result = sb.ToString();
        if (options.NormalizePunctuation)
        {
            result = NormalizeWhitespace(result);
            result = CollapsePunctuation(result);
            result = TrimLeadingPunctuation(result);
        }
        result = result.Trim();

        // 兜底：整句被剥空（用户只说了声「嗯」）时交回原文，绝不返回空串——
        // 「整理」把内容清空是最坏的结果，宁可原样还给用户。
        if (result.Length == 0)
        {
            var fallback = text.Trim();
            if (fallback.Length > 0) return new SpeechPolishResult(fallback, 0);
        }

        return new SpeechPolishResult(result, removed);
    }

    /// <summary>
    /// 处理一个分句（标点/空白之间的一段），把结果追加到 <paramref name="sb"/>，返回删掉的字符数。
    /// 顺序有讲究：先删"整分句即水词"（此时才知道分句边界），再剥句首语气词，最后折叠叠字——
    /// 折叠放最后，因为它依赖前面的删除结果（「嗯我我我」剥掉「嗯」后「我我我」才成为句首）。
    /// </summary>
    private static int StripClause(string clause, ref StringBuilder sb,
        HashSet<string> interjections, HashSet<string> fillers, HashSet<string> repeatWords)
    {
        int removed = 0;
        var body = clause;

        // ① 整分句就是水词（可能重复叠加，如「那个那个」）→ 整分句丢弃
        while (true)
        {
            var stripped = StripWholeClauseFiller(body, fillers);
            if (stripped.Length == body.Length) break;
            removed += body.Length - stripped.Length;
            body = stripped;
        }
        if (body.Length == 0) return removed;

        // ② 句首单字语气词的连续串（「嗯嗯呃我们走」→「我们走」）。
        // 整分句都是语气词（用户只说了声「嗯」）也照剥，剥空的兜底交给 Polish 的"空结果回落原文"。
        int start = 0;
        while (start < body.Length && interjections.Contains(body.Substring(start, 1))) start++;
        if (start > 0)
        {
            removed += start;
            body = body.Substring(start);
        }
        if (body.Length == 0) return removed;

        // ③ 连续重复的叠字词并成一次（「我我我」→「我」，「这个这个」→「这个」）
        var collapsed = CollapseRepeats(body, repeatWords);
        if (collapsed.Length != body.Length)
        {
            removed += body.Length - collapsed.Length;
            body = collapsed;
        }

        sb.Append(body);
        return removed;
    }

    /// <summary>分句整体由水词短语拼成（含重复）时返回空串；否则原样返回。</summary>
    private static string StripWholeClauseFiller(string clause, HashSet<string> fillers)
    {
        var rest = clause;
        while (rest.Length > 0)
        {
            string? hit = null;
            foreach (var f in fillers)
            {
                if (f.Length <= rest.Length && rest.StartsWith(f, StringComparison.Ordinal)
                    && (hit == null || f.Length > hit.Length))
                {
                    hit = f;   // 取最长匹配，避免「那个什么」被「那个」先吃掉
                }
            }
            if (hit == null) return clause;   // 出现非水词内容：整分句不动
            rest = rest.Substring(hit.Length);
        }
        return rest;
    }

    /// <summary>把连续重复 ≥2 次的叠字词并成一次；不在白名单里的重复一律保留。</summary>
    private static string CollapseRepeats(string text, HashSet<string> repeatWords)
    {
        var sb = new StringBuilder(text.Length);
        int i = 0;
        while (i < text.Length)
        {
            string? word = null;
            for (int len = Math.Min(4, text.Length - i); len >= 1; len--)
            {
                var candidate = text.Substring(i, len);
                if (repeatWords.Contains(candidate)) { word = candidate; break; }
            }
            if (word == null)
            {
                sb.Append(text[i]);
                i++;
                continue;
            }

            sb.Append(word);
            i += word.Length;
            while (i + word.Length <= text.Length
                   && string.CompareOrdinal(text, i, word, 0, word.Length) == 0)
            {
                i += word.Length;   // 吞掉后续重复
            }
        }
        return sb.ToString();
    }

    /// <summary>标点规整：同类连写并成一个；「。，」「，。」这类混写取句末终结符。</summary>
    private static string CollapsePunctuation(string text)
    {
        var sb = new StringBuilder(text.Length);
        int i = 0;
        while (i < text.Length)
        {
            if (!IsPunctuation(text[i]))
            {
                sb.Append(text[i]);
                i++;
                continue;
            }

            char best = text[i];
            bool bestIsTerminal = IsTerminalPunctuation(best);
            int j = i + 1;
            while (j < text.Length && IsPunctuation(text[j]))
            {
                if (!bestIsTerminal && IsTerminalPunctuation(text[j]))
                {
                    best = text[j];
                    bestIsTerminal = true;
                }
                j++;
            }
            sb.Append(best);
            i = j;
        }
        return sb.ToString();
    }

    /// <summary>折叠空白，并去掉两个中日韩字符之间被 ASR 插进来的空格。</summary>
    private static string NormalizeWhitespace(string text)
    {
        var sb = new StringBuilder(text.Length);
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (char.IsWhiteSpace(c) || c == '　')
            {
                bool prevCjk = sb.Length > 0 && IsCjk(sb[sb.Length - 1]);
                int k = i + 1;
                while (k < text.Length && (char.IsWhiteSpace(text[k]) || text[k] == '　')) k++;
                bool nextCjk = k < text.Length && IsCjk(text[k]);
                if (prevCjk && nextCjk) { i = k - 1; continue; }   // 中文字之间的空格：直接吃掉
                if (sb.Length > 0 && sb[sb.Length - 1] != ' ') sb.Append(' ');
                i = k - 1;
                continue;
            }
            sb.Append(c);
        }
        return sb.ToString();
    }

    /// <summary>去掉开头的标点（ASR 常给出「，我们今天…」；结尾的句号保留，那是正常的句读）。</summary>
    private static string TrimLeadingPunctuation(string text)
    {
        int i = 0;
        while (i < text.Length && (IsPunctuation(text[i]) || text[i] == ' ')) i++;
        return i == 0 ? text : text.Substring(i);
    }

    /// <summary>把词表编译成集合，并丢掉长度不在 [min, max] 内的项（防 tuning.json 配错导致误删）。</summary>
    private static HashSet<string> BuildSet(IReadOnlyCollection<string>? words, int min, int max)
    {
        var set = new HashSet<string>(StringComparer.Ordinal);
        if (words == null) return set;
        foreach (var w in words)
        {
            if (string.IsNullOrEmpty(w)) continue;
            if (w.Length < min || w.Length > max) continue;
            set.Add(w);
        }
        return set;
    }

    private static bool IsBoundary(char c) => IsPunctuation(c) || char.IsWhiteSpace(c) || c == '　';

    private static bool IsPunctuation(char c) => c switch
    {
        ',' or '.' or '?' or '!' or ';' or ':' or '、' or '。' or '，' or '？' or '！' or '；' or '：'
            or '…' or '—' or '～' or '~' or '‘' or '’' or '“' or '”' => true,
        _ => false,
    };

    private static bool IsTerminalPunctuation(char c) => c is '。' or '？' or '！' or '?' or '!' or '…';

    private static bool IsCjk(char c) => c >= '一' && c <= '鿿';
}
