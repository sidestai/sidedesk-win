using SideDesk.Framework;
using System;
using System.IO;
using System.Net.Http;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SideDesk.ViewModels;

namespace SideDesk.Views;

/// <summary>
/// 设置-团队页（[UI-2] #72 Stage 4d 第八批）：状态与流程在
/// <see cref="TeamsSettingsViewModel"/>，本文件只做「需要窗口/进程」的接线——
/// 文本输入弹窗（三处输入共用 <see cref="TextInputWindow"/>）、剪贴板、提示框、
/// 头像下载（WPF 图像类型），以及两个必须回到设置窗口的口子
/// （刷新左侧团队下拉 / Token 失效时清除本地登录态）。
/// </summary>
public partial class TeamsSettingsPage : UserControl
{
    /// <summary>成员头像下载用的 HttpClient（8 秒超时，与整改前 _avatarHttp 同款）</summary>
    private static readonly HttpClient AvatarHttp = new() { Timeout = TimeSpan.FromSeconds(8) };

    private readonly TeamsSettingsViewModel _viewModel;

    public TeamsSettingsPage()
    {
        InitializeComponent();
        _viewModel = new TeamsSettingsViewModel(
            loadAvatarAsync: LoadAvatarAsync,
            uiInvoke: action => UiDispatch.Send(action));
        DataContext = _viewModel;

        Func<Window?> owner = () => Window.GetWindow(this);
        _viewModel.PromptText = (title, initial) =>
        {
            var dialog = new TextInputWindow(title, initial) { Owner = owner() };
            return dialog.ShowDialog() == true ? dialog.Value : null;
        };
        _viewModel.CopyText = text =>
        {
            // 复制失败静默（剪贴板可能被别的进程占用；与整改前一致）
            try { Clipboard.SetText(text); } catch { }
        };
        _viewModel.ShowMessage = (title, message) => ThemedMessageBox.Show(owner(), message, title);

        // 这两件事属于设置窗口的既有职责（左侧团队下拉 / 登录态失效清理），经页面级入口回调宿主
        _viewModel.RefreshCorpSelector = () => (owner() as SettingsWindow)?.RefreshCorpSelectorForPages();
        _viewModel.InvalidateToken = message => (owner() as SettingsWindow)?.InvalidateLocalTokenForPages(message);
    }

    /// <summary>供宿主设置窗口调用（导航到本页时刷新）</summary>
    public TeamsSettingsViewModel ViewModel => _viewModel;

    /// <summary>下载头像并转成可跨线程使用的 ImageBrush；失败返回 null（界面保留首字占位圆）</summary>
    private static async Task<object?> LoadAvatarAsync(string? url)
    {
        if (string.IsNullOrEmpty(url)) return null;
        try
        {
            byte[] bytes = await AvatarHttp.GetByteArrayAsync(url);
            if (bytes.Length == 0) return null;

            var bitmap = new BitmapImage();
            using var stream = new MemoryStream(bytes);
            bitmap.BeginInit();
            bitmap.StreamSource = stream;
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.EndInit();
            if (bitmap.CanFreeze) bitmap.Freeze();
            return new ImageBrush(bitmap) { Stretch = Stretch.Uniform };
        }
        catch
        {
            return null;
        }
    }
}
