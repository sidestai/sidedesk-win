using System;
using System.Windows;
using System.Windows.Controls;
using SideDesk.Controls;
using SideDesk.ViewModels;
using SideDesk.Services;

namespace SideDesk.Views;

/// <summary>
/// 设置-我的数据页（[UI-2] #72 Stage 4d 第十六批）：状态与流程在
/// <see cref="MyDataSettingsViewModel"/>，本文件只做接线——
/// 打开七类详情窗口（共用 <see cref="MyDataDetailWindow"/>）、打开「我的数据看板」窗口、
/// 打开便签 / 笔记编辑浮窗、弹出「创建变量集」窗口。
/// </summary>
public partial class MyDataSettingsPage : UserControl
{
    private readonly MyDataSettingsViewModel _viewModel;

    /// <summary>便签编辑浮窗（与侧边栏共用 StickyNotePanel，页面内单例复用）</summary>
    private StickyNotePanel? _stickyEditor;

    /// <summary>笔记编辑浮窗（与侧边栏共用 DeskNotePanel，页面内单例复用）</summary>
    private DeskNotePanel? _deskNoteEditor;

    public MyDataSettingsPage()
    {
        InitializeComponent();
        _viewModel = new MyDataSettingsViewModel();
        DataContext = _viewModel;

        _viewModel.OpenDetail = OpenDetail;
        _viewModel.OpenDashboard = OpenDashboard;
    }

    /// <summary>供宿主设置窗口调用（导航到本页时重算卡片摘要）</summary>
    public MyDataSettingsViewModel ViewModel => _viewModel;

    /// <summary>打开某类详情窗口（七个 kind 共用同一个窗口壳）</summary>
    private void OpenDetail(string kind)
    {
        var vm = _viewModel.CreateDetail(kind, OpenStickyEditor, ShowCreateVariableSet, OpenDeskNoteEditor);
        new MyDataDetailWindow(vm) { Owner = Window.GetWindow(this) }.Show();
    }

    /// <summary>打开「我的数据看板」独立窗口</summary>
    private void OpenDashboard()
        => new DashboardListWindow(_viewModel.CreateDashboard()) { Owner = Window.GetWindow(this) }.Show();

    /// <summary>打开便签编辑浮窗：紧贴本窗口右侧弹出（与整改前一致）</summary>
    private void OpenStickyEditor(StickyRowData row, Action onSaved)
    {
        var owner = Window.GetWindow(this);
        if (owner == null) return;
        _stickyEditor ??= new StickyNotePanel();
        _stickyEditor.Show(owner, owner.Left + owner.ActualWidth, owner.Top, 420, owner.ActualHeight, row.Note, onSaved);
    }

    /// <summary>打开笔记编辑浮窗：紧贴本窗口右侧弹出（与便签编辑浮窗同构）</summary>
    private void OpenDeskNoteEditor(NoteRowData row, Action onSaved)
    {
        var owner = Window.GetWindow(this);
        if (owner == null) return;
        _deskNoteEditor ??= new DeskNotePanel();
        _deskNoteEditor.Show(owner, owner.Left + owner.ActualWidth, owner.Top, 420, owner.ActualHeight, row.Note, onSaved);
    }

    /// <summary>弹出「创建变量集」窗口，返回是否创建成功</summary>
    private bool ShowCreateVariableSet()
        => new VariableSetEditWindow { Owner = Window.GetWindow(this) }.ShowDialog() == true;
}
