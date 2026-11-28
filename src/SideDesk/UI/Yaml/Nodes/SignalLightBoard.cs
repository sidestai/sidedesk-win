using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using SideDesk.Models;

namespace SideDesk.UI.Yaml.Nodes;

/// <summary>
/// 信号灯看板的**视觉与状态机**宿主节点（自绘批次第一个，ADR-0017 §5 的宿主节点路线）。
///
/// <para><b>边界刻意划在这里</b>：灯的形状/亮灭/闪烁/条件求值/双定时器/订阅是自包含的渲染职责，
/// 归节点；每盏灯的点击切换与右键菜单（编辑/删除/设置）需要宿主对话框与配置保存，由宿主在
/// Wire 阶段挂到对应元素上（与 DataDashboard 的混合形态同构 —— 见 <c>WireDashboardItemBehaviors</c>）。</para>
///
/// <para><b>视觉逐字搬自 <c>NativeModePanel</c> 的旧实现</b>（CreateLightShape 的形状分派 /
/// ApplyLightVisual 的亮灭配色——含"去白分量再压暗到≈130"的熄灭算法 / 按系统时钟算闪烁相位），
/// 因为外观不能变。状态机语义一致：闪烁 &gt; 关 &gt; 开 &gt; 手动 IsOn。</para>
///
/// <para><b>生命周期自包含</b>：构造即订阅 DataPollingService + 起监控定时器，Unloaded 里全部
/// 释放 —— 节点不依赖宿主记得清理（旧实现的 container.Unloaded 同款，但现在跟着节点走）。</para>
/// </summary>
public sealed class SignalLightBoardNode
{
    private readonly Panel _root;
    private readonly IReadOnlyList<SignalLightItem> _lights;
    private readonly List<(SignalLightItem light, Shape shape)> _shapeRefs = new();
    private System.Windows.Threading.DispatcherTimer? _blinkTimer;
    private System.Windows.Threading.DispatcherTimer? _monitorTimer;
    private bool _subscribed;

    private SignalLightBoardNode(Panel root, IReadOnlyList<SignalLightItem> lights)
    {
        _root = root;
        _lights = lights;
    }

    /// <summary>
    /// 工厂：从声明构造。<paramref name="lights"/> 是**类型直通**的数据（经绑定从数据源拿
    /// <c>List&lt;SignalLightItem&gt;</c> 原对象 —— 条件组是结构化对象，压成标量字段会丢信息）。
    /// </summary>
    public static UIElement Create(IReadOnlyList<SignalLightItem> lights, bool vertical,
                                   double spacing, string align)
    {
        var root = new StackPanel { Orientation = Orientation.Vertical };
        var node = new SignalLightBoardNode(root, lights);

        Panel lightsPanel = vertical
            ? new StackPanel { Orientation = Orientation.Vertical }
            : new WrapPanel { Orientation = Orientation.Horizontal };
        lightsPanel.HorizontalAlignment = align switch
        {
            "left" => HorizontalAlignment.Left,
            "right" => HorizontalAlignment.Right,
            _ => HorizontalAlignment.Center
        };
        node._root.Children.Add(lightsPanel);
        root.Tag = node;   // 宿主 Wire 阶段取回节点实例（刷新/位置对应）

        node.RenderLights(lightsPanel, spacing);
        node.StartMonitoring();
        return root;
    }

    /// <summary>灯容器（宿主 Wire 按位置对应 lights[i] ↔ 容器孩子[i]）</summary>
    public Panel LightsPanel => (Panel)_root.Children[0];

    /// <summary>宿主改了 light 状态后调它立即反映（否则等监控定时器最多 1s）</summary>
    public void Refresh() => RefreshVisuals();

    // ---------- 渲染 ----------

    private void RenderLights(Panel lightsPanel, double spacing)
    {
        lightsPanel.Children.Clear();
        _shapeRefs.Clear();
        foreach (var light in _lights)
        {
            var lightContainer = new StackPanel
            {
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(spacing, 4, spacing, 4)
            };
            if (!string.IsNullOrEmpty(light.Icon))
            {
                lightContainer.Children.Add(new Emoji.Wpf.TextBlock
                {
                    Text = light.Icon,
                    FontSize = light.Size * 0.5,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Margin = new Thickness(0, 0, 0, 2)
                });
            }
            var shape = CreateLightShape(light);
            _shapeRefs.Add((light, shape));
            lightContainer.Children.Add(shape);
            lightsPanel.Children.Add(lightContainer);
        }
        RefreshVisuals();
    }

    private Shape CreateLightShape(SignalLightItem light)
    {
        var size = light.Size;
        return light.LightStyle switch
        {
            "Square" => (Shape)new Rectangle { Width = size, Height = size, RadiusX = size * 0.15, RadiusY = size * 0.15 },
            "Pixel" => new Rectangle { Width = size, Height = size, RadiusX = 0, RadiusY = 0 },
            _ => new Ellipse { Width = size, Height = size }
        };
    }

    // ---------- 状态机（逐字搬自旧实现） ----------

    private void RefreshVisuals()
    {
        bool anyBlink = false;
        foreach (var (light, shape) in _shapeRefs)
        {
            bool lit;
            if (CondsMet(light.BlinkConditions, light.BlinkConditionMode)) { anyBlink = true; lit = BlinkPhaseOn(light); }
            else if (CondsMet(light.OffConditions, light.OffConditionMode)) lit = false;
            else if (CondsMet(light.OnConditions, light.OnConditionMode)) lit = true;
            else lit = light.IsOn;
            ApplyLightVisual(shape, light, lit);
        }
        if (anyBlink && _blinkTimer == null)
        {
            _blinkTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
            _blinkTimer.Tick += (_, _) => RefreshVisuals();
            _blinkTimer.Start();
        }
        else if (!anyBlink && _blinkTimer != null)
        {
            _blinkTimer.Stop();
            _blinkTimer = null;
        }
    }

    private static bool BlinkPhaseOn(SignalLightItem light)
    {
        var intervalMs = (long)(Math.Max(0.1, light.BlinkIntervalSeconds) * 1000);
        return Environment.TickCount64 / intervalMs % 2 == 0;
    }

    private void ApplyLightVisual(Shape shape, SignalLightItem light, bool lit)
    {
        var color = (Color)ColorConverter.ConvertFromString(light.Color);
        if (lit)
        {
            shape.Fill = new SolidColorBrush(color);
            shape.Effect = new DropShadowEffect { Color = color, BlurRadius = light.Size * 0.4, ShadowDepth = 0, Opacity = 0.7 };
        }
        else
        {
            // 去白分量（min 通道归零）得到纯色相，再压暗到最大通道≈130：明显暗于点亮态，但原色可辨
            int min = Math.Min(color.R, Math.Min(color.G, color.B));
            int r = color.R - min, g = color.G - min, b = color.B - min;
            int max = Math.Max(r, Math.Max(g, b));
            var dim = max <= 0
                ? Color.FromRgb((byte)(color.R * 0.4), (byte)(color.G * 0.4), (byte)(color.B * 0.4))
                : Color.FromRgb((byte)(r * (130.0 / max)), (byte)(g * (130.0 / max)), (byte)(b * (130.0 / max)));
            shape.Fill = new SolidColorBrush(dim);
            shape.Effect = null;
        }
    }

    // ---------- 条件求值（逐字搬自旧实现） ----------

    private static bool CondsMet(List<SignalLightCondition>? conds, string mode)
    {
        if (conds == null || conds.Count == 0) return false;
        var and = string.Equals(mode, "AND", StringComparison.OrdinalIgnoreCase);
        foreach (var c in conds)
        {
            var met = CondMet(c);
            if (and && !met) return false;
            if (!and && met) return true;
        }
        return and;
    }

    private static bool CondMet(SignalLightCondition c)
    {
        if (string.IsNullOrEmpty(c.VarKey)) return false;
        var src = SideDesk.Composition.AppContainer.Resolve<Services.DataPollingService>().FindItemByVarKey(c.VarKey);
        var missing = src == null || string.IsNullOrEmpty(src.Value) || src.Value == "--";
        if (string.Equals(c.Op, "MISSING", StringComparison.OrdinalIgnoreCase)) return missing;
        string rawValue = src?.Value ?? "";
        if (rawValue.Length == 0 || rawValue == "--") return false;
        var val = rawValue.Trim();
        var expect = (c.Value ?? "").Trim();
        if (string.Equals(c.Op, "GT", StringComparison.OrdinalIgnoreCase)
            || string.Equals(c.Op, "LT", StringComparison.OrdinalIgnoreCase))
        {
            var a = ExtractNumber(val);
            var b = ExtractNumber(expect);
            var cmp = a != null && b != null ? a.Value.CompareTo(b.Value) : string.CompareOrdinal(val, expect);
            return string.Equals(c.Op, "GT", StringComparison.OrdinalIgnoreCase) ? cmp > 0 : cmp < 0;
        }
        return string.Equals(val, expect, StringComparison.OrdinalIgnoreCase);
    }

    private static double? ExtractNumber(string s)
    {
        s = s.Trim();
        if (double.TryParse(s, out var d)) return d;
        var m = System.Text.RegularExpressions.Regex.Match(s, @"-?\d+(\.\d+)?");
        return m.Success && double.TryParse(m.Value, out var v) ? v : null;
    }

    // ---------- 定时器与订阅（生命周期自包含） ----------

    private void StartMonitoring()
    {
        // 变量值更新时重新评估；事件可能在后台线程 —— 切回元素的 Dispatcher
        Action<string, string> handler = (_, _) => _root.Dispatcher.BeginInvoke(new Action(RefreshVisuals));
        SideDesk.Composition.AppContainer.Resolve<Services.DataPollingService>().DataUpdated += handler;
        _subscribed = true;

        // 每 1 秒重算三态条件：变量缺失/未被轮询等场景也能及时激活状态
        _monitorTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _monitorTimer.Tick += (_, _) => RefreshVisuals();
        _monitorTimer.Start();

        void Teardown()
        {
            if (_subscribed)
            {
                SideDesk.Composition.AppContainer.Resolve<Services.DataPollingService>().DataUpdated -= handler;
                _subscribed = false;
            }
            _monitorTimer?.Stop();
            _blinkTimer?.Stop();
            _blinkTimer = null;
        }
        _root.Unloaded += (_, _) => Teardown();
    }
}
