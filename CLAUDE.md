# CLAUDE.md

@AGENTS.md

## Claude Code 补充

- 自定义命令：`/build`（构建）、`/check-i18n`（词典校验）、`/pack`（vpk 打包模板），见 `.claude/commands/`。
- **CI 失败不要只重跑**：先归因（本 PR 引入 / 已知病因复发 / 全新病因）→ 建 issue 前**先搜判重** → 同因就**追加回复**到已有 issue（附 PR 号、节点名、失败原文、时间），新因才开新 issue → 无论哪条，都在**该 PR 上**留一条归因回复并指名 issue。规范见 `docs/workflow.md`「CI 失败处置」节。
- **开 PR 后立刻为它开启 auto-fix 监控**（`ccd_pr` 的 `set_monitor`，传 PR URL，`auto_fix: true` + `address_comments: true`）：CI 转红、合并冲突、review 评论会自动唤醒本会话继续修复，不必等人工来催。规范见 `docs/workflow.md`「开 PR 后：为 PR 开启 auto-fix 监控」节。
- 共享配置在 `.claude/settings.json`（随仓库）；个人覆盖写 `.claude/settings.local.json`（已 gitignore）。
- 文档按需 Read：入口在 `AGENTS.md` 的"文档地图"，不要一次读完 `docs/`。
