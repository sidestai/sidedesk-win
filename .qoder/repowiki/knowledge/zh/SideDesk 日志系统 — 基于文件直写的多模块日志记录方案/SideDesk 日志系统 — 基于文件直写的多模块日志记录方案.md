---
kind: logging_system
name: SideDesk 日志系统 — 基于文件直写的多模块日志记录方案
category: logging_system
scope:
    - '**'
source_files:
    - Windows/WindowLogger.cs
    - ScreenCaptureLogger.cs
    - Windows/WindowUsageStats.cs
    - App.xaml.cs
    - AppBarWindow.cs
---

## 1. 系统概述
SideDesk 未引入第三方日志框架（如 Serilog、NLog、Microsoft.Extensions.Logging），而是采用**自实现的轻量级文件直写日志**。所有日志均通过 `System.IO.File.AppendAllText` 直接追加到本地文本文件，按日期分文件存储于 `%LOCALAPPDATA%\SideDesk\*Logs` 目录下。同时大量使用 `System.Diagnostics.Debug.WriteLine` 输出调试信息至 Visual Studio/VS Code 输出窗口。

## 2. 核心组件与职责
- **WindowLogger** (`Windows/WindowLogger.cs`)：每 5 秒轮询前台窗口，记录进程名、类名、标题、EXE 路径及浏览器 URL，去重后写入 `windowlog_yyyyMMdd.txt`。
- **ScreenCaptureLogger** (`ScreenCaptureLogger.cs`)：每 3 秒检测微信前台窗口，截取可见区域到内存 Bitmap 并采样平均颜色，坐标变化时写入 `screenlog_yyyyMMdd.txt`。
- **WindowUsageStats** (`Windows/WindowUsageStats.cs`)：解析当日 `windowlog_*.txt` 计算各应用使用时长、子项聚合（浏览器按域名、微信按标题）。
- **AppBarWindow 异常日志**：在 AppBarWindow.cs 中捕获异常并写入 `window-yyyy-MM-dd.log`。
- **App.xaml.cs 崩溃日志**：全局异常捕获写入 `crash-yyyy-MM-dd-HHmmss.log` 或 `crash-yyyy-MM-dd.log`。

## 3. 日志格式约定
- **窗口日志** (`windowlog_*.txt`)：`时间戳\t类名\t标题\t进程名\tEXE路径\tURL`（Tab 分隔，便于 WindowUsageStats 解析）
- **截图日志** (`screenlog_*.txt`)：`时间戳\tProcess=...\tTitle=[...]\tHwnd=0x...\tRect=(X,Y,W,H)\tCapture=(WxH)\tAvgColor=#RRGGBB`
- **崩溃日志** (`crash-*.log`)：堆栈文本，UTF-8 编码
- **调试输出**：`System.Diagnostics.Debug.WriteLine("[模块] 消息")`，带方括号模块前缀

## 4. 架构与约定
- **无统一 Logger 抽象**：每个功能模块自行实现独立的日志类，通过 `Timer` + `File.AppendAllText` 完成异步落盘。
- **线程安全**：所有文件写入均使用 `lock (_lock)` 保护，避免并发冲突。
- **去重机制**：通过 `_lastWindowKey` / `_lastCoordKey` 缓存上一条记录键值，仅当内容变化时才落盘。
- **按日切分**：日志文件名包含日期后缀，每日自动切换新文件。
- **错误隔离**：单次采集异常被 try-catch 吞掉，保证后台定时器持续运行。
- **资源释放**：实现 `IDisposable`，提供 `Stop()` 方法停止定时器并释放资源。

## 5. 开发者规范
- 新增日志需求应参考 `WindowLogger` 模式：创建独立类、实现 `IDisposable`、使用 `Timer` 轮询、`lock` 保护文件写入、按日分文件。
- 调试信息统一使用 `System.Diagnostics.Debug.WriteLine`，并加上 `[模块名]` 前缀。
- 不要引入第三方日志库，保持轻量直写风格。
- 敏感信息（如 API Key）需脱敏后再输出（参见 AIChatDialog.cs 中对 ApiKey 的截断处理）。