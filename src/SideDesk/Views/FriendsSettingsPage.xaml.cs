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
/// 设置-好友页（[UI-2] #72 Stage 4d 第六批）：状态与流程在
/// <see cref="FriendsSettingsViewModel"/>，本文件只做「需要窗口/进程」的接线——
/// 头像下载（WPF 图像类型）、剪贴板、确认与提示框的 owner、展开搜索后取焦点。
/// </summary>
public partial class FriendsSettingsPage : UserControl
{
    /// <summary>头像下载用的 HttpClient（8 秒超时，与整改前的 _avatarHttp 同款）</summary>
    private static readonly HttpClient AvatarHttp = new() { Timeout = TimeSpan.FromSeconds(8) };

    private readonly FriendsSettingsViewModel _viewModel;

    public FriendsSettingsPage()
    {
        InitializeComponent();
        _viewModel = new FriendsSettingsViewModel(
            loadAvatarAsync: LoadAvatarAsync,
            uiInvoke: action => UiDispatch.Send(action));
        DataContext = _viewModel;

        Func<Window?> owner = () => Window.GetWindow(this);
        _viewModel.Confirm = (message, title) => ThemedMessageBox.Confirm(owner(), message, title);
        _viewModel.ShowMessage = (title, message) => ThemedMessageBox.Show(owner(), message, title);
        _viewModel.CopyText = text =>
        {
            // 复制失败静默（剪贴板可能被别的进程占用；与整改前一致）
            try { Clipboard.SetText(text); } catch { }
        };
        _viewModel.FocusSearch = () => SearchBox.Focus();
    }

    /// <summary>供宿主设置窗口调用（导航到本页时按登录态刷新）</summary>
    public FriendsSettingsViewModel ViewModel => _viewModel;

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
            return new ImageBrush(bitmap) { Stretch = Stretch.UniformToFill };
        }
        catch
        {
            return null;
        }
    }
}
