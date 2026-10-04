// ============================================================================
// SettingsWindow.xaml.cs — 设置主窗体（~325KB 巨文件，全库最大）
// 已拆 partial：MyData / Voice
// 开发者页（API 密钥 / 环境体检 / 测试面板）已迁 Views/DeveloperSettingsPage.xaml + ViewModels/DeveloperSettingsViewModel.cs
// 插件页（列表 / 启停 / 删除 / 导入 / 市场入口）已迁 Views/PluginsSettingsPage.xaml + ViewModels/PluginSettingsViewModel.cs；大模型页（多组 API Key / 云同步）已迁 Views/LlmKeysSettingsPage.xaml + ViewModels/LlmKeysSettingsViewModel.cs；关于页（版本 / 自动更新 / 支持链接）已迁 Views/AboutSettingsPage.xaml + ViewModels/AboutSettingsViewModel.cs；程序管理页（系统安装应用 / 已注册程序 / 浏览器配置）已迁 Views/ProgramManagerSettingsPage.xaml + ViewModels/ProgramManagerSettingsViewModel.cs；好友页（好友列表 / 请求 / 搜索 / 好友码）已迁 Views/FriendsSettingsPage.xaml + ViewModels/FriendsSettingsViewModel.cs；云空间页（列表 / 打开 / 编辑 / 删除）已迁 Views/CloudSpaceSettingsPage.xaml + ViewModels/CloudSpaceSettingsViewModel.cs，两个编辑器窗口见 Views/CloudSpaceEditWindow.xaml 与 Views/S3SourceEditWindow.xaml；团队页（团队 / 申请 / 邀请）已迁 Views/TeamsSettingsPage.xaml + ViewModels/TeamsSettingsViewModel.cs，三处输入共用 Views/TextInputWindow.xaml；该页共用的 RefreshCorpSelector / BuildAvatarCircle 等仍留在本文件；工具页（标题锁定 / MCP / HTTP 服务 / 用量统计 / 开机自启 + 诊断区）已迁 Views/ToolsSettingsPage.xaml + ViewModels/ToolsSettingsViewModel.cs，原 SettingsWindow.Diagnostics.cs 分片随之删除；外观页（主题模式 / 配色主题 / 透明度 / 隐藏标题 / 通知条 / 卡片边框色 / 卡片字号）已迁 Views/AppearanceSettingsPage.xaml + ViewModels/AppearanceSettingsViewModel.cs（停靠配置与虚拟桌面那一族属通用页，未随本批迁出）；数据看板页（数据连接方式 / 扩展插件 / CDP 自检 / 数据模板列表与市场）已迁 Views/ModulesSettingsPage.xaml + ViewModels/ModulesSettingsViewModel.cs，两个子窗口见 Views/DataTemplateEditorWindow.xaml（新建模板编辑器）与 Views/CdpTestResultWindow.xaml（CDP 自检结果），原 SettingsWindow.DataTemplates.cs 分片随之删除；通用页（界面语言 / AI 对话模式 / MCP 工具配置 / 软件渲染 / 虚拟桌面 / 停靠配置 / AI 推荐提示窗）已迁 Views/GeneralSettingsPage.xaml + ViewModels/GeneralSettingsViewModel.cs（seam 见 ViewModels/GeneralSeam.cs）；快捷键页（Ctrl+数字 切换窗口 / 语音输入热键录制 / 识别引擎 / 出字位置 / 回改上限）已迁 Views/ShortcutsSettingsPage.xaml + ViewModels/ShortcutsSettingsViewModel.cs（seam 见 ViewModels/ShortcutsSeam.cs），原 SettingsWindow.Voice.cs 分片随之整体删除；微屏窗口页（窗口列表 / 显示开关 / ⋯ 操作 / 导入微屏 / 我的分享 / 窗口结构编辑器）已迁 Views/WindowsSettingsPage.xaml + ViewModels/WindowsSettingsViewModel.cs（seam 见 ViewModels/WindowsSeam.cs），两个子窗口见 Views/WindowStructureEditorWindow.xaml（结构编辑器，含树拖拽与卡片级分享）与 Views/MySharesWindow.xaml（我的分享，取消分享）；面板类型名映射 GetPanelTypeName 因通知文案复用仍留在本文件（internal）；我的数据页（六类概述卡片 / 便签·剪贴板·每日活跃·数据变量·待办·屏幕时长六类详情 / 我的数据看板窗口与添加后台数据项窗口 / 变量集创建）已迁 Views/MyDataSettingsPage.xaml + ViewModels/MyDataSettingsViewModel.cs（seam 见 ViewModels/MyDataSeam.cs），详情共用 Views/MyDataDetailWindow.xaml，变量集见 Views/VariableSetEditWindow.xaml，看板见 Views/DashboardListWindow.xaml 与 Views/AddBackgroundDashItemWindow.xaml，原 SettingsWindow.MyData.cs 与 SettingsWindow.MyData.Sticky.cs 两个分片随之删除；设置窗口实例与 RefreshDashboardViews 外部刷新入口仍留在本文件
// 导航地图：docs/file-map.md ｜ 新增功能继续拆 partial，勿回填本文件
// ============================================================================
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using SideDesk.Models;
using SideDesk.Services;
using SideDesk.Windows;
using System.Text;
using Velopack;

namespace SideDesk
{
    public partial class SettingsWindow : Window
    {
        private readonly App _app;
        private bool _isLoading = true;

        public SettingsWindow()
        {
            InitializeComponent();
            _app = (App)Application.Current;
            LoadCurrentSettings();
            _isLoading = false;
            Instance = this;

            Closed += (s, e) =>
            {
                if (ReferenceEquals(Instance, this)) Instance = null;
            };

            SourceInitialized += (s, e) => App.UpdateWindowDwmTheme(this, App.IsCurrentThemeLight());
        }

        private void LoadCurrentSettings()
        {

            // 通用页（页面自行重读设置）
            pageGeneral?.ViewModel?.OnPageShown();


            // 快捷键页（页面自行重读设置）
            pageShortcuts?.ViewModel?.OnPageShown();

            // 账户 / 云同步（页面自行重读状态）
            pageAccount?.ViewModel?.OnPageShown();

            // 团队切换下拉框
            RefreshCorpSelector();

        }

        private void Nav_Changed(object sender, SelectionChangedEventArgs e)
        {
            if (_isLoading) return;
            if (pageGeneral == null || pageAccount == null || pageCloudSpaces == null || pageTeams == null || pageFriends == null || pageAppearance == null || pageProgramManager == null || pagePlugins == null || pageTools == null || pageModules == null || pageMyData == null || pageWindows == null || pageShortcuts == null || pageAbout == null || pageDeveloper == null) return;
                    
            // 隐藏所有页面
            pageGeneral.Visibility = Visibility.Collapsed;
            pageAccount.Visibility = Visibility.Collapsed;
            pageCloudSpaces.Visibility = Visibility.Collapsed;
            pageTeams.Visibility = Visibility.Collapsed;
            pageFriends.Visibility = Visibility.Collapsed;
            pageAppearance.Visibility = Visibility.Collapsed;
            pageProgramManager.Visibility = Visibility.Collapsed;
            pagePlugins.Visibility = Visibility.Collapsed;
            pageTools.Visibility = Visibility.Collapsed;
            pageModules.Visibility = Visibility.Collapsed;
            pageMyData.Visibility = Visibility.Collapsed;
            pageLlmKeys.Visibility = Visibility.Collapsed;
            pageWindows.Visibility = Visibility.Collapsed;
            pageShortcuts.Visibility = Visibility.Collapsed;
            pageAbout.Visibility = Visibility.Collapsed;
            pageDeveloper.Visibility = Visibility.Collapsed;
                    
            // 显示选中页面
            switch (navList.SelectedIndex)
            {
                case 0: pageGeneral.Visibility = Visibility.Visible; pageGeneral.ViewModel.OnPageShown(); break;
                case 1: pageWindows.Visibility = Visibility.Visible; pageWindows.ViewModel.OnPageShown(); break;
                case 2: pageAccount.Visibility = Visibility.Visible; pageAccount.ViewModel.OnPageShown(); break;
                case 3: pageTeams.Visibility = Visibility.Visible; pageTeams.ViewModel.OnPageShown(); break;
                case 4: pageFriends.Visibility = Visibility.Visible; pageFriends.ViewModel.OnPageShown(); break;
                case 5: pageCloudSpaces.Visibility = Visibility.Visible; pageCloudSpaces.ViewModel.OnPageShown(); break;
                case 6: pageAppearance.Visibility = Visibility.Visible; pageAppearance.ViewModel.OnPageShown(); break;
                case 7: pageProgramManager.Visibility = Visibility.Visible; pageProgramManager.ViewModel.OnPageShown(); break;
                case 8: pagePlugins.Visibility = Visibility.Visible; pagePlugins.ViewModel.OnPageShown(); break;
                case 9: pageTools.Visibility = Visibility.Visible; pageTools.ViewModel.OnPageShown(); break;
                case 10: pageModules.Visibility = Visibility.Visible; pageModules.ViewModel.OnPageShown(); break;
                case 11: pageMyData.Visibility = Visibility.Visible; pageMyData.ViewModel.OnPageShown(); break;
                case 12: pageLlmKeys.Visibility = Visibility.Visible; pageLlmKeys.ViewModel.OnPageShown(); break;
                case 13: pageShortcuts.Visibility = Visibility.Visible; pageShortcuts.ViewModel.OnPageShown(); break;
                case 14: pageAbout.Visibility = Visibility.Visible; pageAbout.ViewModel.OnPageShown(); break;
                case 15: pageDeveloper.Visibility = Visibility.Visible; pageDeveloper.ViewModel.OnPageShown(); break;
            }
        }

        /// <summary>切换到好友页（供外部导航调用，如好友卡片圆加号）</summary>
        public void SwitchToFriendsPage()
        {
            if (navList.SelectedIndex == 4)
                Nav_Changed(this, null!); // 已在好友页：手动触发以确保显示并刷新
            else
                navList.SelectedIndex = 4; // 触发 Nav_Changed 显示好友页
        }

        /// <summary>收到后端 friend_request 推送时刷新好友请求列表（覆盖自己加自己、多设备登录等场景，避免停留在本页时看不到新请求）</summary>
        public void OnFriendRequestReceived()
        {
            if (!IsLoaded) return;
            if (string.IsNullOrEmpty(_app.AppSettings.AccountToken)) return;
            _ = pageFriends.ViewModel.RefreshFriendRequestsAsync();
        }
        
        /// <summary>收到后端 friend_online/friend_offline 推送时刷新好友页（在线状态点与列表展示）</summary>
        public void OnFriendStatusChanged()
        {
            if (!IsLoaded) return;
            if (string.IsNullOrEmpty(_app.AppSettings.AccountToken)) return;
            pageFriends.ViewModel.OnPageShown();
        }

        /// <summary>收到后端团队相关 WS 推送时刷新团队页（membershipChanged=true 表示成员关系变化，同步刷新团队切换下拉）</summary>
        public void OnTeamEventReceived(bool membershipChanged = false)
        {
            if (!IsLoaded) return;
            if (string.IsNullOrEmpty(_app.AppSettings.AccountToken)) return;
            pageTeams.ViewModel.OnPageShown();
            if (membershipChanged) RefreshCorpSelector();
        }

        /// <summary>切换到账户页（供外部导航调用，如掉线通知点击）</summary>
        public void SwitchToAccountPage()
        {
            if (navList.SelectedIndex == 2)
                Nav_Changed(this, null!); // 已在账户页：手动触发以确保显示并刷新
            else
                navList.SelectedIndex = 2; // 触发 Nav_Changed 显示账户页
        }

        /// <summary>切换到关于页（供外部导航调用，如升级就绪通知条点击）：固定索引直连，不经页面名字符串映射，杜绝映射错位跳错页</summary>
        public void SwitchToAboutPage()
        {
            if (navList.SelectedIndex == 14)
                Nav_Changed(this, null!); // 已在关于页：手动触发以确保显示并刷新
            else
                navList.SelectedIndex = 14; // 触发 Nav_Changed 显示关于页
        }

        /// <summary>外部状态变化（如离线标记切换）时刷新账户页 UI</summary>
        public void RefreshAccountPage() => pageAccount?.ViewModel?.Refresh();

        /// <summary>账号作用域切换后刷新依赖窗口/账号数据的视图（账户页 + 当前可见的窗口管理页）</summary>
        public void RefreshAfterScopeSwitch()
        {
            pageAccount?.ViewModel?.Refresh();
            if (pageWindows.Visibility == Visibility.Visible) pageWindows.ViewModel.OnPageShown();
        }

        /// <summary>按页面名称导航（供通知动作 open_settings 调用）。
        /// 索引必须与 Nav_Changed / XAML navList 顺序一致（12=LLM 模型页插入后后续页顺移）。
        /// 支持名称：general/windows/account/teams/friends/cloudspaces/appearance/programs/plugins/tools/modules/mydata/llmkeys/shortcuts/about/developer</summary>
        public void NavigateToPage(string page)
        {
            int index = page.Trim().ToLowerInvariant() switch
            {
                "general" => 0,
                "windows" => 1,
                "account" => 2,
                "teams" => 3,
                "friends" => 4,
                "cloudspaces" or "cloud" => 5,
                "appearance" or "theme" => 6,
                "programs" or "programmanager" => 7,
                "plugins" => 8,
                "tools" => 9,
                "modules" => 10,
                "mydata" => 11,
                "llmkeys" or "llm" or "models" => 12,
                "shortcuts" or "hotkeys" => 13,
                "about" => 14,
                "developer" or "dev" => 15,
                _ => -1
            };
            if (index < 0) return;

            if (navList.SelectedIndex == index)
                Nav_Changed(this, null!);
            else
                navList.SelectedIndex = index;
        }

        /// <summary>F12 转发给开发者页：该页连按 10 次揭示隐藏测试面板（计数与可见性判断在页面 ViewModel 内）</summary>
        private void SettingsWindow_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.F12 || pageDeveloper is null) return;
            pageDeveloper.ViewModel.OnF12Pressed();
        }

        /// <summary>检测到 Token 已失效时，清除本地登录状态并刷新相关 UI</summary>
        private void InvalidateLocalToken(string message)
        {
            var s = _app.AppSettings;
            // 作用域即将从 u:A 回退到未归属 local：先记录是否曾登录（用于决定是否切换窗口数据）
            bool wasLoggedIn = !string.IsNullOrEmpty(s.AccountUserId);
            s.AccountToken = null;
            s.AccountUserId = null;
            s.AccountName = null;
            s.AccountLoginTime = null;
            s.EnableCloudSync = false;
            s.SelectedCorpId = null;
            s.SelectedCorpName = null;
            s.Save();

            App.AccountTokenExpiredMessage = message;
            try { Composition.AppContainer.Resolve<Services.CloudSyncService>().Stop(); } catch { }
            try { Composition.AppContainer.Resolve<Services.BackendWebSocketService>().Start(null); } catch { } // 降级为访客连接，保持可接收设备维度通知
            _ = Composition.AppContainer.Resolve<Services.McpToolRegistryService>().SyncAsync(); // Token 失效：注册表回退内置工具

            pageAccount?.ViewModel?.Refresh();
            RefreshCorpSelector();

            // 作用域已回退：进程内切换到未登录（本地）数据，无需重启打断用户
            if (wasLoggedIn)
                _app.ReloadWindowConfigsForNewScope();
        }


        #region 云空间管理




        /// <summary>WebDAV 存储源配置对话框（space=null 表示新建）。
        /// 保存后自动同步一条关联的云空间条目，可在列表中打开直连使用</summary>

        /// <summary>S3 存储源配置对话框（source=null 表示新建）。支持直接输入 AK/SK，也提供 web 引导页获取密钥；
        /// 保存后自动同步一条关联的云空间条目，可在列表中打开直连使用</summary>

        #endregion

        #region 团队管理

        /// <summary>头像下载专用 HttpClient（共享复用）</summary>
        private static readonly System.Net.Http.HttpClient _avatarHttp = new() { Timeout = TimeSpan.FromSeconds(8) };

        /// <summary>团队切换下拉框加载中标志（防止填充 Items 时触发 SelectionChanged）</summary>
        private bool _corpLoading = false;

        /// <summary>刷新左侧面板顶部的团队切换下拉框（未登录显示"未登录"，登录后显示"个人"+团队列表）</summary>
        private async void RefreshCorpSelector()
        {
            if (corpSelectorCombo == null) return;
            _corpLoading = true;
            corpSelectorCombo.Items.Clear();

            var s = _app.AppSettings;
            bool loggedIn = !string.IsNullOrEmpty(s.AccountToken);

            if (!loggedIn)
            {
                corpSelectorCombo.Items.Add(new ComboBoxItem { Content = Framework.Lang.T("common.notLoggedIn"), IsEnabled = false });
                corpSelectorCombo.SelectedIndex = 0;
                corpSelectorCombo.IsEnabled = false;
                _corpLoading = false;
                return;
            }

            corpSelectorCombo.IsEnabled = true;

            // 个人选项（有账户名/手机号时显示账户名，否则显示"个人"）
            string personalLabel = string.IsNullOrEmpty(s.AccountName) ? Framework.Lang.T("common.personal") : s.AccountName;
            corpSelectorCombo.Items.Add(new ComboBoxItem { Content = personalLabel, Tag = null });

            // 异步加载团队列表
            var teams = await Composition.AppContainer.Resolve<TeamService>().ListTeamsAsync();
            if (corpSelectorCombo == null) return; // 窗口可能已关闭

            // 检测 Token 失效：清除登录状态并重置下拉框
            if (teams == null && Composition.AppContainer.Resolve<TeamService>().LastAuthFailed)
            {
                InvalidateLocalToken(Framework.Lang.T("settings.loginExpired"));
                return; // InvalidateLocalToken 已调用 RefreshCorpSelector 重新填充
            }

            if (teams != null)
            {
                // 分组表头：「团队」标题 + 横向分割线，与上方个人账户区分（禁用项，不可选）
                if (teams.Count > 0)
                {
                    var headerPanel = new System.Windows.Controls.DockPanel { Margin = new Thickness(0, 2, 0, 2) };
                    var headerText = new System.Windows.Controls.TextBlock
                    {
                        Text = Framework.Lang.T("common.team"),
                        FontSize = 12,
                        Foreground = (System.Windows.Media.Brush)FindResource("BrushTextMuted"),
                        VerticalAlignment = VerticalAlignment.Center
                    };
                    System.Windows.Controls.DockPanel.SetDock(headerText, System.Windows.Controls.Dock.Left);
                    headerPanel.Children.Add(headerText);
                    headerPanel.Children.Add(new System.Windows.Shapes.Rectangle
                    {
                        Height = 1,
                        Fill = (System.Windows.Media.Brush)FindResource("BrushBorder"),
                        VerticalAlignment = VerticalAlignment.Center,
                        Margin = new Thickness(8, 0, 0, 0)
                    });
                    corpSelectorCombo.Items.Add(new ComboBoxItem { Content = headerPanel, IsEnabled = false, Tag = "__group_header__" });
                }

                foreach (var team in teams)
                    corpSelectorCombo.Items.Add(new ComboBoxItem { Content = team.Name, Tag = team.Id });
            }

            // 恢复上次选中的团队；若已不存在则回退到"个人"
            int selIdx = 0;
            if (!string.IsNullOrEmpty(s.SelectedCorpId))
            {
                for (int i = 1; i < corpSelectorCombo.Items.Count; i++)
                {
                    if ((corpSelectorCombo.Items[i] as ComboBoxItem)?.Tag as string == s.SelectedCorpId)
                    { selIdx = i; break; }
                }
                if (selIdx == 0)
                {
                    // 之前选中的团队已不在列表中，清除记录
                    s.SelectedCorpId = null;
                    s.SelectedCorpName = null;
                    s.Save();
                }
            }
            corpSelectorCombo.SelectedIndex = selIdx;
            _corpLoading = false;
        }

        /// <summary>团队切换下拉框选中变化：更新全局 corpId 并持久化</summary>
        private void CorpSelector_Changed(object sender, SelectionChangedEventArgs e)
        {
            if (_corpLoading) return;
            if (corpSelectorCombo.SelectedItem is not ComboBoxItem item) return;

            var s = _app.AppSettings;
            string? corpId = item.Tag as string;
            s.SelectedCorpId = corpId;
            s.SelectedCorpName = corpId == null ? null : item.Content?.ToString();
            s.Save();
        }







        /// <summary>
        /// 构建圆形头像：有头像 URL 时后台下载并替换为图片，否则显示名称首字占位圆。
        /// isMore 表示“+N”省略圆（灰色背景）。
        /// </summary>
        private Border BuildAvatarCircle(string name, string? avatarUrl, double size, bool isMore = false)
        {
            var border = new Border
            {
                Width = size,
                Height = size,
                CornerRadius = new CornerRadius(size / 2),
                BorderBrush = (Brush)FindResource("BrushInputBG"), // 与面板背景同色，堆叠时形成间隔
                BorderThickness = new Thickness(1.5),
                ClipToBounds = true,
                VerticalAlignment = VerticalAlignment.Center
            };

            // 占位内容：首字（或 +N）
            var placeholder = new TextBlock
            {
                Text = isMore ? name : GetInitial(name),
                Foreground = Brushes.White,
                FontSize = size * 0.45,
                FontWeight = FontWeights.SemiBold,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            border.Background = isMore
                ? (Brush)FindResource("BrushTextMuted")
                : new SolidColorBrush(HashToColor(name));
            border.Child = placeholder;

            // 有头像 URL 时后台下载，成功后切回 UI 线程替换为图片
            if (!isMore && !string.IsNullOrEmpty(avatarUrl))
            {
                string url = avatarUrl;
                _ = Task.Run(async () =>
                {
                    try
                    {
                        byte[] bytes = await _avatarHttp.GetByteArrayAsync(url);
                        if (bytes.Length == 0) return;
                        var bi = new System.Windows.Media.Imaging.BitmapImage();
                        using (var ms = new System.IO.MemoryStream(bytes))
                        {
                            bi.BeginInit();
                            bi.StreamSource = ms;
                            bi.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
                            bi.EndInit();
                        }
                        if (bi.CanFreeze) bi.Freeze();
                        await Dispatcher.InvokeAsync(() =>
                        {
                            border.Background = new ImageBrush(bi);
                            border.Child = null;
                        });
                    }
                    catch { /* 下载失败保留占位圆 */ }
                });
            }

            return border;
        }

        /// <summary>取名称首字（用于头像占位，兼容 emoji 代理对）</summary>
        private static string GetInitial(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return "?";
            string s = name.Trim();
            return char.IsSurrogatePair(s, 0) ? s.Substring(0, 2) : s.Substring(0, 1);
        }

        /// <summary>根据名称哈希生成稳定的头像背景色</summary>
        private static Color HashToColor(string name)
        {
            Color[] palette =
            {
                Color.FromRgb(0x5B, 0x8F, 0xF5), // 蓝
                Color.FromRgb(0x52, 0xC4, 0x7B), // 绿
                Color.FromRgb(0xF5, 0x8B, 0x5B), // 橙
                Color.FromRgb(0x9B, 0x6B, 0xF0), // 紫
                Color.FromRgb(0xF0, 0x6B, 0x9B), // 粉
                Color.FromRgb(0x3B, 0xC4, 0xC4), // 青
            };
            int hash = 0;
            foreach (char c in name) hash = hash * 31 + c;
            return palette[Math.Abs(hash) % palette.Length];
        }








        #endregion




        /// <summary>配色主题中文显示名（仅中文语言时生效；键为主题文件名无扩展名，比 JSON 内 name 更稳定）</summary>

        /// <summary>配色主题显示名：当前语言为中文时给中文翻译，其余语言（或无译文的新主题）显示主题原名</summary>





        // ===== 卡片内字体大小 =====




        // ===== 分享/团队卡片边框颜色 =====















        #region 插件管理（转发）

        /// <summary>刷新插件页列表。整页已迁 Views/PluginsSettingsPage.xaml（[UI-2] #72 Stage 4d 第二批），
        /// 保留此公开入口是因为插件市场安装完成后由 PluginMarketBridge 回调设置窗口。</summary>
        public void RefreshPluginList() => pagePlugins.ViewModel.Load();

        /// <summary>页面级入口：团队页创建团队 / 受邀入团后刷新左侧团队下拉（[UI-2] #72 Stage 4d 第八批）</summary>
        public void RefreshCorpSelectorForPages() => RefreshCorpSelector();

        /// <summary>页面级入口：团队页检测到 Token 失效时清除本地登录态（同上）</summary>
        public void InvalidateLocalTokenForPages(string message) => InvalidateLocalToken(message);

        /// <summary>页面级入口：通用页切换语言后重建外观页的配色主题下拉（[UI-2] #72 Stage 4d 第十三批）</summary>
        public void RefreshAppearanceThemesForPages() => pageAppearance.ViewModel.ReloadCustomThemes();

        #endregion

        #region 工具 - 任务栏标题锁定


        #endregion

        /// <summary>当前活跃的设置窗口实例（供 WS 加看板等外部数据变更触发列表刷新）</summary>
        public static SettingsWindow? Instance { get; private set; }

        /// <summary>外部数据变更（如 Chrome 扩展经 WS 添加看板）后刷新看板/模板列表，避免已打开窗口停留旧数据</summary>
        public void RefreshDashboardViews()
        {
            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.BeginInvoke(new Action(RefreshDashboardViews));
                return;
            }
            // 看板列表已迁「我的数据」页的看板窗口（[UI-2] #72 Stage 4d 第十六批）：交给页面 VM
            pageMyData?.ViewModel?.RefreshDashboardIfOpen();
            _ = pageModules?.ViewModel?.RefreshTemplatesFromExternal();
        }


        #region 微屏窗口管理
        /// <summary>PanelType → 中文类型名（与「添加卡片」菜单的标准命名一致）。
        /// internal：通知文案在服务端未给显示名时（便签/待办等）按类型回退本地化名，复用同一份映射避免多处不一致</summary>
        internal static string GetPanelTypeName(PanelType type) => type switch
        {
            PanelType.QuickGroup => Framework.Lang.T("common.shortcut"),
            PanelType.StickyNotes => Framework.Lang.T("common.stickyNotes"),
            PanelType.Notes => Framework.Lang.T("common.notes"),
            PanelType.Clipboard => Framework.Lang.T("common.clipboardFavorites"),
            PanelType.SystemMonitor => Framework.Lang.T("common.systemInfo"),
            PanelType.UsageStats => Framework.Lang.T("common.usageStatistics"),
            PanelType.AIChat => Framework.Lang.T("common.aiChat"),
            PanelType.FileArea => Framework.Lang.T("common.fileArea"),
            PanelType.ClipboardHistory => Framework.Lang.T("common.clipboardHistory"),
            PanelType.DataDashboard => Framework.Lang.T("common.dataDashboard"),
            PanelType.Timer => Framework.Lang.T("common.timer"),
            PanelType.Group => Framework.Lang.T("common.group"),
            PanelType.TodoList => Framework.Lang.T("common.todayTodos"),
            PanelType.SignalLight => Framework.Lang.T("common.signalLight"),
            PanelType.DigitalEmployee => Framework.Lang.T("common.digitalEmployees"),
            PanelType.Friend => Framework.Lang.T("common.friends"),
            PanelType.ImageCarousel => Framework.Lang.T("common.imageCarousel"),
            PanelType.DailyActivity => Framework.Lang.T("common.dailyActivity"),
            PanelType.Calendar => Framework.Lang.T("common.calendar"),
            PanelType.Plugin => Framework.Lang.T("common.plugins"),
            PanelType.ScreenTime => Framework.Lang.T("common.screenTime"),
            PanelType.Countdown => Framework.Lang.T("common.countdown"),
            PanelType.Pomodoro => Framework.Lang.T("common.pomodoroAlarm"),
            PanelType.WebBaidu => Framework.Lang.T("settings.baiduSearch"),
            _ => type.ToString()
        };
        #endregion
    }
}
