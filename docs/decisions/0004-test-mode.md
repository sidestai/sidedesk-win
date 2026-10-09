# ADR-0004：--test-mode 启动参数（E2E 进程测试模式）

- 日期：2026-09-20
- 状态：已接受
- 关联：issue #23、ADR-0003（路径注入缝隙）

## 背景

E2E 测试需要启动真实 `SideDesk.exe` 验证进程级行为（启动耗时/日志/插件加载/HTTP 就绪/干净退出），
但 GUI 应用启动即开 AppBar 窗口、装全局键盘钩子、写自启注册表、检查更新——
测试跑在开发机上会产生视觉侵入和真实副作用，无法进 CI。

## 决策

启动参数 `--test-mode`（`RuntimeMode.IsTestMode`），App.OnStartup 顶部解析：

**数据隔离**：五个持久化缝隙（ADR-0003）统一重定向到 `%TEMP%\SideDesk-test`，
进程启动时先清空该目录保证确定性。真实 `%LocalAppData%\SideDesk` 零接触。

**守卫的调用点**（跳过的副作用）：

| 类别 | 调用点 |
|---|---|
| GUI | ApplyLayout（侧栏窗口）、InitNotifyIcon（托盘）、ApplyRenderingModeFallback |
| 系统钩子 | GlobalHotkeyService（键盘）、VirtualDesktopService（COM）、DisplaySettingsChanged |
| 注册表/文件破坏性 | AutoStartService.Apply、StaleInstanceReclaimer.Reclaim（回收残留实例）、MigrateLogs/ClearDebugLogs/PruneOldWindowLogs |
| 外部窗口操作 | TaskbarOverlayManager.RestoreLocksFromRules、TitleLock 自动开启 |
| 网络 | CloudSyncService、ValidateTokenAsync、Velopack 静默更新、McpToolRegistry 同步、PullRemoteAsync、DeviceIdService（WMI） |

**保留的服务**（E2E 验证目标）：Settings.Load、RuntimeLog、Lang.Init、插件加载、
主题应用、WebSocket 19191、HTTP 19195、事件订阅。

**退出机制**：`--test-timeout <秒>`（默认 60）后 `Shutdown()` 干净退出（OnExit 正常执行），
冒烟验证 exit code 0。TestKit ProcessHost 默认传 120 秒兜底。

**日志标志**：`RuntimeMode.Name` 返回 `"test"`，启动首行 `mode=test`、boot 行带 `test-mode` 标记——
E2E 断言点。

## 理由

- **组合根布置缝隙**：DirOverride 写在 App.OnStartup 而非 RuntimeMode 内部——
  Framework 不得依赖 Services/Settings（分层），且测试模式语义（隔离+守卫）本就属于应用编排。
- **固定临时目录而非每进程随机**：E2E 需要预知 app.log 位置来断言；并行实例用不同目录留待需要时再演进。
- **每启动清空**：同目录跨 run 残留会让"零 ERROR"类断言失效，清空换确定性。
- **--test-timeout 而非 HTTP /shutdown**：零新增攻击面/端点语义，进程级兜底最简单；
  HTTP 触发退出待有真实需求再加。

## 修订（2026-09-20，issue #35）

新增子开关 `--test-with-bars`：窗口级 E2E 需要真实 AppBar 注册与 Z 序让位链路——
恢复 ApplyLayout，其余守卫（钩子/托盘/网络/更新）保持。配套 TestKit 基建：
`WindowProbe`（EnumWindows Z 序/topmost 断言 + 失败即取证 Dump）、
`FakeGameWindow`（borderless 全屏 topmost 模拟游戏，CI 无需真实游戏）、
`tools/diag-zorder.ps1`（真实环境取证）。

## 后果

- 正面：集成测试从"侵入式（开窗口+钩子）"变为零视觉侵入；5 个进程生命周期测试全绿可进 CI。
- 负面：守卫点 ~15 处随 OnStartup 演进需同步维护（新增副作用调用点默认会跑——
  新副作用应自觉判断 IsTestMode；E2E 的"零 ERROR+无更新痕迹"断言可兜住大部分遗漏）。
- 不变：无 `--test-mode` 参数时行为与改动前完全一致。
