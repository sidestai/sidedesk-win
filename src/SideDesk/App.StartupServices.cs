// ============================================================================
// App.StartupServices.cs — 启动期间「与 App 壳强耦合」的单点初始化（自 App.xaml.cs 迁出，#749）
// 迁出原因：ADR-0011 要求把 App.OnStartup 的圈复杂度（60）拆到 ≤ 阈值。
// 划界：**真拆职责**（check-ui-decoupling「拆成 partial 不算拆」）——能收敛到 Services 的启动动作
// 已迁往 StartupServiceBootstrapper.cs；这里仅保留依赖 App 私有成员 / 事件 / 副作用的少数启动步骤。
// 迁移纪律（红线 8）：纯移动不改执行顺序/时机/错误处理语义。
// ============================================================================
using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using SideDesk.Services;

namespace SideDesk;

public partial class App : Application
{
    /// <summary>
    /// 测试模式（--test-mode）：数据目录隔离到 %TEMP%\\SideDesk-test + 跳过 GUI/钩子/自启/更新等副作用（ADR-0004）。
    /// 必须在 Settings.Load / 日志初始化 / 任何服务拿路径之前完成 DirOverride 布置。
    /// --test-dir=&lt;path&gt; 显式指定数据目录（#707 多会话 E2E 各自隔离，TestKit 每会话 GUID 目录）；
    /// 缺省维持固定目录，向后兼容既有测试与手工验证。返回是否启用窗口级 E2E（--test-with-bars）。
    /// </summary>
    private bool ApplyTestMode(StartupEventArgs e)
    {
        if (!e.Args.Contains("--test-mode", StringComparer.OrdinalIgnoreCase))
            return false;

        Framework.RuntimeMode.IsTestMode = true;
        bool testWithBars = e.Args.Contains("--test-with-bars", StringComparer.OrdinalIgnoreCase); // 窗口级 E2E：恢复 AppBar 注册/Z 序（fixes #35），其余守卫保持
        string testDir = ParseTestDirArg(e.Args) ?? Path.Combine(Path.GetTempPath(), "SideDesk-test");
        try { if (Directory.Exists(testDir)) Directory.Delete(testDir, true); } catch { } // 静默: 清理旧测试目录失败不影响启动（E2E 数据是一次性临时目录）
        Services.LocalDbService.DirOverride = testDir;
        Settings.DirOverride = testDir;
        SideDesk.Services.ProgramCategoryManager.DirOverride = testDir; // 全限定：避免与 Application.Windows 属性撞名
        Framework.RuntimeLog.DirOverride = Path.Combine(testDir, "Logs");
        Framework.RuntimeConfig.DirOverride = testDir; // 同上：否则模板会写进测试所运行的真实 bin 目录（副作用泄漏）
        return testWithBars;
    }

    /// <summary>旧日志迁移到统一 Logs 目录 + 清空上次调试日志 + 窗口时长日志保留 7 天 + 网络日志开关（均为 test-mode 跳过）</summary>
    private void InitLoggingCleanup()
    {
        // 旧日志文件迁移到统一的 Logs 目录（需在各类日志器写入前执行；test-mode 跳过——不做破坏性文件操作）
        if (!Framework.RuntimeMode.IsTestMode)
            MigrateLogsToLogsFolder();

        // 每次启动清空上一次运行留下的调试日志（日志已改为固定名、不再按天分文件）
        // 例外：windowlog_*.txt 是「使用时长/屏幕时长」功能的历史数据，保留不清
        if (!Framework.RuntimeMode.IsTestMode)
            ClearDebugLogsOnStartup();

        // 窗口使用时长原始日志 windowlog_*.txt 仅保留最近 7 天，清理更早的（数据已聚合入库，与开关状态无关）
        if (!Framework.RuntimeMode.IsTestMode)
            Services.ScreenTimeHourlyService.PruneOldWindowLogs();

        // 网络请求日志开关（默认开启；日志写入 %LocalAppData%\\SideDesk\\Logs\\http.log）；开发模式强制开启
        Services.HttpLog.Enabled = Framework.RuntimeMode.IsDev || AppSettings.HttpLogEnabled;
    }

    /// <summary>应用主题 + 环境适应层 + 自定义主题恢复 + 高对比度接管（迁移自 OnStartup，顺序/时机不变）</summary>
    private void InitThemeEnvironment()
    {
        // 应用主题
        ApplyTheme(AppSettings.ThemeMode);

        // —— 环境适应层（issue #48）：系统偏好 + 文本缩放 + 尺寸档位 + 高对比度 ——
        Framework.SystemPreferences.Init();
        Framework.SystemPreferences.Changed += OnSystemPreferencesChanged;
        Framework.Motion.ApplyToResources();

        // 恢复用户上次选择的 JSON 自定义主题（若配置了且文件有效）
        if (!string.IsNullOrWhiteSpace(Framework.AppSettings.Instance.CurrentTheme))
        {
            Services.ThemeManager.RestoreFromName(Framework.AppSettings.Instance.CurrentTheme);
        }

        Services.ThemeManager.UpdateTierFromSettings();
        Services.ThemeManager.ApplyFontScale();
        if (Framework.SystemPreferences.HighContrast)
            Services.ThemeManager.ApplyHighContrast(); // 高对比度接管在主题之后（优先级最高）
    }

    /// <summary>渲染管线回退 + 开机自启同步 + 后台预计算设备 ID（均为 test-mode 跳过）</summary>
    private void ApplyRenderAndAutostart(string[] args)
    {
        // 渲染管线回退：必须在任何窗口创建前设置（支持 --software-rendering 启动参数、设置项、虚拟/远程主显示自动检测）
        if (!Framework.RuntimeMode.IsTestMode)
            ApplyRenderingModeFallback(args);

        // 开机自启：按设置同步注册表 Run 项（每次启动同步，可自动修正 exe 路径变化；test-mode 跳过——不动真实注册表）
        if (!Framework.RuntimeMode.IsTestMode)
            Services.AutoStartService.Apply(Framework.AppSettings.Instance.RunAtStartup);

        // 后台预计算设备唯一 ID（CPU ID + MAC 指纹）：WMI 查询较慢，放线程池避免阻塞启动（test-mode 跳过）
        if (!Framework.RuntimeMode.IsTestMode)
            _ = Task.Run(() => { var _ = Services.DeviceIdService.DeviceId; });
    }
}
