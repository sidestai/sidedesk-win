## 关联 issue

（必填；每个 issue 一行，格式如下）

- fixes #N    ← 应随合并自动关闭的
- fixes #N    ← 同上（多个逐行列出，**不要写占位 fixes #N**——GitHub 只认字面编号）
- 关联 #N    ← deferred 不该关的（**禁用 fixes/closes**，否则合并时误关）
- 无 issue 请先建——异步规范

⚠️ 自查：commit 里的每个 `fixes #N` 是否都出现在上面？deferred 的 issue 是否确保**没有**关闭关键字？

## 变更说明

（做了什么、为什么；行为变化点单独列出）

⚠️ **push 新提交到本 PR 分支后必须回到这里更新变更说明**——过时的正文 = 审查者看不到真实全貌

## 自查清单

- [ ] 新逻辑有对应测试（`dotnet test SideDesk.slnx -c Debug` 全绿）
- [ ] 用户可见文案走了 i18n 流程（keymap → gen-dicts → 补译，check-i18n exit 0）
- [ ] 日志用 RuntimeLog（无新增裸 Debug.WriteLine）
- [ ] 行为变化的文档已更新（docs/ 对应篇目；改了中文主题文档/ADR 时同步 `docs/en/` 英文版）
- [ ] 若本 PR 出现过 CI 红灯：已按 `docs/workflow.md`「CI 失败处置」归因，并在本 PR 留了归因回复（同因 → 追加到已有 issue，新因 → 建档；两种都要指名 issue 编号）
- [ ] 已为该 PR 开启 auto-fix 监控（Claude Code 桌面 app：`ccd_pr` 的 `set_monitor`，见 `docs/workflow.md`「开 PR 后」节）
- [ ] CI 全绿（单测 / Release / 国际版 / i18n 零容忍）

## 给仓库主人的验收提示

- 打回返工是常态：返工将在**原分支**继续提交，本 PR 保持打开
- 完整流程见 `docs/workflow.md`
