// ============================================================================
// SettingsWindow.xaml.cs — 设置主窗体（~325KB 巨文件，全库最大）
// 已拆 partial：MyData / Voice
// 开发者页（API 密钥 / 环境体检 / 测试面板）已迁 Views/DeveloperSettingsPage.xaml + ViewModels/DeveloperSettingsViewModel.cs
// 插件页（列表 / 启停 / 删除 / 导入 / 市场入口）已迁 Views/PluginsSettingsPage.xaml + ViewModels/PluginSettingsViewModel.cs；大模型页（多组 API Key / 云同步）已迁 Views/LlmKeysSettingsPage.xaml + ViewModels/LlmKeysSettingsViewModel.cs；关于页（版本 / 自动更新 / 支持链接）已迁 Views/AboutSettingsPage.xaml + ViewModels/AboutSettingsViewModel.cs；程序管理页（系统安装应用 / 已注册程序 / 浏览器配置）已迁 Views/ProgramManagerSettingsPage.xaml + ViewModels/ProgramManagerSettingsViewModel.cs；好友页（好友列表 / 请求 / 搜索 / 好友码）已迁 Views/FriendsSettingsPage.xaml + ViewModels/FriendsSettingsViewModel.cs；云空间页（列表 / 打开 / 编辑 / 删除）已迁 Views/CloudSpaceSettingsPage.xaml + ViewModels/CloudSpaceSettingsViewModel.cs，两个编辑器窗口见 Views/CloudSpaceEditWindow.xaml 与 Views/S3SourceEditWindow.xaml；团队页（团队 / 申请 / 邀请）已迁 Views/TeamsSettingsPage.xaml + ViewModels/TeamsSettingsViewModel.cs，三处输入共用 Views/TextInputWindow.xaml；该页共用的 RefreshCorpSelector / BuildAvatarCircle 等仍留在本文件；工具页（标题锁定 / MCP / HTTP 服务 / 用量统计 / 开机自启 + 诊断区）已迁 Views/ToolsSettingsPage.xaml + ViewModels/ToolsSettingsViewModel.cs，原 SettingsWindow.Diagnostics.cs 分片随之删除；外观页（主题模式 / 配色主题 / 透明度 / 隐藏标题 / 通知条 / 卡片边框色 / 卡片字号）已迁 Views/AppearanceSettingsPage.xaml + ViewModels/AppearanceSettingsViewModel.cs（停靠配置与虚拟桌面那一族属通用页，未随本批迁出）；数据看板页（数据连接方式 / 扩展插件 / CDP 自检 / 数据模板列表与市场）已迁 Views/ModulesSettingsPage.xaml + ViewModels/ModulesSettingsViewModel.cs，两个子窗口见 Views/DataTemplateEditorWindow.xaml（新建模板编辑器）与 Views/CdpTestResultWindow.xaml（CDP 自检结果），原 SettingsWindow.DataTemplates.cs 分片随之删除；「我的数据看板」独立窗口一族仍在本文件（myData 批迁出）；通用页（界面语言 / AI 对话模式 / MCP 工具配置 / 软件渲染 / 虚拟桌面 / 停靠配置 / AI 推荐提示窗）已迁 Views/GeneralSettingsPage.xaml + ViewModels/GeneralSettingsViewModel.cs（seam 见 ViewModels/GeneralSeam.cs）；快捷键页（Ctrl+数字 切换窗口 / 语音输入热键录制 / 识别引擎 / 出字位置 / 回改上限）已迁 Views/ShortcutsSettingsPage.xaml + ViewModels/ShortcutsSettingsViewModel.cs（seam 见 ViewModels/ShortcutsSeam.cs），原 SettingsWindow.Voice.cs 分片随之整体删除；微屏窗口页（窗口列表 / 显示开关 / ⋯ 操作 / 导入微屏 / 我的分享 / 窗口结构编辑器）已迁 Views/WindowsSettingsPage.xaml + ViewModels/WindowsSettingsViewModel.cs（seam 见 ViewModels/WindowsSeam.cs），两个子窗口见 Views/WindowStructureEditorWindow.xaml（结构编辑器，含树拖拽与卡片级分享）与 Views/MySharesWindow.xaml（我的分享，取消分享）；面板类型名映射 GetPanelTypeName 因通知文案复用仍留在本文件（internal）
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
                case 11: pageMyData.Visibility = Visibility.Visible; RefreshMyDataPage(); break;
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
            try { Services.CloudSyncService.Instance.Stop(); } catch { }
            try { Services.BackendWebSocketService.Instance.Start(null); } catch { } // 降级为访客连接，保持可接收设备维度通知
            _ = Services.McpToolRegistryService.Instance.SyncAsync(); // Token 失效：注册表回退内置工具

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
            var teams = await TeamService.Instance.ListTeamsAsync();
            if (corpSelectorCombo == null) return; // 窗口可能已关闭

            // 检测 Token 失效：清除登录状态并重置下拉框
            if (teams == null && TeamService.Instance.LastAuthFailed)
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

        #region 数据看板 - 我的数据看板（独立窗口，整批待迁）

        // 「我的数据看板」独立窗口的列表容器（原内嵌在设置页，现移入独立窗口）
        private Window? _dashboardListWindow;
        private StackPanel dashboardItemListPanel = new();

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
            RefreshDashboardItemList();
            _ = pageModules?.ViewModel?.RefreshTemplatesFromExternal();
        }

        /// <summary>打开「我的数据看板」独立窗口（已打开则聚焦），列表/添加/隐藏浏览器配置都在该窗口内</summary>
        private void OpenDashboardList_Click(object sender, RoutedEventArgs e)
        {
            if (_dashboardListWindow != null)
            {
                _dashboardListWindow.Activate();
                return;
            }

            var win = new Window
            {
                Title = Framework.Lang.T("settings.myDataDashboard"),
                Width = 560,
                Height = 520,
                Owner = this,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Background = (Brush)FindResource("BrushDialogBG"),
                Foreground = (Brush)FindResource("BrushTextMain"),
                ResizeMode = ResizeMode.CanResizeWithGrip
            };
            win.SourceInitialized += (s, ev) => App.UpdateWindowDwmTheme(win, App.IsCurrentThemeLight());
            win.Closed += (s, ev) => _dashboardListWindow = null;

            var root = new StackPanel { Margin = new Thickness(16) };

            // 顶部栏：添加后台数据项 + 说明
            var topBar = new DockPanel { Margin = new Thickness(0, 0, 0, 12) };
            var rightActions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };

            var addBtn = new Button
            {
                Content = Framework.Lang.T("settings.addBackgroundDataItemButton"),
                Style = (Style)FindResource("GhostButtonStyle"),
                Padding = new Thickness(12, 6, 12, 6)
            };
            addBtn.Click += AddBackgroundDashItem_Click;
            rightActions.Children.Add(addBtn);
            DockPanel.SetDock(rightActions, Dock.Right);
            topBar.Children.Add(rightActions);

            var hint = new TextBlock
            {
                Text = Framework.Lang.T("settings.unifiedPollingDataSources"),
                Foreground = (Brush)FindResource("BrushTextMuted"),
                FontSize = (double)FindResource("FontSizeSmall"),
                VerticalAlignment = VerticalAlignment.Center
            };
            topBar.Children.Add(hint);
            root.Children.Add(topBar);

            // 列表（可滚动）
            dashboardItemListPanel = new StackPanel();
            root.Children.Add(new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Content = dashboardItemListPanel
            });

            win.Content = root;
            _dashboardListWindow = win;
            RefreshDashboardItemList();
            win.Show();
        }

        /// <summary>连接方式 RadioButton 初始化护栏：初始化赋值也会触发 Changed，不能视为用户明确选择</summary>
        /// <summary>添加后台数据项（不在面板显示，仅后台轮询）：选数据模板或无模板自定义 → 名字 → 变量名 → 浏览器/Profile 即可生效</summary>
        private void AddBackgroundDashItem_Click(object sender, RoutedEventArgs e)
        {
            var templates = DataTemplateManager.Load().Templates;

            var dialog = new Window
            {
                Title = Framework.Lang.T("settings.addBackgroundDataItem"),
                Width = 420,
                SizeToContent = SizeToContent.Height,
                MaxHeight = 620,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Owner = this,
                ResizeMode = ResizeMode.NoResize,
                Background = (Brush)FindResource("BrushDialogBG"),
                Foreground = (Brush)FindResource("BrushTextMain")
            };
            dialog.SourceInitialized += (s, ev) => App.UpdateWindowDwmTheme(dialog);

            var root = new StackPanel { Margin = new Thickness(20) };
            var labelBrush = (Brush)FindResource("BrushTextSec");
            var smallFont = (double)FindResource("FontSizeSmall");
            var textBoxStyle = (Style)FindResource("GlobalTextBoxStyle");
            var comboStyle = (Style)FindResource("GlobalComboBoxStyle");

            // 数据模板（URL/选择器/刷新间隔由模板提供；选「无模板」则手动配置）
            root.Children.Add(new Emoji.Wpf.TextBlock { Text = Framework.Lang.T("common.dataTemplates"), Foreground = labelBrush, FontSize = smallFont, Margin = new Thickness(0, 0, 0, 4) });
            var templateCombo = new ComboBox { Style = comboStyle, Margin = new Thickness(0, 0, 0, 12), IsEditable = false };
            templateCombo.Items.Add(new ComboBoxItem { Content = Framework.Lang.T("settings.noTemplate"), Tag = (string?)null });
            foreach (var t in templates)
                templateCombo.Items.Add(new ComboBoxItem { Content = string.IsNullOrEmpty(t.DisplayTag) ? t.Name : $"{t.Name}  [{t.DisplayTag}]", Tag = t.Id, ToolTip = t.Description });
            templateCombo.SelectedIndex = templates.Count > 0 ? 1 : 0;
            root.Children.Add(templateCombo);

            // 无模板自定义配置区（选择器 或 API 请求）
            var customPanel = new StackPanel();
            customPanel.Children.Add(new Emoji.Wpf.TextBlock { Text = Framework.Lang.T("settings.fetchMethod"), Foreground = labelBrush, FontSize = smallFont, Margin = new Thickness(0, 0, 0, 4) });
            var modeCombo = new ComboBox { Style = comboStyle, Margin = new Thickness(0, 0, 0, 12), IsEditable = false };
            modeCombo.Items.Add(new ComboBoxItem { Content = Framework.Lang.T("settings.pageSelector"), Tag = "SEL" });
            modeCombo.Items.Add(new ComboBoxItem { Content = Framework.Lang.T("common.apiRequest"), Tag = "API" });
            modeCombo.SelectedIndex = 0;
            customPanel.Children.Add(modeCombo);

            customPanel.Children.Add(new Emoji.Wpf.TextBlock { Text = Framework.Lang.T("common.url"), Foreground = labelBrush, FontSize = smallFont, Margin = new Thickness(0, 0, 0, 4) });
            var urlBox = new TextBox { Style = textBoxStyle, Margin = new Thickness(0, 0, 0, 12) };
            customPanel.Children.Add(urlBox);

            var selTypeLabel = new Emoji.Wpf.TextBlock { Text = Framework.Lang.T("settings.selectorType"), Foreground = labelBrush, FontSize = smallFont, Margin = new Thickness(0, 0, 0, 4) };
            customPanel.Children.Add(selTypeLabel);
            var selTypeCombo = new ComboBox { Style = comboStyle, Margin = new Thickness(0, 0, 0, 12), IsEditable = false };
            selTypeCombo.Items.Add(new ComboBoxItem { Content = "XPath", Tag = "xpath" });
            selTypeCombo.Items.Add(new ComboBoxItem { Content = Framework.Lang.T("settings.cssSelector"), Tag = "css" });
            selTypeCombo.Items.Add(new ComboBoxItem { Content = Framework.Lang.T("settings.regularExpression"), Tag = "regex" });
            selTypeCombo.Items.Add(new ComboBoxItem { Content = Framework.Lang.T("settings.jsScript"), Tag = "js" });
            selTypeCombo.SelectedIndex = 0;
            customPanel.Children.Add(selTypeCombo);

            var selectorLabel = new Emoji.Wpf.TextBlock { Text = Framework.Lang.T("settings.selectorContent"), Foreground = labelBrush, FontSize = smallFont, Margin = new Thickness(0, 0, 0, 4) };
            customPanel.Children.Add(selectorLabel);
            var selectorBox = new TextBox { Style = textBoxStyle, Margin = new Thickness(0, 0, 0, 12), AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 60, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            customPanel.Children.Add(selectorBox);

            var methodLabel = new Emoji.Wpf.TextBlock { Text = Framework.Lang.T("settings.requestMethod"), Foreground = labelBrush, FontSize = smallFont, Margin = new Thickness(0, 0, 0, 4) };
            customPanel.Children.Add(methodLabel);
            var methodCombo = new ComboBox { Style = comboStyle, Margin = new Thickness(0, 0, 0, 12), IsEditable = false };
            methodCombo.Items.Add(new ComboBoxItem { Content = "GET", Tag = "GET" });
            methodCombo.Items.Add(new ComboBoxItem { Content = "POST", Tag = "POST" });
            methodCombo.SelectedIndex = 0;
            customPanel.Children.Add(methodCombo);

            var postBodyLabel = new Emoji.Wpf.TextBlock { Text = Framework.Lang.T("settings.postBody"), Foreground = labelBrush, FontSize = smallFont, Margin = new Thickness(0, 0, 0, 4) };
            customPanel.Children.Add(postBodyLabel);
            var postBodyBox = new TextBox { Style = textBoxStyle, Margin = new Thickness(0, 0, 0, 12), AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 60, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            customPanel.Children.Add(postBodyBox);

            var extractLabel = new Emoji.Wpf.TextBlock { Text = Framework.Lang.T("settings.responseExtractJsonPath"), Foreground = labelBrush, FontSize = smallFont, Margin = new Thickness(0, 0, 0, 4) };
            customPanel.Children.Add(extractLabel);
            var extractBox = new TextBox { Style = textBoxStyle, Margin = new Thickness(0, 0, 0, 12) };
            customPanel.Children.Add(extractBox);

            customPanel.Children.Add(new Emoji.Wpf.TextBlock { Text = Framework.Lang.T("settings.refreshIntervalSeconds"), Foreground = labelBrush, FontSize = smallFont, Margin = new Thickness(0, 0, 0, 4) });
            var intervalBox = new TextBox { Style = textBoxStyle, Text = "60", Margin = new Thickness(0, 0, 0, 12) };
            customPanel.Children.Add(intervalBox);
            root.Children.Add(customPanel);

            // 所属团队（个人 + 团队列表，异步加载；决定变量名唯一性作用域）
            root.Children.Add(new Emoji.Wpf.TextBlock { Text = Framework.Lang.T("common.affiliatedTeam"), Foreground = labelBrush, FontSize = smallFont, Margin = new Thickness(0, 0, 0, 4) });
            var teamCombo = new ComboBox { Style = comboStyle, Margin = new Thickness(0, 0, 0, 12), IsEditable = false };
            teamCombo.Items.Add(new ComboBoxItem { Content = Framework.Lang.T("common.personal"), Tag = (string?)null });
            teamCombo.SelectedIndex = 0;
            root.Children.Add(teamCombo);
            string? pendingTeamId = null; // 模板切换时待恢复的团队选中
            _ = Task.Run(async () =>
            {
                try
                {
                    var teams = await TeamService.Instance.ListTeamsAsync();
                    await Dispatcher.InvokeAsync(() =>
                    {
                        if (teamCombo.Items.Count > 1) return; // 已加载过，避免重复
                        if (teams != null)
                        {
                            foreach (var t in teams)
                                teamCombo.Items.Add(new ComboBoxItem { Content = t.Name, Tag = t.Id });
                        }
                        if (pendingTeamId != null)
                        {
                            for (int i = 1; i < teamCombo.Items.Count; i++)
                            {
                                if ((teamCombo.Items[i] as ComboBoxItem)?.Tag as string == pendingTeamId)
                                { teamCombo.SelectedIndex = i; break; }
                            }
                        }
                    });
                }
                catch { }
            });

            root.Children.Add(new Emoji.Wpf.TextBlock { Text = Framework.Lang.T("common.name"), Foreground = labelBrush, FontSize = smallFont, Margin = new Thickness(0, 0, 0, 4) });
            var nameBox = new TextBox { Style = textBoxStyle, Margin = new Thickness(0, 0, 0, 12) };
            root.Children.Add(nameBox);

            root.Children.Add(new Emoji.Wpf.TextBlock { Text = Framework.Lang.T("settings.variableNameHint"), Foreground = labelBrush, FontSize = smallFont, Margin = new Thickness(0, 0, 0, 4) });
            var varKeyBox = new TextBox { Style = textBoxStyle, Margin = new Thickness(0, 0, 0, 12) };
            root.Children.Add(varKeyBox);

            // 浏览器（与数据看板对话框一致：默认浏览器 + 已登记浏览器，Profile 联动）
            var browsers = _app.ProgramRegistry.Browsers;

            root.Children.Add(new Emoji.Wpf.TextBlock { Text = Framework.Lang.T("common.browser"), Foreground = labelBrush, FontSize = smallFont, Margin = new Thickness(0, 0, 0, 4) });
            var browserLabel = (Emoji.Wpf.TextBlock)root.Children[root.Children.Count - 1];
            var browserCombo = new ComboBox { Style = comboStyle, Margin = new Thickness(0, 0, 0, 12), IsEditable = false };
            browserCombo.Items.Add(new ComboBoxItem { Content = Framework.Lang.T("common.defaultBrowser"), Tag = (string?)null });
            foreach (var b in browsers)
                browserCombo.Items.Add(new ComboBoxItem { Content = b.Name, Tag = b.Id });
            browserCombo.SelectedIndex = 0;
            root.Children.Add(browserCombo);

            root.Children.Add(new Emoji.Wpf.TextBlock { Text = "Profile", Foreground = labelBrush, FontSize = smallFont, Margin = new Thickness(0, 0, 0, 4) });
            var profileLabel = (Emoji.Wpf.TextBlock)root.Children[root.Children.Count - 1];
            var profileCombo = new ComboBox { Style = comboStyle, Margin = new Thickness(0, 0, 0, 16), IsEditable = false };
            root.Children.Add(profileCombo);

            // Profile 联动刷新
            Action refreshProfiles = () =>
            {
                profileCombo.Items.Clear();
                if (browserCombo.SelectedItem is ComboBoxItem selectedBrowserItem && selectedBrowserItem.Tag is string browserId)
                {
                    var browser = browsers.FirstOrDefault(b => b.Id == browserId);
                    if (browser != null)
                    {
                        foreach (var p in browser.Profiles)
                            profileCombo.Items.Add(new ComboBoxItem { Content = p.Name, Tag = p.Id });
                        if (profileCombo.Items.Count > 0)
                            profileCombo.SelectedIndex = 0;
                    }
                }
            };
            browserCombo.SelectionChanged += (s, ev) => refreshProfiles();

            // 选中模板时预填名称、模板归属团队与模板默认浏览器/Profile
            void ApplyTemplate()
            {
                if (templateCombo.SelectedItem is not ComboBoxItem ci || ci.Tag is not string tplId) return;
                var tpl = templates.FirstOrDefault(t => t.Id == tplId);
                if (tpl == null) return;
                nameBox.Text = tpl.Name;
                // 预填模板归属团队（列表未加载完时暂存，加载完成后自动恢复）
                pendingTeamId = tpl.TeamId;
                teamCombo.SelectedIndex = 0;
                for (int i = 1; i < teamCombo.Items.Count; i++)
                {
                    if ((teamCombo.Items[i] as ComboBoxItem)?.Tag as string == tpl.TeamId)
                    { teamCombo.SelectedIndex = i; break; }
                }
                // 预填模板默认浏览器
                for (int i = 0; i < browserCombo.Items.Count; i++)
                {
                    if (browserCombo.Items[i] is ComboBoxItem bci
                        && (tpl.DefaultBrowserId == null ? bci.Tag == null : (bci.Tag as string) == tpl.DefaultBrowserId))
                    { browserCombo.SelectedIndex = i; break; }
                }
                refreshProfiles();
                if (!string.IsNullOrEmpty(tpl.DefaultProfileId))
                {
                    for (int i = 0; i < profileCombo.Items.Count; i++)
                    {
                        if (profileCombo.Items[i] is ComboBoxItem pci && (pci.Tag as string) == tpl.DefaultProfileId)
                        { profileCombo.SelectedIndex = i; break; }
                    }
                }
            }
            templateCombo.SelectionChanged += (s, ev) => { ApplyTemplate(); SyncCustomVisibility(); };
            modeCombo.SelectionChanged += (s, ev) => SyncCustomVisibility();
            methodCombo.SelectionChanged += (s, ev) => SyncCustomVisibility();

            // 无模板/获取方式切换时同步各输入区显隐（API 模式不需要浏览器/Profile）
            void SyncCustomVisibility()
            {
                bool isCustom = templateCombo.SelectedIndex >= 0
                    && (templateCombo.SelectedItem as ComboBoxItem)?.Tag is not string;
                bool isApi = isCustom && (modeCombo.SelectedItem as ComboBoxItem)?.Tag as string == "API";
                bool isPost = (methodCombo.SelectedItem as ComboBoxItem)?.Tag as string == "POST";
                customPanel.Visibility = isCustom ? Visibility.Visible : Visibility.Collapsed;
                selectorLabel.Visibility = selectorBox.Visibility = selTypeLabel.Visibility = selTypeCombo.Visibility = isApi ? Visibility.Collapsed : Visibility.Visible;
                methodLabel.Visibility = methodCombo.Visibility = isApi ? Visibility.Visible : Visibility.Collapsed;
                postBodyLabel.Visibility = postBodyBox.Visibility = isApi && isPost ? Visibility.Visible : Visibility.Collapsed;
                extractLabel.Visibility = extractBox.Visibility = isApi ? Visibility.Visible : Visibility.Collapsed;
                browserLabel.Visibility = browserCombo.Visibility = isApi ? Visibility.Collapsed : Visibility.Visible;
                profileLabel.Visibility = profileCombo.Visibility = isApi ? Visibility.Collapsed : Visibility.Visible;
            }
            SyncCustomVisibility();
            ApplyTemplate();

            var btnPanel = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            var okBtn = new Button { Content = Framework.Lang.T("common.ok"), Width = 70, IsDefault = true, Style = (Style)FindResource("PrimaryButtonStyle"), Margin = new Thickness(0, 0, 8, 0) };
            var cancelBtn = new Button { Content = Framework.Lang.T("common.cancel"), Width = 70, IsCancel = true, Style = (Style)FindResource("StandardButtonStyle") };

            okBtn.Click += async (s, ev) =>
            {
                var tplId = (templateCombo.SelectedItem as ComboBoxItem)?.Tag as string;
                Models.DataTemplate? tpl = null;
                if (tplId != null)
                {
                    tpl = templates.FirstOrDefault(t => t.Id == tplId);
                    if (tpl == null)
                    {
                        MessageBox.Show(Framework.Lang.T("settings.pleaseSelectAData"), Framework.Lang.T("common.notice"), MessageBoxButton.OK, MessageBoxImage.Warning);
                        return;
                    }
                }
                else
                {
                    // 无模板自定义：网址必填；选择器模式下选择器必填
                    if (string.IsNullOrWhiteSpace(urlBox.Text))
                    {
                        MessageBox.Show(Framework.Lang.T("settings.enterRequestUrl"), Framework.Lang.T("common.notice"), MessageBoxButton.OK, MessageBoxImage.Warning);
                        urlBox.Focus();
                        return;
                    }
                    bool isApi = (modeCombo.SelectedItem as ComboBoxItem)?.Tag as string == "API";
                    if (!isApi && string.IsNullOrWhiteSpace(selectorBox.Text))
                    {
                        MessageBox.Show(Framework.Lang.T("settings.pleaseEnterASelector"), Framework.Lang.T("common.notice"), MessageBoxButton.OK, MessageBoxImage.Warning);
                        selectorBox.Focus();
                        return;
                    }
                }
                string name = nameBox.Text.Trim();
                if (string.IsNullOrEmpty(name))
                {
                    MessageBox.Show(Framework.Lang.T("settings.pleaseEnterAName"), Framework.Lang.T("common.notice"), MessageBoxButton.OK, MessageBoxImage.Warning);
                    nameBox.Focus();
                    return;
                }
                string varKey = varKeyBox.Text.Trim();
                if (string.IsNullOrEmpty(varKey))
                {
                    MessageBox.Show(Framework.Lang.T("settings.pleaseEnterAVariable"), Framework.Lang.T("common.notice"), MessageBoxButton.OK, MessageBoxImage.Warning);
                    varKeyBox.Focus();
                    return;
                }

                // 变量作用域：团队下拉选中团队则为团队内唯一，否则个人内唯一
                string? teamId = (teamCombo.SelectedItem as ComboBoxItem)?.Tag as string;
                string? teamName = teamCombo.SelectedIndex > 0 ? (teamCombo.SelectedItem as ComboBoxItem)?.Content as string : null;

                // 变量名唯一性校验：本地（全部面板 + 后台数据项）+ 后端权威校验
                if (IsVarKeyDuplicateLocally(varKey, teamId, null))
                {
                    MessageBox.Show(Framework.Lang.TF("settings.variableNameAlreadyExists", varKey), Framework.Lang.T("common.notice"), MessageBoxButton.OK, MessageBoxImage.Warning);
                    varKeyBox.Focus();
                    return;
                }
                okBtn.IsEnabled = false;
                bool available;
                try { available = await DataVariableService.Instance.CheckAsync(varKey, teamId); }
                finally { okBtn.IsEnabled = true; }
                if (!available)
                {
                    MessageBox.Show(Framework.Lang.TF("settings.variableNameAlreadyExists", varKey), Framework.Lang.T("common.notice"), MessageBoxButton.OK, MessageBoxImage.Warning);
                    varKeyBox.Focus();
                    return;
                }

                var item = new DataDashboardItem
                {
                    Label = name,
                    TeamId = teamId,
                    TeamName = teamId == null ? null : teamName,
                    VarKey = varKey,
                    Value = "--"
                };
                if (tpl != null)
                {
                    item.TemplateId = tpl.Id;
                    item.TargetUrl = tpl.TargetUrl;
                    item.Selector = tpl.Selector;
                    item.SelectorType = tpl.SelectorType;
                    item.RefreshIntervalSeconds = tpl.RefreshIntervalSeconds > 0 ? tpl.RefreshIntervalSeconds : 60;
                    item.BrowserId = (browserCombo.SelectedItem as ComboBoxItem)?.Tag as string;
                    item.ProfileId = (profileCombo.SelectedItem as ComboBoxItem)?.Tag as string;
                }
                else
                {
                    // 无模板：选择器 或 API 请求手动配置
                    bool isApi = (modeCombo.SelectedItem as ComboBoxItem)?.Tag as string == "API";
                    item.TemplateId = "";
                    item.TargetUrl = urlBox.Text.Trim();
                    if (isApi)
                    {
                        item.Selector = "";
                        item.ApiMethod = (methodCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? "GET";
                        item.ApiBody = postBodyBox.Text.Trim();
                        item.ResponseExtract = extractBox.Text.Trim();
                        item.BrowserId = null;
                        item.ProfileId = null;
                    }
                    else
                    {
                        item.Selector = selectorBox.Text.Trim();
                        item.SelectorType = (selTypeCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? "";
                        item.BrowserId = (browserCombo.SelectedItem as ComboBoxItem)?.Tag as string;
                        item.ProfileId = (profileCombo.SelectedItem as ComboBoxItem)?.Tag as string;
                    }
                    item.RefreshIntervalSeconds = int.TryParse(intervalBox.Text.Trim(), out var secs) && secs >= 5 ? secs : 60;
                }
                // 重复添加拦截：同一数据源（同模板/同网址+选择器/提取，且同浏览器+Profile）已存在则拒绝；浏览器或 Profile 不一致则放行
                if (DataPollingService.Instance.IsDuplicateSource(item))
                {
                    MessageBox.Show(Framework.Lang.T("settings.dashboardSourceAlreadyAdded"), Framework.Lang.T("common.notice"), MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }
                _app.WindowConfigs.BackgroundDashboardItems.Add(item);
                _app.WindowConfigs.Save();

                // 同步到轮询服务
                DataPollingService.Instance.SyncFromConfigs(_app.WindowConfigs);
                dialog.Close();
                RefreshDashboardItemList();
            };
            cancelBtn.Click += (s, ev) => dialog.Close();
            btnPanel.Children.Add(okBtn);
            btnPanel.Children.Add(cancelBtn);
            root.Children.Add(btnPanel);

            dialog.Content = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = root };
            dialog.ShowDialog();
        }

        /// <summary>
        /// 变量名本地唯一性校验：跨所有窗口面板与后台数据项，同作用域（同为个人，或同一团队）内不能有同名变量。
        /// excludeItemId 用于编辑时排除数据项自身。
        /// </summary>
        private bool IsVarKeyDuplicateLocally(string varKey, string? teamId, string? excludeItemId)
        {
            bool SameScope(DataDashboardItem di)
            {
                if (di.Id == excludeItemId) return false;
                if (string.IsNullOrEmpty(di.VarKey)) return false;
                if (!string.Equals(di.VarKey, varKey, StringComparison.OrdinalIgnoreCase)) return false;
                bool diPersonal = string.IsNullOrEmpty(di.TeamId);
                bool targetPersonal = string.IsNullOrEmpty(teamId);
                return (diPersonal && targetPersonal) || (!diPersonal && !targetPersonal && di.TeamId == teamId);
            }

            bool PanelHas(PanelItem panel)
            {
                if (panel.DashboardItems != null && panel.DashboardItems.Any(SameScope)) return true;
                if (panel.ChildPanels != null)
                {
                    foreach (var child in panel.ChildPanels)
                        if (PanelHas(child)) return true;
                }
                return false;
            }

            foreach (var win in _app.WindowConfigs.Windows)
                foreach (var panel in win.Panels)
                    if (PanelHas(panel)) return true;
            return _app.WindowConfigs.BackgroundDashboardItems.Any(SameScope);
        }

        /// <summary>刷新“我的数据看板”列表（遍历所有窗口/面板的 DashboardItems）</summary>
        private void RefreshDashboardItemList()
        {
            dashboardItemListPanel.Children.Clear();

            var polling = Services.DataPollingService.Instance;
            var rawItems = new List<(string source, Models.DataDashboardItem item)>();

            // 面板数据项（含分组子面板：扩展侧卡片可能落入组内看板面板）
            foreach (var win in _app.WindowConfigs.Windows)
            {
                void Visit(Models.PanelItem p, string path)
                {
                    var title = p.Title ?? p.Type.ToString();
                    var cur = string.IsNullOrEmpty(path) ? title : $"{path} / {title}";
                    if (p.DashboardItems != null)
                        foreach (var item in p.DashboardItems)
                            rawItems.Add(($"{win.Name} / {cur}", item));
                    if (p.ChildPanels != null)
                        foreach (var c in p.ChildPanels) Visit(c, cur);
                }
                foreach (var panel in win.Panels) Visit(panel, "");
            }

            // 后台数据项
            foreach (var item in _app.WindowConfigs.BackgroundDashboardItems)
                rawItems.Add((Framework.Lang.T("settings.backgroundPolling"), item));

            // 同一数据源（同看板模板/同变量）出现在多个窗口时只轮询一个实例，列表同样合并展示
            var allItems = new List<(string source, Models.DataDashboardItem item)>();
            foreach (var (source, item) in rawItems)
            {
                var key = Services.DataPollingService.GetItemIdentity(item);
                var existing = allItems.FindIndex(t => Services.DataPollingService.GetItemIdentity(t.item) == key);
                if (existing >= 0)
                    allItems[existing] = ($"{allItems[existing].source}、{source}", allItems[existing].item);
                else
                    allItems.Add((source, item));
            }

            if (allItems.Count == 0)
            {
                dashboardItemListPanel.Children.Add(new TextBlock
                {
                    Text = Framework.Lang.T("settings.noDashboardItemsAdd"),
                    Foreground = (Brush)FindResource("BrushTextMuted"),
                    FontSize = (double)FindResource("FontSizeSmall")
                });
                return;
            }

            foreach (var (source, item) in allItems)
            {
                var row = new Grid { Margin = new Thickness(0, 4, 0, 4) };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });   // 状态点
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }); // 信息
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });   // 按钮

                // 连接状态点
                var state = polling.GetItemState(item);
                var dotColor = state switch
                {
                    Services.ConnectionState.Connected => System.Windows.Media.Brushes.LimeGreen,
                    Services.ConnectionState.Connecting => System.Windows.Media.Brushes.Gold,
                    Services.ConnectionState.Error => System.Windows.Media.Brushes.IndianRed,
                    _ => System.Windows.Media.Brushes.Gray
                };
                var dot = new System.Windows.Shapes.Ellipse
                {
                    Width = 8, Height = 8, Fill = dotColor,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(0, 0, 8, 0),
                    ToolTip = state.ToString()
                };
                Grid.SetColumn(dot, 0);
                row.Children.Add(dot);

                // 信息区
                var info = new StackPanel();
                info.Children.Add(new Emoji.Wpf.TextBlock
                {
                    Text = $"{item.Label}  =  {item.Value}",
                    Foreground = (Brush)FindResource("BrushTextMain"),
                    FontSize = (double)FindResource("FontSizeNormal"),
                    FontWeight = FontWeights.SemiBold
                });
                info.Children.Add(new Emoji.Wpf.TextBlock
                {
                    Text = Framework.Lang.TF("settings.itemStatusOwner", item.TargetUrl, item.RefreshIntervalSeconds, source)
                        + (string.IsNullOrEmpty(item.VarKey) ? "" : Framework.Lang.TF("crash.contextVariable", item.VarKey)),
                    Foreground = (Brush)FindResource("BrushTextMuted"),
                    FontSize = (double)FindResource("FontSizeSmall"),
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    Margin = new Thickness(0, 2, 0, 0)
                });
                Grid.SetColumn(info, 1);
                row.Children.Add(info);

                // 按钮区：刷新 + 断开
                var btnPanel = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };

                var refreshBtn = new Button
                {
                    Content = "↻", Style = (Style)FindResource("GhostButtonStyle"),
                    Padding = new Thickness(6, 2, 6, 2), FontSize = 11, Margin = new Thickness(0, 0, 4, 0),
                    ToolTip = Framework.Lang.T("data.refreshNow")
                };
                var capturedItem = item;
                refreshBtn.Click += async (s, e) =>
                {
                    try { await polling.RefreshItemAsync(capturedItem); RefreshDashboardItemList(); }
                    catch { }
                };
                btnPanel.Children.Add(refreshBtn);

                var connKey = polling.GetConnectionKey(item);
                var conn = polling.GetConnection(connKey);
                if (conn != null)
                {
                    var disconnectBtn = new Button
                    {
                        Content = Framework.Lang.T("common.disconnect"), Style = (Style)FindResource("GhostButtonStyle"),
                        Padding = new Thickness(6, 2, 6, 2), FontSize = 10,
                        ToolTip = conn.IsSelfLaunched ? Framework.Lang.T("settings.disconnectCdpCloseBrowser") : Framework.Lang.T("settings.disconnectCdp")
                    };
                    var capturedKey = connKey;
                    disconnectBtn.Click += (s, e) => { polling.DisconnectConnection(capturedKey); RefreshDashboardItemList(); };
                    btnPanel.Children.Add(disconnectBtn);
                }

                Grid.SetColumn(btnPanel, 2);
                row.Children.Add(btnPanel);

                dashboardItemListPanel.Children.Add(row);
            }
        }


        #endregion


        #region 微屏窗口管理
        /// <summary>PanelType → 中文类型名（与「添加卡片」菜单的标准命名一致）。
        /// internal：通知文案在服务端未给显示名时（便签/待办等）按类型回退本地化名，复用同一份映射避免多处不一致</summary>
        internal static string GetPanelTypeName(PanelType type) => type switch
        {
            PanelType.QuickGroup => Framework.Lang.T("common.shortcut"),
            PanelType.StickyNotes => Framework.Lang.T("common.stickyNotes"),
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
