using System;
using SideDesk.Services.Modules;

namespace SideDesk.UI.Yaml.Cards;

/// <summary>
/// 模块卡的数据源（#657 批 2）：把 <see cref="ModuleUiRuntime"/> 的状态包投成绑定词表，
/// 供模块自己声明的 <c>sideui/v1</c> 布局里 <c>{path}</c> 取值。
///
/// <para>词表就是模块 <c>state</c> 事件 payload 的**顶层键**（不嵌套解析）——模块声明什么键，
/// 卡片就绑什么路径，宿主不替它造键。Changed 由运行器（后台线程）驱动，渲染器负责切 UI 线程。</para>
/// </summary>
public sealed class ModuleUiSource : IUiDataSource
{
    private readonly ModuleUiRuntime _runtime;

    private static readonly System.Collections.Generic.Dictionary<ModuleUiRuntime, ModuleUiSource> Cache =
        new(System.Collections.Generic.ReferenceEqualityComparer.Instance);

    /// <summary>取或建（同一条运行器只留一个数据源，避免重绘时重复挂 Changed 订阅）。</summary>
    public static ModuleUiSource For(ModuleUiRuntime runtime)
    {
        if (Cache.TryGetValue(runtime, out var hit)) return hit;
        var src = new ModuleUiSource(runtime);
        Cache[runtime] = src;
        return src;
    }

    private ModuleUiSource(ModuleUiRuntime runtime)
    {
        _runtime = runtime;
        _runtime.Changed += OnRuntimeChanged;
    }

    public event Action? Changed;

    public bool TryGet(string path, out object? value) => _runtime.TryGetState(path, out value);

    /// <summary>退订（卡片不可见时随 <c>UiCardView.Dispose</c> 一并解除）。</summary>
    public void Detach() => _runtime.Changed -= OnRuntimeChanged;

    private void OnRuntimeChanged() => Changed?.Invoke();
}
