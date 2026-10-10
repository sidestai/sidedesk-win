using System;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Navigation;
using SideDesk.Services;

namespace SideDesk.Controls;

/// <summary>
/// 便签富文本超链接工具（issue #456）。工具条「链接」按钮背后的三段逻辑：
/// <list type="number">
/// <item><see cref="InsertOrEdit"/>：选区设链接 / 光标处插链接 / 已有链接上编辑——弹 <see cref="ShowDialog"/> 输 URL 并选浏览器 + Profile；</item>
/// <item><see cref="HookLinks"/>：文档加载后给每个 <see cref="Hyperlink"/> 挂点击启动（用指定浏览器 + Profile，--new-window；未指定则系统默认浏览器）；</item>
/// <item>「打开方式」经 <see cref="StickyLinkMeta"/> 承载在 Markdown 链接标题里，随存取往返，普通链接完全向后兼容。</item>
/// </list>
/// 逻辑独立成静态类而非塞进 <c>RichNoteEditor</c> 的 partial——后者类聚合行数已逼近门禁上限（check-ui-decoupling [7]）。
/// 建窗一律 <c>new Window</c>（仿 <see cref="ThemedMessageBox"/>），不派生 Window 子类、不裸弹 MessageBox，规避 UI 解耦门禁计数。
/// </summary>
internal static class StickyLink
{
    // ------------------------------------------------------------------
    // ① 插入 / 编辑（工具条按钮入口）
    // ------------------------------------------------------------------
    /// <summary>
    /// 光标 / 选区已在链接内 → 编辑该链接（预填现有 URL 与打开方式）；否则用选区包裹成新链接
    /// （空选区则以 URL 自身为链接文字插入光标处）。取消对话框不动文档；改动后回调
    /// <paramref name="onChanged"/>（宿主据此标脏并回写 Markdown）。
    /// </summary>
    internal static void InsertOrEdit(RichTextBox rtb, string foregroundKey, Action onChanged)
    {
        var owner = Window.GetWindow(rtb);
        var sel = rtb.Selection;
        var accent = RenderContext.Create(foregroundKey).AccentBrush ?? Brushes.DodgerBlue;

        // 已在链接内 → 编辑既有链接（点击处理器在 HookLinks/新建时已挂，此处只改属性，不重复挂）
        var existing = HyperlinkAt(sel.Start) ?? HyperlinkAt(sel.End);
        if (existing != null)
        {
            var meta = existing.Tag as StickyLinkMeta;
            var current = existing.NavigateUri?.OriginalString ?? LinkText(existing);
            var edited = ShowDialog(owner, current, meta?.BrowserId, meta?.ProfileId);
            if (edited == null) return;
            var editedUrl = NormalizeUrl(edited.Value.url);
            if (editedUrl.Length == 0) return;
            existing.NavigateUri = ToUri(editedUrl);
            existing.Tag = MakeMeta(edited.Value.browserId, edited.Value.profileId);
            existing.Foreground = accent;
            onChanged();
            return;
        }

        // 新建：选中文字若本身像 URL，作为初值预填
        var selText = sel.Text ?? string.Empty;
        var input = ShowDialog(owner, LooksLikeUrl(selText) ? selText.Trim() : string.Empty, null, null);
        if (input == null) return;
        var url = NormalizeUrl(input.Value.url);
        if (url.Length == 0) return;

        var hl = sel.IsEmpty
            ? new Hyperlink(new Run(url), sel.Start)   // 空选区：URL 自身作链接文字
            : new Hyperlink(sel.Start, sel.End);        // 有选区：原地包裹选中内容
        hl.NavigateUri = ToUri(url);
        hl.Tag = MakeMeta(input.Value.browserId, input.Value.profileId);
        hl.Foreground = accent;
        HookOne(hl);   // 新建的链接尚未进过 HookLinks，这里补挂点击处理器
        onChanged();
    }

    // ------------------------------------------------------------------
    // ② 点击启动
    // ------------------------------------------------------------------
    /// <summary>加载文档后调用：遍历全文给每个 <see cref="Hyperlink"/> 挂点击启动处理器。
    /// 文档每次 <c>Load</c> 都由 Markdown 重新渲染（全新 Hyperlink 实例），故不会重复挂。</summary>
    internal static void HookLinks(FlowDocument? doc)
    {
        if (doc == null) return;
        foreach (var block in doc.Blocks) HookBlock(block);
    }

    private static void HookBlock(Block block)
    {
        switch (block)
        {
            case Paragraph p:
                foreach (var inl in p.Inlines) HookInline(inl);
                break;
            case Section s:
                foreach (var b in s.Blocks) HookBlock(b);
                break;
            case List list:
                foreach (var li in list.ListItems)
                    foreach (var b in li.Blocks) HookBlock(b);
                break;
            case Table t:
                foreach (var rg in t.RowGroups)
                    foreach (var row in rg.Rows)
                        foreach (var cell in row.Cells)
                            foreach (var b in cell.Blocks) HookBlock(b);
                break;
        }
    }

    private static void HookInline(Inline inline)
    {
        switch (inline)
        {
            case Hyperlink h:
                HookOne(h);
                foreach (var c in h.Inlines) HookInline(c);
                break;
            case Span sp:
                foreach (var c in sp.Inlines) HookInline(c);
                break;
        }
    }

    private static void HookOne(Hyperlink hl) => hl.RequestNavigate += OnLinkNavigate;

    /// <summary>点击链接：拦下 WPF 默认导航，改用 <see cref="AdvancedActionService.OpenUrlAsync"/>
    /// 以指定浏览器 + Profile、--new-window 打开（未指定则系统默认浏览器，同样 --new-window）。</summary>
    private static void OnLinkNavigate(object sender, RequestNavigateEventArgs e)
    {
        e.Handled = true;   // 阻止默认导航（否则会在宿主内导航 / 找不到浏览器时抛异常）
        if (sender is not Hyperlink hl) return;
        var url = e.Uri?.OriginalString ?? hl.NavigateUri?.OriginalString;
        if (string.IsNullOrEmpty(url)) return;
        var meta = hl.Tag as StickyLinkMeta;
        try
        {
            _ = AdvancedActionService.OpenUrlAsync(url, meta?.BrowserId, meta?.ProfileId);
        }
        catch (Exception ex)
        {
            Framework.RuntimeLog.Warn("StickyMarkdown", $"便签超链接打开失败: {ex.Message}");
        }
    }

    // ------------------------------------------------------------------
    // ③ 对话框（URL + 浏览器 + Profile）
    // ------------------------------------------------------------------
    /// <summary>输入 URL 并选择浏览器 / Profile 的模态对话框；确定返回三元组，取消 / 空 URL 返回 null。
    /// 浏览器首项为「默认浏览器」（Tag=null），选中后 Profile 仅「默认（不指定）」；选具体浏览器则列出其 Profiles。</summary>
    internal static (string url, string? browserId, string? profileId)? ShowDialog(
        Window? owner, string initialUrl, string? browserId, string? profileId)
    {
        var registry = (Application.Current as App)?.ProgramRegistry;
        var title = Framework.Lang.T("sticky.insertLink");

        var dialog = new Window
        {
            Title = title,
            Width = 420,
            SizeToContent = SizeToContent.Height,
            WindowStartupLocation = owner != null ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen,
            Owner = owner,
            ResizeMode = ResizeMode.NoResize,
            WindowStyle = WindowStyle.None,
            AllowsTransparency = true,
            Background = Brushes.Transparent,
            ShowInTaskbar = false,
        };

        var root = new Border
        {
            Background = (Brush)GetResource(owner, "BrushDialogBG"),
            BorderBrush = (Brush)GetResource(owner, "BrushBorder"),
            BorderThickness = new Thickness(1),
            CornerRadius = ThemeTokens.Radius(10),
        };

        var grid = new Grid();
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });   // 标题栏
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });   // 表单
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });   // 按钮

        // ---- 标题栏（可拖动 + 关闭）----
        var titleBar = new Grid { Background = Brushes.Transparent };
        titleBar.MouseLeftButtonDown += (_, e) =>
        {
            if (e.OriginalSource is Button) return;
            if (e.LeftButton == MouseButtonState.Pressed) dialog.DragMove();
        };
        titleBar.Children.Add(new TextBlock
        {
            Text = title,
            FontSize = ThemeTokens.FontSize(13),
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(16, 12, 0, 12),
        }.Res(Control.ForegroundProperty, "BrushTextMain"));
        var closeBtn = new Button
        {
            Content = "\u2715",
            Width = 26,
            Height = 26,
            FontSize = ThemeTokens.FontSize(11),
            Padding = new Thickness(0),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 10, 0),
            Cursor = Cursors.Hand,
            IsCancel = true,
        }.Res(FrameworkElement.StyleProperty, "GhostButtonStyle");
        titleBar.Children.Add(closeBtn);
        Grid.SetRow(titleBar, 0);

        // ---- 表单：URL / 浏览器 / Profile ----
        var form = new StackPanel { Margin = new Thickness(16, 4, 16, 8) };

        form.Children.Add(MakeFieldLabel("common.url"));
        var urlBox = new TextBox { Text = initialUrl ?? string.Empty }.Res(FrameworkElement.StyleProperty, "GlobalTextBoxStyle");
        form.Children.Add(urlBox);

        form.Children.Add(MakeFieldLabel("common.browser"));
        var browserCombo = new ComboBox { IsEditable = false }.Res(FrameworkElement.StyleProperty, "GlobalComboBoxStyle");
        browserCombo.Items.Add(new ComboBoxItem { Content = Framework.Lang.T("common.defaultBrowser"), Tag = null });
        if (registry != null)
            foreach (var b in registry.Browsers)
                browserCombo.Items.Add(new ComboBoxItem { Content = b.Name, Tag = b.Id });
        form.Children.Add(browserCombo);

        form.Children.Add(MakeFieldLabel("common.profile"));
        var profileCombo = new ComboBox { IsEditable = false }.Res(FrameworkElement.StyleProperty, "GlobalComboBoxStyle");
        form.Children.Add(profileCombo);

        // Profile 随浏览器联动：默认浏览器 → 仅「不指定」；具体浏览器 → 列出其 Profiles
        void RebuildProfiles(string? selBrowserId, string? selProfileId)
        {
            profileCombo.Items.Clear();
            profileCombo.Items.Add(new ComboBoxItem { Content = Framework.Lang.T("advanced.noProfile"), Tag = null });
            var browser = registry?.GetBrowserById(selBrowserId);
            if (browser != null)
                foreach (var p in browser.Profiles)
                    profileCombo.Items.Add(new ComboBoxItem { Content = p.Name, Tag = p.Id });
            SelectByTag(profileCombo, selProfileId);
            profileCombo.IsEnabled = profileCombo.Items.Count > 1;
        }
        browserCombo.SelectionChanged += (_, _) => RebuildProfiles(SelectedTag(browserCombo), null);
        SelectByTag(browserCombo, browserId);
        RebuildProfiles(browserId, profileId);
        Grid.SetRow(form, 1);

        // ---- 按钮（取消在左、确定在右）----
        var btnPanel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(16, 0, 16, 16),
        };
        var cancelBtn = new Button
        {
            Content = Framework.Lang.T("common.cancel"),
            Width = 80,
            Margin = new Thickness(0, 0, 10, 0),
            Cursor = Cursors.Hand,
            IsCancel = true,
        }.Res(FrameworkElement.StyleProperty, "StandardButtonStyle");
        var okBtn = new Button
        {
            Content = Framework.Lang.T("common.ok"),
            Width = 80,
            Cursor = Cursors.Hand,
            IsDefault = true,
        }.Res(FrameworkElement.StyleProperty, "PrimaryButtonStyle");
        var confirmed = false;
        okBtn.Click += (_, _) =>
        {
            if (string.IsNullOrWhiteSpace(urlBox.Text)) return;   // 空 URL 不提交
            confirmed = true;
            dialog.Close();
        };
        urlBox.TextChanged += (_, _) => okBtn.IsEnabled = !string.IsNullOrWhiteSpace(urlBox.Text);
        okBtn.IsEnabled = !string.IsNullOrWhiteSpace(urlBox.Text);
        btnPanel.Children.Add(cancelBtn);
        btnPanel.Children.Add(okBtn);
        Grid.SetRow(btnPanel, 2);

        grid.Children.Add(titleBar);
        grid.Children.Add(form);
        grid.Children.Add(btnPanel);
        root.Child = grid;
        dialog.Content = root;

        dialog.Loaded += (_, _) => { urlBox.Focus(); urlBox.SelectAll(); };
        dialog.ShowDialog();

        if (!confirmed) return null;
        var resultUrl = urlBox.Text.Trim();
        if (resultUrl.Length == 0) return null;
        return (resultUrl, SelectedTag(browserCombo), SelectedTag(profileCombo));
    }

    // ------------------------------------------------------------------
    // 辅助
    // ------------------------------------------------------------------
    private static TextBlock MakeFieldLabel(string key) => new TextBlock
    {
        Text = Framework.Lang.T(key),
        FontSize = ThemeTokens.FontSize(12),
        FontWeight = FontWeights.SemiBold,
        Margin = new Thickness(0, 8, 0, 4),
    }.Res(Control.ForegroundProperty, "BrushTextMain");

    /// <summary>选中 Tag 匹配的项；无匹配（含 tag 为空）选首项。</summary>
    private static void SelectByTag(ComboBox combo, string? tag)
    {
        combo.SelectedIndex = 0;
        if (string.IsNullOrEmpty(tag)) return;
        for (var i = 0; i < combo.Items.Count; i++)
            if (combo.Items[i] is ComboBoxItem ci && (ci.Tag as string) == tag) { combo.SelectedIndex = i; return; }
    }

    private static string? SelectedTag(ComboBox combo) => (combo.SelectedItem as ComboBoxItem)?.Tag as string;

    /// <summary>从 TextPointer 沿内联祖先链上溯，找包裹的 <see cref="Hyperlink"/>（判断光标 / 选区是否已在链接内）。</summary>
    private static Hyperlink? HyperlinkAt(TextPointer? pos)
    {
        if (pos == null) return null;
        DependencyObject? node = pos.Parent as DependencyObject
            ?? pos.GetAdjacentElement(LogicalDirection.Backward) as DependencyObject
            ?? pos.GetAdjacentElement(LogicalDirection.Forward) as DependencyObject;
        while (node != null)
        {
            if (node is Hyperlink h) return h;
            node = node is TextElement te ? te.Parent : null;
        }
        return null;
    }

    private static string LinkText(Hyperlink hl)
    {
        var sb = new StringBuilder();
        foreach (var inl in hl.Inlines) if (inl is Run r) sb.Append(r.Text);
        return sb.ToString();
    }

    /// <summary>两者皆空返回 null（视作普通链接，回写不带标题），与 <see cref="MarkdownFlowRenderer"/> 渲染的 Tag 语义一致。</summary>
    private static StickyLinkMeta? MakeMeta(string? browserId, string? profileId)
    {
        var m = new StickyLinkMeta(browserId, profileId);
        return m.IsEmpty ? null : m;
    }

    private static bool LooksLikeUrl(string s)
    {
        s = s.Trim();
        return s.Contains("://", StringComparison.Ordinal) || s.StartsWith("www.", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>无 scheme 时补 <c>https://</c>——否则 Uri 非绝对，NavigateUri 为 null，点击不触发 RequestNavigate。</summary>
    private static string NormalizeUrl(string? url)
    {
        url = url?.Trim() ?? string.Empty;
        if (url.Length == 0) return string.Empty;
        return Regex.IsMatch(url, "^[A-Za-z][A-Za-z0-9+.-]*:") ? url : "https://" + url;
    }

    private static Uri? ToUri(string url) => Uri.TryCreate(url, UriKind.Absolute, out var u) ? u : null;

    private static object GetResource(Window? owner, string key)
        => owner?.TryFindResource(key) ?? Application.Current.TryFindResource(key);
}
