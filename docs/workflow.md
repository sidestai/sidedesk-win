# 开发飞轮（issue → AI 实现 → 文档 → 代码 → 测试 → CI → 回到 issue）

```
┌────────────────────────────────────────────────────────────────┐
│ ① 建 issue（模板：要解决的问题/背景/验收标准——异步、独立、先于代码） │
│                    ↓                                           │
│ ② 开分支  feat/#N-简述 / fix/#N-简述                            │
│                    ↓                                           │
│ ③ 按 AGENTS.md 红线实现（AI 协作：Claude Code / Qoder 均可）     │
│                    ↓                                           │
│ ④ 测试随代码进 tests/（新逻辑必须带测试；纯函数优先）              │
│                    ↓                                           │
│ ⑤ 文档随代码更新（涉及行为变化时同步 docs/ 对应篇目）             │
│                    ↓                                           │
│ ⑥ 提交信息带 fixes #N → push → PR                              │
│                    ↓                                           │
│ ⑦ CI 门禁（ci.yml）：单测 76+ / Release / 国际版构建 / i18n 零容忍 │
│                    ↓                                           │
│ ⑧ 仓库主人 review ──打回返工──→ 回到 ③ 原分支继续提交 → 再 push   │
│                    ↓ 合并                                       │
│ ⑨ 合并 = 仓库主人最终确认 → issue 自动关闭 → 下一个 issue          │
└────────────────────────────────────────────────────────────────┘
```

## 合并 = 仓库主人的最终确认（核心语义）

- **合并前一切皆提案态**：分支上的代码、测试、文档都只是"提议"，不存在"已完成"——issue 保持 open，修复提交的 `fixes #N` 也只在合并进 main 时才触发关闭
- **打回返工是常态，不是异常**：仓库主人有权对任何 PR 要求返工；返工 = 在**原分支**继续提交后重新 push，不换分支不换 issue
- 协作者（不负责合并的一方）的自我定位：交付的是"待验收提案"，收到返工意见是正常工作流的一环

## 各环规范

| 环 | 规范 | 落点 |
|---|---|---|
| issue | 异步单独操作，禁止与代码提交捆绑；模板含验收标准 | `.github/ISSUE_TEMPLATE/`（+config.yml 禁空白） |
| 分支 | `feat/#N-xxx` / `fix/#N-xxx`，从 main 切 | — |
| 实现 | AGENTS.md 红线（i18n/日志/命名空间/巨文件拆 partial） | `AGENTS.md` |
| 测试 | xUnit，tests/SideDesk.Tests；新纯函数优先覆盖；InternalsVisibleTo 已配 | `tests/` |
| 文档 | 单文件单主题；行为变化同步对应篇目 | `docs/INDEX.md` |
| 提交 | 中文 conventional commits + `fixes #N`（进 main 自动关） | — |
| PR | 验收载体：模板自带自查单；CODEOWNERS 自动 request 仓库主人 | `.github/PULL_REQUEST_TEMPLATE.md` / `CODEOWNERS` |
| CI | 双指标 i18n 门禁零容忍；测试不绿不合入 | `.github/workflows/ci.yml`（README 徽章） |
| 合并 | **仓库主人最终确认**；可打回返工（原分支继续提交） | — |
| 发布 | tag `v*` → vpk 打包 → **GitHub Release 正式条目**（永久可下载+自动 changelog） | `.github/workflows/release.yml` |
| 依赖 | Dependabot 每周检查 nuget/actions，更新 PR 同样过 CI 门禁 | `.github/dependabot.yml` |
| 贡献 | PR 界面自动展示贡献指引 | `CONTRIBUTING.md` |

## PR 自查清单

- [ ] 新逻辑有对应测试（`dotnet test` 全绿）
- [ ] 用户可见文案走了 i18n 流程（keymap → gen-dicts → 补译）
- [ ] 日志用 RuntimeLog（禁止新增裸 Debug.WriteLine）
- [ ] 涉及行为变化的文档已更新
- [ ] 提交信息含 `fixes #N`（或说明为何无关联 issue）

## 本地等价命令（提交前自查 = CI 同款门禁）

```powershell
dotnet test SideDesk.slnx -c Debug
dotnet build SideDesk.slnx -c Release
dotnet build src/SideDesk/SideDesk.csproj -c Debug -p:ApiRegion=en
powershell -ExecutionPolicy Bypass -File tools/i18n/check-i18n.ps1   # exit 0 才算过
```

## 建议（需仓库管理员操作）

- 分支保护：main 禁 force-push、要求 CI 通过才能合并
- 配置 secret `VPK_SIGN_PARAMS` 启用发布签名（未配置时出未签名内测包）
