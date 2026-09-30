# ADR-0002：自建 RuntimeLog 而非引入日志框架

- 日期：2026-09-19
- 状态：已实施（commits 4103dae / 6ca8b02 / 3790e21）
- 关联：docs/observability.md；问题跟踪在 GitHub Issues（异步，不在代码流内）

## 背景

689 处 `Debug.WriteLine` 在 Release 全部被 `[Conditional("DEBUG")]` 剔除，生产环境近乎零日志；crash.log 被启动清理删除。

## 决策

**自建静态类 `Framework/RuntimeLog`**，克隆库内已验证的 HttpLog 骨架（lock + AppendAllText + 大小滚动 + 异常自吞），而非引入 Serilog/NLog/Microsoft.Extensions.Logging。

## 理由

1. **匹配库内惯用形态**：HttpLog 已在生产验证，风格统一、零新依赖；本库无 DI 容器，ILogger 注入式框架反而是异类
2. **桌面单机场景够用**：无需多 sink/结构化 JSON/网络转发；文件 + 级别 + 滚动已覆盖
3. **迁移成本最低**：静态调用形态与 Debug.WriteLine 一致，691 处可机械替换

## 关键设计取舍

- **双写 Debug.WriteLine**：调试器可见性不降级
- **Debug 级默认不落盘**（门槛 Info）：存量纯调试输出迁移后行为等价，避免日志文件被高频调试输出撑爆；需要时一行配置打开
- **crash.log 独立滚动保留 5 份**且启动清理豁免：崩溃证据优先级最高
- **app.log 启动不清但滚动只留一份 old**：与"调试日志重开即清"的旧哲学折中——运行日志保留上一轮供对照崩溃

## 后果

- 全库日志调用统一到单一 API；新代码红线禁止裸 Debug.WriteLine
- 若未来需要结构化日志/OTel，RuntimeLog 是唯一改造点（接口收敛的好处）
