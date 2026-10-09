# ADR-0033：实例生命周期契约——渲染恢复自重启握手 + 残留实例优雅回收

- **状态**：已落地（#532）
- **日期**：2026-10-09
- **关联**：ADR-0004（test-mode 跳过该回收路径）、ADR-0011（巨类只减不增，故本块拆出 App partial）

## 1. 背景

dev 上出现「侧栏刚出现又消失、约 5 分钟内进程以退出码 `4294967295 (0xffffffff)` 结束」。该退出码是
`TerminateProcess(-1)` 的值，即 `Process.Kill()` 的产物——不是崩溃码（.NET 未处理异常为 `0xE0434352`，
访问违例为 `0xC0000005`）。全库对 `SideDesk.exe` 自身唯一的 Kill 路径是启动期的
`src/SideDesk/StaleInstanceReclaimer.cs`：每次启动都会回收其他同名进程。

两个各自合理的机制相撞才产生该竞态：

1. **启动期回收无条件立即杀**（`42ca81d`，2026-06-07）：枚举其他 `SideDesk` 进程即 `p.Kill()`，
   不区分「残留的僵尸实例」与「正在退出的活实例」。
2. **渲染恢复先拉新实例、后退出旧实例**（`ce5fb23`，2026-10-03）：`src/SideDesk/App.RenderRecovery.cs`
   在渲染线程死亡（`UCEERR_RENDERTHREADFAILURE` 等 `0x8898xxxx` 段）时 `Process.Start` 新实例，
   随后 `Environment.Exit(0)`。渲染线程已死时 `Environment.Exit` 可能长时间阻塞，于是新实例
   抢先 Kill 掉尚未退出的旧实例——旧实例退出码由 0 变成 `0xffffffff`。
3. **环回保护不收敛**（放大项）：原判据只有「60s 内连打 3 次」。失败间隔一旦超过 60s
   （例如 90s 一次），计数每次归零，保护永不生效，重启链无限延续——这就是「反复出现又消失」。

## 2. 决策

### D1 自重启握手：以 PID 区分「上游」与「残留」

渲染恢复拉起新实例时，命令行带上旧实例 PID：`--render-recovery-pid=<pid>`
（`src/SideDesk/App.RenderRecovery.cs`）。启动期回收据此分流
（`src/SideDesk/StaleInstanceReclaimer.cs`）：

- 命中握手 PID → 等待其自行退出（上限 5s），成功则**保留其退出码 0**；
- 其余实例 → 给 2s 优雅退出宽限，超时才判定为残留并终止。

等待窗口由 `src/SideDesk/StaleInstancePolicy.cs` 的纯函数给出，上限只作为安全阀
（渲染线程已死时旧实例可能永远退不出），而非预期路径。

### D2 环回保护改为双层窗口

`src/SideDesk/RenderRecoveryPolicy.cs` 统一收敛口径：

- **突发窗口**：60s 内重启满 3 次 → 抑制（原逻辑保留）；
- **绝对窗口**：600s 内重启满 6 次 → 抑制，**无论间隔多大**（新增，修复第 1 节第 3 点）。

标记文件格式升级为 `windowStart|windowCount|lastUnix|burstCount`，并兼容旧的两段格式
`lastUnix|count`；内容脏/截断一律视为全新，避免脏标记永久压制恢复。抑制时**不改写标记**——
保留证据，且不让「被抑制期间的静默」反过来让突发窗口提前放行。

### D3 判定逻辑外置为可测纯函数

两个策略类均为根目录 `internal static`（范式同 `AppBarFullscreenPolicy`），由
`InternalsVisibleTo` 暴露给单测，穷举 `tests/SideDesk.Tests/RenderRecoveryPolicyTests.cs`
与 `tests/SideDesk.Tests/StaleInstancePolicyTests.cs`。回收与恢复的「怎么等 / 要不要重启」
因此不再寄居在无法单测的 IO 过程里。

## 3. 理由

- **退出码即证据**：把「谁杀了谁」变成可判读的信号——渲染恢复链中旧实例退出码必须是 0。
  此前「先拉后杀」把这个信号抹平成 `0xffffffff`，反过来干扰了故障定位。
- **保留原意图**：启动期回收要解决的是「上次崩溃留下 AppBar 残留」，而非「抢占正在运行的实例」。
  僵尸实例本就已死，等待立即返回；活实例才需要宽限。语义收窄而非推翻。
- **收敛优先**：环回保护的目标是「确定性地停下来」，任一时间尺度的重启链都必须有界。
  单窗口判据在间隔大于窗口时天然失效，故必须补绝对窗口。

## 4. 后果与验收

- 渲染恢复重启链中旧实例以退出码 0 结束；手工/自启重复拉起不再瞬间杀死运行中的实例。
- 渲染持续失败时，重启链在 600s/6 次内收敛并留下 ERROR 级证据，不死循环。
- 巨类口径：本块自 `src/SideDesk/App.xaml.cs` 拆出后主文件行数下降，但把它做成 `App` 的 partial 仍计入「类聚合行数」棘轮（#382 明示「拆成 partial 不算拆」）——故回收职责落在 `App` 类之外的 `StaleInstanceReclaimer`，这也解释了它为何不是 `App.*.cs` 分片。
