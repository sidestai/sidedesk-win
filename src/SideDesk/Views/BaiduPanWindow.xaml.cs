using SideDesk.Framework;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;
using SideDesk.Controls;
using SideDesk.Models;
using SideDesk.Services;

namespace SideDesk
{
    /// <summary>百度网盘文件管理窗口：OAuth 授权、文件夹层级浏览、上传、新建目录、下载、删除</summary>
    public partial class BaiduPanWindow : Window
    {
        /// <summary>面包屑路径栈：空 = 根目录 "/"；每项为 (dirPath, folderName)</summary>
        private readonly List<(string Path, string Name)> _pathStack = new();
        private bool _uploading;

        public BaiduPanWindow()
        {
            InitializeComponent();
            SourceInitialized += (s, e) => App.UpdateWindowDwmTheme(this);
            Loaded += async (_, _) => await LoadFilesAsync(updateQuota: true);
        }

        /// <summary>打开并定位到指定目录</summary>
        public BaiduPanWindow(string initialDir, string initialName) : this()
        {
            if (!string.IsNullOrEmpty(initialDir) && initialDir != "/")
                _pathStack.Add((initialDir, initialName));
        }

        /// <summary>当前所在目录路径（"/" = 根目录）</summary>
        private string CurrentDir => _pathStack.Count > 0 ? _pathStack[^1].Path : "/";

        private bool IsAuthorized => Composition.AppContainer.Resolve<BaiduPanService>().IsAuthorized || Composition.AppContainer.Resolve<BaiduPanService>().HasRefreshToken;

        #region 文件列表加载

        private async Task LoadFilesAsync(bool updateQuota = false)
        {
            if (!IsAuthorized)
            {
                ShowPanel(notAuthPanel);
                return;
            }

            ShowPanel(loadingText);
            RefreshBreadcrumb();

            var files = await Composition.AppContainer.Resolve<BaiduPanService>().ListFilesAsync(CurrentDir);

            if (files == null)
            {
                // token 可能过期且刷新失败 → 回到未授权状态
                if (!Composition.AppContainer.Resolve<BaiduPanService>().IsAuthorized && !Composition.AppContainer.Resolve<BaiduPanService>().HasRefreshToken)
                {
                    ShowPanel(notAuthPanel);
                    return;
                }
                ShowPanel(errorPanel);
                statusText.Text = "";
                return;
            }

            fileListView.ItemsSource = files;

            if (files.Count == 0)
                ShowPanel(emptyText);
            else
                ShowPanel(fileListView);

            statusText.Text = Framework.Lang.TF("cloudDrive.itemsInTotal", files.Count);

            if (updateQuota) _ = UpdateQuotaAsync();
        }

        /// <summary>获取并显示网盘容量信息</summary>
        private async Task UpdateQuotaAsync()
        {
            try
            {
                var quota = await Composition.AppContainer.Resolve<BaiduPanService>().GetQuotaAsync();
                quotaText.Text = quota?.Summary ?? "";   // 去掉 💾 前缀（红线 10 / issue #252）
            }
            catch
            {
                quotaText.Text = "";
            }
        }

        /// <summary>切换中部区域显示内容</summary>
        private void ShowPanel(UIElement target)
        {
            notAuthPanel.Visibility = ReferenceEquals(target, notAuthPanel) ? Visibility.Visible : Visibility.Collapsed;
            loadingText.Visibility = ReferenceEquals(target, loadingText) ? Visibility.Visible : Visibility.Collapsed;
            emptyText.Visibility = ReferenceEquals(target, emptyText) ? Visibility.Visible : Visibility.Collapsed;
            errorPanel.Visibility = ReferenceEquals(target, errorPanel) ? Visibility.Visible : Visibility.Collapsed;
            fileListView.Visibility = ReferenceEquals(target, fileListView) ? Visibility.Visible : Visibility.Collapsed;
        }

        #endregion

        #region 面包屑导航

        private void RefreshBreadcrumb()
        {
            breadcrumbPanel.Children.Clear();

            // 根目录按钮
            breadcrumbPanel.Children.Add(CreateCrumbButton(Framework.Lang.T("cloudDrive.allFiles"), -1));

            for (int i = 0; i < _pathStack.Count; i++)
            {
                breadcrumbPanel.Children.Add(new TextBlock
                {
                    Text = "›",
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(6, 0, 6, 0)
                }.Res(Control.ForegroundProperty, "BrushTextMuted"));
                breadcrumbPanel.Children.Add(CreateCrumbButton(_pathStack[i].Name, i));
            }
        }

        private Button CreateCrumbButton(string text, int level)
        {
            bool isCurrent = level == _pathStack.Count - 1;
            var btn = new Button
            {
                Content = text,
                Padding = new Thickness(6, 2, 6, 2),
                FontSize = Services.ThemeTokens.FontSize(12),
                FontWeight = isCurrent ? FontWeights.SemiBold : FontWeights.Normal,
                IsEnabled = !isCurrent
            }.Res(FrameworkElement.StyleProperty, "GhostButtonStyle");
            int targetLevel = level;
            btn.Click += async (_, _) =>
            {
                while (_pathStack.Count > targetLevel + 1)
                    _pathStack.RemoveAt(_pathStack.Count - 1);
                await LoadFilesAsync();
            };
            return btn;
        }

        #endregion

        #region 事件处理

        /// <summary>解除授权（#444）：清 token 回未授权态——此前 ClearAuth 全库零调用，授权后无解绑入口只能手改配置</summary>
        private async void Unauthorize_Click(object sender, RoutedEventArgs e)
        {
            if (!ThemedMessageBox.Confirm(this,
                    Framework.Lang.T("cloudDrive.unauthorizeConfirm"),
                    Framework.Lang.T("cloudDrive.unauthorize")))
                return;

            uploadBtn.IsEnabled = false;
            await Task.Run(() => Composition.AppContainer.Resolve<BaiduPanService>().ClearAuth());
            fileListView.ItemsSource = null;
            _pathStack.Clear();
            quotaText.Text = "";
            breadcrumbPanel.Children.Clear();
            statusText.Text = "";
            ShowPanel(notAuthPanel);
            uploadBtn.IsEnabled = true;
        }

        /// <summary>授权登录</summary>
        private async void Authorize_Click(object sender, RoutedEventArgs e)
        {
            ShowPanel(loadingText);
            statusText.Text = Framework.Lang.T("cloudDrive.waitingForBrowserAuthorization");

            bool ok = await Task.Run(() => Composition.AppContainer.Resolve<BaiduPanService>().AuthorizeAsync());

            if (ok)
            {
                statusText.Text = Framework.Lang.T("cloudDrive.authorizationSucceeded");

                // 授权成功后自动添加云空间条目（若尚未存在）
                if (!Composition.AppContainer.Resolve<CloudSpaceService>().GetAll().Exists(s => s.Name == "百度网盘"))
                {
                    Composition.AppContainer.Resolve<CloudSpaceService>().Add(new CloudSpace
                    {
                        Name = "百度网盘",
                        Url = "baidupan://",
                        Icon = "🅱️",
                        Note = "百度网盘开放平台"
                    });
                }

                await LoadFilesAsync(updateQuota: true);
            }
            else
            {
                statusText.Text = Framework.Lang.T("cloudDrive.authFailedOrCancelled");
                ShowPanel(notAuthPanel);
            }
        }

        private async void Refresh_Click(object sender, RoutedEventArgs e)
        {
            await LoadFilesAsync(updateQuota: true);
        }

        /// <summary>双击列表项：文件夹则进入子目录</summary>
        private async void FileList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            if (fileListView.SelectedItem is BaiduPanFile file && file.IsFolder)
            {
                _pathStack.Add((file.Path, file.Name));
                await LoadFilesAsync();
            }
        }

        /// <summary>上传文件（支持多选）</summary>
        private async void Upload_Click(object sender, RoutedEventArgs e)
        {
            if (_uploading) return;
            if (!IsAuthorized)
            {
                ThemedMessageBox.Show(this, Framework.Lang.T("cloudDrive.pleaseAuthorizeBaiduPan"), Framework.Lang.T("common.notice"));
                return;
            }

            var dlg = new OpenFileDialog
            {
                Title = Framework.Lang.T("cloudDrive.selectFilesToUpload"),
                Multiselect = true
            };
            if (dlg.ShowDialog(this) != true || dlg.FileNames.Length == 0) return;

            _uploading = true;
            uploadBtn.IsEnabled = false;
            progressPanel.Visibility = Visibility.Visible;

            int successCount = 0;
            int totalCount = dlg.FileNames.Length;
            string remoteDir = CurrentDir;

            for (int i = 0; i < totalCount; i++)
            {
                string path = dlg.FileNames[i];
                string fileName = System.IO.Path.GetFileName(path);
                uploadProgressText.Text = Framework.Lang.TF("cloudDrive.uploading", i + 1, totalCount, fileName);
                uploadProgress.Value = 0;

                bool ok = await Task.Run(() =>
                    Composition.AppContainer.Resolve<BaiduPanService>().UploadFileAsync(path, remoteDir,
                        percent => UiDispatch.Post(() => uploadProgress.Value = percent)));

                if (ok) successCount++;
                else
                    Framework.RuntimeLog.Debug($"[BaiduPan] upload failed: {fileName}");
            }

            _uploading = false;
            uploadBtn.IsEnabled = true;

            if (successCount < totalCount)
            {
                uploadProgressText.Text = Framework.Lang.TF("cloudDrive.doneSummary", successCount, totalCount);
                ThemedMessageBox.Show(this, Framework.Lang.TF("cloudDrive.uploadSummary", successCount, totalCount - successCount), Framework.Lang.T("cloudDrive.uploadResult"));
            }
            else
            {
                uploadProgressText.Text = Framework.Lang.TF("cloudDrive.uploadAllSucceeded", successCount);
            }

            await Task.Delay(3000);
            if (!_uploading) progressPanel.Visibility = Visibility.Collapsed;

            await LoadFilesAsync(updateQuota: true);
        }

        /// <summary>新建文件夹</summary>
        private async void NewFolder_Click(object sender, RoutedEventArgs e)
        {
            if (!IsAuthorized) return;

            // 简单输入对话框
            var inputDialog = new Window
            {
                Title = Framework.Lang.T("cloudDrive.newFolder"), Width = 320,
                SizeToContent = SizeToContent.Height, // 高度随内容自适应，避免固定高度裁切底部按钮
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Owner = this, ResizeMode = ResizeMode.NoResize,
            }.Res(Control.BackgroundProperty, "BrushBG");
            inputDialog.SourceInitialized += (s, ev) => App.UpdateWindowDwmTheme(inputDialog);
            var panel = new StackPanel { Margin = new Thickness(16) };
            panel.Children.Add(new TextBlock
            {
                Text = Framework.Lang.T("cloudDrive.folderName"), Foreground = (Brush)FindResource("BrushTextMain"),
                FontSize = Services.ThemeTokens.FontSize(12), Margin = new Thickness(0, 0, 0, 6)
            });
            var nameBox = new TextBox { Style = (Style)FindResource("GlobalTextBoxStyle") };

            panel.Children.Add(nameBox);
            var btnRow = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 14, 0, 0) };
            var okBtn = new Button { Content = Framework.Lang.T("common.ok"), Width = 64, IsDefault = true, Margin = new Thickness(0, 0, 8, 0) }.Res(FrameworkElement.StyleProperty, "PrimaryButtonStyle");
            var cancelBtn = new Button { Content = Framework.Lang.T("common.cancel"), Width = 64, IsCancel = true }.Res(FrameworkElement.StyleProperty, "StandardButtonStyle");
            btnRow.Children.Add(okBtn);
            btnRow.Children.Add(cancelBtn);
            panel.Children.Add(btnRow);
            inputDialog.Content = panel;

            bool confirmed = false;
            okBtn.Click += (_, _) => { confirmed = true; inputDialog.Close(); };
            cancelBtn.Click += (_, _) => inputDialog.Close();
            inputDialog.ShowDialog();

            if (!confirmed) return;
            string folderName = nameBox.Text.Trim();
            if (string.IsNullOrEmpty(folderName)) return;

            string newPath = CurrentDir.TrimEnd('/') + "/" + folderName;
            var result = await Composition.AppContainer.Resolve<BaiduPanService>().MkdirAsync(newPath);
            if (result != null)
                await LoadFilesAsync(updateQuota: true);
            else
                ThemedMessageBox.Show(this, Framework.Lang.T("cloudDrive.createFolderFailedExists"), Framework.Lang.T("common.operationFailed"));
        }

        /// <summary>右键菜单 - 下载</summary>
        private async void Download_Click(object sender, RoutedEventArgs e)
        {
            if (fileListView.SelectedItem is not BaiduPanFile file) return;
            if (file.IsFolder)
            {
                _pathStack.Add((file.Path, file.Name));
                await LoadFilesAsync();
                return;
            }

            // 获取下载链接
            statusText.Text = Framework.Lang.T("cloudDrive.gettingDownloadUrl");
            string? dlink = await Composition.AppContainer.Resolve<BaiduPanService>().GetDownloadLinkAsync(file.FsId);
            if (string.IsNullOrEmpty(dlink))
            {
                ThemedMessageBox.Show(this, Framework.Lang.T("cloudDrive.downloadUrlUnavailable"), Framework.Lang.T("common.downloadFailed"));
                statusText.Text = "";
                return;
            }

            // 选择保存位置
            var saveDlg = new SaveFileDialog
            {
                Title = Framework.Lang.T("cloudDrive.saveFile"),
                FileName = file.Name,
                Filter = Framework.Lang.T("cloudDrive.allFilesFilter")
            };
            if (saveDlg.ShowDialog(this) != true) return;

            statusText.Text = Framework.Lang.TF("cloudDrive.downloadingFile", file.Name);
            progressPanel.Visibility = Visibility.Visible;
            uploadProgress.Value = 0;

            bool ok = await Task.Run(() =>
                Composition.AppContainer.Resolve<BaiduPanService>().DownloadFileAsync(dlink, saveDlg.FileName,
                    percent => UiDispatch.Post(() =>
                    {
                        uploadProgress.Value = percent;
                        uploadProgressText.Text = Framework.Lang.TF("cloudDrive.downloading", percent);
                    })));

            if (ok)
            {
                uploadProgressText.Text = Framework.Lang.T("cloudDrive.downloadComplete");
                statusText.Text = Framework.Lang.TF("cloudDrive.saved", saveDlg.FileName);
            }
            else
            {
                uploadProgressText.Text = Framework.Lang.T("common.downloadFailed");
                statusText.Text = "";
                ThemedMessageBox.Show(this, Framework.Lang.T("cloudDrive.downloadFailedPleaseTry"), Framework.Lang.T("common.downloadFailed"));
            }

            await Task.Delay(3000);
            progressPanel.Visibility = Visibility.Collapsed;
            uploadProgressText.Text = "";
        }

        /// <summary>右键菜单 - 删除（带确认）</summary>
        private async void Delete_Click(object sender, RoutedEventArgs e)
        {
            if (fileListView.SelectedItem is not BaiduPanFile file) return;

            string typeText = file.IsFolder ? Framework.Lang.T("cloudDrive.folderWithContents") : Framework.Lang.T("common.files");
            if (!ThemedMessageBox.Confirm(this, Framework.Lang.TF("common.deleteConfirmRecycleBin", typeText, file.Name), Framework.Lang.T("cloudDrive.confirmDeletion")))
                return;

            bool ok = await Composition.AppContainer.Resolve<BaiduPanService>().DeleteAsync(file.Path);
            if (ok)
                await LoadFilesAsync(updateQuota: true);
            else
                ThemedMessageBox.Show(this, Framework.Lang.T("cloudDrive.deletionFailedPleaseTry"), Framework.Lang.T("common.operationFailed"));
        }

        #endregion
    }
}
