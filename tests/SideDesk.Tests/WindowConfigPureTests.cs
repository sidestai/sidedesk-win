using System;
using SideDesk.Models;
using Xunit;

namespace SideDesk.Tests
{
    /// <summary>WindowConfig 计算属性与方法：计时器/倒计时/番茄钟/签到/共享权限（纯函数）</summary>
    public class WindowConfigPureTests
    {
        // ---------- TimerItem.GetElapsed ----------

        [Fact]
        public void Timer_GetElapsed_Running()
        {
            var t = new TimerItem { StartTime = DateTime.Now.AddMinutes(-5), IsRunning = true };
            var elapsed = t.GetElapsed();
            Assert.True(elapsed >= TimeSpan.FromMinutes(4.9) && elapsed <= TimeSpan.FromMinutes(5.1));
        }

        [Fact]
        public void Timer_GetElapsed_NotRunning_ReturnsAccumulated()
        {
            var t = new TimerItem { StartTime = DateTime.Now.AddMinutes(-10), IsRunning = false, ElapsedTime = TimeSpan.FromMinutes(3) };
            Assert.Equal(TimeSpan.FromMinutes(3), t.GetElapsed());
        }

        // ---------- CountdownItem.GetRemaining ----------

        [Fact]
        public void Countdown_GetRemaining_NotExpired()
        {
            var c = new CountdownItem { RemainingSeconds = 3600, IsRunning = true };
            var remaining = c.GetRemaining();
            Assert.True(remaining > TimeSpan.FromMinutes(59) && remaining <= TimeSpan.FromHours(1));
        }

        [Fact]
        public void Countdown_GetRemaining_Expired_ReturnsZero()
        {
            var c = new CountdownItem { RemainingSeconds = 0, IsRunning = false, IsFinished = true };
            Assert.Equal(TimeSpan.Zero, c.GetRemaining());
        }

        // ---------- PomodoroSettings ----------

        [Fact]
        public void Pomodoro_FocusMode25Min()
        {
            var p = new PomodoroSettings { WorkMinutes = 25 };
            Assert.Equal(25 * 60, p.GetModeTotalSeconds());
        }

        // ---------- CheckInItem ----------

        [Fact]
        public void CheckIn_TodayCount_Initial()
        {
            var c = new CheckInItem();
            c.EnsureTodayCount();
            var count = c.TodayCount();
            Assert.True(count >= 0); // 确保不崩溃且返回合理值
        }

        // ---------- PanelItem / WindowConfig 共享权限 ----------

        [Fact]
        public void PanelItem_ReferenceMode_NoEdit_ReadOnly()
        {
            var p = new PanelItem { ShareMode = "reference", AllowEdit = false };
            Assert.True(p.IsShareReadOnly);
        }

        [Fact]
        public void PanelItem_ReferenceMode_AllowEdit_NotReadOnly()
        {
            var p = new PanelItem { ShareMode = "reference", AllowEdit = true };
            Assert.False(p.IsShareReadOnly);
        }

        [Fact]
        public void PanelItem_OwnMode_NotReadOnly()
        {
            var p = new PanelItem { ShareMode = "own", AllowEdit = false };
            Assert.False(p.IsShareReadOnly);
        }

        [Fact]
        public void WindowConfig_ReferenceNoDelete_DeleteBlocked()
        {
            var w = new WindowConfig { ShareMode = "reference", AllowDelete = false };
            Assert.True(w.IsShareDeleteBlocked);
        }

        [Fact]
        public void WindowConfig_ReferenceAllowDelete_NotBlocked()
        {
            var w = new WindowConfig { ShareMode = "reference", AllowDelete = true };
            Assert.False(w.IsShareDeleteBlocked);
        }
    }

    /// <summary>零散纯函数：S3Source.NormalizedPrefix / WebDavSource.BaseUrl / DigitalEmployee.AvatarFallback</summary>
    public class ScatteredPureFunctionTests
    {
        [Theory]
        [InlineData("", "")]           // 空 → 空
        [InlineData("backup", "backup/")]   // 无斜杠 → 加尾斜杠
        [InlineData("backup/", "backup/")]  // 已有尾斜杠 → 不变
        [InlineData("/backup", "backup/")]  // 首斜杠 → 去掉再加尾斜杠
        [InlineData("/backup/", "backup/")] // 首尾都有 → 去首保尾
        public void S3_NormalizedPrefix_StripsLeading_AddsTrailing(string input, string expected)
        {
            var s3 = new S3Source { Prefix = input };
            Assert.Equal(expected, s3.NormalizedPrefix);
        }

        [Fact]
        public void WebDav_BaseUrl_NoSlash_AddsSlash()
        {
            var wd = new WebDavSource { Url = "https://dav.example.com" };
            Assert.Equal("https://dav.example.com/", wd.BaseUrl);
        }

        [Fact]
        public void WebDav_BaseUrl_HasSlash_Kept()
        {
            var wd = new WebDavSource { Url = "https://dav.example.com/" };
            Assert.Equal("https://dav.example.com/", wd.BaseUrl);
        }

        [Fact]
        public void DigitalEmployee_AvatarFallback_NonEmpty()
        {
            var de = new DigitalEmployee { Name = "测试" };
            Assert.False(string.IsNullOrEmpty(de.AvatarFallback));
        }
    }
}
