using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace SideDesk.Controls
{
    /// <summary>
    /// <see cref="StickyNotePanel"/> 的**预览分片**（从主文件拆出：check-ui-decoupling 的巨类规则只减不增，
    /// 同 <c>StickyNotePanel.ImagePaste.cs</c> 的先例）。
    ///
    /// <para>拆出的是「进/出预览态」这一整块：<c>ShowPreview</c> / <c>SwitchToEdit</c> /
    /// <c>UpdateModeButton</c> / <c>OnPreviewFailed</c>，以及它们的**加载占位**（issue #298）。</para>
    ///
    /// <para><b>为什么要有占位</b>：主文件 <c>Show()</c> 打开一条有内容的便签时会先把编辑框藏起来
    /// （"首帧不露源码"，#87 的既有决定），而预览要等 WebView2 初始化 + 首帧绘完才由
    /// <c>MakeInteractive()</c> 显形 —— 本机实测冷路径 2.8 秒（应用日志里「导航到页面就绪」稳定
    /// 2000–2050ms，另有一次 WebView2 初始化 5204ms）。这段时间里两个面都不可见，
    /// 用户看到的就是**一片空白窗口**（#298 实测：开窗瞬间预览宿主 <c>Visible, Opacity:0</c>、
    /// 编辑框 <c>Collapsed</c>）。占位把这段等待变成"加载中…"，同时**不露源码**这条既有约束照样守住。</para>
    /// </summary>
    public partial class StickyNotePanel
    {
        /// <summary>
        /// 加载占位的标记。集成用例 <c>StickyNotePreviewE2ETests</c> 据此把它算作"一面"——
        /// 那条用例断言的是"开窗瞬间就必须有一面可见"，而占位正是承诺里的一员。
        /// </summary>
        internal const string PreviewPlaceholderTag = "sticky-preview-loading";

        private TextBlock? _previewPlaceholder;

        /// <summary>建加载占位。<c>BuildUI</c> 把它叠进内容区（与编辑框/预览宿主同格，靠 Visibility 互斥）。</summary>
        internal UIElement BuildPreviewPlaceholder()
        {
            _previewPlaceholder = new TextBlock
            {
                Text = Framework.Lang.T("common.loading"),
                Tag = PreviewPlaceholderTag,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Visibility = Visibility.Collapsed,   // 中性态：只有"预览准备中"这一段才显示
            };
            UI.Yaml.UiTokens.SetBrush(_previewPlaceholder, TextBlock.ForegroundProperty, "text.muted");
            return _previewPlaceholder;
        }

        /// <summary>预览准备中：显示占位（内容区不再是空的）</summary>
        private void ShowPreviewPlaceholder()
        {
            if (_previewPlaceholder != null) _previewPlaceholder.Visibility = Visibility.Visible;
        }

        /// <summary>
        /// 收起占位。**SaveAndClose 与预热收尾处也要调**：Windows 会缓存被隐藏窗口的位图，
        /// 占位留在里面会在下次显示时先闪一帧（与 <c>_saveButton</c> 的中性态复位同理）。
        /// </summary>
        private void HidePreviewPlaceholder()
        {
            if (_previewPlaceholder != null) _previewPlaceholder.Visibility = Visibility.Collapsed;
        }

        /// <summary>
        /// 进入预览态：把编辑框的当前文本转 HTML 交渲染页画出来（#87）。
        /// 失败（WebView2 运行时缺失等）自动退回编辑态，不打断用户。
        ///
        /// <para><b>绝不把用户留在"两个面都不可见"里</b>（#298）：调用方 <c>Show()</c> 已经藏了编辑框，
        /// 所以本方法**每一条提前退出都必须把视图还回编辑态**，而不是静默返回。</para>
        /// </summary>
        private async void ShowPreview()
        {
            // 上一版这里是五个条件的静默 return —— #298 里最难查的地方：什么都没留下，
            // 界面上也看不出发生过什么，而编辑框已被 Show() 藏掉 → 用户停在空白窗里。
            // 现在：留下原因（日志）+ 回落编辑态（有出口）。
            var blocked =
                _previewHost is null ? "预览宿主为空"
                : _contentBox is null ? "编辑框为空"
                : _previewFailed ? "预览曾初始化失败"
                : _disposed ? "窗口已释放"
                : _previewPreparing ? "上一次预览初始化仍在飞"
                : null;
            if (blocked != null)
            {
                Framework.RuntimeLog.Debug("StickyMarkdown", $"[sticky] ShowPreview 跳过（{blocked}）→ 回落编辑态");
                SwitchToEdit();
                return;
            }

            var host = _previewHost!;
            var box = _contentBox!;

            // 预览前先落库：列表/统计立刻反映最新内容，也避免切来切去丢改动
            SaveIfChanged();
            // 按钮立刻出现（此刻仍是编辑态语义），别等 WebView2 初始化完才让它现身——
            // 首帧要建浏览器进程，按钮迟到会被读成"卡顿"
            UpdateModeButton();

            // **先等预览就绪再切换视图**（踩坑教训：先藏编辑框再初始化，一旦初始化吊住，
            // 用户就停在一片空白且无法输入的死状态里）。就绪前保持编辑器可见可编辑。
            _previewPreparing = true;
            try
            {
                var sw = System.Diagnostics.Stopwatch.StartNew();
                var ok = await host.EnsureReadyAsync();
                if (_disposed) return;
                if (!ok)
                {
                    SwitchToEdit();   // OnPreviewFailed 已记日志，这里只复位视图
                    return;
                }
                // 首次打开的成本（建控件/建浏览器进程/导航/页面就绪）——留痕便于判断"卡顿"来自哪一段
                Framework.RuntimeLog.Debug("StickyMarkdown", $"预览就绪耗时 {sw.ElapsedMilliseconds}ms");

                _previewVisible = true;
                box.Visibility = Visibility.Collapsed;
                host.Render(Services.MarkdownService.ToHtml(box.Text));
                // 等内容真画上去再显形：否则先露出"空的底色面板"再跳出内容，又是一次闪烁
                var painted = await host.WaitFirstRenderAsync(2000);
                if (_disposed) return;
                if (!painted) Framework.RuntimeLog.Debug("StickyMarkdown", "首帧渲染回报超时，直接显形");
                host.MakeInteractive();
                HidePreviewPlaceholder();   // 预览已显形，占位退场（放在 MakeInteractive 之后，中间不留空档）
                UpdateModeButton();
            }
            finally
            {
                _previewPreparing = false;
            }
        }

        /// <summary>切回源码编辑态。内容唯一真源始终是编辑框，这里不做任何回写。</summary>
        private void SwitchToEdit()
        {
            HidePreviewPlaceholder();   // 编辑框现身即占位退场（提前退出的路径全经这里）
            if (_disposed) return;
            _previewVisible = false;
            _previewHost?.Clear();                                   // 释放页内渲染对象（图/SVG 不小）
            if (_previewHost != null) _previewHost.Visibility = Visibility.Collapsed;
            if (_contentBox != null)
            {
                _contentBox.Visibility = Visibility.Visible;
                _contentBox.Focus();
            }
            UpdateModeButton();
        }

        /// <summary>切换按钮的文案与可用性：显示的是"点下去会变成什么"。</summary>
        private void UpdateModeButton()
        {
            // 渲染态没有"保存"可点（不在编辑态，改的是编辑框文本）——随状态一起显隐
            if (_saveButton != null) _saveButton.Visibility = _previewVisible ? Visibility.Collapsed : Visibility.Visible;
            if (_modeButton == null) return;
            if (_previewFailed) { _modeButton.Visibility = Visibility.Collapsed; return; }
            _modeButton.Visibility = Visibility.Visible;
            var key = _previewVisible ? "sticky.switchToEdit" : "sticky.switchToPreview";
            _modeButton.Content = Framework.Lang.T(key);
            _modeButton.ToolTip = Framework.Lang.T(key);
        }

        /// <summary>预览不可用（WebView2 初始化失败）：留在编辑态，按钮隐掉，行为等同改造前。</summary>
        private void OnPreviewFailed(string message)
        {
            _previewFailed = true;
            _previewVisible = false;
            HidePreviewPlaceholder();
            if (_previewHost != null) _previewHost.Visibility = Visibility.Collapsed;
            if (_contentBox != null)
            {
                _contentBox.Visibility = Visibility.Visible;
                _contentBox.Focus();
            }
            UpdateModeButton();
        }
    }
}
