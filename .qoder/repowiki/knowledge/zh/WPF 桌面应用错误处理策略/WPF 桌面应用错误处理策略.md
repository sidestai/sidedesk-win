---
kind: error_handling
name: WPF 桌面应用错误处理策略
category: error_handling
scope:
    - '**'
source_files:
    - App.xaml.cs
    - AIChatDialog.cs
    - Controls/NativeModePanel.xaml.cs
    - AddCloudFileDialog.xaml.cs
    - CloudDriveWindow.xaml.cs
---

该 SideDesk WPF 桌面应用采用**分层兜底 + 局部静默失败**的错误处理策略，未定义统一的自定义异常类型或错误码体系，而是依赖 .NET 内置 Exception 与 WPF 全局异常事件进行兜底捕获。

### 1. 全局异常兜底（App.xaml.cs）
- **三个全局钩子**在 OnStartup 中注册：
  - AppDomain.CurrentDomain.UnhandledException：进程级未处理异常，写入崩溃日志文件（crash-{日期}.log），不阻止程序退出。
  - DispatcherUnhandledException：UI 线程未处理异常，记录后通过 MessageBox.Show 弹窗展示堆栈，并设置 Handled = true 阻止崩溃。
  - TaskScheduler.UnobservedTaskException：未观察的异步任务异常，记录后调用 SetObserved() 阻止崩溃。
- 所有全局异常统一通过 LogCrash(source, ex) 方法输出到 LocalApplicationData\SideDesk\crash-{日期}.log，同时 Debug.WriteLine 输出到调试控制台。

### 2. 启动阶段容错（try-catch 静默失败）
OnStartup 中对所有可选服务初始化均包裹 try { ... } catch (Exception ex) { Debug.WriteLine(...) }：
- 虚拟桌面服务、WebSocket 服务端、MCP Server、全局热键、标题锁定规则恢复、云同步等任一失败仅打印日志，不影响主流程继续启动。
- OnExit 中释放资源同样使用 try { ... } catch { } 确保清理过程不会抛出异常导致二次崩溃。

### 3. UI 层错误呈现
- **用户输入校验**：各对话框直接使用 MessageBox.Show(..., "提示", MessageBoxButton.OK, MessageBoxImage.Warning) 提示非法输入（如空选择、无效 URL、未登录等）。
- **网络/IO 操作**：AI 对话等异步操作在 catch (Exception ex) 中将 ex.Message 拼接为"请求失败: ..."显示在 UI 状态栏，而非向上抛出。
- **系统 API 调用**：对 Win32/DWM 等底层调用的失败通常以空 catch { } 忽略，保证 UI 健壮性。

### 4. 业务层异常传播
- 少数关键路径（如 AIChatDialog 的 HTTP 请求）会 throw new Exception($"{StatusCode} {StatusDescription}") 向上传播，由调用方 catch 后转为友好消息。
- 未发现统一的 Result<T>/Either 模式或自定义 Error 类型，错误信息直接以字符串形式传递。

### 5. 日志与诊断
- 无结构化日志框架（如 Serilog/NLog），全部使用 System.Diagnostics.Debug.WriteLine 和 File.AppendAllText 写入本地文本日志。
- 崩溃日志包含时间戳、异常类型、消息、完整堆栈、InnerException 及是否终止标志。

### 开发者约定
- 可选功能初始化必须用 try-catch(Exception) 包裹，失败仅记录日志不中断启动。
- UI 交互错误优先使用 MessageBox.Show 即时反馈，避免向上抛出。
- 异步操作内部 catch 后应更新 UI 状态（如 _statusText.Text = "错误"），并在 finally 中恢复可交互状态。
- 禁止吞掉 catch { } 中的异常信息，至少保留 Debug.WriteLine 以便调试。