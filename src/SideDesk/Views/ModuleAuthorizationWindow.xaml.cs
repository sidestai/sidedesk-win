using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using SideDesk.Contracts;
using SideDesk.Framework;
using SideDesk.Services;
using SideDesk.Services.Modules;

namespace SideDesk
{
    /// <summary>
    /// 模块能力授权与接管确认窗口（ADR-0019 §2 第一时刻「安装期授权」/ §3「supersede」，#214）。
    ///
    /// <para><b>为什么是独立窗口而不是设置页某区的卡片</b>：授权是「用户对一份能力清单做决定」的一次性动作，
    /// 不是一个常驻配置项；独立窗口也让它能直接从安装/首见路径唤起（同一个入口，两种触发）。</para>
    ///
    /// <para><b>数据源</b>：随包模块的授权面取自契约生成常量（<c>contracts/&lt;m&gt;/v1/gen/*.g.cs</c>）——
    /// 与模块握手时上报的是**同一份数据**，不存在"UI 显示一套、运行时按另一套校验"的漂移；
    /// **第三方模块**（#657 批 2）取自其安装清单 <c>module.json</c>（<see cref="ModuleCatalog"/>）；
    /// 授权状态与接管确认取自 <see cref="ModuleAuthorizationStore"/>（用户决定的唯一落点）。</para>
    ///
    /// <para><b>皮肤纪律</b>：外观一律走 <c>SetResourceReference</c>（随主题/换肤跟随）而不是
    /// <c>FindResource</c> 快照，圆角走 <see cref="ThemeTokens.Radius"/> —— 见 check-theme-coupling.ps1。</para>
    ///
    /// <para><b>缺省语义</b>：随包模块由 <c>EnsureSeeded</c> 视为已授权；第三方模块缺省
    /// <c>undecided</c> = 运行时能力调用恒拒（fail-closed，ADR-0019）——本窗口提供的就是**用户改判**的出口
    /// （改判立即生效：调用时刻的授权检查读的就是这份存储）。</para>
    /// </summary>
    public partial class ModuleAuthorizationWindow : Controls.ThemedWindow
    {
        /// <summary>一个模块的授权面（能力/提供/接管声明）。</summary>
        private sealed record ModuleEntry(string Id, IReadOnlyList<string> Capabilities, IReadOnlyList<string> Provides, IReadOnlyList<string> Supersedes);

        /// <summary>随包官方模块的授权面（契约生成常量）。</summary>
        private static readonly ModuleEntry[] BundledModules =
        {
            new(PomodoroContract.ModuleId, PomodoroContract.Capabilities, PomodoroContract.Provides, PomodoroContract.Supersedes),
        };

        /// <summary>授权面清单 = 随包模块（契约常量）+ 已装第三方模块（module.json 清单）。</summary>
        private static List<ModuleEntry> BuildEntries()
        {
            var list = new List<ModuleEntry>(BundledModules);
            foreach (var m in new ModuleCatalog().Scan())
                list.Add(new ModuleEntry(m.Id, m.Capabilities, m.Provides, m.Supersedes));
            return list;
        }

        public ModuleAuthorizationWindow()
        {
            InitializeComponent();
            Rebuild();
        }

        private void Rebuild()
        {
            moduleListPanel.Children.Clear();
            foreach (var m in BuildEntries()) moduleListPanel.Children.Add(BuildCard(m));
        }

        // ---------- 卡片构建 ----------

        private Border BuildCard(ModuleEntry m)
        {
            var card = new Border
            {
                BorderThickness = new Thickness(1),
                CornerRadius = ThemeTokens.Radius(8),
                Padding = new Thickness(14),
                Margin = new Thickness(0, 0, 0, 10),
            };
            card.SetResourceReference(Border.BackgroundProperty, "BrushInputBG");
            card.SetResourceReference(Border.BorderBrushProperty, "BrushBorder");

            var stack = new StackPanel();
            card.Child = stack;

            // 标题行：moduleId（技术标识，不翻译）+ 当前状态
            var head = new DockPanel();
            var status = new TextBlock { Text = StatusText(m.Id), VerticalAlignment = VerticalAlignment.Center };
            status.SetResourceReference(TextBlock.ForegroundProperty, "BrushTextMuted");
            status.SetResourceReference(TextBlock.FontSizeProperty, "FontSizeSmall");
            DockPanel.SetDock(status, Dock.Right);
            head.Children.Add(status);

            var title = new TextBlock { Text = m.Id, FontWeight = FontWeights.SemiBold };
            title.SetResourceReference(TextBlock.ForegroundProperty, "BrushTextMain");
            title.SetResourceReference(TextBlock.FontSizeProperty, "FontSizeNormal");
            head.Children.Add(title);
            stack.Children.Add(head);

            stack.Children.Add(DetailRow(Lang.T("settings.moduleAuthConsumes"), JoinOrNone(m.Capabilities)));
            stack.Children.Add(DetailRow(Lang.T("settings.moduleAuthProvides"), JoinOrNone(m.Provides)));

            // 接管声明：只有模块声明了 supersedes 才出现（v1 的两个官方模块都是空的）
            if (m.Supersedes.Count > 0)
            {
                stack.Children.Add(DetailRow(Lang.T("settings.moduleAuthSupersedes"), JoinOrNone(m.Supersedes)));
                var supersedeActions = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
                foreach (var cap in m.Supersedes)
                {
                    var previous = CapabilityRegistry.ProviderOf(cap) ?? "";
                    bool confirmed = ModuleAuthorizationStore.GetSupersedeConsent(m.Id, cap) != null;
                    var label = confirmed
                        ? Lang.T("settings.moduleAuthRevokeSupersede")
                        : Lang.T("settings.moduleAuthConfirmSupersede");
                    supersedeActions.Children.Add(ActionButton(label, () => ToggleSupersede(m.Id, cap, previous, confirmed)));
                }
                stack.Children.Add(supersedeActions);
            }

            // 授权决定：授予 / 拒绝（改判即时生效——运行时授权检查读的就是这份存储）
            var actions = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 12, 0, 0) };
            actions.Children.Add(ActionButton(Lang.T("settings.moduleAuthGrant"),
                () => Decide(m.Id, ModuleAuthorizationStore.ModuleGrant.Granted, m.Capabilities)));
            actions.Children.Add(ActionButton(Lang.T("common.decline"),
                () => Decide(m.Id, ModuleAuthorizationStore.ModuleGrant.Denied, m.Capabilities)));
            stack.Children.Add(actions);

            return card;
        }

        private Button ActionButton(string text, Action onClick)
        {
            var button = new Button { Content = text, Padding = new Thickness(10, 5, 10, 5), Margin = new Thickness(0, 0, 8, 0) };
            button.SetResourceReference(FrameworkElement.StyleProperty, "GhostButtonStyle");
            button.Click += (_, _) => onClick();
            return button;
        }

        /// <summary>左侧 i18n 标签 + 右侧数据值（不拼中文，避免把标点带进硬编码文案）</summary>
        private DockPanel DetailRow(string label, string value)
        {
            var row = new DockPanel { Margin = new Thickness(0, 6, 0, 0) };
            var lbl = new TextBlock
            {
                Text = label,
                Width = 76,
                VerticalAlignment = VerticalAlignment.Top,
            };
            lbl.SetResourceReference(TextBlock.ForegroundProperty, "BrushTextMuted");
            lbl.SetResourceReference(TextBlock.FontSizeProperty, "FontSizeSmall");
            DockPanel.SetDock(lbl, Dock.Left);
            row.Children.Add(lbl);

            var val = new TextBlock { Text = value, TextWrapping = TextWrapping.Wrap };
            val.SetResourceReference(TextBlock.ForegroundProperty, "BrushTextMain");
            val.SetResourceReference(TextBlock.FontSizeProperty, "FontSizeSmall");
            row.Children.Add(val);
            return row;
        }

        // ---------- 动作 ----------

        private void Decide(string moduleId, string status, IReadOnlyList<string> families)
        {
            ModuleAuthorizationStore.Set(moduleId, status, families);
            RuntimeLog.Info("Modules", $"[auth] 用户将模块 {moduleId} 的授权置为 {status}（能力族：{string.Join(",", families)}）");
            Rebuild();
            statusText.Text = Lang.TF("settings.moduleAuthSaved", StatusText(moduleId));
        }

        private void ToggleSupersede(string moduleId, string capability, string previousProvider, bool alreadyConfirmed)
        {
            if (alreadyConfirmed)
            {
                ModuleAuthorizationStore.RevokeSupersedeConsent(moduleId, capability);
                Rebuild();
                statusText.Text = Lang.TF("settings.moduleAuthSupersedeRevoked", capability);
                return;
            }
            // 确认接管：落存储 → 触发 Superseded 事件通知旧提供方（ADR-0019 §3 的通知形态）
            ModuleAuthorizationStore.SetSupersedeConsent(moduleId, capability, previousProvider);
            Rebuild();
            statusText.Text = Lang.TF("settings.moduleAuthSupersedeConfirmed", capability, previousProvider);
        }

        private static string StatusText(string moduleId) => ModuleAuthorizationStore.StatusOf(moduleId) switch
        {
            ModuleAuthorizationStore.ModuleGrant.Granted => Lang.T("settings.moduleAuthGranted"),
            ModuleAuthorizationStore.ModuleGrant.Denied => Lang.T("settings.moduleAuthDenied"),
            _ => Lang.T("settings.moduleAuthUndecided"),
        };

        private static string JoinOrNone(IReadOnlyList<string> items)
            => items.Count == 0 ? Lang.T("common.none") : string.Join(", ", items);

        private void Close_Click(object sender, RoutedEventArgs e) => Close();
    }
}
