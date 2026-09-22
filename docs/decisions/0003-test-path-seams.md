# ADR-0003：路径注入缝隙（测试数据目录隔离）

- 日期：2026-09-20
- 状态：已接受
- 关联：issue #23（测试覆盖率推进）、ADR-0002（运行日志与双模式）

## 背景

集成测试（Phase 4）需要真实走 SQLite/JSON 持久化链路，但五个持久化类把
`%LocalAppData%\SideDesk` 硬编码在字段初始化里。测试直接跑会污染真实用户数据，
且无法并行（多测试争抢同一目录/文件）。

## 决策

统一模式：每个类加 `internal static string? DirOverride`，路径解析改为表达式属性，
`DirOverride ?? 真实路径`。`SideDesk.Tests` 已通过 `InternalsVisibleTo` 访问 internal。

| 类 | 原实现 | 改后 |
|---|---|---|
| `LocalDbService` | `Dir` 表达式属性 | 前置 `DirOverride ??` |
| `Settings` | `SettingsDir` readonly 字段 | 表达式属性 |
| `ProgramCategoryManager` | readonly 字段 + 静态构造 | 表达式属性（静态构造删除） |
| `RuntimeLog` | `_dir/_filePath/_crashPath` 三个 readonly 字段 | 三个表达式属性 |
| `RuntimeMode` | `Detect()` 私有全读取环境 | 拆纯函数 `DetectCore(env, debugger, baseDir)` internal + `ResetCache()` |

## 理由

- **internal 而非 public**：缝隙只给测试程序集用，不进公共 API 面，不承诺兼容。
- **静态字段改属性的性能代价可忽略**：`Path.Combine` 每次 ~百纳秒，调用频率为
  低频路径操作（保存/加载/滚动检查），非热路径。
- **RuntimeMode 拆纯函数**而非只加 Reset：优先级逻辑（env > debugger > bin 启发式）
  本身值得单测直接验证输入组合，不必通过环境变量全局状态间接测。
- **统一模式而非各写各的**：五个类一个模式，后续类照抄即可，认知成本最低。

## 后果

- 正面：Phase 4 集成测试可用 `TempEnv` 临时目录完全隔离；RuntimeMode 判定逻辑可纯函数穷举。
- 负面：每次路径访问多一次 null 检查（可忽略）；`DirOverride` 忘记清理会串目录——
  由测试基建（TempEnv 释放时统一置 null）兜底。
- 不变的语义：`DirOverride == null` 时行为与改动前完全一致。
