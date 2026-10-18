using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using SideDesk.Models;
using SideDesk.Controls;

namespace SideDesk.Services;

/**
 * QuickGroupUIService 文件级拆分（#90 批 1b）：Drag & Drop + Foreground Watcher + Tile Windows 三个交互 region。
 * 同上：文件级减负，非耦合级解耦。
 */
public partial class QuickGroupUIService
{
        #region Drag & Drop (Group Reorder)

        private void GroupContainer_DragOver(object sender, DragEventArgs ev)
        {
            if (!ev.Data.GetDataPresent("QuickGroupId"))
            {
                ev.Effects = DragDropEffects.None;
                ev.Handled = true;
                return;
            }
            ev.Effects = DragDropEffects.Move;
            ev.Handled = true;
            int insertIdx = GetDropIndex(ev);
            ShowDragIndicator(insertIdx);
        }

        private void GroupContainer_Drop(object sender, DragEventArgs ev)
        {
            HideDragIndicator();
            if (!ev.Data.GetDataPresent("QuickGroupId")) return;
            string draggedId = (string)ev.Data.GetData("QuickGroupId");
            int insertIdx = GetDropIndex(ev);
            MoveGroupToIndex(draggedId, insertIdx);
            ev.Handled = true;
        }

        private int GetDropIndex(DragEventArgs ev)
        {
            Point pos = ev.GetPosition(_container);
            double y = 0;
            for (int i = 0; i < _container.Children.Count; i++)
            {
                var child = _container.Children[i] as FrameworkElement;
                if (child == null || child == _dragIndicator) continue;
                double childH = child.ActualHeight + child.Margin.Top + child.Margin.Bottom;
                if (pos.Y < y + childH / 2) return i;
                y += childH;
            }
            return _container.Children.Count;
        }

        private void ShowDragIndicator(int insertIdx)
        {
            if (_dragIndicator == null) return;
            if (_container.Children.Contains(_dragIndicator))
                _container.Children.Remove(_dragIndicator);
            _dragIndicator.Visibility = Visibility.Visible;
            if (insertIdx >= _container.Children.Count)
                _container.Children.Add(_dragIndicator);
            else
                _container.Children.Insert(insertIdx, _dragIndicator);
        }

        private void HideDragIndicator()
        {
            if (_dragIndicator == null) return;
            _dragIndicator.Visibility = Visibility.Collapsed;
            if (_container.Children.Contains(_dragIndicator))
                _container.Children.Remove(_dragIndicator);
        }

        private void MoveGroupToIndex(string draggedId, int insertIdx)
        {
            Border? draggedBorder = null;
            int draggedIdx = -1;
            for (int i = 0; i < _container.Children.Count; i++)
            {
                var child = _container.Children[i] as Border;
                if (child != null && (child.Tag as string) == draggedId)
                {
                    draggedBorder = child;
                    draggedIdx = i;
                    break;
                }
            }
            if (draggedBorder == null || draggedIdx == insertIdx || draggedIdx == insertIdx - 1) return;

            _container.Children.RemoveAt(draggedIdx);
            int newIdx = insertIdx > draggedIdx ? insertIdx - 1 : insertIdx;
            _container.Children.Insert(newIdx, draggedBorder);

            for (int i = 0; i < _container.Children.Count; i++)
            {
                var child = _container.Children[i] as Border;
                if (child == null) continue;
                string? id = child.Tag as string;
                var g = Composition.AppContainer.Resolve<QuickGroupService>().GetAll().FirstOrDefault(x => x.Id == id);
                if (g != null)
                {
                    g.Order = i + 1;
                    Composition.AppContainer.Resolve<QuickGroupService>().UpdateGroup(g);
                }
            }
            Composition.AppContainer.Resolve<QuickGroupService>().Save();
        }

        #endregion

        #region Foreground Watcher & Long-term Window

        /// <summary>上次记录的前台窗口句柄（仅诊断日志用）</summary>
        private IntPtr _lastLoggedFg = IntPtr.Zero;

        /// <summary>最近一次非 SideDesk 自身的前台窗口：面板抢焦点时用它维持高亮判定</summary>
        private IntPtr _lastExternalFg = IntPtr.Zero;

        private void EnsureForegroundWatcher()
        {
            if (_foregroundWatcher != null)
            {
                // Shutdown 等路径可能只 Stop 未置 null：发现已停就复活，避免高亮静默失效
                if (!_foregroundWatcher.IsEnabled) _foregroundWatcher.Start();
                return;
            }
            LogDebug("watcher: (re)started");
            _foregroundWatcher = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(700) };
            _foregroundWatcher.Tick += (s, e) => RefreshActiveHighlight();
            _foregroundWatcher.Start();
            RefreshActiveHighlight();
        }

        private void EnsureLongTermWatcher()
        {
            if (_longTermWatcher != null) return;
            _longTermWatcher = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
            _longTermWatcher.Tick += (s, e) => ScanLongTermWindows();
            _longTermWatcher.Start();
            try { ScanLongTermWindows(); } catch { }
        }

        private void RefreshActiveHighlight()
        {
            if (_itemButtonRefs.Count == 0) return;
            IntPtr fgRaw;
            try { fgRaw = NativeMethods.GetForegroundWindow(); }
            catch { return; }

            // 自身窗口抢到前台时不作为判定依据：点击按钮的 mouse-down、悬停展开/收回都会
            // 短暂把前台变成 SideDesk 面板自己（日志中反复出现的 fg→「微屏」），
            // 严格匹配会导致黄框闪断/鼠标移开即消失；此时沿用最近一次外部窗口作为「当前窗口」
            //（同 NativeModePanel._lastExternalForeground 粘贴收藏的处理套路）
            IntPtr fg = fgRaw;
            if (fgRaw != IntPtr.Zero)
            {
                NativeMethods.GetWindowThreadProcessId(fgRaw, out uint fgPid);
                if (fgPid == Environment.ProcessId)
                    fg = _lastExternalFg;
                else
                    _lastExternalFg = fgRaw;
            }

            // 前台变化时间线：记录每次生效 fg 切换（含标题），自身窗口短暂抢焦点已被过滤
            if (fg != _lastLoggedFg)
            {
                LogDebug($"fg change: 0x{_lastLoggedFg.ToInt64():X}({GetWindowTitle(_lastLoggedFg)}) -> 0x{fg.ToInt64():X}({GetWindowTitle(fg)}) raw=0x{fgRaw.ToInt64():X}({GetWindowTitle(fgRaw)})");
                _lastLoggedFg = fg;
            }

            foreach (var r in _itemButtonRefs)
            {
                if (r.Item == null || r.Button == null) continue;
                bool alive = r.Item.WindowHandle != IntPtr.Zero && NativeMethods.IsWindow(r.Item.WindowHandle);
                if (alive != r.IsAlive)
                {
                    r.IsAlive = alive;
                    r.Button.SetResourceReference(Control.ForegroundProperty, "BrushItemButtonText");
                }
                bool active = alive && fg != IntPtr.Zero && r.Item.WindowHandle == fg;
                if (active == r.IsActive) continue;
                r.IsActive = active;
                LogDebug($"highlight: item={r.Item.Name} active={active} handle=0x{r.Item.WindowHandle.ToInt64():X} fg=0x{fg.ToInt64():X} fgTitle={GetWindowTitle(fg)}");
                r.Button.BorderBrush = active ? Views.QuickGroupWidgetBuilder.ActiveHighlightBorder : Brushes.Transparent;
                r.Button.FontWeight = active ? FontWeights.Bold : FontWeights.Normal;
            }
        }

        private void ScanLongTermWindows()
        {
            var pending = new List<QuickItem>();
            foreach (var grp in Composition.AppContainer.Resolve<QuickGroupService>().GetAll())
            {
                if (grp?.Items == null) continue;
                foreach (var it in grp.Items)
                {
                    if (it == null || !it.IsLongTermWindow) continue;
                    if (it.WindowHandle != IntPtr.Zero && NativeMethods.IsWindow(it.WindowHandle)) continue;
                    if (string.IsNullOrEmpty(it.MatchExe) && string.IsNullOrEmpty(it.MatchClass) && string.IsNullOrEmpty(it.MatchTitle)) continue;
                    if (it.WindowHandle != IntPtr.Zero && !NativeMethods.IsWindow(it.WindowHandle))
                    {
                        _quickItemHandles.Remove(it.WindowHandle);
                        it.WindowHandle = IntPtr.Zero;
                    }
                    pending.Add(it);
                }
            }
            if (pending.Count == 0) return;

            NativeMethods.EnumWindows((hWnd, lParam) =>
            {
                if (pending.Count == 0) return false;
                if (!NativeMethods.IsWindowVisible(hWnd)) return true;
                if (_quickItemHandles.Contains(hWnd)) return true;

                int len = NativeMethods.GetWindowTextLength(hWnd);
                string title = "";
                if (len > 0)
                {
                    var sb = new StringBuilder(len + 1);
                    NativeMethods.GetWindowText(hWnd, sb, sb.Capacity);
                    title = sb.ToString();
                }

                string? className = null;
                try
                {
                    var csb = new StringBuilder(256);
                    NativeMethods.GetClassName(hWnd, csb, csb.Capacity);
                    className = csb.ToString();
                }
                catch { }

                for (int i = pending.Count - 1; i >= 0; i--)
                {
                    var it = pending[i];
                    if (MatchLongTermWindow(it, title, className))
                    {
                        it.WindowHandle = hWnd;
                        _quickItemHandles.Add(hWnd);
                        try { ApplyTopmostIfPossible(it); } catch { }
                        try { ApplyTaskbarVisibility(it); } catch { }
                        pending.RemoveAt(i);
                        break;
                    }
                }
                return pending.Count > 0;
            }, IntPtr.Zero);

            try { RefreshActiveHighlight(); } catch { }
        }

        private bool MatchLongTermWindow(QuickItem item, string title, string? className)
        {
            bool any = false;
            if (!string.IsNullOrEmpty(item.MatchClass))
            {
                any = true;
                if (string.IsNullOrEmpty(className) || !string.Equals(className, item.MatchClass, StringComparison.OrdinalIgnoreCase))
                    return false;
            }
            if (!string.IsNullOrEmpty(item.MatchTitle))
            {
                any = true;
                if (string.IsNullOrEmpty(title)) return false;
                if (string.Equals(item.MatchTitleMode, "exact", StringComparison.OrdinalIgnoreCase))
                {
                    if (!string.Equals(title, item.MatchTitle, StringComparison.OrdinalIgnoreCase))
                        return false;
                }
                else
                {
                    if (title.IndexOf(item.MatchTitle, StringComparison.OrdinalIgnoreCase) < 0)
                        return false;
                }
            }
            return any;
        }

        #endregion

        #region Tile Windows

        private async void TileGroupWindows(QuickGroup group)
        {
            try
            {
                bool hasUnopened = false;
                foreach (var item in group.Items)
                {
                    if (item.WindowHandle == IntPtr.Zero || !NativeMethods.IsWindow(item.WindowHandle))
                    {
                        hasUnopened = true;
                        OpenQuickItem(item);
                    }
                }
                if (hasUnopened) await Task.Delay(1500);

                var windowHandles = new List<IntPtr>();
                foreach (var item in group.Items)
                {
                    if (item.WindowHandle != IntPtr.Zero && NativeMethods.IsWindow(item.WindowHandle))
                        windowHandles.Add(item.WindowHandle);
                }
                if (windowHandles.Count == 0)
                {
                    MessageBox.Show(Framework.Lang.T("nativePanel.noTileableWindowsIn"), Framework.Lang.T("common.notice"), MessageBoxButton.OK, MessageBoxImage.Information);
                    return;
                }

                // 步骤1：先将所有需要平铺的窗口恢复为「正常状态」（既非最大化也非最小化），
                // 否则处于最大化状态的窗口 SetWindowPos 无法生效（会保持最大化），无法调整位置和尺寸。
                foreach (var hwnd in windowHandles)
                {
                    if (NativeMethods.IsIconic(hwnd) || NativeMethods.IsZoomed(hwnd))
                        NativeMethods.ShowWindow(hwnd, NativeMethods.SW_RESTORE);
                }
                // 给窗口从最大化/最小化恢复到正常状态留出短暂时间，确保后续尺寸调整可靠生效。
                await Task.Delay(200);

                // 光标所在屏工作区（物理像素，#464/#465：原 SystemParameters.WorkArea 是主屏 DIP）
                var workingArea = ScreenGeometry.WorkAreaPhysicalAtCursor();
                int windowCount = windowHandles.Count;
                int cols = (int)Math.Ceiling(Math.Sqrt(windowCount));
                int rows = (int)Math.Ceiling((double)windowCount / cols);
                int windowWidth = (int)(workingArea.Width / cols);
                int windowHeight = (int)(workingArea.Height / rows);

                // 步骤2：逐个调整窗口位置和尺寸
                for (int i = 0; i < windowHandles.Count; i++)
                {
                    IntPtr hwnd = windowHandles[i];
                    int row = i / cols;
                    int col = i % cols;
                    int x = (int)workingArea.Left + col * windowWidth;
                    int y = (int)workingArea.Top + row * windowHeight;

                    // 双保险：若窗口仍处于最大化/最小化状态，再次恢复为正常状态
                    if (NativeMethods.IsIconic(hwnd) || NativeMethods.IsZoomed(hwnd))
                        NativeMethods.ShowWindow(hwnd, NativeMethods.SW_RESTORE);
                    NativeMethods.SetWindowPos(hwnd, IntPtr.Zero, x, y, windowWidth, windowHeight, SWP_NOACTIVATE);
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show(Framework.Lang.TF("nativePanel.failedToTileWindows", ex.Message), Framework.Lang.T("common.error"), MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        #endregion
}
