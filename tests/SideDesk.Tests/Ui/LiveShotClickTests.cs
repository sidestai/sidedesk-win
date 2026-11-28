using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using Newtonsoft.Json;
using SideDesk.Models;
using SideDesk.UI;
using SideDesk.Views;
using Xunit;

namespace SideDesk.Tests.Ui;

public class LiveShotClickTests
{
    private static LiveShotRegion Region() => new()
    {
        X = 10,
        Y = 20,
        Width = 100,
        Height = 80,
        IsClickable = true
    };

    [Fact]
    public void 无留白等比缩放_显示点映射到对应位图像素()
    {
        var region = Region();

        bool ok = LiveShotClickMapper.TryMap(new Point(25, 20),
            new Size(50, 40), new Size(100, 80), region, out var actual);

        Assert.True(ok);
        Assert.Equal(new Point(60, 60), actual);
    }

    [Fact]
    public void 上下留白_点击内容框中心映射到位图中心()
    {
        var region = Region();

        bool ok = LiveShotClickMapper.TryMap(new Point(50, 50),
            new Size(100, 100), new Size(100, 50), region, out var actual);

        Assert.True(ok);
        Assert.Equal(new Point(60, 45), actual);
    }

    [Fact]
    public void 左右留白_点击内容框中心映射到位图中心()
    {
        var region = Region();

        bool ok = LiveShotClickMapper.TryMap(new Point(50, 50),
            new Size(100, 100), new Size(50, 100), region, out var actual);

        Assert.True(ok);
        Assert.Equal(new Point(35, 70), actual);
    }

    [Fact]
    public void 留白区域不产生点击坐标()
    {
        var region = Region();

        bool ok = LiveShotClickMapper.TryMap(new Point(50, 10),
            new Size(100, 100), new Size(100, 50), region, out _);

        Assert.False(ok);
    }

    [Fact]
    public void 窗口变小后_按实际裁剪位图尺寸映射()
    {
        var region = Region();
        region.X = 200;
        region.Y = 100;
        region.Width = 300;
        region.Height = 200;

        bool ok = LiveShotClickMapper.TryMap(new Point(59.999, 39.999),
            new Size(60, 40), new Size(120, 80), region, out var actual);

        Assert.True(ok);
        Assert.Equal(new Point(319, 179), actual);
    }

    [Fact]
    public void 显示边缘浮点误差_钳制到最后一行一列()
    {
        var region = Region();

        bool ok = LiveShotClickMapper.TryMap(new Point(9.999, 9.999),
            new Size(10, 10), new Size(3, 3), region, out var actual);

        Assert.True(ok);
        Assert.Equal(new Point(12, 22), actual);
    }

    [Fact]
    public void 未勾选可点击_不产生坐标()
    {
        var region = Region();
        region.IsClickable = false;

        bool ok = LiveShotClickMapper.TryMap(new Point(10, 10),
            new Size(20, 20), new Size(20, 20), region, out _);

        Assert.False(ok);
    }

    [Theory]
    [InlineData(-1, 10)]
    [InlineData(10, -1)]
    [InlineData(20, 10)]
    [InlineData(10, 20)]
    public void 显示点越界_不产生坐标(double x, double y)
    {
        bool ok = LiveShotClickMapper.TryMap(new Point(x, y),
            new Size(20, 20), new Size(20, 20), Region(), out _);

        Assert.False(ok);
    }

    [Fact]
    public void 旧配置缺少点击字段_反序列化后保持不可点击()
    {
        var region = JsonConvert.DeserializeObject<LiveShotRegion>(
            "{\"Hwnd\":123,\"X\":10,\"Y\":20,\"Width\":100,\"Height\":80}");

        Assert.NotNull(region);
        Assert.False(region!.IsClickable);
        Assert.Equal("", region.OriginDeviceId);
        Assert.Equal(0, region.TargetProcessId);
        Assert.Equal(0, region.TargetProcessStartTimeTicks);
        Assert.Equal("", region.TargetWindowClass);
    }

    [Fact]
    public void 点击与目标身份字段_序列化往返不丢失()
    {
        var region = Region();
        region.OriginDeviceId = "device-a";
        region.TargetProcessId = 42;
        region.TargetProcessStartTimeTicks = 123456789;
        region.TargetWindowClass = "TargetWindowClass";

        var round = JsonConvert.DeserializeObject<LiveShotRegion>(JsonConvert.SerializeObject(region));

        Assert.NotNull(round);
        Assert.True(round!.IsClickable);
        Assert.Equal("device-a", round.OriginDeviceId);
        Assert.Equal(42, round.TargetProcessId);
        Assert.Equal(123456789, round.TargetProcessStartTimeTicks);
        Assert.Equal("TargetWindowClass", round.TargetWindowClass);
    }

    [Fact]
    public void 目标身份_设备进程实例或窗口类任一变化均拒绝()
    {
        var region = Region();
        region.OriginDeviceId = "device-a";
        region.TargetProcessId = 42;
        region.TargetProcessStartTimeTicks = 123456789;
        region.TargetWindowClass = "TargetWindowClass";
        var identity = new LiveShotTargetIdentity("device-a", 42, 123456789, "TargetWindowClass");

        Assert.True(identity.Matches(region));
        Assert.False(new LiveShotTargetIdentity("device-b", 42, 123456789, "TargetWindowClass").Matches(region));
        Assert.False(new LiveShotTargetIdentity("device-a", 43, 123456789, "TargetWindowClass").Matches(region));
        Assert.False(new LiveShotTargetIdentity("device-a", 42, 123456788, "TargetWindowClass").Matches(region));
        Assert.False(new LiveShotTargetIdentity("device-a", 42, 123456789, "OtherWindowClass").Matches(region));
    }

    [Fact]
    public void 缺少目标身份的旧区域_即使勾选也不匹配()
    {
        var region = Region();
        var identity = new LiveShotTargetIdentity("device-a", 42, 123456789, "TargetWindowClass");

        Assert.False(identity.Matches(region));
    }

    [Fact]
    public void 新增区域确认页_可点击勾选写回模型()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                var region = Region();
                region.IsClickable = false;
                var dialog = new LiveShotConfirmDialog("target", null, new List<LiveShotRegion> { region });
                dialog.Measure(new Size(440, 520));
                dialog.Arrange(new Rect(0, 0, 440, 520));
                dialog.UpdateLayout();

                var checks = Descendants<CheckBox>((DependencyObject)dialog.Content).ToList();
                Assert.Equal(2, checks.Count);
                var clickable = checks[1];
                Assert.Equal(Framework.Lang.T("liveShot.clickable"), clickable.Content);
                Assert.False(clickable.IsChecked);
                clickable.IsChecked = true;
                Assert.True(region.IsClickable);
                clickable.IsChecked = false;
                Assert.False(region.IsClickable);
                dialog.Close();
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(10)), "WPF 确认对话框测试线程超时");
        if (failure != null) throw failure;
    }

    [Fact]
    public void 实际窗口句柄_收到按客户区坐标打包的完整按下抬起()
    {
        Exception? failure = null;
        bool sent = false;
        var messages = new List<(uint Message, IntPtr WParam, IntPtr LParam)>();
        var expected = new POINT();
        var thread = new Thread(() =>
        {
            try
            {
                var window = new Window
                {
                    Width = 240,
                    Height = 160,
                    WindowStyle = WindowStyle.None,
                    ResizeMode = ResizeMode.NoResize,
                    ShowActivated = false
                };
                var hwnd = new WindowInteropHelper(window).EnsureHandle();
                var source = HwndSource.FromHwnd(hwnd)!;
                HwndSourceHook hook = (IntPtr targetHwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled) =>
                {
                    if (message == NativeMethods.WM_LBUTTONDOWN || message == NativeMethods.WM_LBUTTONUP)
                        messages.Add(((uint)message, wParam, lParam));
                    return IntPtr.Zero;
                };
                source.AddHook(hook);

                var identity = LiveShotTargetIdentity.Capture(hwnd);
                Assert.NotNull(identity);
                var region = Region();
                region.Hwnd = hwnd.ToInt64();
                region.OriginDeviceId = identity!.DeviceId;
                region.TargetProcessId = identity.ProcessId;
                region.TargetProcessStartTimeTicks = identity.ProcessStartTimeTicks;
                region.TargetWindowClass = identity.WindowClass;
                Assert.True(NativeMethods.GetWindowRect(hwnd, out RECT windowRect));
                var screenPoint = new POINT { X = windowRect.Left + 50, Y = windowRect.Top + 60 };
                Assert.True(NativeMethods.ScreenToClient(hwnd, ref screenPoint));
                expected = screenPoint;

                sent = LiveShotClickForwarder.TryForward(region, new Point(50, 60));
                source.RemoveHook(hook);
                window.Close();
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(10)), "WPF 点击转发测试线程超时");
        if (failure != null) throw failure;

        Assert.True(sent);
        Assert.Equal(new[]
        {
            (NativeMethods.WM_LBUTTONDOWN, (IntPtr)NativeMethods.MK_LBUTTON),
            (NativeMethods.WM_LBUTTONUP, IntPtr.Zero)
        }, messages.Select(m => (m.Message, m.WParam)));
        Assert.NotEmpty(messages);
        var lParam = messages[0].LParam;
        Assert.Equal(lParam, messages[1].LParam);
        Assert.Equal(expected.X, (short)(lParam.ToInt64() & 0xFFFF));
        Assert.Equal(expected.Y, (short)((lParam.ToInt64() >> 16) & 0xFFFF));
    }

    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        foreach (var item in LogicalTreeHelper.GetChildren(root))
        {
            if (item is not DependencyObject child) continue;
            if (child is T match) yield return match;
            foreach (var descendant in Descendants<T>(child))
                yield return descendant;
        }
    }

    [Fact]
    public void 空句柄_目标校验与转发均拒绝()
    {
        var region = Region();

        Assert.False(LiveShotClickForwarder.IsTargetAlive(region));
        Assert.False(LiveShotClickForwarder.TryForward(region, new Point(10, 20)));
    }
}
