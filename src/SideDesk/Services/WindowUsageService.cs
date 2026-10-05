using System;
using SideDesk.Windows;

namespace SideDesk.Services
{
    /// <summary>
    /// 窗口使用时长采集服务：按需启动 WindowLogger，后台每 5 秒轮询前台窗口并写入日志，
    /// 供 WindowUsageStats / WindowUsagePanel 统计与展示。仅在“使用时长分析”开启时运行。
    /// </summary>
    public sealed class WindowUsageService
    {
        private readonly object _lock = new();
        private WindowLogger? _logger;

        /// <summary>由组合根构造（<see cref="Composition.AppBootstrap"/>）。</summary>
        internal WindowUsageService() { }

        /// <summary>采集器是否正在运行</summary>
        public bool IsRunning { get; private set; }

        /// <summary>启动采集（幂等）</summary>
        public void Start()
        {
            lock (_lock)
            {
                if (IsRunning) return;
                _logger = new WindowLogger();
                _logger.Start();
                IsRunning = true;
            }
            // 联动小时粒度落库：补齐历史 + 定期重算今天
            // 服务间取用也走容器（解析在方法体内，惰性；ADR-0025）
            Composition.AppContainer.Resolve<ScreenTimeHourlyService>().Start();
        }

        /// <summary>停止采集并释放资源（幂等）</summary>
        public void Stop()
        {
            lock (_lock)
            {
                if (!IsRunning) return;
                try { _logger?.Dispose(); } catch { }
                _logger = null;
                IsRunning = false;
            }
            Composition.AppContainer.Resolve<ScreenTimeHourlyService>().Stop();
        }

        /// <summary>根据开关状态启动/停止采集</summary>
        public void ApplyEnabled(bool enabled)
        {
            if (enabled) Start();
            else Stop();
        }
    }
}
