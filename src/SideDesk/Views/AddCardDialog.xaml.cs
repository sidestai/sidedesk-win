using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using SideDesk.Controls;
using SideDesk.UI;

namespace SideDesk;

/// <summary>
/// 添加卡片对话框 - 显示所有可用卡片类型，点击添加。
///
/// <para><b>目录从哪来</b>：构造参数传入（<see cref="CardCategory"/>，由
/// <c>NativeModePanel.BuildCardCatalog</c> 用编译期检查的委托构建）。
/// 此前这里硬编码 33 行目录、把 <b>"AddXxx_Click" 方法名字符串</b>回传给调用方的
/// 20-case switch —— 两处靠字符串对齐，改一边名另一边静默断（switch 无 default，
/// 未知名字什么都不做）。现在目录与动作是一份数据，没有字符串分发。</para>
/// </summary>
public partial class AddCardDialog : Window
{
    private readonly IReadOnlyList<CardCategory> _categories;

    /// <summary>创建添加卡片对话框</summary>
    public AddCardDialog(IReadOnlyList<CardCategory> categories)
    {
        InitializeComponent();
        SourceInitialized += (s, e) => App.UpdateWindowDwmTheme(this);
        _categories = categories;
        PopulateCardTypes();
    }

    /// <summary>按分类分组填充（分类标题 + WrapPanel 按钮组）</summary>
    private void PopulateCardTypes()
    {
        for (int i = 0; i < _categories.Count; i++)
        {
            var category = _categories[i];

            // 分类标题
            cardSections.Children.Add(new TextBlock
            {
                Text = category.Label,
                FontSize = Services.ThemeTokens.FontSize(12),

                FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(4, i == 0 ? 0 : 14, 0, 4)
            }.Res(Control.ForegroundProperty, "BrushTextMuted"));

            var wrap = new WrapPanel { Orientation = Orientation.Horizontal };
            foreach (var entry in category.Entries) wrap.Children.Add(BuildCardButton(entry));
            cardSections.Children.Add(wrap);
        }
    }

    /// <summary>单个卡片类型按钮：矢量图标 + 名称（样式共用 CardButtonStyle）</summary>
    private Button BuildCardButton(CardEntry entry)
    {
        var btn = new Button().Res(FrameworkElement.StyleProperty, "CardButtonStyle");

        var content = new StackPanel { Orientation = Orientation.Horizontal };
        // 图标是语义名 → UiIcons 取矢量图（红线 10：图标一律 SVG；原为彩色 emoji，见 issue #252）
        var icon = UiIcons.Create(entry.Icon, 20);
        icon.Margin = new Thickness(0, 0, 8, 0);
        content.Children.Add(icon);
        content.Children.Add(new TextBlock
        {
            Text = entry.Name,
            FontSize = Services.ThemeTokens.FontSize(13),
            VerticalAlignment = VerticalAlignment.Center,
        }.Res(Control.ForegroundProperty, "BrushTextMain"));
        btn.Content = content;   // 漏了这行按钮就是空壳：ContentPresenter 无内容可呈现（#897）
        btn.Click += (_, _) =>
        {
            entry.OnClick();
            DialogResult = true;
            Close();
        };
        return btn;
    }
}
