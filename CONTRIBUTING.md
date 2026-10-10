# 贡献指南

本仓库的开发流程是**飞轮闭环**：issue → 分支 → 实现+测试+文档 → CI 门禁 → 仓库主人合并验收（issue 自动关闭）。打回返工是常态。

**提交前必读：[docs/workflow.md](docs/workflow.md)**（全流程图 + PR 自查单）

要点速记：

- 问题先建 issue（异步，不与代码提交捆绑）；修复提交信息带 `fixes #N`
- 分支命名 `feat/#N-xxx` / `fix/#N-xxx`
- 提交前本地跑与 CI 同款的九道脚本门禁（`dotnet test` / Release 构建 / 国际版构建 / check-i18n / check-registry / check-style / check-wiring / check-ui-decoupling / check-theme-coupling / check-ui-yaml / check-module-manifest / check-cost，详见 AGENTS.md「常用命令」或 `/test` 技能）
- 合并 = 仓库主人最终确认；在此之前一切皆为提案态
