using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using SideDesk.Models;
using SideDesk.Services.Modules;

namespace SideDesk.ViewModels;

/// <summary>
/// 工具页「模块工具与悬浮窗」区的独立段 ViewModel（#708）：展示声明了 <c>tool</c> / <c>overlay</c>
/// 挂载形态的已装第三方模块，动作经事件钩子回调页面 code-behind 开窗（ViewModel 不构造窗口）。
///
/// <para><b>为什么单开一段而不是并进 <c>ToolsSettingsViewModel</c></b>：本段要摸模块目录
/// （ModuleCatalog/ModuleManifest/ModuleMountKind，Models 与 Modules 领域）——工具页主 VM 的
/// 领域扇出在冻结名单（check-ui-decoupling 只减不增），跨领域的活收敛在本文件（自身扇出
/// 低于冻结线）；主 VM 以组合属性持有本段（同 UI 领域，扇出零增长）。</para>
/// </summary>
public sealed class ModuleToolsSectionViewModel : ViewModelBase
{
    private readonly IModuleToolsSeam _seam;

    public ModuleToolsSectionViewModel(IModuleToolsSeam? seam = null)
    {
        _seam = seam ?? new ModuleToolsSeam();
        OpenToolCommand = new RelayCommand(o =>
        {
            if (o is ModuleToolRowViewModel r) OpenModuleTool?.Invoke(r.Manifest);
        });
        OpenOverlayCommand = new RelayCommand(o =>
        {
            if (o is ModuleToolRowViewModel r) OpenModuleOverlay?.Invoke(r.Manifest);
        });
        Load();
    }

    /// <summary>打开某模块的工具面板（由页面 code-behind 接线到 <c>ModuleToolWindow</c>）</summary>
    public Action<ModuleManifest>? OpenModuleTool { get; set; }

    /// <summary>打开某模块的悬浮窗（由页面 code-behind 接线到 <c>ModuleOverlayWindow</c>）</summary>
    public Action<ModuleManifest>? OpenModuleOverlay { get; set; }

    /// <summary>区行列表（只含声明了 tool/overlay 形态的模块）</summary>
    public ObservableCollection<ModuleToolRowViewModel> Rows { get; } = new();

    /// <summary>是否有可展示的第三方模块（无则整区隐藏——没装模块时不留空标题）</summary>
    public bool HasAny => Rows.Count > 0;

    /// <summary>打开工具面板（CommandParameter = 行 VM）</summary>
    public RelayCommand OpenToolCommand { get; }

    /// <summary>打开悬浮窗（CommandParameter = 行 VM）</summary>
    public RelayCommand OpenOverlayCommand { get; }

    /// <summary>读已装模块目录重建本区（#708：导航到本页时刷新）。</summary>
    public void Load()
    {
        Rows.Clear();
        foreach (var r in _seam.ScanMountable())
            Rows.Add(r);
        OnPropertyChanged(nameof(HasAny));
    }
}

/// <summary>工具页模块区的域接缝：扫描并装配行数据（单测注入替身；实现摸模块目录）。</summary>
public interface IModuleToolsSeam
{
    /// <summary>扫描声明了 tool/overlay 形态的已装模块，装配为行数据（无则空表）</summary>
    IReadOnlyList<ModuleToolRowViewModel> ScanMountable();
}

/// <summary>接缝的真实实现：目录视图 + 形态过滤 + 行装配。</summary>
internal sealed class ModuleToolsSeam : IModuleToolsSeam
{
    public IReadOnlyList<ModuleToolRowViewModel> ScanMountable()
    {
        var rows = new List<ModuleToolRowViewModel>();
        foreach (var m in new ModuleCatalog().Scan())
        {
            if (!m.HasMount(ModuleMountKind.Tool) && !m.HasMount(ModuleMountKind.Overlay)) continue;
            rows.Add(new ModuleToolRowViewModel(m));
        }
        return rows;
    }
}

/// <summary>
/// 工具页「模块工具与悬浮窗」区的数据行（#708）：一个声明了 tool/overlay 形态的已装模块。
/// 纯数据（与插件页 ModuleRowViewModel 同形），外观由 DataTemplate 决定。
/// </summary>
public sealed class ModuleToolRowViewModel
{
    public ModuleToolRowViewModel(ModuleManifest manifest)
    {
        Manifest = manifest;
        Name = manifest.DisplayName;
        Description = manifest.DisplayDescription;
        HasDescription = !string.IsNullOrEmpty(Description);
        HasTool = manifest.HasMount(ModuleMountKind.Tool);
        HasOverlay = manifest.HasMount(ModuleMountKind.Overlay);
    }

    /// <summary>模块清单原件（开窗回调回传给页面）</summary>
    public ModuleManifest Manifest { get; }

    /// <summary>显示名（按宿主语言解析）</summary>
    public string Name { get; }

    /// <summary>模块自述（可为空）</summary>
    public string Description { get; }

    /// <summary>是否有自述</summary>
    public bool HasDescription { get; }

    /// <summary>是否声明了工具形态（mounts 含 tool → 显示「打开工具面板」）</summary>
    public bool HasTool { get; }

    /// <summary>是否声明了悬浮形态（mounts 含 overlay → 显示「打开悬浮窗」）</summary>
    public bool HasOverlay { get; }
}
