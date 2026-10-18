# ADR-0035：钩子家族治理与回调零 I/O 纪律（#472）

## 状态

已定（2026-10-09）。关联：issue #472、#151（钩子 E2E 取证）、#82（按键边沿过滤）。

## 背景

仓内并存**四套低级钩子**，且存在两处结构性缺陷（2026-10-08 交互审计）：

1. **Ctrl+1~9 双实现**：`GlobalHotkeyService` 全局钩子（`WH_KEYBOARD_LL`，命中即**吞键**，默认关闭）
   与 `MainWindow.MainWindow_PreviewKeyDown` 窗口级 KeyDown（焦点在 WPF 时生效）各自解析键位。
2. **钩子回调内写盘**：`KeyboardHookService` 的回调里直接 `File.AppendAllText` 写 `keyboard.log`，
   且跨天时直接 `SaveKeyCount()`——两者都是磁盘 I/O。**慢回调会被系统摘钩**，`GlobalHotkeyService`
   的 #151 实证已把「回调内禁 I/O」写进注释，但 `KeyboardHookService` 未遵守。

## 决策

### 1. 钩子家族清单（职责边界，不合并）

| 钩子 | 所属 | 职责 | 生命周期 |
|---|---|---|---|
| LL 键盘 | `GlobalHotkeyService` | 全局热键（语音启停、可选的窗口切换） | 按设置启停 |
| LL 键盘 + LL 鼠标 | `KeyboardHookService` | 鼠键计数（侧栏状态行）+ `keyboard.log` | 按侧栏「鼠键记录器」开关 |
| Esc 钩子 | `AIChatDialog`（每实例） | 会话内 Esc 终止（挂起期间吞键） | 随窗口实例 |
| 鼠标钩子 | `FloatingContextWindow` | 浮动上下文取词触发 | 随浮动窗 |

**归并为「四钩子共存」**：四者职责与生命周期互不相同（全局热键 / 计数 / 会话交互 / 取词），
合并只会把不同关注点耦进一个回调。**本 ADR 冻结该格局**；若后续要合并，须另立 ADR 说明收益。

### 2. 回调零 I/O 纪律（强制）

**LL 钩子回调内禁止任何磁盘 I/O**（含日志与计数落盘）。允许的只有：内存读、`GetAsyncKeyState`
等即时查询、以及**投递到其他线程**的动作。

- 落地：`KeyboardHookService` 回调改入内存队列（`EnqueueLog`），由后台定时器每 800ms 批量落盘
  （`KeyboardHookService.Flush.cs`）；跨天计数只置脏标记（`_pendingCountSave`），同样交刷新器。
- 既有合规实现：`GlobalHotkeyService` 的 `HookDiagnosticSink` 自始为「内存回调，零 I/O」。

### 3. 键位映射单一实现

`Ctrl+1~9`（主键盘 `0x31-0x39` 与小键盘 `0x61-0x69`）的**键位→下标映射只有一个实现**：
`GlobalHotkeyService.TryWindowSwitchIndex(uint vkCode, out int index)`。两个触发点共用它：

- 全局钩子路径（可选开关，命中吞键）；
- 窗口级路径（`MainWindow.PreviewKeyDown`，经 `KeyInterop.VirtualKeyFromKey` 归一为 vk 后调用同一映射）。

双触发不是双实现：触发点因焦点归属而天然需要两个（钩子覆盖焦点在 WebView2/其他应用时的情况、
窗口级覆盖常规情形），但**解析逻辑单一**。

## 后果

- 钩子回调恢复「快进快出」，不再有被系统摘钩的风险；日志与计数的落盘延迟 ≤ 800ms 且进程退出前收尾。
- 键盘日志在隐私闸门关闭时既不排队也不落盘（入队与落盘两侧同判）。
- 新增任何 LL 钩子必须遵守本节纪律；评审以「回调体内是否出现 I/O」为检查点。
