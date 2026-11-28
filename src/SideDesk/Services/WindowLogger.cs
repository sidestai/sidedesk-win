using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Automation;

namespace SideDesk.Services;

public class WindowLogger : IDisposable
{
    /// <summary>UIA 取网址的单次超时（Edge 全树遍历可能数秒，超时即弃本轮）</summary>
    private const int UiaTimeoutMs = 1500;

    /// <summary>网址采样间隔：廉价特征（类名|标题|进程|路径）未变化时至多按此间隔取一次网址</summary>
    private static readonly TimeSpan UrlSampleInterval = TimeSpan.FromSeconds(30);

    /// <summary>同一进程连续 UIA 故障达到此次数后进入退避期</summary>
    private const int FaultThreshold = 3;

    /// <summary>退避期时长：期间该进程的浏览器窗口跳过 UIA 取网址</summary>
    private static readonly TimeSpan UiaBackoffDuration = TimeSpan.FromSeconds(60);

    // 未启动/已释放时为 null（Start 创建、Dispose 释放）
    private Timer? _timer;
    private readonly string _logFolder;
    // 由构造函数中的 UpdateLogFilePath() 赋值为当日日志路径
    private string _currentLogFile = string.Empty;
    private DateTime _currentDate;
    private readonly object _lock = new object();
    private bool _isRunning = false;
    // 上一条记录的窗口特征；尚无记录时为 null
    private string? _lastWindowKey;
    // 跳过叠跑：Timer 回调可能重入（上轮 UIA 卡顿超过周期），并发进 UIA/写文件会放大提供程序竞态
    private int _busy;
    // 上次廉价特征与网址采样时间（仅 TickOnce 串行访问）
    private string _lastCheapKey = string.Empty;
    private string _lastUrl = string.Empty;
    private DateTime _lastUrlFetch = DateTime.MinValue;
    // 进程连续 UIA 故障计数与退避截止时间（仅 TickOnce 串行访问）
    private readonly Dictionary<string, int> _uiaFaultCounts = new();
    private readonly Dictionary<string, DateTime> _uiaBackoffUntil = new();

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Auto)]
    private static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Auto)]
    private static extern int GetClassName(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    public WindowLogger()
    {
        string appData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        _logFolder = Path.Combine(appData, "SideDesk", "Logs");
        if (!Directory.Exists(_logFolder))
            Directory.CreateDirectory(_logFolder);

        UpdateLogFilePath();
    }

    private void UpdateLogFilePath()
    {
        DateTime now = DateTime.Now;
        if (_currentDate.Date != now.Date || string.IsNullOrEmpty(_currentLogFile))
        {
            _currentDate = now.Date;
            _currentLogFile = Path.Combine(_logFolder, $"windowlog_{_currentDate:yyyyMMdd}.txt");
        }
    }

    public void Start()
    {
        if (_isRunning)
            return;

        _isRunning = true;
        TickOnce();
        _timer = new Timer(OnTimerTick, null, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(5));
    }

    public void Stop()
    {
        if (!_isRunning)
            return;

        _isRunning = false;
        _timer?.Change(Timeout.Infinite, Timeout.Infinite);
    }

    private void OnTimerTick(object? state) => TickOnce();

    private void TickOnce()
    {
        if (Interlocked.Exchange(ref _busy, 1) == 1) return;
        try
        {
            LogCurrentWindow();
        }
        catch (Exception ex)
        {
            Framework.RuntimeLog.Debug($"[WindowLogger] 记录异常：{ex.GetType().Name}: {ex.Message}");
        }
        finally
        {
            Interlocked.Exchange(ref _busy, 0);
        }
    }

    private void LogCurrentWindow()
    {
        IntPtr hwnd = GetForegroundWindow();
        if (hwnd == IntPtr.Zero)
            return;

        var sbTitle = new StringBuilder(512);
        var sbClass = new StringBuilder(256);
        GetWindowText(hwnd, sbTitle, sbTitle.Capacity);
        GetClassName(hwnd, sbClass, sbClass.Capacity);

        uint processId = 0;
        GetWindowThreadProcessId(hwnd, out processId);

        string processName = "Unknown";
        string exePath = "Unknown";
        try
        {
            var process = Process.GetProcessById((int)processId);
            processName = process.ProcessName;
            try
            {
                exePath = process.MainModule?.FileName ?? processName;
            }
            catch
            {
                exePath = processName;
            }
        }
        catch
        {
            // Process may have exited
        }

        string title = sbTitle.ToString().Replace("\t", " ").Replace("\n", " ").Replace("\r", " ");
        string className = sbClass.ToString();

        // 微信聊天对象识别功能已废弃（WeChatRegionRecognizer / ScreenCaptureLogger 已整体禁用），此处不做特殊处理

        // 取浏览器网址：采样节流——Edge 的 UIA 全树遍历可能数秒，每 5s 无条件取一次会饿死
        // UiaWorker 队列并拖垮焦点监测；廉价特征变化时立即取，否则至多每 UrlSampleInterval 取一次
        string url = "";
        if (IsBrowserProcess(processName))
        {
            string cheapKey = $"{className}|{title}|{processName}|{exePath}";
            if (NeedUrlSample(processName, cheapKey))
            {
                _lastUrlFetch = DateTime.Now;
                _lastUrl = TryGetBrowserUrl(hwnd, processName) ?? "";
            }
            url = _lastUrl;
        }

        // Only log if window info changed
        string windowKey = $"{className}|{title}|{processName}|{exePath}|{url}";
        if (windowKey == _lastWindowKey)
            return;

        _lastWindowKey = windowKey;
        string timestamp = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");

        lock (_lock)
        {
            UpdateLogFilePath();
            string logLine = $"{timestamp}\t{className}\t{title}\t{processName}\t{exePath}\t{url}";
            File.AppendAllText(_currentLogFile, logLine + Environment.NewLine);
        }
    }

    private bool IsBrowserProcess(string processName)
    {
        if (string.IsNullOrEmpty(processName))
            return false;
        string p = processName.ToLowerInvariant();
        return p == "chrome" || p == "msedge" || p == "firefox" || p == "opera" || p == "brave" || p == "vivaldi" || p == "waterfox";
    }

    /// <summary>判定本轮是否采样网址：退避期内直接跳过；廉价特征变化立即取，否则按采样间隔取</summary>
    private bool NeedUrlSample(string processName, string cheapKey)
    {
        if (_uiaBackoffUntil.TryGetValue(processName, out DateTime until))
        {
            if (DateTime.Now < until) return false;
            _uiaBackoffUntil.Remove(processName);
            _uiaFaultCounts.Remove(processName);
        }
        bool keyChanged = cheapKey != _lastCheapKey;
        _lastCheapKey = cheapKey;
        return keyChanged || DateTime.Now - _lastUrlFetch >= UrlSampleInterval;
    }

    /// <summary>经 UiaWorker 工作线程取网址（带超时与故障退避）；取不到返回 null</summary>
    private string? TryGetBrowserUrl(IntPtr hwnd, string processName)
    {
        var outcome = UiaWorker.Run(() => ReadUrlFromUia(hwnd, processName), UiaTimeoutMs, out object? raw);
        if (outcome != UiaWorker.Outcome.Ok)
        {
            int count = _uiaFaultCounts.GetValueOrDefault(processName) + 1;
            _uiaFaultCounts[processName] = count;
            if (count >= FaultThreshold)
                _uiaBackoffUntil[processName] = DateTime.Now + UiaBackoffDuration;
            Framework.RuntimeLog.Debug($"[WindowLogger] UIA 取网址 {outcome}：process={processName}, consecutive={count}");
            return null;
        }
        return raw as string;
    }

    internal static string? TryReadBrowserUrlOnce(IntPtr hwnd, string processName)
    {
        var outcome = UiaWorker.Run(() => ReadUrlFromUia(hwnd, processName), 1000, out object? raw);
        return outcome == UiaWorker.Outcome.Ok ? raw as string : null;
    }

    /// <summary>尝试从浏览器地址栏（UI Automation）取当前网址；取不到返回 null（UiaWorker 线程执行）。</summary>
    /// <remarks>
    /// 按浏览器家族分派到各自的地址栏探测（各家的 AutomationId / Name 都不一样，混在一个方法里
    /// 就是 30 个决策点的意大利面）。本方法只留「取根元素 → 选家族 → 兜异常」三步。
    /// </remarks>
    private static string? ReadUrlFromUia(IntPtr hwnd, string processName)
    {
        try
        {
            var element = AutomationElement.FromHandle(hwnd);
            if (element == null)
                return null;
            return ReadUrlByFamily(element, processName.ToLowerInvariant());
        }
        catch (Exception ex)
        {
            Framework.RuntimeLog.Debug($"[WindowLogger] UIA 异常：{ex.GetType().Name}: {ex.Message}");
        }
        return null;
    }

    /// <summary>按进程名选浏览器家族；不认识返回 null（宁可不取网址，也不猜地址栏）。</summary>
    private static string? ReadUrlByFamily(AutomationElement element, string processName)
    {
        switch (processName)
        {
            case "chrome":
            case "msedge":
            case "brave":
            case "vivaldi":
                return ReadChromiumAddressBar(element);
            case "firefox":
            case "waterfox":
                return ReadFirefoxAddressBar(element);
            case "opera":
                return ReadAddressBarByCondition(element,
                    new PropertyCondition(AutomationElement.NameProperty, "Address field"));
            default:
                return null;
        }
    }

    /// <summary>Chromium 系（Chrome / Edge / Brave / Vivaldi）：先认地址栏，再退到 ControlType.Edit 模糊匹配。</summary>
    private static string? ReadChromiumAddressBar(AutomationElement element)
    {
        var cond = new OrCondition(
            new PropertyCondition(AutomationElement.NameProperty, "Address and search bar"),
            new PropertyCondition(AutomationElement.NameProperty, Framework.Lang.T("window.addressAndSearchBar")),
            new PropertyCondition(AutomationElement.AutomationIdProperty, "addressEditBox")
        );
        var direct = ReadAddressBarByCondition(element, cond);
        return direct ?? ReadChromiumAddressBarFallback(element);
    }

    /// <summary>
    /// Chromium 兜底：地址栏认不出来时遍历 Edit 控件，按名称含 address/search/url/地址/搜索 认，
    /// 且只接受 http/file 开头的值（避免把搜索建议、输入法候选当成网址）。
    /// </summary>
    private static string? ReadChromiumAddressBarFallback(AutomationElement element)
    {
        var editCond = new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Edit);
        var edits = element.FindAll(TreeScope.Descendants, editCond);
        for (int i = 0; i < edits.Count; i++)
        {
            string val = ReadAddressCandidate(edits[i]);
            if (val != null) return val;
        }
        return null;
    }

    /// <summary>单个 Edit 控件够不够格当地址栏：名字像地址栏且值是 http/file 开头才收，否则 null。</summary>
    private static string? ReadAddressCandidate(AutomationElement edit)
    {
        string name = edit.Current.Name ?? "";
        string nameLower = name.ToLowerInvariant();
        bool looksLikeAddressBar = nameLower.Contains("address") || nameLower.Contains("search") || nameLower.Contains("url")
            || name.Contains("地址") || name.Contains("搜索");
        if (!looksLikeAddressBar || !edit.TryGetCurrentPattern(ValuePattern.Pattern, out object p))
            return null;
        string val = ((ValuePattern)p).Current.Value;
        return !string.IsNullOrEmpty(val) && (val.StartsWith("http") || val.StartsWith("file")) ? val : null;
    }

    /// <summary>Firefox / Waterfox：地址栏 ID 稳定，认不出时退到 Document 名称（含标题里的 URL）。</summary>
    private static string? ReadFirefoxAddressBar(AutomationElement element)
    {
        var direct = ReadAddressBarByCondition(element, new OrCondition(
            new PropertyCondition(AutomationElement.NameProperty, "Search or enter address"),
            new PropertyCondition(AutomationElement.AutomationIdProperty, "urlbar-input")));
        if (direct != null) return direct;

        var doc = element.FindFirst(TreeScope.Descendants,
            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Document));
        if (doc == null) return null;
        string val = doc.Current.Name;
        return !string.IsNullOrEmpty(val) && val.StartsWith("http") ? val : null;
    }

    /// <summary>按条件找地址栏并读 ValuePattern；找不到或没有该模式返回 null。</summary>
    private static string? ReadAddressBarByCondition(AutomationElement element, Condition condition)
    {
        var addrBar = element.FindFirst(TreeScope.Descendants, condition);
        if (addrBar == null || !addrBar.TryGetCurrentPattern(ValuePattern.Pattern, out object pattern))
            return null;
        return ((ValuePattern)pattern).Current.Value;
    }

    public void Dispose()
    {
        Stop();
        _timer?.Dispose();
        _timer = null;
    }
}
