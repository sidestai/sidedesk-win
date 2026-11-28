using System.Windows;
using System.Windows.Controls;
using SideDesk.Controls;
using SideDesk.Framework;
using SideDesk.ViewModels;

namespace SideDesk.Views;

/// <summary>
/// 我的数据-详情窗口（[UI-2] #72 Stage 4d 第十六批）：结构与样式在 XAML，
/// 数据与命令在各详情 VM（<see cref="MyDataDetailViewModelBase"/> 的实现），
/// 本文件只做接线——装载 VM、便签模式下显示搜索框并接关键词变化与删除确认框、行标题高亮。
/// </summary>
public partial class MyDataDetailWindow : ThemedWindow
{
    private readonly StickyDetailViewModel? _sticky;

    public MyDataDetailWindow(MyDataDetailViewModelBase viewModel)
    {
        InitializeComponent();
        DataContext = viewModel;

        if (viewModel is StickyDetailViewModel sticky)
        {
            _sticky = sticky;
            SearchBox.Visibility = Visibility.Visible;
            sticky.Confirm = message => ThemedMessageBox.Confirm(this, message, Lang.T("common.notice"));
            SearchBox.KeywordChanged += keyword => sticky.ApplyFilter(keyword);
        }
        else if (viewModel is NotesDetailViewModel notes)
        {
            // 笔记详情不带搜索框，仅需接删除确认框
            notes.Confirm = message => ThemedMessageBox.Confirm(this, message, Lang.T("common.notice"));
        }
    }

    /// <summary>便签行标题：按当前关键词高亮命中片段（其他详情不做处理）</summary>
    private void RowTitle_Loaded(object sender, RoutedEventArgs e)
    {
        if (_sticky == null || sender is not TextBlock tb || tb.DataContext is not MyDataRowViewModel row) return;
        StickyNoteSearchBox.ApplyHighlight(tb, row.Title, _sticky.Keyword);
    }
}
