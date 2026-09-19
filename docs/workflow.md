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
│ ⑧ 维护者合并 main → issue 自动关闭 → 下一个 issue                │
└────────────────────────────────────────────────────────────────┘
```

## 各环规范

| 环 | 规范 | 落点 |
|---|---|---|
| issue | 异步单独操作，禁止与代码提交捆绑；模板含验收标准 | `.github/ISSUE_TEMPLATE/` |
| 分支 | `feat/#N-xxx` / `fix/#N-xxx`，从 main 切 | — |
| 实现 | AGENTS.md 红线（i18n/日志/命名空间/巨文件拆 partial） | `AGENTS.md` |
| 测试 | xUnit，tests/SideDesk.Tests；新纯函数优先覆盖；InternalsVisibleTo 已配 | `tests/` |
| 文档 | 单文件单主题；行为变化同步对应篇目 | `docs/INDEX.md` |
| 提交 | 中文 conventional commits + `fixes #N`（进 main 自动关） | — |
| CI | 双指标 i18n 门禁零容忍；测试不绿不合入 | `.github/workflows/ci.yml` |
| 发布 | 打 tag `v*` 触发 vpk 打包上传 artifact（`release.yml`） | `.github/workflows/release.yml` |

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
