# ADR-0035：UI 线程投递的死调度器兜底与单一入口（#740）

## 状态

已定（2026-10-16）。关联：issue #740（阶梯③暴露的顺序相关失败）、#340（Dispatcher 直写收口）、
ADR-0003（测试路径缝隙）。

## 背景

集成测试 `VoiceHotkeyHookE2ETests` 出现**顺序相关**失败：单独跑必绿，完整档必红。根因不是产品
逻辑，而是**投递面的静默丢失**：

- `Application` 是**进程级**对象，绑定在创建它的线程上；
- 该线程退出后，`Application.Current` 仍返回非 null，但 `Dispatcher.Thread.IsAlive == false`；
- 此时 `Dispatcher.BeginInvoke(...)` **不抛异常，回调永不执行**——任务被静默吞掉
  （实测：Windows 11 / .NET 10，`BeginInvoke` 正常返回、回调零执行）。

集成测试程序集里 19 个兄弟测试类各自 `new SideDesk.App()` 于**一次性 STA 线程**（冒烟测试建
主题词典用），谁先跑到谁就把 `Application.Current` 建在自己的短命线程上。于是：
`GlobalHotkeyService.FireOnUI` 的事件投到**已死调度器**，钩子诊断明明
`start=True first=True`，订阅者却永不触发。**谁先跑决定了成败**——这正是「单独绿、混跑红」。

既有 `Framework/UiDispatch`（#340 的调度单一入口）已有「`Application.Current` 为 null → 同步执行」
的兜底，但**没有覆盖「非 null 但线程已死」**；而 `GlobalHotkeyService` 另持一份投递实现
（直写 `Application.Current.Dispatcher.BeginInvoke`），连那半条兜底都没有。

## 决策

### 1. 判活兜底（`UiDispatch`）

投递前判 `Dispatcher.Thread.IsAlive`；不活则**退化为同步执行**，绝不静默丢回调。

- **判据用线程存活态，不用 `HasShutdownStarted`**：后者在线程被 `Thread.Join`／自然退出后
  仍为 `false`（实测），挡不住本形态。
- 判据抽为纯函数 `UiDispatch.ResolveLiveDispatcher(Dispatcher?)`，不碰 `Application.Current`，
  因而可在**单测进程**覆盖（该进程硬前提是「不得出现 WPF Application」，见
  `DeveloperSettingsPageSmokeTests` 类注释）。

### 2. 投递单一入口

**任何 UI 线程投递一律经 `Framework/UiDispatch`**（Post / Send / RunAsync），
**禁止直写** `Application.Current.Dispatcher.BeginInvoke/Invoke` —— 直写绕过兜底。

`GlobalHotkeyService.FireOnUI` 改为委托 `UiDispatch.Post`（删除其自有投递实现）。

## 后果

- 事件投递不再因「`Application` 属于已退出线程」而静默丢失；测试宿主里退化为同步执行，
  生产（UI 线程存活）行为不变。
- 顺序相关性消除：修复后完整集成档 147/147 全绿，定向复现（冒烟类 + 语音热键类）6/6 全绿。
- **测试基建的更深问题仍存在**：十余个兄弟类各建 `Application` 于一次性 STA 线程，
  `Application.Current` 的线程归属取决于调度顺序（`StickyNotePreviewE2ETests` 类注释已记）。
  本 ADR 只保证「投递不静默丢」，**不等于**该格局合理；要根治得让整个程序集共用一条 STA 泵线程
  （重构测试基建，另立 issue）。
- 新增任何 UI 投递点必须走 `UiDispatch`；评审以「是否出现直写 `Dispatcher.BeginInvoke`」为检查点。
