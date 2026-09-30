using System;
using System.Windows;
using System.Windows.Controls;

namespace SideDesk.Controls;

/// <summary>气泡提示卡片：主题圆角小卡片 + 关闭小叉子；换行与否由调用方决定（长文案换行看全、短文案单行省略）</summary>
public partial class BubbleCard : UserControl
{
    /// <summary>关闭小叉子被点击：宿主据此立即移除本卡片</summary>
    public event Action? CloseRequested;

    public BubbleCard()
    {
        InitializeComponent();
    }

    /// <summary>填入提示文本并设置换行模式</summary>
    public void Show(string text, bool wrap)
    {
        textContent.Text = text;
        textContent.TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap;
        textContent.TextTrimming = wrap ? TextTrimming.None : TextTrimming.CharacterEllipsis;
    }

    private void CloseBtn_Click(object sender, RoutedEventArgs e) => CloseRequested?.Invoke();
}
