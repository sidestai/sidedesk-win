using SideDesk.Controls;

namespace SideDesk.Views;

/// <summary>
/// CDP 连接自检结果窗（[UI-2] #72 Stage 4d 第十二批）：只读文本 + 滚动。
/// 标题与正文由调用方（数据看板页）构造时传入，窗口自身无逻辑。
/// </summary>
public partial class CdpTestResultWindow : ThemedWindow
{
    public CdpTestResultWindow(string title, string text)
    {
        InitializeComponent();
        Title = title;
        ResultBox.Text = text;
    }
}
