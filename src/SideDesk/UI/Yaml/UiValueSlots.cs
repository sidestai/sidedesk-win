using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace SideDesk.UI.Yaml;

/// <summary>
/// <see cref="UiRenderer"/> 的**值槽位系统**（partial 拆分）：
/// 统一取值入口（<c>ApplyValueSlot</c>）、token 解析与用户数据回落
/// （<c>ApplyTokenSlot</c>）、通用版面属性（<c>ApplyCommon</c>）、渲染上下文（<c>Ctx</c>）。
///
/// <para><b>为什么拆</b>：check-ui-decoupling 对进基线的文件要求只减不增 ——
/// 渲染器加"用户数据回落"与"Repeat 绑定列数"时越线了。拆出后两个文件各 <800 行，
/// 且"节点渲染"与"取值系统"本来就是两条演进线。</para>
/// </summary>
public static partial class UiRenderer
{
    private sealed class Ctx
    {
        private readonly List<Action> _rebinders;
        private readonly List<(string Name, IUiDataSource Source)> _scopes;

        public Ctx(UiRegistries reg, IUiDataSource? data, IUiActionHost? actions,
                   List<Action>? rebinders = null,
                   List<(string Name, IUiDataSource Source)>? scopes = null)
        {
            Reg = reg;
            Data = data;
            Actions = actions;
            _rebinders = rebinders ?? new List<Action>();
            _scopes = scopes ?? new List<(string, IUiDataSource)>();
        }

        public UiRegistries Reg { get; }
        public IUiDataSource? Data { get; }
        public IUiActionHost? Actions { get; }

        /// <summary>数据变化时重跑的动作（每个绑定一处）</summary>
        public List<Action> Rebinders => _rebinders;

        /// <summary>当前作用域栈（内层在末尾）</summary>
        public IReadOnlyList<(string Name, IUiDataSource Source)> Scopes => _scopes;

        /// <summary>
        /// 进入一层作用域（<c>Repeat</c> 的每一项）。**共享同一份重求值登记表** ——
        /// 否则子节点里登记的绑定不会随数据变化被重跑。
        /// </summary>
        public Ctx WithScope(string name, IUiDataSource source)
        {
            var scopes = new List<(string, IUiDataSource)>(_scopes) { (name, source) };
            return new Ctx(Reg, Data, Actions, _rebinders, scopes);
        }

        /// <summary>
        /// 解析绑定路径：<c>as.field</c> 从**内层**作用域找 <c>as</c>（内层遮蔽外层）；
        /// 不匹配任何作用域则问卡片级数据源。
        /// </summary>
        public bool Resolve(string path, out object? value)
        {
            for (var i = _scopes.Count - 1; i >= 0; i--)
            {
                var (name, src) = _scopes[i];
                if (path.Length > name.Length + 1
                    && path.StartsWith(name, StringComparison.Ordinal)
                    && path[name.Length] == '.')
                {
                    return src.TryGet(path[(name.Length + 1)..], out value);
                }
            }
            if (Data != null) return Data.TryGet(path, out value);
            value = null;
            return false;
        }
    }

    private static void ApplyValueSlot(UiNode node, string prop, Ctx ctx, string here, Action<string> apply)
    {
        var raw = Prop(node, prop);
        if (raw.Length >= 2 && raw[0] == '{' && raw[^1] == '}')
        {
            var path = raw[1..^1];
            void Eval()
            {
                if (ctx.Resolve(path, out var v)) apply(v?.ToString() ?? "");
                else { apply(""); Log($"{here}.{prop} 绑定路径 '{raw}' 取不到（数据源未提供）"); }
            }
            ctx.Rebinders.Add(Eval);
            Eval();
            return;
        }
        if (raw.Length >= 1 && raw[0] == '@') { apply(Framework.Lang.T(raw[1..])); return; }
        apply(raw);
    }

    /// <summary>
    /// 读 <c>bind:</c> 里的路径（值在加载时已去掉花括号）。**与 <see cref="BindText"/> 的区别**：
    /// <c>bind</c> 用于**没有字面量形态**的属性 —— 如 <c>Meter.value/max</c>，它们永远是数据，
    /// 写成字面量没有意义（注册表的 bindable 也据此声明）。未声明即不绑，不报错。
    /// </summary>
    private static void BindProp(UiNode node, string name, Ctx ctx, string here, Action<string> apply)
    {
        if (!node.Bind.TryGetValue(name, out var path) || path.Length == 0) return;
        void Eval()
        {
            if (ctx.Resolve(path, out var v)) apply(v?.ToString() ?? "");
            else { Log($"{here}.{name} 绑定路径 '{{{path}}}' 取不到（数据源未提供）"); }
        }
        ctx.Rebinders.Add(Eval);
        Eval();
    }

    /// <summary>
    /// 颜色槽位：语义名 → 资源键 → <c>SetResourceReference</c>（动态引用，随换肤生效）。
    ///
    /// <para><b>声明省略时用 <paramref name="fallback"/>，绝不落到"继承"</b>：
    /// 靠继承就是 ADR-0012 的 P6 坑（"宿主底色一变即破相"）。而 P6 的既有门禁
    /// （<c>check-style</c> 的 <c>new TextBlock\s*[\{{\r]</c> 正则）**看不见渲染器造的控件** ——
    /// 它只匹配对象初始化器写法，而这里是工厂方法 <c>new TextBlock()</c>。
    /// 所以这条覆盖必须放在渲染器里：**省略 = 取主题默认值，永不是"没设"**。</para>
    /// </summary>
    private static void ApplyBrush(UiNode node, string prop, Ctx ctx, FrameworkElement el,
                                   DependencyProperty target, string? fallback)
        => ApplyTokenSlot(node, prop, ctx, el, "brush", fallback, key =>
            el.SetResourceReference(target, key), v => { },
            raw => el.SetValue(target, raw));

    /// <summary>
    /// 字号槽位。**必须传 DP**：<c>TextBlock.FontSizeProperty</c> 与 <c>Control.FontSizeProperty</c>
    /// 是两个不同的依赖属性，按 <c>Control</c> 收参会让 TextBlock 系编译不过。
    /// </summary>
    private static void ApplyFontSize(UiNode node, string prop, Ctx ctx, FrameworkElement el,
                                      DependencyProperty fontProperty, string? fallback = null)
        => ApplyTokenSlot(node, prop, ctx, el, "font", fallback, key =>
            el.SetResourceReference(fontProperty, key), v => { },
            raw => el.SetValue(fontProperty, raw));

    /// <summary>
    /// token 槽位（颜色/字号/圆角）的**统一取值路径**。支持两种来源：
    /// <list type="bullet">
    /// <item>字面语义名（<c>color: accent</c>）—— 直接查表。</item>
    /// <item><b>绑定</b>（<c>color: "{day.level}"</c>）—— <b>语义名由数据给</b>。
    /// 这是 P2 才加上的：每日活跃的行色、日历的格子深浅、看板的条目色都是"数据算出来的"，
    /// 而**计算归数据源**（ADR-0017 §1：YAML 不做运算），所以数据源返回语义名、渲染器查表。
    /// 校验器早就允许这样（<c>CheckToken</c> 对绑定直接放行），缺的只是渲染器这一侧。</item>
    /// </list>
    ///
    /// <para>绑定时**登记重求值**：数据变了，颜色/字号要跟着变（否则就是"首帧对、之后不更新"）。</para>
    /// </summary>
    private static void ApplyTokenSlot(UiNode node, string prop, Ctx ctx, FrameworkElement el,
                                       string kind, string? fallback, Action<string> applyKey)
        => ApplyTokenSlot(node, prop, ctx, el, kind, fallback,
            applyKey, v => { }, _ => { });

    /// <summary>
    /// 带**用户数据回落**的版本。<paramref name="applyRaw"/> 处理"绑定取到的值不是语义名"的情况：
    /// <paramref name="kind"/> 为 <c>font</c> 时回落数值、为 <c>brush</c> 时回落颜色串。
    ///
    /// <para><b>为什么要有这条回落</b>：数据看板的数据项字号/颜色是**用户在样式对话框里配的任意值**
    /// （int / 颜色串），经绑定流入 —— 那是**用户运行时数据**，不是声明字面量。ADR-0017 §4 管的是
    /// <b>声明</b>不得带字面量（门禁扫 YAML 与代码），管不着用户配置；仓库自己也有先例
    /// （自定义主题就接受用户 hex）。绑定值先按语义名查表（命中 = 主题感知），查不到才回落，
    /// 两头都不行记日志并不设值。</para>
    /// </summary>
    private static void ApplyTokenSlot(UiNode node, string prop, Ctx ctx, FrameworkElement el,
                                       string kind, string? fallback, Action<string> applyKey,
                                       Action<string> applyRawText, Action<object> applyRawValue)
    {
        var raw = Prop(node, prop);
        if (raw.Length == 0) raw = fallback ?? "";
        // 未声明且**没有**默认值（fallback=null）⇒ 不设局部值，交给控件的隐式样式。
        // 这是有意留的口子：Button/Toggle 在 Controls.xaml 里有隐式样式，而那个样式
        // **本身就挂了主题资源**（绑定 AppSettings，会跟随换肤）—— 给它们设局部值反而会
        // 盖掉样式。判据是"这个控件有没有主题隐式样式"，不是"有没有写 color"。
        if (raw.Length == 0) return;

        void Apply(string semantic)
        {
            if (semantic.Length == 0) return;
            var key = ctx.Reg.ResourceKey(kind, semantic);
            if (key == null)
            {
                Log($"{el.GetType().Name}.{prop} 的 {kind} 语义名 '{semantic}' 不在 tokens.v1.json");
                return;
            }
            applyKey(key);
        }

        if (raw.Length >= 2 && raw[0] == '{' && raw[^1] == '}')
        {
            var path = raw[1..^1];
            void Eval()
            {
                if (!ctx.Resolve(path, out var v))
                {
                    Log($"{el.GetType().Name}.{prop} 的 {kind} 绑定 '{raw}' 取不到（数据源未提供）");
                    return;
                }
                var semantic = v?.ToString() ?? "";
                // 空串 = 数据源有意"不设值"（如每日活跃非今天格子的无边框）。与字面量路径
                // （Apply 遇空静默返回）对齐：跳过，不进用户值回落 —— BrushConverter 解析
                // 空串会抛 FormatException，再刷一条"既不是语义名也不是用户值"的日志。
                if (semantic.Length == 0) return;
                if (ctx.Reg.IsToken(kind, semantic)) { Apply(semantic); return; }
                // 不是语义名 → 按用户数据回落（见方法注释）；两头不行才记日志
                if (TryApplyRaw(kind, semantic, applyRawText, applyRawValue)) return;
                Log($"{el.GetType().Name}.{prop} 的 {kind} 绑定值 '{semantic}' 既不是语义名也不是可识别的用户值");
            }
            ctx.Rebinders.Add(Eval);
            Eval();
            return;
        }

        Apply(raw);
    }

    /// <summary>用户数据回落：font 收数值、brush 收颜色串。都不认返回 false</summary>
    private static bool TryApplyRaw(string kind, string value, Action<string> applyRawText, Action<object> applyRawValue)
    {
        if (kind == "font" && double.TryParse(value.Trim(), NumberStyles.Float,
                CultureInfo.InvariantCulture, out var size))
        {
            applyRawValue(size);
            return true;
        }
        if (kind == "brush")
        {
            try
            {
                var brush = new System.Windows.Media.BrushConverter().ConvertFromString(value.Trim());
                if (brush is System.Windows.Media.Brush b) { applyRawValue(b); return true; }
            }
            catch { /* 不是颜色串，交给调用方记日志 */ }
        }
        _ = applyRawText;   // 文本类回落暂无（保留参数对称，将来 textToken 若需原样直出再接）
        return false;
    }

    /// <summary>
    /// 字号槽位。**必须传 DP**：<c>TextBlock.FontSizeProperty</c> 与 <c>Control.FontSizeProperty</c>
    /// 是两个不同的依赖属性，按 <c>Control</c> 收参会让 TextBlock 系编译不过。
    /// </summary>

    /// <summary>
    /// 读一个**结构性**属性（决定容器怎么建：列数、间距、方向）。这类属性**不接受绑定** ——
    /// 一变就得整段重建（像 Repeat 那样），而目前没有卡片需要。**拿到绑定要记日志**：
    /// 静默按默认值处理会表现为"YAML 里写了但没生效"，那是最难查的一类。
    /// </summary>
    private static string StructuralProp(UiNode node, string prop, string here)
    {
        var v = Prop(node, prop);
        if (v.Length >= 2 && v[0] == '{' && v[^1] == '}')
        {
            Log($"{here}.{prop} 是结构性属性（决定容器怎么建），不支持绑定 '{v}' —— 已按默认值处理");
            return "";
        }
        return v;
    }

    private static double Num(string s, double fallback) =>
        double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : fallback;

    private static void Log(string message) => Framework.RuntimeLog.Debug("ui.yaml", message);
}
