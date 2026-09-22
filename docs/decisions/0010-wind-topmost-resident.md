# ADR-0010：Win+D 显示桌面常驻置顶——多层守卫而非单点拦截

- 日期：2026-09-21
- 状态：已实施（fixes #52）
- 关联：`src/SideDesk/AppBarWindow.cs`；docs/architecture.md（分层）

## 背景

用户按 `Win+D`（显示桌面）后侧栏"消失"。实机取证（user32 探针逐消息记录）还原的完整机制：

1. **主症状**：窗口既未被最小化（iconic=False）也未被隐藏，唯一变化是 `WS_EX_TOPMOST` 位丢失——侧栏从置顶层跌入普通窗口层，之后被任意后开的窗口盖住，视觉上即"消失"。再次 Win+D 不恢复。
2. **取证排除的假设**：
   - 不是 `WM_SYSCOMMAND/SC_MINIMIZE`（已有拦截，且显示桌面根本不走它）；
   - 不是 `SetWindowLong`（`WM_STYLECHANGED` 新旧值相同，是 shell"碰"样式触发重算）；
   - 不是 `SetWindowPos` 摘置顶（`WM_WINDOWPOSCHANGING` 里的变更均带 `SWP_NOZORDER`）——摘除发生在**零窗口消息**的异步路径上，任何消息级拦截都拦不到。
3. **次生症状**：第二次 Win+D 恢复窗口时伴随 `ABN_FULLSCREENAPP(entering)`（显示桌面的全屏壳窗「任务切换」被当成全屏应用），误触全屏让位逻辑把侧栏**沉底约 6 秒**，直到 exit 通知到达才恢复。

## 决策

**多层守卫 + 自愈，不追求单点根治**（摘除路径无消息，单点拦截在原理上不可行）：

| 层 | 触发点 | 行为 |
|---|---|---|
| 拦截 | `WM_WINDOWPOSCHANGING` + `IsTopmostRemoval`（纯函数） | 摘置顶方向（`HWND_NOTOPMOST`/`HWND_BOTTOM`）的 Z 序变更追加 `SWP_NOZORDER` |
| 事件自愈 | `WM_WINDOWPOSCHANGED` / `ABN_POSCHANGED`（Win+D 后约 100ms 可靠到达）/ `RegisterAppBar` 末尾 | `EnsureTopmost`：topmost 位丢失且非让位中 → 重新 `HWND_TOPMOST` |
| 看门狗 | `DispatcherTimer` 250ms（注册期常驻，注销即停） | 同上，兜底所有无消息路径，最坏 250ms 恢复 |
| 让位误判修正 | `IsFullscreenAppOnMyMonitor` | 前台属 explorer 进程（shell 全屏宿主）不视为全屏应用，消除次生症状 |

`EnsureTopmost` 已置顶时直接返回（零日志零开销），全屏让位期间（`_fullscreenYielded`）不干预，与 #14/#35 的让位机制互不打架。

## 理由

1. **实证优先**：三层探针（窗口消息 / AppBar 回调 / STYLESTRUCT 展开）逐层排除后才动手，避免"看着像 SC_MINIMIZE 就拦"式的对症下药
2. **看门狗 250ms**：摘除无消息、事件触发点可能永远等不到，周期自检是唯一保证收敛的手段；代价是每 250ms 一次 `GetWindowLong`，可忽略
3. **不重造 WorkerW 挂靠**：把窗口重父到桌面层（壁纸引擎方案）侵入性大、与 AppBar 注册语义冲突，弃用

## 后果

- Win+D 显示桌面 / 恢复全程侧栏保持置顶常驻（实机验证：探针三次快照 + 用户手动触发均 `topmost=True`）
- 任何第三方工具摘置顶（`SetWindowPos NOTOPMOST/BOTTOM`）同样被第一层拦截
- 若未来出现新的摘除路径，看门狗保证 ≤250ms 自愈，无需逐路径打补丁
