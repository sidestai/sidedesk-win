# 可观察性

## 日志通道总览

| 通道 | 文件 | 级别/滚动 | 用途 |
|---|---|---|---|
| **RuntimeLog**（主力） | `%LocalAppData%\SideDesk\Logs\app.log` | Debug~Error；8MB→app.old.log | 应用全链路运行日志，Release 可用 |
| Crash | `...\Logs\crash.log` | 滚动保留 5 份，启动清理豁免 | 三兜底处理器（AppDomain/Dispatcher/TaskScheduler）的崩溃证据 |
| HttpLog | `...\Logs\http.log` | 8MB 滚动；Authorization 脱敏；**8 位关联 ID** 配对 `-->`/`<--` | 后端请求/响应全量 |
| 专项文件 | window/rendering/keyboard/lang-missing.log | 固定名，启动清空 | 各子系统独立诊断 |

## RuntimeLog 用法

```csharp
Framework.RuntimeLog.Info("update", "new version found: 1.0.9");   // 双参：category + message
Framework.RuntimeLog.Warn("CloudSync", $"retry: {ex.Message}");
Framework.RuntimeLog.Error("startup", ex);                        // 异常重载带堆栈
Framework.RuntimeLog.Debug($"[LegacyTag] ...");                   // 单参（迁移兼容形态）
```

- **级别语义**：Debug=仅调试器可见（默认不落盘）；Info=关键里程碑；Warn=可恢复异常/重试；Error=功能失败
- **category 命名**：短小写单词（update/ws/PluginLoader/CloudSync/LocalDb/startup）；迁移自旧 `[Tag]` 前缀的可用单参形态保留原文
- **级别门槛**：`Settings.LogLevel`（默认 Info），环境变量 `SIDESK_LOG_LEVEL` 优先
- **红线**：新代码禁止裸 `Debug.WriteLine` 作唯一日志（Release 编译剔除 = 线上静默）

## 开发/生产双模式（Framework/RuntimeMode）

判定（短路顺序，进程内一次）：`SIDESK_DEV=1` 环境变量 → `Debugger.IsAttached` → exe 在 `...\bin\...` 构建输出目录 → Prod。

| 行为 | Dev | Prod |
|---|---|---|
| RuntimeLog 级别 | 强制 Debug（全量落盘） | Settings.LogLevel（默认 Info） |
| HttpLog | 强制开启 | 跟随设置 |
| Velopack 更新检查 | 跳过（防调试中被重启） | 正常 |

- 显式 `SIDESK_LOG_LEVEL` 仍优先于 Dev 的 Debug 强制
- 与 `_updateManager.IsInstalled` 独立：便携版是 Prod 但不可更新，IsInstalled 仍是更新能力的权威判定
- 日志首行带 `mode=dev|prod`

## 埋点

- 启动耗时：`app.log` 首行 `boot done in {N}ms (first bar shown)`
- 插件加载：`[PluginLoader] loaded N plugins in Xms` + 每插件耗时

## 测试观测通道（TestKit）

E2E 与进程内测试对日志的三件消费基建（`tests/SideDesk.TestKit`，不改动 RuntimeLog 本体）：

| 件 | 能力 | 用法要点 |
|---|---|---|
| **LogTail** | 日志增量通道：锚点 `Mark()` / 增量 `Since(mark)` / 等待 `WaitForLine` / `WaitForEntry(category, contains)` | 等日志里程碑代替裸 sleep；跨进程读**会话专属目录**下 `Logs\app.log`（#707 起每会话一个 GUID 目录，权威路径是 `ProcessHost.LogsDir`），`FileShare.ReadWrite` 打开，未写完的半行自动丢弃 |
| **E2e** | E2E 场景入口：`E2e.Run(用例名, async s => { … })` 一行起进程→跑体→失败自动取证→清理 | 「一个用例一个进程」的标准形态；需要跨用例共用进程/等自退出的场景直接用 E2eSession |
| **E2eSession** | 真进程统一会话：ProcessHost + LogTail + 取证 三合一，`await using` 自动清理 | `await using var s = await E2eSession.StartAsync(nameof(用例));`；`s.Logs` / `s.Http` / `s.WsPort` / `s.WaitForExitAsync()` / `s.Capture()` |
| **FailureCapture** | 失败取证落盘：app.log 尾 300 行 + crash.log 全文 + WindowProbe 窗口 Z 序快照 | 落 `%TEMP%\sidedesk-testkit\artifacts-<用例名>-<时间戳>\`（**不放会话数据目录内**：ProcessHost.Dispose 即回收该目录，取证活不过用例结束）；单步采集失败不盖掉用例本体异常 |

标准失败取证模式（用 `E2e.Run` 时已内置，不必手写）：

```csharp
await using var s = await E2eSession.StartAsync(nameof(我的用例));
try { /* 驱动与断言 */ }
catch (Exception ex) { s.Capture(ex.Message); throw; }
```

验收用例：`tests/SideDesk.Tests/LogTailTests.cs`（文件层）+ `tests/SideDesk.IntegrationTests/E2eInfraTests.cs`（真进程链）。

### 阶梯③（真 Windows）远程触发与取证出口

`tools/e2e-service/`（#739）把集成档封装成环回 HTTP 服务，部署在 docker Windows 节点上——
这是 `RequiresWindows` 用例在 Wine 之外唯一的执行点，也是它们的取证出口：

| 端点 | 取证内容 |
|---|---|
| `POST /run` | 同步等到终态，返回计数（total/passed/failed/skipped）+ 失败用例名与消息 + TRX/日志路径 |
| `GET /jobs/{id}` | 单个作业快照（状态、退出码、耗时、失败明细） |
| `GET /jobs` | 全部作业，看队列 |

作业产物落 guest 的 `--work-dir`（默认 `C:\e2e-artifacts\<id>\`）：`results.trx`（主判据，
语言无关）、`stdout.log`/`stderr.log`（原始输出）。被测套件自身的失败取证（app.log 尾部 +
crash.log + 窗口 Z 序快照）仍由 TestKit 的 `FailureCapture` 落各会话目录。

## 用例级取证：已被实测排除的路径（别再走一遍）

#660 要求「崩在用例中途时点到具体用例」。2026-10-16 逐条实测，**三条便宜路径全部不通**：

| 路径 | 实测结果 | 结论 |
|---|---|---|
| `xunit.runner.json` 的 `diagnosticMessages: true` | 吐 **0 行**到测试输出 | vstest 的 console logger 不转发 xunit 的诊断消息，无效 |
| `--logger "console;verbosity=detailed"` | 有逐用例行 | **但汇总行格式被换掉**（`测试总数/通过数/总时间` 取代 `已通过! - 失败: …，总计: …`），会连带打断 `assess-test-run.ps1` 的判据与 verify.yml 的 `min_total` 护栏 |
| 从正常 verbosity 的日志里读 | 只打印**失败**用例行 | 「崩之前最后完成的是哪条」读不出来 |

**顺带修掉一处静默失效**：`tests/SideDesk.IntegrationTests/xunit.runner.json` 长期存在但
**从未进过输出目录**（csproj 没写 `CopyToOutputDirectory`，默认 glob 不带它；xunit.runner.visualstudio
只在测试程序集旁找）。里面的 `parallelizeTestCollections: false` 是死重——真正关并行的是
`IntegrationAssemblyInfo.cs` 的 `CollectionBehavior` 特性，改配置也不会有任何反应。
已加显式复制 + `XunitRunnerConfigTests` 自守卫（摘掉复制声明即红，附修法）。

**剩下的路**：自定义 xunit `TestFramework`（需串起
`TestFramework→Executor→TestAssemblyRunner→TestCollectionRunner→TestClassRunner→TestMethodRunner→TestRunner→TestInvoker`
的覆写链，约 150 行），或给每个测试类挂 `BeforeAfterTestAttribute`（约 120 处改动）。
**性价比存疑**：已知崩溃点在 .NET 线程池的 IO 完成回调（`IPEndPoint.Create(SocketAddress)` 拿到非法长度），
**不在任何用例体内**——per-test 起止大概率只得到「某条 BEGIN 没有 END」，而这一点用
`assess-test-run.ps1` 的 `run-aborted` + 汇总计数已能推断。真正该做的是根治那个崩溃本身。

## UI 线程投递：死调度器会静默吞回调（#740）

`Application.Current` 非 null **不代表**它的 Dispatcher 还能执行回调。`Application` 是进程级对象、
绑定在创建它的线程上；该线程退出后对象仍在，但 `Dispatcher.Thread.IsAlive == false`，此时
`BeginInvoke` **不抛异常却永不执行**（Windows 11 / .NET 10 实测）。

- **症状**：事件/回调"发了但没人收到"，日志里调用点正常返回、订阅方永不触发；极难归因。
- **判据**：投递前查 `Dispatcher.Thread.IsAlive`，**不要**用 `HasShutdownStarted`——线程
  `Join`/自然退出后它仍是 false，挡不住这个形态。
- **唯一入口**：`Framework/UiDispatch`（#340）已内置该兜底（不活则退化为同步执行）。
  **新代码不要直写** `Application.Current.Dispatcher.BeginInvoke`——那会绕过兜底；
  `GlobalHotkeyService.FireOnUI` 曾因自持一份投递实现而落进这个坑（#740）。
- **为什么测试里高发**：集成程序集里十余个兄弟测试类各自 `new SideDesk.App()` 于一次性 STA 线程，
  `Application.Current` 的线程归属**取决于调度顺序**——单跑绿、混跑红。回归守门：
  `tests/SideDesk.Tests/UiDispatchTests.cs`。

## 失败取证回传 CI（观测性闭环）

取证本身已有（`TestKit.FailureCapture` 落 app.log 尾部 + crash.log + 窗口 Z 序快照；
输入链路探针落三层留痕），但它们**只写在 runner 的临时目录里**——CI 从不回传，
人看着红灯却拿不到任何证据，取证等于白做。这一节补的就是回传。

**采集器**：`tools/tests/collect-e2e-artifacts.ps1`（纯本地文件操作，不联网；`-SelfTest` 伪造布局自检）。

采集面（跨 Wine 前缀 / 跨用户名解析）：

| 来源 | 内容 |
|---|---|
| `<temp>/sidedesk-testkit/artifacts-*/` | FailureCapture 的取证包 |
| `<temp>/SideDesk-test*/Logs/` | test-mode 应用日志（app.log / crash.log） |
| `<temp>/sidedesk-testkit/run-trace.log` | 用例时间线（若已引入） |

⚠️ **落点在 `<temp>/sidedesk-testkit/` 下面**，不是 `<temp>/` 一层（自检先于接线暴露过这一点）。
⚠️ Wine 下 C# 的 `Path.GetTempPath()` 解析到 `<前缀>/drive_c/users/<用户>/AppData/Local/Temp`，
而采集脚本跑在 **Linux 侧**，故按「前缀 + 用户名」猜，不能直接用 `$env:TEMP`。

**两层输出**：
1. **作业日志里的摘要**——每份日志尾 N 行 + 取证包清单（含失败原因）+ 窗口快照存在性。红了**第一眼可见**，不必先想「证据在哪」。
2. `-OutDir` 下的**完整包**——由 `verify.yml` 的 `actions/upload-artifact` 回传（`retention-days: 7`，`continue-on-error: true`：出口抖动不盖掉原本的失败结论）。

**只在 `if: failure()` 时跑**：取证是给红灯用的，绿灯不必留。集成档放在收尾清扫**之前**——先取证据再动手回收。

自检：`pwsh -NoProfile -File tools/tests/collect-e2e-artifacts.ps1 -SelfTest`

## 已知边界（跟踪于 GitHub Issues，异步操作）

- 60+ 处裸 SendAsync 未走 HttpLog（无日志无关联 ID）
- 存量无痕 catch 以 `tools/catch-baseline.json` 为准（`tools/check-silent-catch.ps1` 棘轮只减不增；新增须补诊断或写 `// 静默: <理由>`，见 conventions 日志节）。此处不写死计数：它正是棘轮要往下压的数。
