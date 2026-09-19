# 问题与技术债登记（issues）

## 管理约定

- **编号**：`<域>-<序号>`，域按问题类别（如 `OBS` 可观察性、`I18N` 多语言、`PLG` 插件、`ARCH` 架构），序号全局递增不复用
- **字段**：优先级（P0 致命 / P1 重要 / P2 改进 / P3 低）｜状态（open / in-progress / done / deferred）
- **规则**：
  1. 审计或开发中发现的可观问题**先登记再动手**，防止口头结论蒸发
  2. 解决后改状态并附 commit 哈希；**不删条目**（历史可溯）
  3. 每条必含：现象（含 `文件:行号`）、影响、验收标准
  4. deferred 必须注明依赖条件（何时解锁）
- **来源**：2026-09-19 可观察性审计（Claude Code 会话）

## 问题清单

| 编号 | 标题 | 优先级 | 状态 |
|---|---|---|---|
| [OBS-1](#obs-1) | 生产环境日志真空（Release 无日志） | P0 | done（4103dae/6ca8b02/3790e21） |
| [OBS-2](#obs-2) | crash.log 重启即清，崩溃证据丢失 | P0 | done（4103dae） |
| [OBS-3](#obs-3) | 空 catch 无痕吞异常（高危路径 15 处） | P1 | done（3790e21） |
| [OBS-4](#obs-4) | 零指标：无启动耗时/插件加载耗时 | P1 | done（4103dae） |
| [OBS-5](#obs-5) | 日志无用户出口（设置页无诊断区） | P2 | deferred |
| [OBS-6](#obs-6) | keyboard.log 无开关（隐私边界） | P3 | deferred |
| [OBS-7](#obs-7) | 60+ 处裸 SendAsync 绕过 HttpLog | P2 | deferred |
| [OBS-8](#obs-8) | TODO 存量 4 处技术债 | P3 | open |

## 详情

### OBS-1 生产环境日志真空

- **现象**：689 处 `Debug.WriteLine`（72 文件）是唯一日志面，`[Conditional("DEBUG")]` 使 Release 编译后全部消失；线上仅剩 crash/http/window/rendering/keyboard 五个专项文件。更新失败（`VelopackUpdateService` 32 处全 Debug.WriteLine）、WS 断连重连（`BackendWebSocketService` 14 处）、插件加载失败（`PluginLoaderService` 12 处）线上静默。
- **影响**：C 端自动更新应用线上不可诊断，用户报障无线索。
- **决策**：建 `Framework/RuntimeLog`（Release 可用、分级、8MB 滚动、双写 Debug.WriteLine），**全量迁移**存量调用点；关键链路（更新/WS/插件）升级 Info/Warn/Error 级别。ADR：`decisions/0002-runtime-log.md`。
- **验收**：`grep Debug.WriteLine` 在 src/ 与 plugins/ 归零（RuntimeLog.cs 自身除外）；Release 构建 + 运行 `app.log` 有关键链路日志。

### OBS-2 crash.log 重启即清

- **现象**：`ClearDebugLogsOnStartup`（`App.xaml.cs:2961` 区域）删除 Logs 下除 `windowlog_*` 外全部文件，**含 crash.log**。
- **影响**：崩溃 → 用户重开 → 证据销毁，最需要留的日志反而最短命。
- **决策**：豁免 `crash*`；滚动保留最近 5 份（crash.log → crash.1.log …）。
- **验收**：写入 crash.log 后重启应用，文件仍在；第 6 次崩溃时最旧的被滚动淘汰。

### OBS-3 空 catch 无痕吞异常（高危 15 处）

- **现象**：全库 337/883 (38%) 空 catch。持久化/同步高危点：`LocalDbService.cs` 5 处（:123 :412 :1265 :1416 :1605）+ `CloudSyncService.cs` 10 处（:523 :590 :1979 :2155 :2663 :2664 :2714 :2809 :2835 :2845）。
- **影响**：数据迁移/同步静默失败，不可排查。
- **决策**：本轮补齐这 15 处（`catch (Exception ex)` + `RuntimeLog.Warn`）；其余 ~322 处存量按文件触碰时渐进补（约定见 conventions.md）。
- **验收**：15 处行号处均有 RuntimeLog 调用；build 通过。

### OBS-4 零指标

- **现象**：全库无 Stopwatch、无 EventSource/Meter（0 命中）。
- **影响**：启动性能退化、插件拖慢启动无从发现。
- **决策**：log 级埋点先行：boot Stopwatch（`Program.Main`→`ApplyLayout` 完成）+ 插件加载总耗时/每插件耗时。OpenTelemetry 不引入（桌面单机收益低）。
- **验收**：app.log 首行含 `boot {N}ms`；`[PluginLoader] loaded N plugins in Xms`。

### OBS-5 日志无用户出口

- **现象**：`HttpLog.FilePath` 注释"供 UI 展示/打开"但全库无引用；设置页 16 个分区无日志/诊断入口；无诊断包导出。
- **影响**：用户报障需手翻 `%LocalAppData%\SideDesk\Logs`。
- **决策**：**deferred（2026-09-19 用户决定本轮不动 UI）**。解锁条件：下一轮 UI 迭代，落点 `pageTools`（`SettingsWindow.xaml:957`，已有诊断类开关先例），含打开日志目录/诊断包导出/日志级别/键盘日志开关。新 partial：`SettingsWindow.Diagnostics.cs`。

### OBS-6 keyboard.log 无开关

- **现象**：`KeyboardHookService.WriteLog`（`KeyboardHookService.cs:252`）无任何设置检查，钩子每次 keydown/keyup 无条件落盘（记 VK 键名，非输入内容；击键节奏仍在本地明文）。
- **影响**：隐私边界缺失；无用户告知。
- **决策**：deferred（依赖 OBS-5 的 UI 开关）。数据链路注意：键计数功能（`_todayKeyCount`→`LocalDbService.SaveKeyCount`）**不可破坏**，开关只 gate WriteLog 落盘、不 gate 计数。

### OBS-7 裸 SendAsync 绕过 HttpLog

- **现象**：34 处走 `HttpLog.SendAsync`（有日志/脱敏/关联 ID），但 TeamService ×15、FriendService ×14、WebDavStorage ×6 等 **60+ 处**裸 `_http.SendAsync`。
- **影响**：这些请求无日志、无关联 ID、无脱敏。
- **决策**：HttpLog 内 reqId 已加（4103dae，34 调用点受益）；接管 60+ 裸调用点 deferred 列入后续迭代。

### OBS-8 TODO 存量 4 处

- **现象**：真实技术债 TODO 4 处（已标准化 `TODO(上下文):` 格式）：`NativeModePanel.xaml.cs:6792`（活跃小点）、`WindowUsageStats.cs:150/179/199`（分类集成 ×3）。
- **决策**：open，随对应功能迭代消化。
