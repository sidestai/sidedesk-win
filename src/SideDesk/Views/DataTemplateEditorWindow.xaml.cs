using System;
using System.Windows;
using SideDesk.Controls;
using SideDesk.Framework;
using SideDesk.ViewModels;

namespace SideDesk.Views;

/// <summary>
/// 「新建数据模板」编辑器窗口（[UI-2] #72 Stage 4d 第十二批）：结构与样式在 XAML，
/// 状态与保存流程在 <see cref="DataTemplateEditorViewModel"/>，本文件只做接线——
/// 装载 VM、窗口加载时拉团队列表、保存成功 / 取消时关窗、提示框与帮助链接。
/// </summary>
public partial class DataTemplateEditorWindow : ThemedWindow
{
    private readonly DataTemplateEditorViewModel _viewModel;

    public DataTemplateEditorWindow()
    {
        InitializeComponent();
        _viewModel = new DataTemplateEditorViewModel();
        DataContext = _viewModel;

        // 与原实现一致：内容过高时不超过屏幕 85%
        MaxHeight = SystemParameters.PrimaryScreenHeight * 0.85;

        _viewModel.Alert = (message, title, warn) => ThemedMessageBox.Show(this, message, title);
        _viewModel.OpenHelp = OpenHelp;

        _viewModel.Saved += () => { DialogResult = true; };
        _viewModel.Cancelled += () => { DialogResult = false; };

        Loaded += async (s, e) => await _viewModel.InitializeAsync();
    }

    /// <summary>打开在线帮助（按语言分流：中文站 / 国际站）</summary>
    private static void OpenHelp()
    {
        string helpUrl = Lang.Current.StartsWith("zh", StringComparison.OrdinalIgnoreCase)
            ? "https://sidedesk.bigjing.com/help/card-databoard"
            : "https://sidesktop.com/help/card-databoard";
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(helpUrl) { UseShellExecute = true });
        }
        catch
        {
            // 打不开浏览器不阻断（与整改前一致）
        }
    }
}
