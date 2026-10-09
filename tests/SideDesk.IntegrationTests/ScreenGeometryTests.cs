using System;
using System.Threading;
using System.Windows;
using SideDesk.Services;
using Xunit;

namespace SideDesk.IntegrationTests;

/// <summary>
/// ScreenGeometry 冒烟（#464）：多屏定位统一后口径自洽性。真正的双屏落屏断言需多屏环境
/// （CI 单屏），此处验证回退语义与 DIP/物理两口径的基本不变量。
/// </summary>
[Trait("Category", "Integration")]
public class ScreenGeometryTests
{
    private static void Sta(Action body)
    {
        Exception? error = null;
        var t = new Thread(() =>
        {
            try { body(); }
            catch (Exception e) { error = e; }
        });
        t.SetApartmentState(ApartmentState.STA);
        t.IsBackground = true;
        t.Start();
        Assert.True(t.Join(TimeSpan.FromSeconds(30)), "STA 线程未在 30s 内结束");
        if (error != null) throw new AggregateException(error).Flatten();
    }

    [Fact]
    public void owner为null_DIP口径回退主屏工作区()
    {
        Sta(() =>
        {
            Assert.Equal(SystemParameters.WorkArea, ScreenGeometry.WorkAreaOf(null));
        });
    }

    [Fact]
    public void owner为null_物理口径回退主屏工作区()
    {
        Sta(() =>
        {
            var phys = ScreenGeometry.WorkAreaPhysicalOf(null);
            var primary = System.Windows.Forms.Screen.PrimaryScreen!.WorkingArea;
            Assert.Equal(primary, phys);
        });
    }

    [Fact]
    public void 物理与DIP口径_主屏上量级自洽()
    {
        Sta(() =>
        {
            var phys = ScreenGeometry.WorkAreaPhysicalOf(null);
            var dip = ScreenGeometry.WorkAreaOf(null);
            // 物理像素 ≥ 逻辑像素（DPI ≥ 100%）；100% 缩放下两者相等——粗粒度不变量防口径接反
            Assert.True(phys.Width >= dip.Width - 1, $"物理宽 {phys.Width} 不应小于 DIP 宽 {dip.Width}");
            Assert.True(phys.Height >= dip.Height - 1, $"物理高 {phys.Height} 不应小于 DIP 高 {dip.Height}");
        });
    }

    [Fact]
    public void 光标所在屏_返回非空物理工作区()
    {
        Sta(() =>
        {
            var wa = ScreenGeometry.WorkAreaPhysicalAtCursor();
            Assert.True(wa.Width > 0 && wa.Height > 0, "光标所在屏工作区不应为空");
        });
    }
}
