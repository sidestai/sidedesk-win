## 关联 issue

（必填：`fixes #N` 或 `关联 #N`；无 issue 请先建——异步规范）

## 变更说明

（做了什么、为什么；行为变化点单独列出）

## 自查清单

- [ ] 新逻辑有对应测试（`dotnet test SideDesk.slnx -c Debug` 全绿）
- [ ] 用户可见文案走了 i18n 流程（keymap → gen-dicts → 补译，check-i18n exit 0）
- [ ] 日志用 RuntimeLog（无新增裸 Debug.WriteLine）
- [ ] 行为变化的文档已更新（docs/ 对应篇目）
- [ ] CI 全绿（单测 / Release / 国际版 / i18n 零容忍）

## 给仓库主人的验收提示

- 打回返工是常态：返工将在**原分支**继续提交，本 PR 保持打开
- 完整流程见 `docs/workflow.md`
