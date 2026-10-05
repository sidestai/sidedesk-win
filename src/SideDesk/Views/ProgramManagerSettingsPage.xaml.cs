using System;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using SideDesk.Framework;
using SideDesk.ViewModels;

namespace SideDesk.Views;

/// <summary>
/// 设置-程序管理页（[UI-2] #72 Stage 4d 第五批）：三段流程在
/// <see cref="ProgramManagerSettingsViewModel"/>，本文件只做「需要窗口/布局」的接线——
/// 四类文件/目录选择器的标题与过滤器、以及把图标墙的实测宽度交给 ViewModel 算列数
/// （布局量不进 ViewModel，但列数数学留在那里可测）。
/// </summary>
public partial class ProgramManagerSettingsPage : UserControl
{
    private readonly ProgramManagerSettingsViewModel _viewModel;

    public ProgramManagerSettingsPage()
    {
        InitializeComponent();
        _viewModel = new ProgramManagerSettingsViewModel();
        DataContext = _viewModel;

        _viewModel.PickProgramExe = () => PickFile(Lang.T("settings.exeFilter"), Lang.T("settings.selectProgram"));
        _viewModel.PickBrowserExe = () => PickFile(Lang.T("settings.browserExeFilter"), Lang.T("settings.selectTheBrowserExecutable"));
        _viewModel.PickProfileBaseDir = () => PickFolder(Lang.T("settings.selectDefaultProfileDir"));
        _viewModel.PickUserDataDir = () => PickFolder(Lang.T("settings.selectUserdataDirectory"));

        // 图标墙列数随宽度变化：用外层 ItemsControl 的实测宽度（ItemsPanel 模板里的名字取不到字段）
        InstalledAppsList.SizeChanged += (_, _) => _viewModel.RenderForWidth(InstalledAppsList.ActualWidth);
    }

    /// <summary>供宿主设置窗口调用（导航到本页时刷新图标墙）</summary>
    public ProgramManagerSettingsViewModel ViewModel => _viewModel;

    private static string? PickFile(string filter, string title)
    {
        var dlg = new OpenFileDialog { Filter = filter, Title = title };
        return dlg.ShowDialog() == true ? dlg.FileName : null;
    }

    private static string? PickFolder(string title)
    {
        var dlg = new OpenFolderDialog { Title = title };
        return dlg.ShowDialog() == true ? dlg.FolderName : null;
    }
}
