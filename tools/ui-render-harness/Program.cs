using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SideDesk.Framework;
using SideDesk.UI.Yaml;
using SideDesk.UI.Yaml.Cards;

namespace SideDesk.UiRenderHarness;

/// <summary>
/// 声明式卡片的**外观验收**：把试点卡真的渲染成 PNG，并与**迁移前的命令式实现**逐像素比对。
///
/// <para><b>为什么要有逐像素比对，而不是只存图给人看</b>：P1 的验收是"外观人工逐项核对"，
/// 而人工看只能发现"明显不对"。逐像素比对把"看起来差不多"变成可证伪的结论 ——
/// 它同时是一道**回归闸**：P2~P5 每迁一批，跑一次就知道有没有悄悄改动外观。</para>
///
/// <para><b>为什么"迁移前的实现"要在这里复刻一份</b>：它是**基准**，必须保持迁移前的样子，
/// 不能跟着新实现一起演进 —— 否则就成了自己跟自己比。复刻自 git 历史（commit 59be5f6 之前），
/// 唯一改写是把 <c>FindResource("X")</c> 换成同一份字典的索引（真实应用里 FindResource
/// 沿树向上最终命中的就是它）。</para>
///
/// <para><b>必须在真 Application 里跑</b>：主题字典用 <c>pack://application:,,,</c> URI 合并，
/// 该方案要 Application 注册。这也是它不能放进测试进程的原因（见 csproj 注释）。</para>
/// </summary>
internal static class Program
{
    private const int CardWidth = 240;

    /// <summary>App.xaml 里主题之前的四项，顺序即依赖（Styles 用 StaticResource 引用转换器）</summary>
    private static readonly string[] PreTheme =
        { "Converters.xaml", "Typography.xaml", "Controls.xaml", "Styles.xaml" };

    private static readonly (string Card, string Theme)[] Cases =
    {
        ("system-monitor", "DarkTheme.xaml"),
        ("system-monitor", "LightTheme.xaml"),
        ("usage-stats", "DarkTheme.xaml"),
        ("usage-stats", "LightTheme.xaml"),
    };

    /// <summary>
    /// **只渲染、不做逐像素比对**的卡片。为什么它们没有基准：
    /// 每日活跃的旧实现直接读**机器实时使用数据**（<c>WindowUsageStats</c>），
    /// 没法给新旧两侧喂同一份假数据 —— 比不了。所以这几张只能"渲染成图 + 人工看 + 断言非空白"。
    /// **这是一处真实的验收强度下降，不要误读成"也验过了"。**
    /// </summary>
    private static readonly (string Card, string Theme)[] RenderOnly =
    {
        ("daily-activity-today", "DarkTheme.xaml"),
        ("daily-activity-week", "DarkTheme.xaml"),
        ("daily-activity-month", "DarkTheme.xaml"),
        ("daily-activity-month", "LightTheme.xaml"),
        ("signal-light", "DarkTheme.xaml"),
        ("image-carousel", "DarkTheme.xaml"),
        ("screen-time-list", "DarkTheme.xaml"),
        ("screen-time-pie", "DarkTheme.xaml"),
        ("screen-time-category", "DarkTheme.xaml"),
        ("dsh", "DarkTheme.xaml"),
    };

    [STAThread]
    private static int Main()
    {
        // 关于隔离：ADR-0003 的 DirOverride 缝隙是 **internal**（有意如此：缝隙只给测试程序集，
        // 不进公共 API 面），本工具在另一个程序集里够不到它。所以这里**不设**隔离 ——
        // 依据是：本工具只**读**设置（样式里的 {x:Static AppSettings.Instance} 绑定）且从不写，
        // 而逐像素比对的两侧用的是同一份设置，所以在谁的机器上跑结论都自洽。
        // 若将来这个工具开始写业务数据，必须先给它开缝隙，而不是让它去写真实配置。
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        var outDir = Path.Combine(AppContext.BaseDirectory, "render");
        Directory.CreateDirectory(outDir);

        // 屏幕时长三视图：真采集数据只有运行中的 app 才有 → 注入固定行，出图可核对
        SideDesk.UI.Yaml.Cards.ScreenTimeSource.AppsOverride = () => new[]
        {
            new SideDesk.UI.Yaml.Cards.ScreenTimeSource.AppRow("devenv", TimeSpan.FromHours(2.4)),
            new SideDesk.UI.Yaml.Cards.ScreenTimeSource.AppRow("chrome", TimeSpan.FromMinutes(95)),
            new SideDesk.UI.Yaml.Cards.ScreenTimeSource.AppRow("weixin", TimeSpan.FromMinutes(22)),
        };
        SideDesk.UI.Yaml.Cards.ScreenTimeSource.RecentOverride = () => new[]
        {
            new SideDesk.UI.Yaml.Cards.ScreenTimeSource.RecentRow(DateTime.Now.AddMinutes(-4), TimeSpan.FromMinutes(7), "chrome", "新闻", "https://news.example.com"),
            new SideDesk.UI.Yaml.Cards.ScreenTimeSource.RecentRow(DateTime.Now.AddMinutes(-31), TimeSpan.FromMinutes(12), "devenv", "", ""),
        };

        Console.WriteLine($"卡片声明目录: {UiCardHost.CardsDir}");
        Console.WriteLine($"产物目录    : {outDir}");
        Console.WriteLine();

        var failed = 0;
        foreach (var (card, themeFile) in Cases)
        {
            var theme = ThemeResources(themeFile);
            if (theme == null) { failed++; continue; }

            var newBits = Bits(card, theme, legacy: false);
            var oldBits = Bits(card, theme, legacy: true);

            Save(newBits, Path.Combine(outDir, $"{card}-{Stem(themeFile)}.png"));
            if (newBits.Width != oldBits.Width || newBits.Height != oldBits.Height)
            {
                Console.WriteLine($"[尺寸不同] {card}/{themeFile}: 旧 {oldBits.Width}x{oldBits.Height} " +
                                  $"新 {newBits.Width}x{newBits.Height}");
                failed++;
                continue;
            }

            var diff = 0;
            for (var i = 0; i < oldBits.Px.Length; i++)
                if (oldBits.Px[i] != newBits.Px[i]) diff++;

            var (opaque, colors) = Analyze(newBits);
            var blank = opaque <= 200 || colors.Count < 3;

            if (diff == 0 && !blank)
            {
                Console.WriteLine($"[一致] {card}/{themeFile}  尺寸 {newBits.Width}x{newBits.Height}" +
                                  $"  与迁移前逐像素相同（不透明像素 {opaque}，{colors.Count} 种颜色）");
                continue;
            }

            failed++;
            if (blank)
                Console.WriteLine($"[空白!] {card}/{themeFile} 渲染结果几乎全透明 —— token 没取到值？");
            if (diff > 0)
                Console.WriteLine($"[差异] {card}/{themeFile}  {diff}/{oldBits.Px.Length} 字节不同" +
                                  $"（{diff * 100.0 / oldBits.Px.Length:0.00}%）—— 这是**外观变更**，不是重构");
        }

        Console.WriteLine();
        Console.WriteLine("--- 只渲染、无比对基准的卡片（旧实现读实时数据，比不了）---");
        Console.WriteLine("[diag] AppsOverride().Count=" + SideDesk.UI.Yaml.Cards.ScreenTimeSource.AppsOverride().Count);
        foreach (var (card, themeFile) in RenderOnly)
        {
            var theme = ThemeResources(themeFile);
            if (theme == null) { failed++; continue; }

            var bits = Bits(card, theme, legacy: false);
            var path = Path.Combine(outDir, $"{card}-{Stem(themeFile)}.png");
            Save(bits, path);

            var (opaque, colors) = Analyze(bits);
            var blank = opaque <= 200 || colors.Count < 3;
            if (blank) failed++;
            Console.WriteLine($"{(blank ? "[空白!]" : "[已渲染]")} {card}/{themeFile}  " +
                              $"{bits.Width}x{bits.Height}  不透明像素 {opaque}，{colors.Count} 种颜色");
        }

        Console.WriteLine();
        Console.WriteLine(failed == 0
            ? "结论：两张试点卡与迁移前的命令式实现**逐像素一致**（明暗两主题）。"
            : $"结论：{failed} 项未通过。");
        Console.Out.Flush();
        return failed == 0 ? 0 : 1;
    }

    private static string Stem(string f) => Path.GetFileNameWithoutExtension(f);

    private static ResourceDictionary? ThemeResources(string themeFile)
    {
        var root = new ResourceDictionary();
        foreach (var f in PreTheme.Concat(new[] { themeFile }))
        {
            try
            {
                root.MergedDictionaries.Add(new ResourceDictionary
                {
                    Source = new Uri($"pack://application:,,,/SideDesk;component/Themes/{f}", UriKind.Absolute)
                });
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[主题加载失败] {f}: {ex.Message}");
                return null;
            }
        }
        return root;
    }

    // ---------- 渲染 ----------

    private sealed class FixedSource : IUiDataSource
    {
        private readonly Dictionary<string, object?> _v;
        public FixedSource(Dictionary<string, object?> v) => _v = v;
        // 显式空访问器：本工具只渲染一次、不改数据，因此事件永不触发。
        // 写成 add/remove 是为了不产生"未使用字段/事件"的告警（CS0067）。
        public event Action? Changed { add { } remove { } }
        public bool TryGet(string path, out object? value)
        {
            if (_v.TryGetValue(path, out value)) return true;
            value = null;
            return false;
        }
    }

    /// <summary>固定取值 —— 渲染产物要可复现，用真数据源每次都不一样就没法比对</summary>
    private static FixedSource Metrics() => new(new Dictionary<string, object?>(StringComparer.Ordinal)
    {
        ["metrics.cpuText"] = "🖥 42%",
        ["metrics.cpuTip"] = "CPU 42%",
        ["metrics.memText"] = "🧠 61%",
        ["metrics.memTip"] = "9.8 GB / 16.0 GB (61%)",
        ["metrics.netText"] = "🌐 128K/s",
        ["metrics.netTip"] = "↓ 96K/s  ↑ 32K/s",
    });

    private static (int Width, int Height, byte[] Px) Bits(string card, ResourceDictionary theme, bool legacy)
    {
        var host = new Grid { Resources = theme };
        host.Children.Add(legacy ? Legacy(card, theme) : Built(card));

        host.Measure(new Size(CardWidth, double.PositiveInfinity));
        host.Arrange(new Rect(0, 0, CardWidth, Math.Max(1, host.DesiredSize.Height)));
        host.UpdateLayout();

        var h = (int)Math.Ceiling(Math.Max(1, host.DesiredSize.Height));
        var bmp = new RenderTargetBitmap(CardWidth, h, 96, 96, PixelFormats.Pbgra32);
        bmp.Render(host);
        bmp.Freeze();

        var stride = bmp.PixelWidth * 4;
        var px = new byte[stride * bmp.PixelHeight];
        bmp.CopyPixels(px, stride, 0);
        return (bmp.PixelWidth, bmp.PixelHeight, px);
    }

    /// <summary>DSH 卡数据源：真 DshSource + 预置落点态的快照（running + detail），只读渲染不 spawn。</summary>
    private static DshSource DshCardSource()
    {
        var svc = new SideDesk.Services.Modules.DshModuleService();
        svc.Snapshot.Ready = true;
        svc.Snapshot.State = "running";
        svc.Snapshot.Detail = "已发送 dsh://open";
        return new DshSource(svc);
    }

    /// <summary>轮播测试面板：临时目录里生成两张 PNG（不依赖任何真实图片目录）</summary>
    private static SideDesk.Models.PanelItem CarouselPanel()
    {
        var dir = System.IO.Path.Combine(System.IO.Path.GetTempPath(),
            "uirender-carousel-" + Guid.NewGuid().ToString("N"));
        System.IO.Directory.CreateDirectory(dir);
        foreach (var (name, color) in new[] { ("a.png", Color.FromRgb(180, 60, 60)), ("b.png", Color.FromRgb(60, 120, 200)) })
        {
            var wb = new System.Windows.Media.Imaging.WriteableBitmap(120, 80, 96, 96, PixelFormats.Pbgra32, null);
            wb.Lock();
            var px = new byte[120 * 80 * 4];
            for (var i = 0; i < px.Length; i += 4)
            { px[i] = color.B; px[i + 1] = color.G; px[i + 2] = color.R; px[i + 3] = 255; }
            wb.WritePixels(new System.Windows.Int32Rect(0, 0, 120, 80), px, 120 * 4, 0);
            wb.Unlock();
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(wb));
            using var fs = System.IO.File.Create(System.IO.Path.Combine(dir, name));
            enc.Save(fs);
        }
        return new SideDesk.Models.PanelItem { CarouselFolder = dir, CarouselHeight = 120 };
    }

    private static UIElement Built(string card)
    {
        // 每日活跃三张卡需要它们自己的数据源（视图分支在这里由 cardId 反推）。
        // 用 **screen** 类型：那次读的是本机屏幕使用统计，所以出图内容随机器而变 ——
        // 这也是它们"只渲染、不做逐像素比对"的原因。
        IUiDataSource? data = card switch
        {
            "system-monitor" => Metrics(),
            "daily-activity-today" => new DailyActivitySource(null, "screen", "Today"),
            "daily-activity-week" => new DailyActivitySource(null, "screen", "Week"),
            "daily-activity-month" => new DailyActivitySource(null, "screen", "Month"),
            "image-carousel" => new CarouselSource(CarouselPanel(), autoPlayEnabled: false),
            "screen-time-list" => new ScreenTimeSource("List", compact: false),
            "screen-time-pie" => new ScreenTimeSource("Pie", compact: false),
            "screen-time-category" => new ScreenTimeSource("Category", compact: false),
            // DSH 卡（#176）：**真 DshSource** 喂真服务的快照（Ready + running 落点态）——
            // 走的不是假源替身，绑定词表 ds.* 的解析路径就是生产路径
            "dsh" => DshCardSource(),
            "signal-light" => new SignalLightSource(new SideDesk.Models.PanelItem
            {
                SignalLights = new List<SideDesk.Models.SignalLightItem>
                {
                    new() { Color = "#FF4444", Size = 36, IsOn = true },
                    new() { Color = "#FFAA00", Size = 36, IsOn = false },
                    new() { Color = "#44CC44", Size = 36, IsOn = true, LightStyle = "Square" },
                }
            }),
            _ => null
        };
        var view = UiCardHost.Build(card, data, new DelegateUiActionHost(_ => true), out var reason);
        if (view == null) throw new InvalidOperationException($"卡片 {card} 构建失败：{reason}");
        return view.Element;
    }

    private static void Save((int Width, int Height, byte[] Px) bits, string path)
    {
        var bmp = BitmapSource.Create(bits.Width, bits.Height, 96, 96, PixelFormats.Pbgra32, null,
                                      bits.Px, bits.Width * 4);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(bmp));
        using var fs = File.Create(path);
        enc.Save(fs);
    }

    private static (int Opaque, HashSet<int> Colors) Analyze((int Width, int Height, byte[] Px) bits)
    {
        var opaque = 0;
        var colors = new HashSet<int>();
        var px = bits.Px;
        for (var i = 0; i < px.Length; i += 4)
        {
            if (px[i + 3] == 0) continue;
            opaque++;
            // Pbgra32 的字节序是 B, G, R, A（不是 RGBA —— 按 RGBA 打包会读到反的通道）
            colors.Add((px[i + 2] << 16) | (px[i + 1] << 8) | px[i]);
        }
        return (opaque, colors);
    }

    // ---------- 迁移前的命令式实现（基准，勿随新实现演进）----------

    private static UIElement Legacy(string card, ResourceDictionary theme) =>
        card == "system-monitor" ? LegacySystemMonitor(theme) : LegacyUsageStats();

    private static StackPanel LegacySystemMonitor(ResourceDictionary theme)
    {
        var panel = new StackPanel();
        panel.Children.Add(LegacyMetricCard("🖥 42%", "CPU 42%", theme));
        panel.Children.Add(LegacyMetricCard("🧠 61%", "9.8 GB / 16.0 GB (61%)", theme));
        panel.Children.Add(LegacyMetricCard("🌐 128K/s", "↓ 96K/s  ↑ 32K/s", theme));
        return panel;
    }

    private static Button LegacyMetricCard(string content, string toolTip, ResourceDictionary theme) =>
        new()
        {
            Content = content,
            ToolTip = toolTip,
            Height = 28,
            Margin = new Thickness(4, 2, 4, 2), Padding = new Thickness(2),
            Background = (Brush)theme["BrushAccent"],
            Foreground = (Brush)theme["BrushTextMain"], BorderThickness = new Thickness(0),
            FontSize = 12, FontWeight = FontWeights.Bold,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Center
        };

    private static StackPanel LegacyUsageStats()
    {
        var container = new StackPanel();
        container.Children.Add(new Button
        {
            Content = SideDesk.Framework.Lang.T("nativePanel.viewUsageStatistics"),
            Height = 28,
            Margin = new Thickness(0, 3, 0, 3),
            Cursor = System.Windows.Input.Cursors.Hand
        });
        container.Children.Add(new Button
        {
            Content = SideDesk.Framework.Lang.T("nativePanel.taskbarMarker"),
            Height = 28,
            Margin = new Thickness(0, 3, 0, 3),
            Cursor = System.Windows.Input.Cursors.Hand
        });
        return container;
    }
}
