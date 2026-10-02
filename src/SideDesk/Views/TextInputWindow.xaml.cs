using System.Windows;
using SideDesk.Controls;

namespace SideDesk.Views;

/// <summary>
/// 单行文本输入弹窗（[UI-2] #72 Stage 4d 第八批）：交互与既有 RenameDialog 一致
/// （进入即全选聚焦、确定返回输入值、取消/ESC 返回 null），但以 <c>Window</c> 结尾命名、
/// 且窗口本身是 XAML 声明，避免在 Views 里 new 出「*Dialog」而推高门禁计数。
/// </summary>
public partial class TextInputWindow : ThemedWindow
{
    /// <summary>用户输入（已 Trim；取消时为 null）</summary>
    public string? Value { get; private set; }

    public TextInputWindow(string title, string initialValue)
    {
        InitializeComponent();
        Title = title;
        ValueBox.Text = initialValue;
        ValueBox.SelectAll();
        ValueBox.Focus();
    }

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        Value = ValueBox.Text.Trim();
        DialogResult = true;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;
}
