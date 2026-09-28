// ============================================================================
// BrowserConnection.cs — 数据看板的浏览器 CDP 连接（自 DataPollingService.cs 拆出）
// 拆出原因：ADR-0011 要求巨类「只减不增」；且这两个类型（连接状态枚举 + 连接本身）
// 本就独立于轮询服务 —— 原来三个类型挤在一个文件里，注册表也只能指向同一个路径。
// ============================================================================
using System.Diagnostics;
using ChromeProtocol.Runtime.Messaging.WebSockets;
using SideDesk.Models;

namespace SideDesk.Services;

/// <summary>
/// 数据看板连接状态
/// </summary>
public enum ConnectionState
{
    Disconnected,
    Connecting,
    Connected,
    Error
}

/// <summary>
/// 浏览器 CDP 连接（按 browserId+profileId 分组）
/// </summary>
public class BrowserConnection
{
    public string Key { get; set; } = "";                // "{browserId}_{profileId}" 或 "default"
    public DefaultProtocolClient? Client { get; set; }
    public Process? LaunchedProcess { get; set; }        // 自启动的隐藏浏览器进程（null=连接的用户浏览器）
    public int Port { get; set; }
    public ConnectionState State { get; set; } = ConnectionState.Disconnected;
    public bool IsSelfLaunched => LaunchedProcess != null;
}

