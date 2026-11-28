using System;
using System.Collections.Generic;
using System.Windows;

namespace SideDesk.UI.Yaml;

/// <summary>
/// 卡片的数据来源。**刻意做窄**：只有"按路径取值"+"变了通知"两件事。
///
/// <para><b>为什么不做通用反射绑定</b>：那需要一整套属性路径解析、订阅管理、集合变更跟踪 ——
/// 计划里点名的风险就是"渲染器变成框架，框架工作无界"。绑定路径的**词汇表由卡片自己声明**，
/// 取不到就渲染成空并记一条 Debug 日志（**不抛** —— 一个数据源缺字段不该让整张卡崩）。
/// **静默返回 null 才是要避免的**：所以取不到会点名。</para>
/// </summary>
public interface IUiDataSource
{
    /// <summary>取绑定路径的值。返回 <c>false</c> 表示该路径未知。</summary>
    bool TryGet(string path, out object? value);

    /// <summary>数据变化。<b>可能在后台线程触发</b> —— 订阅方负责切回 UI 线程。</summary>
    event Action? Changed;

    /// <summary>
    /// 取一个**集合**（<c>Repeat</c> 的 <c>repeat.source</c>）。每一项是它自己的数据源，
    /// 子节点在 <c>{as.field}</c> 里按字段名向它取值。
    ///
    /// <para><b>有默认实现</b>：不支持集合的数据源（如系统指标）一个字都不用改。
    /// 集合类数据源覆盖它即可。</para>
    /// </summary>
    bool TryGetItems(string path, out IReadOnlyList<IUiDataSource> items)
    {
        items = Array.Empty<IUiDataSource>();
        return false;
    }
}

/// <summary>
/// 动作宿主：YAML 里的 <c>events: { click: <动作名> }</c> 只声明**动作名**，
/// 逻辑在宿主/模块里（ADR-0017 §1）。找不到动作名时报错而不是静默吞掉。
/// </summary>
public interface IUiActionHost
{
    /// <summary>执行一个动作。返回 <c>false</c> 表示该动作名未注册。</summary>
    bool TryInvoke(string action);

    /// <summary>
    /// **带值调用**：输入框这类"动作要带上用户给的东西"的节点走它。
    ///
    /// <para><b>默认实现丢弃 value 回落无值调用</b>——既有实现零破坏。为什么单开一条通道而不是
    /// 把值拼进动作名：ADR-0017 §1 明确"动作名不携带参数"（动作名是**约定**，不是数据），
    /// 值与动作分开传才不会让动作名变成一条迷你协议。节点侧同时把值写进元素的 <c>Tag</c>
    /// （与 FileDrop 同款），宿主若拿得到元素可以两处任选其一。</para>
    /// </summary>
    bool TryInvoke(string action, string? value) => TryInvoke(action);
}

/// <summary>把宿主的私有处理器包成 <see cref="IUiActionHost"/>（宿主通常只有一个方法要暴露）。</summary>
public sealed class DelegateUiActionHost : IUiActionHost
{
    private readonly Func<string, bool> _invoke;
    private readonly Func<string, string?, bool>? _invokeWithValue;

    public DelegateUiActionHost(Func<string, bool> invoke) => _invoke = invoke;

    /// <summary>带值处理器：需要接输入框内容的宿主用这个构造（<c>(action, value) =&gt; …</c>）。</summary>
    public DelegateUiActionHost(Func<string, string?, bool> invokeWithValue)
    {
        _invoke = action => invokeWithValue(action, null);
        _invokeWithValue = invokeWithValue;
    }

    public bool TryInvoke(string action, string? value) =>
        _invokeWithValue != null ? _invokeWithValue(action, value) : _invoke(action);

    public bool TryInvoke(string action) => _invoke(action);
}

/// <summary>
/// 一张渲染好的卡片。持有它 = 持有订阅；<see cref="Dispose"/> 退订。
///
/// <para><b>这是"折叠即挂起"的落点</b>（ADR-0018 §5）：卡片不可见时应当 Dispose，
/// 那样数据源订阅随之解除；而不只是把元素从视觉树摘下来。</para>
/// </summary>
public sealed class UiCardView : IDisposable
{
    private readonly Action _detach;
    private bool _disposed;

    /// <summary>
    /// <paramref name="data"/> **不归本视图所有** —— 数据源的生命周期由调用方掌握
    /// （现状与 <c>NativeModePanel</c> 原有的"面板 Loaded 订阅 / Unloaded 退订"一致）。
    /// 之所以不在这里顺手释放：数据源可能被多张卡片共用，先释放的那张会掐掉别人的更新；
    /// 要改成一卡一源（ADR-0018 §5「只为激活项订阅」）时再连同引用计数一起做。
    /// </summary>
    internal UiCardView(UIElement element, Action detach, UiDocument document)
    {
        Element = element;
        _detach = detach;
        Document = document;
    }

    public UIElement Element { get; }

    /// <summary>这张卡片的声明（标题槽位等还需要它）</summary>
    public UiDocument Document { get; }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _detach();
    }
}
