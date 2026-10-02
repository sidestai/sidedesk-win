using System.Windows;
using SideDesk.Controls;
using SideDesk.ViewModels;

namespace SideDesk.Views;

/// <summary>
/// 创建变量集窗口（[UI-2] #72 Stage 4d 第十六批）：结构与样式在 XAML，
/// 表单、唯一性校验与保存流程在 <see cref="VariableSetEditViewModel"/>，
/// 本文件只做接线——装载 VM、提示框、保存 / 取消关窗。
/// </summary>
public partial class VariableSetEditWindow : ThemedWindow
{
    private readonly VariableSetEditViewModel _viewModel;

    /// <summary>用默认宿主能力创建（页面按需直接 new 本窗口即可）</summary>
    public VariableSetEditWindow()
        : this(new VariableSetEditViewModel())
    {
    }

    public VariableSetEditWindow(VariableSetEditViewModel viewModel)
    {
        InitializeComponent();
        _viewModel = viewModel;
        DataContext = viewModel;

        _viewModel.Alert = (message, title, warn) => ThemedMessageBox.Show(this, message, title);
        _viewModel.Saved += () => { DialogResult = true; };
        _viewModel.Cancelled += () => { DialogResult = false; };
    }
}
