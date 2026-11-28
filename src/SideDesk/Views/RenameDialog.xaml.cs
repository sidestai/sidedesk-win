using System.Windows;
using SideDesk.Controls;

namespace SideDesk;

public partial class RenameDialog : ThemedWindow
{
    /// <summary>用户输入的新名称（已 Trim；可能为空字符串，表示恢复默认标题）</summary>
    public string NewName { get; private set; } = "";

    public RenameDialog(string title, string currentName)
    {
        InitializeComponent();
        // DWM 标题栏主题由 ThemedWindow 基类统一处理（原 SourceInitialized 样板已移除）
        Title = title;
        nameBox.Text = currentName;
        nameBox.SelectAll();
        nameBox.Focus();
    }

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        NewName = nameBox.Text.Trim();
        DialogResult = true;
        Close();
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }
}
