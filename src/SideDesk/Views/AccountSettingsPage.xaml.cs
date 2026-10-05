using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using SideDesk.Framework;
using SideDesk.ViewModels;

namespace SideDesk.Views;

/// <summary>
/// 设置-账户页（[UI-2] #72 Stage 4d 第十一批）：状态与流程在
/// <see cref="AccountSettingsViewModel"/>，本文件只做「需要窗口/宿主」的接线——
/// 确认与提示框、三个文件对话框、同步密码输入窗、头像解码、UI 线程投递、
/// 云同步状态订阅，以及「恢复」下拉菜单的打开动作（纯视图动作）。
/// </summary>
public partial class AccountSettingsPage : UserControl
{
    private readonly AccountSettingsViewModel _viewModel;

    public AccountSettingsPage()
    {
        InitializeComponent();
        _viewModel = new AccountSettingsViewModel();
        DataContext = _viewModel;

        Func<Window?> owner = () => Window.GetWindow(this);

        _viewModel.Confirm = (message, title) => ThemedMessageBox.Confirm(owner(), message, title);
        _viewModel.Alert = (message, title, warn) => ThemedMessageBox.Show(owner(), message, title);
        _viewModel.PickAvatarFile = PickAvatarFile;
        _viewModel.PickBackupFile = PickBackupFile;
        _viewModel.PickExportPath = PickExportPath;
        _viewModel.RequestSyncPassword = RequestSyncPassword;
        _viewModel.InvokeOnUi = action => Dispatcher.BeginInvoke(action);
        _viewModel.RefreshCorpSelector = () => (owner() as SettingsWindow)?.RefreshCorpSelectorForPages();
        _viewModel.DecodeAvatar = DecodeAvatar;

        // 构造里的首刷早于上面这些注入，这里补一次，让依赖注入能力的呈现（头像 / 昵称）立刻生效
        _viewModel.Refresh();

        // 订阅云同步状态变化，实时更新本页提示文本（服务可能从线程池回调，VM 内部投递到 UI 线程）
        Composition.AppContainer.Resolve<Services.CloudSyncService>().StatusChanged += OnCloudSyncStatusChanged;
        Unloaded += (s, e) =>
        {
            try { Composition.AppContainer.Resolve<Services.CloudSyncService>().StatusChanged -= OnCloudSyncStatusChanged; } catch { }
        };
    }

    /// <summary>供宿主设置窗口调用（导航到本页时重读状态；掉线 / 作用域切换后也调它）</summary>
    public AccountSettingsViewModel ViewModel => _viewModel;

    /// <summary>云同步状态回调：把提示文本投给 VM（线程投递在 VM 内完成）</summary>
    private void OnCloudSyncStatusChanged(Services.CloudSyncState state, string msg)
        => _viewModel.OnCloudSyncStatus(msg);

    /// <summary>「恢复」下拉按钮：弹出恢复方式菜单（直接恢复最近备份 / 选择备份文件恢复）</summary>
    private void RestoreButton_Click(object sender, RoutedEventArgs e)
    {
        var menu = restoreBtn.ContextMenu;
        if (menu == null) return;
        menu.PlacementTarget = restoreBtn;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    /// <summary>选择头像图片文件</summary>
    private string? PickAvatarFile()
    {
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Title = Lang.T("settings.chooseAvatarImage"),
            Filter = Lang.T("settings.avatarImageFilter"),
        };
        return dlg.ShowDialog(Window.GetWindow(this)) == true ? dlg.FileName : null;
    }

    /// <summary>选择备份文件（默认定位到本地备份目录，方便直接选最近备份包）</summary>
    private string? PickBackupFile()
    {
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Title = Lang.T("settings.restoreBackup"),
            Filter = Lang.T("settings.backupFileFilter"),
        };
        try
        {
            string dir = _viewModel.LocalBackupDir;
            if (System.IO.Directory.Exists(dir)) dlg.InitialDirectory = dir;
        }
        catch { }
        return dlg.ShowDialog(Window.GetWindow(this)) == true ? dlg.FileName : null;
    }

    /// <summary>选择导出目标路径</summary>
    private string? PickExportPath()
    {
        var dlg = new Microsoft.Win32.SaveFileDialog
        {
            Title = Lang.T("settings.exportConfiguration"),
            Filter = Lang.T("settings.backupZipFilter"),
            DefaultExt = "zip",
            FileName = $"SideDesk-backup-{DateTime.Now:yyyyMMdd-HHmmss}.zip",
        };
        return dlg.ShowDialog(Window.GetWindow(this)) == true ? dlg.FileName : null;
    }

    /// <summary>请求同步加密密码（用户取消返回 null）</summary>
    private string? RequestSyncPassword()
    {
        var dlg = new SyncPasswordDialog { Owner = Window.GetWindow(this) };
        return dlg.ShowDialog() == true ? dlg.Password : null;
    }

    /// <summary>头像 base64 → 位图（解码失败返回 null，由 VM 回退为昵称首字）</summary>
    private static object? DecodeAvatar(string base64)
    {
        try
        {
            byte[] bytes = Convert.FromBase64String(base64);
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.StreamSource = new System.IO.MemoryStream(bytes);
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch
        {
            return null;
        }
    }
}
