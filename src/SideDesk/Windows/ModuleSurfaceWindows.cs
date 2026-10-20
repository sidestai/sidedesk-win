using System;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using SideDesk.Models;
using SideDesk.Services.Modules;
using SideDesk.UI;

namespace SideDesk.Windows;

/// <summary>
/// 模块声明界面的**窗口容器**基类（#708）：把「挂载面运行时 ↔ 窗口生命周期」的公共接线
/// 收在一处——取运行时、订阅声明/状态变化（**经 Dispatcher 切回 UI 线程**，#691 的教训：
/// <see cref="ModuleUiRuntime.Changed"/> 在帧泵线程广播，原地渲染会抛跨线程异常且被吞，
/// 界面永久停在「等待声明」）、渲染（容器无关构建器 <see cref="ModuleUiSurfaceBuilder"/>）、
/// 关窗即撤退运行时。
///
/// <para>子类只定形态差异：工具面板（<see cref="ModuleToolWindow"/>，普通窗口）与悬浮窗
/// （<see cref="ModuleOverlayWindow"/>，无边框置顶）。同一份 sideui/v1 声明，不同宿主容器。</para>
/// </summary>
public abstract class ModuleSurfaceWindow : Controls.ThemedWindow
{
    /// <summary>挂载面运行时（构造时取得；关闭时撤退）。</summary>
    protected ModuleUiRuntime Runtime { get; }

    /// <summary>
    /// 挂载面 token（`"tool"` / `"overlay"`）：`ui.lifecycle` 帧用它告诉模块「哪个面变了」，
    /// 字面与 `module.json` 的 mounts 白名单同源（<see cref="ModuleMounts"/>）。
    /// </summary>
    public abstract string SurfaceToken { get; }

    /// <summary>模块清单（标题等展示字段用）。</summary>
    protected ModuleManifest Manifest { get; }

    private readonly string _surfaceKey;

    /// <summary>构造并完成首次渲染（不 Show）。</summary>
    /// <param name="surfaceKey">挂载面键（子类给前缀 + 模块 id，与 <see cref="ModuleUiRuntime.ForSurface"/> 对齐）</param>
    protected ModuleSurfaceWindow(ModuleManifest manifest, string surfaceKey)
    {
        Manifest = manifest;
        _surfaceKey = surfaceKey;
        Runtime = ModuleUiRuntime.ForSurface(surfaceKey, manifest);
        Title = manifest.DisplayName;
        Loaded += (_, _) => Rebuild();
        Closed += (_, _) =>
        {
            Runtime.Changed -= OnRuntimeChanged;
            // closed 必须发在 Retreat **之前**：后者会释放运行时（含边车连接），之后模块永远收不到。
            EmitLifecycle("closed");
            ModuleUiRuntime.Retreat(_surfaceKey);
        };
    }

    /// <summary>订阅声明/状态变化（须在 Show 之前调；先订阅后首渲，堵「声明在读与订阅之间到达」的竞态）。</summary>
    protected void StartListening()
    {
        Runtime.Changed += OnRuntimeChanged;
        Rebuild();
    }

    /// <summary>
    /// 给模块发一帧 `ui.lifecycle`（#774）。边车已退时静默（<see cref="ModuleUiRuntime.NotifyLifecycle"/> 返回 false）。
    /// </summary>
    /// <param name="evt">opened / focused / closed / hidden。</param>
    /// <param name="activation">深度链接载荷（仅 opened/focused 可能带）。</param>
    internal void EmitLifecycle(string evt, JsonElement? activation = null)
        => Runtime.NotifyLifecycle(SurfaceToken, evt, activation);

    /// <summary>帧泵线程回调：切回 UI 线程重渲染；调度失败（Dispatcher 已停摆）只记日志。</summary>
    private void OnRuntimeChanged()
    {
        try
        {
            Dispatcher.BeginInvoke(() =>
            {
                try { Rebuild(); }
                catch (Exception ex) { Framework.RuntimeLog.Warn("Modules", $"[moduleUi] {Manifest.Id} 窗口重渲染失败：{ex.Message}"); }
            });
        }
        catch (Exception ex)
        {
            Framework.RuntimeLog.Warn("Modules", $"[moduleUi] {Manifest.Id} 窗口渲染调度失败（Dispatcher 已停摆？）：{ex.Message}");
        }
    }

    /// <summary>重建内容（渲染 + 标题同步）：挂到 <see cref="ContentMount"，子类可把内容区放在自绘标题条之下。</summary>
    protected void Rebuild()
    {
        var (title, content) = ModuleUiSurfaceBuilder.Render(Runtime, Manifest.DisplayName);
        Title = title;
        var mount = ContentMount;
        if (mount is Border b) b.Child = content;
        else if (mount is ContentControl cc) cc.Content = content;
        else Content = content;   // 缺省：整窗即内容（工具面板形态）
    }

    /// <summary>内容挂载点：缺省整窗；悬浮窗 override 成自绘标题条下方的内容宿主。</summary>
    protected virtual FrameworkElement ContentMount => this;
}

/// <summary>
/// 模块**工具面板**窗口（#708，mounts 含 <c>tool</c>）：普通可调窗口承载模块声明的 sideui/v1
/// 界面——形态对标内置工具（标题锁定器那一族）的「打开面板」，激活挂窗口首次打开。
/// </summary>
public sealed class ModuleToolWindow : ModuleSurfaceWindow
{
    /// <summary>工具面键前缀（与 <see cref="ModuleUiRuntime.ForSurface"/> 的键约定对齐）。</summary>
    public const string SurfacePrefix = "tool:";

    /// <inheritdoc />
    public override string SurfaceToken => ModuleMounts.Tool;

    public ModuleToolWindow(ModuleManifest manifest)
        : base(manifest, SurfacePrefix + manifest.Id)
    {
        Width = 440;
        Height = 560;
        MinWidth = 320;
        MinHeight = 360;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        StartListening();
    }
}

/// <summary>
/// 模块**悬浮窗**（#708，mounts 含 <c>overlay</c>）：无边框置顶小窗承载 sideui/v1 界面——
/// 形态对标 AI 助手/语音那类非卡片流的桌面浮动呈现。自绘标题条（模块名 + 关闭），
/// 按住标题条拖动，激活挂窗口首次打开。
/// </summary>
public sealed class ModuleOverlayWindow : ModuleSurfaceWindow
{
    /// <summary>悬浮面键前缀（与 <see cref="ModuleUiRuntime.ForSurface"/> 的键约定对齐）。</summary>
    public const string SurfacePrefix = "overlay:";

    /// <inheritdoc />
    public override string SurfaceToken => ModuleMounts.Overlay;

    public ModuleOverlayWindow(ModuleManifest manifest)
        : base(manifest, SurfacePrefix + manifest.Id)
    {
        Width = 380;
        Height = 500;
        MinWidth = 280;
        MinHeight = 320;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.CanResizeWithGrip;
        Topmost = true;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;

        // 无边框窗的自绘标题条：模块名（拖动区）+ 关闭按钮；内容区由基类 Rebuild 挂到 ContentHost
        var root = new DockPanel();
        var bar = new DockPanel { LastChildFill = true };
        var close = new Button
        {
            Content = new TextBlock { Text = "✕" },
            Focusable = false,
            Padding = new Thickness(8, 2, 8, 2),
            Margin = new Thickness(0, 2, 4, 2),
            Cursor = System.Windows.Input.Cursors.Hand,
        };
        // 字号走主题令牌（SetResourceReference）：骨架不写死视觉值（皮肤耦合门禁只减不增）
        close.SetResourceReference(System.Windows.Controls.Control.FontSizeProperty, "FontSizeSmall");
        close.Click += (_, _) => Close();
        DockPanel.SetDock(close, Dock.Right);
        var name = new TextBlock
        {
            Text = manifest.DisplayName,
            FontWeight = FontWeights.Bold,
            Margin = new Thickness(10, 6, 4, 6),
            VerticalAlignment = VerticalAlignment.Center,
        };
        name.SetResourceReference(TextBlock.ForegroundProperty, "BrushTextMain");
        bar.Children.Add(close);
        bar.Children.Add(name);
        DockPanel.SetDock(bar, Dock.Top);
        root.Children.Add(bar);
        root.Children.Add(ContentHost);
        Content = root;
        // 标题条拖动（按在关闭按钮上不拖，与 NotificationCenterWindow 同款判定）
        bar.MouseLeftButtonDown += (_, e) =>
        {
            if (e.OriginalSource is Button) return;
            if (System.Windows.Input.Mouse.LeftButton == System.Windows.Input.MouseButtonState.Pressed) DragMove();
        };

        StartListening();
    }

    /// <summary>内容宿主（Rebuild 挂载点）：悬浮窗的内容区在自绘标题条之下。</summary>
    private readonly Border ContentHost = new() { Padding = new Thickness(4) };

    /// <summary>内容挂载点：自绘标题条下方的内容宿主（无边框窗的标题条不能被 Rebuild 覆盖）。</summary>
    protected override FrameworkElement ContentMount => ContentHost;
}
