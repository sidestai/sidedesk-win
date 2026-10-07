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

## 已知边界（跟踪于 GitHub Issues，异步操作）

- 60+ 处裸 SendAsync 未走 HttpLog（无日志无关联 ID）
- 存量无痕 catch 以 `tools/catch-baseline.json` 为准（`tools/check-silent-catch.ps1` 棘轮只减不增；新增须补诊断或写 `// 静默: <理由>`，见 conventions 日志节）。此处不写死计数：它正是棘轮要往下压的数。
