using System.Collections.Generic;
using SideDesk.Models;

namespace SideDesk.Services;

/// <summary>
/// 首次使用引导（issue #40，多步通知序列形态——零新窗口，复用通知系统）：
/// 欢迎(帮助页) → 停靠玩法 → 添加模块 → 个性化，每步一条富通知。
/// 逐键免打扰：每步 NoticeKey 独立，用户点击/关闭后不再弹（Settings.ShouldShowNotice），
/// 已阅步骤以静默已读条目保留在通知中心。正文全 i18n（onboarding.stepN.*）。
/// 替代原 MainWindow 内嵌的单条欢迎通知（逻辑原样迁入步骤 1）。
/// </summary>
public static class OnboardingService
{
    /// <summary>入队完整引导序列（每窗口创建时调用一次，防重入由调用方 _welcomeNoticeEnqueued 控制）</summary>
    public static void EnqueueAll(App app)
    {
        foreach (var payload in BuildSteps(app))
            Composition.AppContainer.Resolve<NotificationService>().Enqueue(payload);
    }

    private static IEnumerable<NotificationPayload> BuildSteps(App app)
    {
        // 步骤 1：欢迎 + 帮助页（原 MainWindow welcome 块原样迁入；分区域 URL/标题）
#if API_REGION_EN
        const string helpUrl = "https://sidedesktop.com/help";
        const string step1Title = "Hello, I am SideDesktop";
#else
        const string helpUrl = "https://sidedesk.bigjing.com/help";
        const string step1Title = "欢迎使用微屏";
#endif
        yield return Step(app, "welcome_open_webview", step1Title,
            Framework.Lang.T("nativePanel.browseTheWebIn"),
            clickUrl: helpUrl, clickTitle: step1Title);

        // 步骤 2：停靠玩法（纯提示，无点击动作）
        yield return Step(app, "onboarding.step2", Framework.Lang.T("onboarding.step2.title"),
            Framework.Lang.T("onboarding.step2.body"));

        // 步骤 3：添加模块（纯提示）
        yield return Step(app, "onboarding.step3", Framework.Lang.T("onboarding.step3.title"),
            Framework.Lang.T("onboarding.step3.body"));

        // 步骤 4：个性化（点击打开设置）
        yield return Step(app, "onboarding.step4", Framework.Lang.T("onboarding.step4.title"),
            Framework.Lang.T("onboarding.step4.body"),
            clickActionType: "open_settings");
    }

    /// <summary>构造单步：未被免打扰时弹气泡；已点击/已阅时降级为静默已读条目（保留在通知中心，时间用首次确认时间）</summary>
    private static NotificationPayload Step(App app, string noticeKey, string title, string body,
        string? clickUrl = null, string? clickTitle = null, string? clickActionType = null)
    {
        var payload = new NotificationPayload { Title = title, Body = body, NoticeKey = noticeKey };
        if (clickActionType != null || clickUrl != null)
        {
            payload.ClickMain = new NotificationAction
            {
                Type = clickActionType ?? "open_webview",
                Payload = clickUrl != null
                    ? new Dictionary<string, object> { ["url"] = clickUrl, ["title"] = clickTitle ?? title }
                    : new Dictionary<string, object>(),
            };
        }
        if (!app.AppSettings.ShouldShowNotice(noticeKey))
        {
            payload.DisplayMode = NotificationDisplayMode.Silent;
            payload.IsRead = true;
            if (app.AppSettings.DismissedNotices.TryGetValue(noticeKey, out var ackTime))
                payload.Timestamp = ackTime;
        }
        return payload;
    }
}
