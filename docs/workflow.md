# 开发飞轮（issue → AI 实现 → 文档 → 代码 → 测试 → CI → 回到 issue）

```
┌────────────────────────────────────────────────────────────────┐
│ ① 建 issue（模板：要解决的问题/背景/验收标准——异步、独立、先于代码） │
│                    ↓                                           │
│ ② 开分支  feat/#N-简述 / fix/#N-简述（从 dev 切，见 #579）        │
│                    ↓                                           │
│ ③ 按 AGENTS.md 红线实现（AI 协作：Claude Code / Qoder 均可）     │
│                    ↓                                           │
│ ④ 测试随代码进 tests/（新逻辑必须带测试；纯函数优先）              │
│                    ↓                                           │
│ ⑤ 文档随代码更新（涉及行为变化时同步 docs/ 对应篇目）             │
│                    ↓                                           │
│ ⑥ 提交信息带 fixes #N → push → 开 Draft PR（base=dev，#579）      │
│                    ↓                                           │
│ ⑦ CI 门禁（verify.yml）：单测全量 / Release / 国际版构建 / 全部门禁 / 边车 / PR 审计 │
│                    ↓ CI 跑完且全绿（不是 pending、不是红灯）   │
│ ⑧ 自测+CI 绿 → Draft 转 Ready（自动合并类：CI 绿即合）         │
│                    ↓ 打回则回 ③（原分支继续提交）              │
│ ⑨ 合并（自动合并类：CI 绿即合；其余：主人确认）→ issue 自动关闭│
└────────────────────────────────────────────────────────────────┘
```

## 合并前置条件：CI 必须**跑完**再合并（2026-09-24 定规）

⑨ 合并不是"review 通过了就合"，它有**硬前置**：

1. **CI 已跑完**——`gh pr checks <N>` 里不能有任何 `pending` / `queued` / `in progress`。
   合并那一刻还在跑的 check，等于没跑：它跑出来的红灯落在主干上，而主干是要被下游
   依赖的地板。
2. **结论全绿**——`success` / `skipped` / `neutral` 可接受；`failure` / `cancelled`
   （非被顶替的）/ `timed_out` / `action_required` 一律先消费（修复 / 重跑 /
   在 PR 正文里写明为什么放行），再合并。
3. **有 CI 记录**——一条 check 都没有就合并 = 绕过门禁，同样违规。

**怎么做**（本地一条命令就够）：

```powershell
gh pr checks <N> --watch     # 等它跑完（--watch 会阻塞到全部结束）
gh pr merge <N> --squash     # 再合并（单 issue 小 PR）
```

**为什么定这条**：2026-09-24 审计实测——近 7 天合并的 PR 里，**6 个带红灯合并、
8 个在 CI 未跑完时就合并、7 个一条 CI 记录都没有**（`audit-flywheel.ps1` 合并顺序检查逐条
列出）。门禁本身没坏，坏的是"门禁结果与合并动作之间的顺序"：CI 在 PR 上跑，
而合并没等它。

**硬门禁（owner 待办，比纪律更可靠）**：仓库 Settings → Branches → 给 `main` 与
`dev` 加保护规则，勾选 **Require status checks to pass before merging**，把
`build` / `build-test` / `gates` 设为必需。规则写在文档里靠自觉，分支保护是
GitHub 侧拒绝合并——两者要一起上（本条与「Automatically delete head branches」
一样，是 owner 一劳永逸的一次操作）。

✅ **开分支保护的前置条件已补齐（#590，2026-10-12）**：`verify.yml` 的 `pull_request` 不再带
`paths-ignore`——新增 `change-scan` 作业（变更扫描，自托管 Linux，秒级）作为纯文档 PR 的
**常绿记录作业**，三个重作业（build-test / build-test-integration / gates）由它的 `has_code`
输出门控（含非 `.md` / 非 `docs/**` 文件即为 true，语义等价旧 paths-ignore）。纯文档 PR 自此
也有「CI 记录」，合并前置条件③在验证侧不再有例外；owner 现可对 `main` / `dev` 开
**Require status checks**（把 `change-scan` 设为必需即可；重作业在文档 PR 下被跳过，
而 skipped 对必需检查计为通过）。「零记录」的另一支（栈式 base / 冲突态）由「零 check-run」判据可见化（#626）。

**审计**：合并顺序检查按 `mergedAt` 与每个 check 的 `startedAt/completedAt` 对时间线反查
（同名 check 只算最后一次，避免 `cancel-in-progress` 顶掉的旧 run 造成假阳性）。

## 自动合并（#638）：全绿 PR 的机器收尾

「合并」这一环对**判据内**的 PR 由机器执行：reclaim.yml 的 `auto-merge` 收尾作业在「验证链全
绿的这次 run」上逐项复核（skipped 计绿——#590 后文档 PR 只有 change-scan 一条记录；与 reclaim
同一判定时刻哲学），全满足即
`gh pr merge --squash --delete-branch`——合并即触发 pr-merge.yml（关 issue + 通知），删分支一步完成。
**这是对「合并 = 仓库主人最终确认」的显式修订**：判据内的 PR 以 CI 为评审，人闸后移至
「合并后 review」——发现问题走 revert PR；`Request changes` 仍是硬阻断（判据含），Approve 不再是前置。

判据（少一条都不合；不满足即打印跳过原因、退出 0——自动合并是收尾不是门禁，绝不能弄脏 PR 的绿）：

| 判据 | 说明 |
|---|---|
| base = dev | 发布线（main/release/hotfix）永不自动合并 |
| 同仓、非 Draft、OPEN、MERGEABLE | fork / Draft / 冲突态直接跳过，等下一次绿 run 再来 |
| 无 CHANGES_REQUESTED | 打回阻断；Approve 非前置（评审后移） |
| 全量 check 无 pending / 失败 | 本作业与 reclaim 两个收尾作业除外（它们此刻正跑着） |
| diff 不触碰 CI/门禁 | `.github/workflows/`、`tools/check*`、`tools/i18n/` 任一命中即跳过——**改 CI 自身的 PR 过人闸**（#638 的实现 PR 自己就被这条挡住） |

配套机制：
- **正文同步前置**（`pr-body.yml` 的 ref-sync）：commit messageHeadline 提及的 #N 若正文未登记，
  push 时即自动补「关联 #N」——否则 check-pr 的「PR 正文过时」判据会让 PR 永远到不了绿
  （鸡生蛋，2026-10-11 #634/#628 实测）。
- **评审后移不等于没有评审**：自动合并不阻断 review——合并后 review 发现问题走 revert PR；
  分支保护（见「合并前置条件」节 owner 待办）建议对自动合并类至少保留 require conversation resolution。

## 分支落点与 PR 生命周期（从 dev 切、Draft 起步，#579）

「dev 是集成分支、main 是发布线」这条边界不能只写在原则上——它要落在**每个 PR 的动作**上：

| 步骤 | 动作 | 抓力（谁在管） |
|---|---|---|
| ① | `git checkout dev && git pull && git checkout -b feat/#N-简述`——**从 dev 切** | CI ERROR（分支命名）+ WARN（落后 base 超阈值提示 rebase） |
| ② | 推分支、开 **Draft PR**：base 选 `dev`，正文写关联 issue + 验收标准 | CI ERROR（落点 + 正文关联，`check-pr` [1]/[5]）；**「以 Draft 起步」本身 CI 判不了** |
| ③ | 边实现边 push；CI 针对「合并到 dev」跑 | CI 常态 |
| ④ | 定期 `git fetch origin && git rebase origin/dev` 减少最后冲突 | CI WARN（落后 base 超 100 个提交即提示） |
| ⑤ | 自测通过 + CI 绿 → Draft 转 **Ready for review**，指定 reviewer | **纪律**（客户端动作，CI 判不了「何时」） |
| ⑥ | review → 合并回 dev → 删 feature 分支 | 合并前置条件节 + 周期审计的分支生命周期检查（已合并未删分支） |
| ⑦ | 发布才从 dev 开 PR 到 `main` / `release/*` | CI ERROR（base=main 只收 `dev` / `release/*` / `hotfix/*`） |

**为什么 Draft 起步**：让协作者能提前看到方向与拆分（不必等「全部做完」才暴露），但**不进入正式评审**——Draft ≠ Ready，reviewer 不会被拉进来。这是「PR 小而短命」的配套：做一半的思路也能早暴露，避免最后一次性砸出大 PR。**注意豁免面**：Draft 免的只是评审与正文结构的判据，「分类」不看 Draft（PR 分类检查含 Draft，见「PR 属性面」）——**草稿不等于可以先欠着队列归属**。

**机械校验的边界（如实写清，不假装门禁比实际更强）**：本仓 CI 能判的是「**落在哪里**」（base 落点、分支命名、落后 base 多少）与「**正文有没有关联 issue**」；判不了「**什么时候**转 Ready」「有没有指定 reviewer」「是不是 Draft 起步」——这些是客户端行为，属纪律条款（同 #562 的 auto-fix 监控：客户端能力而非仓库配置，CI 无法机械校验）。

**CI 判据**（`tools/check-pr.ps1` [5]/[6]，`-SelfTest` 阳性对照，随 gates 作业跑）：

| 判据 | 级别 | 为什么这么定 |
|---|---|---|
| `base=main` 时 head 必须是 `dev` / `release/*` / `hotfix/*` | ERROR | 第 ⑦ 条的机械形态：main 是发布线，日常开发压 main 会让未验收的分支直接对齐发布线 |
| base 必须是长期分支（`dev`/`main`/`release/*`）或工作分支 | ERROR | 挡住「base 落在某个临时/野分支」；**工作分支做 base = 堆叠 PR，明确放行**（「堆叠 PR 纪律」节允许，#573/#578 即此形态——一刀切「base 必须 dev」会误伤） |
| 工作分支名须带类型前缀（`feat`/`fix`/`chore`/`docs`/`refactor`/`perf`/`test`/`ci`） | ERROR | 挡会话自动生成名（`claude/*` 之类，2026-10-10 本仓实际出现过）与随手起名 |
| 分支名建议带关联 issue 号（`feat/574-简述`） | WARN | 与正文关联互补，属软约定，不判死 |
| 落后 base 超 **100** 个提交 | WARN | 「从 main 切出」实测 `behind=381`，而 dev 正常漂移约 100/周（十余次合并/日）——阈值能把两者分开。**判不了「从哪切出」**（API 不给分支创建时的基线），只给「疑似没从 base 切/久未同步」的信号 |

**存量偏离**：本判据 2026-10-10 首落地时，开放 PR #553（`base=main`、head=`ci/self-hosted-wine-split`）属「压发布线」形态，会被判红——按流程应 `gh pr edit 553 --base dev` 并把分支 rebase 到 dev（分支名只触发 WARN，不必改名）。详见 #579。

## 开 PR 后：为 PR 开启 auto-fix 监控（2026-10-10 定规）

PR 创建后，**发起该 PR 的 AI 会话必须立刻为它打开 auto-fix 监控**——CI 转红、出现
合并冲突、或有 review 评论时，app 会自动唤醒该会话接着修，而不是等仓库主人来催。

**为什么定这条**：本仓库绝大多数提交出自 AI 会话，而「CI 跑完红灯」到「有人发现」
之间是空窗。实测教训（2026-10-09 → 10）：#500 合并进 dev 后三道门禁红，dev 基线与
**所有基于 dev 的 7 个 PR** 一起红了一夜，直到次日有人手动翻 CI 才定位到根因
（#559）。auto-fix 把「红灯 → 修复」的反馈环从人工触发改成自动触发，是上面
「合并前置条件」在 AI 协作下的对应机制。

**怎么做**（Claude Code 桌面 app 内，紧接着 `gh pr create` 的一步）：

用 `ccd_pr` 工具的 `set_monitor`，传该 PR 的 URL，置 `auto_fix: true`
（本机上 `address_comments` 与它同开关，须一并置 true）。

**边界（诚实说明）**：

- 这是**客户端能力**，不是仓库或 GitHub 侧的配置。换用其他工具（CLI、Qoder 等）
  发起的 PR 没有这个开关，会话不开就等于没开。
- 因此它是**纪律，不是门禁**：CI 无法机械校验「某个 PR 的会话有没有开监控」。
  与本文档其他纪律条款一样，效力取决于 AI 会话照做——人肉 review 时按 PR 自查
  清单兜底。

## 修复方法论：修机制，不补症状

适用于飞轮中发现的**任何问题**——bug、文档不一致、流程断链、模板缺规则、CI 配置错误：

```
发现问题 → 停下，先问："什么机制缺失让它能发生？"
              ↓
         修机制（让同类问题不再发生）
              ↓
         然后才补内容/修症状（当前实例）
```

**为什么**：手动补症状 = 这一次对了，下次还会漏——因为没有改变"让它发生"的条件。
只有修了机制（加规则/加检查项/加映射/加门禁），同类问题才被系统性消灭。

**已落地的机制修复实例**（教训记录）：

| 问题 | 症状治疗（不够） | 机制修复（治本） |
|---|---|---|
| docs/issues.md 与代码同流 | 废除文件 | GitHub Issues 异步模型 + AGENTS 红线 #7 |
| release.yml 改后 build.md 过时 | 手动补内容 | 能力↔文档映射表 + PR 检查项 #4 |
| 8 个 issue 合并不自动关 | 手动补 PR 正文关键字 | PR 模板逐行列出 + deferred 防误关 + 里程碑归组规则 |
| 文档引用已移走文件 | 手动改路径 | check-registry 第 5 项 docPaths 门禁 |
| PR 正文过时（创建后新增 14 提交未反映） | 手动补一次正文 | workflow 规则"push 后更新 PR 正文" + 模板提醒 + PR 小而短命约束 |
| PR 拆分指引只在对话中说了没落档 | 对话里的正确做法无法传递给下次会话 | workflow.md 新增 PR 拆分指引节（本行自指——落这条的机制也是修机制） |
| 合并没等 CI 跑完（近 7 天：6 带红灯 / 8 未跑完 / 7 无记录） | 口头强调"绿灯再合" | 飞轮图把 CI 完成写成合并的前置箭头 + 「合并前置条件」节 + audit 合并顺序检查按 mergedAt 反查 + owner 上分支保护 |
| issue 不写模型/AI 工具（缺口无法按工具归因，2026-10-09 提出） | 口头提醒 | `docs/conventions.md` 新增「AI 协作声明」节 + issue 模板带该节 + 审计的 AI 协作声明检查 |
| 会话 token 消耗被 `get_usage` 的上下文占用冒充（#621） | 口头提醒 | `docs/conventions.md`「AI 协作声明」节补「会话消耗声明」子节 + 审计的会话消耗声明检查字段完整性判据 |

## 能力 ↔ 文档 映射（入口反查表）

改了左列的能力，**必须**同步右列文档——PR 自查时按此表反查。发现文档与实况不符时，修复方式不是手动补内容了事：**先用本表反查为什么没及时更新**（缺映射？缺检查项？），修机制，机制修完再补内容。

| 能力（改动触发点） | 归属文档 |
|---|---|
| `.github/workflows/verify.yml` / `tools/run-gates.ps1` / `tools/check-pr.ps1` | 本文档（CI 环：验证链 / 门禁清单 / PR 联动审计）+ `AGENTS.md` 常用命令——职责**只做验证**（build-test + gates）；#611 起自 ci.yml 拆出；#603 起 `run-gates.ps1` 是十六道门禁的**清单唯一出处**并逐道上报为 PR 的独立 check；#579 起 `check-pr` 增 [5]/[6]（分支落点/命名/基点） |

| `.github/workflows/verify.yml` / `tools/run-gates.ps1` / `tools/check-pr.ps1` | 本文档（CI 环：验证链 / 门禁清单 / PR 联动审计）+ `AGENTS.md` 常用命令——职责**只做验证**（build-test + gates）；#611 起自 ci.yml 拆出；#603 起 `run-gates.ps1` 是十五道门禁的**清单唯一出处**并逐道上报为 PR 的独立 check；#579 起 `check-pr` 增 [5]/[6]（分支落点/命名/基点）；**失败取证回传**（两档 .NET 作业 `if: failure()` 汇集取证 + 上传 artifact，判据与采集面见 `docs/observability.md`「失败取证回传 CI」） |
| `.github/workflows/package.yml` | 本文档（CI 环）+ `docs/build.md` 打包节——职责**只出包**（restore/publish/zip/上传；#427 时从 build.yml 并入 ci.yml，#611 再独立成文件） |
| `.github/workflows/reclaim.yml` / `tools/reclaim-stale-runs.ps1` | 本文档「绿灯即回收」节——职责**只回收**被取代的失败 run（#574）；#611 起改 `workflow_run` 触发（拆文件后 `needs` 跨不了工作流）；#638 起含收尾作业 auto-merge（全绿即自动合并，infra 豁免） |
| `.github/workflows/audit.yml` / `tools/audit-flywheel.ps1` | 本文档（飞轮自动升级节）——职责**只审计**（#103） |
| `.github/workflows/prune.yml` | 本文档（回收规则节）——职责**只回收资源**（缓存 / artifact / 运行历史）；#582 起并入 labels 标签对账 |
| `.github/workflows/close-issues.yml` / `tools/close-issues-on-dev-merge.ps1` | 本文档（issue 闭环与回收节）——职责**只闭环 issue**：合并进 dev 即关（#109）；#582 起并入 issue-guard 模板校验 |
| `.github/workflows/notify.yml` | 本文档（通知环）——职责**只发通知**：dev PR 清零推企业微信验收（#140，凭据 secret `WECOM_WEBHOOK`） |
| `.github/workflows/dep-upgrade.yml` / `tools/dep-upgrade.ps1`（依赖升级检测与滚动 PR） | 本文档（依赖升级环节）+ `.github/dependabot.yml`——职责**只做依赖升级检测与滚动 PR**（#426；#611 拆文件前并进 weekly.yml） |
| `tools/check-cost.ps1` / `tools/cost-baseline.json` | 本文档（CI 环 + 工作流生命周期节）——计费面判据单源（artifact 保留期 / LFS / 托管作业棘轮 / 工作流登记 / **单一职责面 [6]：总数棘轮 / name 唯一 / workflow_run 引用有效性（#611 改口径）** / **步骤解耦 [7]，#605** / **文件完整性 [8]：冲突标记（#611 实测）** / `-Api` 实际占用） |
| `tools/rules.json` / `tools/check-rules.ps1` | 本文档的能力↔文档映射节（规范↔门禁的同一张反查表）——新立规范或新增门禁时同步登记；`check-rules.ps1` 强制双向一致（#570） |
| `.github/workflows/pr-body.yml` | 本文档（PR 正文机器维护环，#638）——`ref-sync`：commit 提及的 #N 自动补登记进正文（防「PR 正文过时」鸡生蛋红灯）；`anchor`：Dependabot PR 机器代写「关联 #N」正文锚点（#201），防 gates 误红 |
| `.github/workflows/release.yml` | `docs/build.md` 发布节 + 本文档（发布环） |
| `.github/workflows/issue-dedup.yml` | `docs/issue-dedup.md`（issue 查重：事件层自动评论；#583） |
| `.github/dependabot.yml` | 本文档（依赖环） |
| `.github/CODEOWNERS` / PR 模板 / `.github/ISSUE_TEMPLATE/`（+ `tools/check-issue-template.ps1`） / `.github/labels.json`（+ `tools/sync-labels.ps1`） / 里程碑 | 本文档（issue 模板与标签规范节 + issue 回复与核对规范节 + GitHub 使用规范节） |
| 网址图标抓取/渲染（favicon，含反爬兜底） | `docs/decisions/0009-favicon-cdp-fallback.md`（降级链与 CDP 取证） |
| `Framework/RuntimeLog` / `RuntimeMode` | `docs/observability.md` |
| `tests/` 测试基建行为（TestKit：TempEnv/ProcessHost/ProcessReaper/LogTail/E2eSession/FailureCapture/E2eScheduler 多会话调度）+ E2E 执行入口（`tools/e2e-service/` 服务 / `tools/invoke-e2e-service.ps1` 触发 / `tools/provision-e2e-service.ps1` 供给） | 本文档（测试环 + 「E2E 测试执行」节） |
| `tools/i18n/*` 脚本行为 | `docs/i18n.md` |
| `Framework/RuntimeConfig`（运行时配置：端口等，环境变量>文件>默认） | `docs/decisions/0005-runtime-config.md` |
| `Services/OnboardingService`（首次使用引导多步通知） | 本文档 + `docs/registry.json` 条目 |
| `Themes/*.xaml` 令牌（字体/圆角）与 `ThemeManager` v2 样式层 | `docs/decisions/0007-theme-v2-style.md` |
| 环境适应层（`Framework/SystemPreferences`、`Motion`、字号合并管线、尺寸档位） | `docs/decisions/0008-adaptive-environment.md` |
| `Services/Voice/*`（语音识别：Whisper 引擎/引擎工厂/分段器/SAPI 兜底） | `docs/decisions/0006-whisper-asr.md` |
| `Services/Voice/*` 流式管线（水位线/滑动窗口/解码调度/注入/整理文字） | `docs/decisions/0014-voice-streaming-typing.md` + `docs/voice-wechat-gap.md` |
| 语音模型预置与打包链（tools/whisper-downloader、tools/sensevoice-downloader、release.yml 模型步骤） | `docs/build.md` 打包节 + ADR-0006 / ADR-0014 |
| `docs/registry.json` / `tools/check-registry.ps1` | `docs/registry.md` |
| `tools/check-silent-catch.ps1`（无痕 catch 棘轮）/ `tools/catch-baseline.json` | `docs/conventions.md` 日志节 + `docs/observability.md` 已知边界 |
| csproj / ApiRegion / global.json / SDK | `docs/build.md` |
| 目录结构 / 新模块 | `AGENTS.md` 目录速览 + `docs/architecture.md` + `docs/file-map.md` |
| 插件系统 | `docs/plugins.md` + `docs/html-plugin-spec.md` |
| 统一命令总线（`Services/Commands/*`、`ModuleCommandRouter`、`HtmlPluginCommandBridge`、sd CLI `src/sd/`） | `docs/decisions/0031-command-bus.md` + `docs/plugins.md` 命令注册节 + `docs/html-plugin-spec.md` §6.6 |
| AppBar/窗口行为（全屏让位/停靠/热键） | `docs/architecture.md`（分层）+ 如涉日志则同步 `docs/observability.md` |
| 日志观测/埋点变化 | `docs/observability.md` |
| UI 层写法（ViewModel / 绑定 / 对话框 / 组件化迁移） | `docs/ui-componentization.md` |

> 联动教训（2026-09-20）：PR #11 正文只写了模板占位 `fixes #N` 而非实际编号，且漏归后续 issue 里程碑——
> 导致 8 个 issue 合并时不会自动关。根因：各环表没规定"PR 正文必须列关闭关键字"+"创建时归里程碑"。补规则后修的是机制。

> 历史教训（2026-09-20）：release.yml 从"手工 vpk"改为"tag 触发 CI 发布"后，`docs/build.md` 发布节停留在手工时代——因为当时映射表不存在，能力变更没有任何入口指向归属文档。补内容的同时必须补的就是这张表。

## 工作流生命周期（新开与回收，#418/#427/#611）

#372 事故（托管作业被计费拦截全部「未启动」+ 存储超配额 7 倍）暴露的不只是回收缺失，
而是**工作流没有任何生命周期管理**：新开没有门槛（托管 runner 随手用）、存续没有登记
（映射表漏了 build.yml / dependabot-pr-body.yml 两个存量）、废弃没有判定（repo-to-public.yml
挂了 0 次运行直到人工盘点才发现）。#427 的收敛方向是**按触发器合并**（三组合并，8→5）+ 总数棘轮
+ 同触发器检测。强制点在 `tools/check-cost.ps1`（判据 [4]~[6]；#605 起追加 [7] 步骤解耦）。

⚠️ **#611 撤销了 #427 的「同触发器即 ERROR」，改为「单一职责优先」**。理由：触发器相同是**常态**
——验证与打包都该在 PR 与主干上跑；而一个文件里塞多个职责的代价更实（改一件事要动 500 行、
失败归因只能靠作业名猜、一条 concurrency 锁把互不相干的作业绑在一起）。判据 [6] 现在管三件事：
总数棘轮、**name 必须唯一**、**`workflow_run.workflows` 的每一项必须匹配某个 name**（改 name 会让
引用**静默失效**：被引者永不触发且没有任何红灯）。**边界**：「单一职责」本身机械判不了——
"一个 name 说清的粒度"是评审判断，不是正则能定的；门禁只兜住"引用失效"与"数量膨胀"。

### 文件与职责（#611 拆分后的现状，10 个工作流）

| 文件 | 单一职责 | 作业 |
|---|---|---|
| `verify.yml` | 验证可合并性 | `build-test` / `gates` |
| `package.yml` | 出包（可发布性验证 + 主干产物） | `build` |
| `reclaim.yml` | 回收被取代的失败 run | `reclaim` |
| `audit.yml` | 周期审计（建 issue） | `audit` |
| `prune.yml` | 周期资源回收（删缓存/artifact/历史） | `prune` |
| `close-issues.yml` | issue/PR 生命周期闭环：合并进 dev 即关 issue + 新建/编辑即模板校验 | `close-issues` / `issue-guard`（#651 起 Linux 池） |
| `notify.yml` | dev PR 清零 → 企业微信验收通知 | `notify` |
| `release.yml` | 发布（tag → 三环境） | `pack` |
| `issue-dedup.yml` | issue 查重 | `dedup` |
| `pr-body.yml` | 依赖升级 PR 正文锚点 | `anchor` |

作业名保持原样（`build` / `build-test` / `gates`）——文档里「分支保护必备检查」的名字契约依赖它：
拆文件只动**文件边界**，不动 check 名。

### 新开一个工作流的清单

1. **默认自托管，按三级阶梯落位（#635）**：能 Linux 用 Linux；不能 Linux 的优先 Wine；
   实在不行才用 docker Windows。具体：
   - 阶梯① **Linux 原生** `[self-hosted, Linux]`——零 Windows 运行时依赖（脚本 / 交叉编译 /
     纯 API 调用），本机两台 + VPS 三台摊开；
   - 阶梯② **Wine** `[self-hosted, Linux, wine-ci]`——必须跑 `net10.0-windows` **程序**的作业
     （`Microsoft.WindowsDesktop.App` 运行时无 Linux 版；入口 `.github/scripts/run-wine.sh`），
     本机两台（第二台独立 `WINEPREFIX`），两档测试作业可并行；
   - 阶梯③ **docker Windows 兑底** `[self-hosted, Windows, win-ci]`——Wine 跑不了的
     （`RequiresWindows` trait 类用例）；当前全仓零作业引用（触发入口见下条）。节点供给走
   `tools/provision-win-node.ps1`（#631：MinGit 进机器级 PATH + 清 PATH 首项畸形条目 +
   重启 runner 服务，幂等自检）——checkout 缺 git 时降级走 REST 归档解压会在 `.claude`
   目录项上 exit 1，装好 git 后降级路径不再被触发。
   **触发入口（#739）**：节点上的 E2E 测试服务——`tools/e2e-service/`（环回 HTTP，默认
   `127.0.0.1:19295`）+ `tools/provision-e2e-service.ps1`（guest 内供给：钉 `global.json`
   版本装 SDK、源码落地（git 不通转 `api.github.com` tarball）、`dotnet publish`、注册
   **交互式会话**计划任务——桌面档用例需真实窗口站，session 0 服务跑不了）。
   宿主侧触发封装在 `tools/invoke-e2e-service.ps1`（开 SSH 隧道 → `POST /run` → 打印结果，
   `-Suite` 选档、`-Health`/`-Jobs` 只读、`-Attended` 强制跑前台激活用例）——它把
   「隧道 + REST」固定下来，避免手敲；也可直接 `POST` 服务端点，结果含 TRX + 原始日志 + 失败明细。
   托管标签（`windows*` / `ubuntu*` / `macos*`）是**例外**：托管作业数超基线（`tools/cost-baseline.json`）
   直接 ERROR；确需新增须显式上调基线并在 PR 里附 issue 论证——diff 可见，评审能拦。
2. **登记映射表**：`.github/workflows/<name>.yml` 的完整路径必须出现在上方「能力 ↔ 文档 映射」表
   （check-cost [5] 强制，未登记即红）。没有登记就没有回收入口。
3. **单一职责**（#611 取代原「先查同触发器」）：新文件必须能用**一行 `name:`** 说清它管什么；说不清
   就说明它该被拆开而不是新开。同触发器**不再是**合并理由；但总数有棘轮（`maxWorkflows`），
   上调须显式改基线并附 issue 论证。
4. **`name:` 唯一**，且被 `workflow_run` 引用时**逐字对上**（check-cost [6] 两条新判据兜住；
   `workflow_run.workflows` 匹配的是 name 而不是文件名）。
5. **产物设 `retention-days` ≤ 7**（check-cost [1]/[2]；缺省即继承仓库默认 90 天）。
6. **低频错峰**：cron 避开整点、与其他周期工作流错开（audit 周一 02:23、prune 周一 03:23——#611
   拆开后特意错开一小时，免得多条运行记录一起挤自托管池）。
7. **兑底档（阶梯③ win-ci）的脚本用 Windows PowerShell 5.1**：Windows 节点没有 pwsh；
   shell 包装模板（UTF8 读入 + Invoke-Expression，一次绕开执行策略与编码两层坑，#372）
   当前全仓无宿主——新开 Windows 作业时从 git 历史取（dev 的 `ci.yml` `defaults.run.shell`），
   内联脚本保持 ASCII。**Linux 档节点有 pwsh 7**，其作业自行声明 `shell: pwsh`（或 bash），
   不要套 5.1 模板。
8. **探针 / 一次性工作流用后即删**：这类最容易变成 0 运行的僵尸——探针分支也随用随清。

### E2E 测试执行（#744，2026-10-16 定）

**规则：所有 E2E 一律经 E2E 服务跑，禁止在开发机/开发会话的本机直跑。** 红线段落见 AGENTS.md 红线 12。

**为什么**：E2E 会拉起**真实** `SideDesk.exe`——AppBar 常驻窗口、全局 LL 键盘钩子、
窗口 Z 序交互。在开发者的活桌面上直跑会污染桌面（`FullscreenYieldTests` 类注释已记
「本机跑时需无全屏游戏占用」），且失败取证只落本机、无归档、无法回传 CI；多会话并发时还会
互杀进程/互清数据（#707 记录的四类互踩）。

**怎么做（唯一路径）**：

| 步骤 | 命令 |
|---|---|
| ① 部署/更新服务（guest 内，管理员） | `tools/provision-e2e-service.ps1`（一并装 .NET SDK 与 Node——`e2e-named` 档的 DeskPet 皮肤表用例需 node 真执行包内脚本，缺则假红） |
| ② 触发（宿主侧，开隧道 + REST） | `pwsh tools/invoke-e2e-service.ps1 -Suite RequiresWindows` |
| ③ 取回结果与取证 | 服务返回 JSON（计数 + 失败明细 + TRX/日志路径）；`GET /jobs/{id}` 补取 |

`-Suite` 取值：`All`（集成档全部，含 `RequiresWindows`）、`Service`（零窗口档）、
`Desktop`（桌面独占档）、`RequiresWindows`（Wine 跑不了的 6 条）。服务默认 `--repo` 指向 guest
上的检出、`ci=true`（与 GitHub Actions 同口径，让自带 CI 守卫的用例显式跳过而非误报）。

**目标程序集**（请求体 `target`）：`integration`（默认，`tests/SideDesk.IntegrationTests`）与
`e2e-named`（`tests/SideDesk.Tests` 里 `*E2ETests` 命名的真进程用例——`ModuleApiBusE2ETests` /
`DeskPetPluginE2ETests` / `TavernAiPluginE2ETests`）。「所有 E2E 经服务」要名副其实就得覆盖这两处，
而不是只看集成程序集。

**边界（诚实写清）**：

- **CI 不受本规则约束**：`verify.yml` 的 `build-test-integration` 跑在**非桌面**自托管 runner 上
  （三级阶梯②，受 #635 约束），它污染不了任何人的桌面；换成调服务会推翻阶梯②，属另一件事。
- **`tools/run-e2e.ps1` 随之废止**（#707 的本机调度入口）：E2E 不再在本机跑，它作为执行入口已无对象；
  文件保留仅因 `-Status` 仍可查调度锁状态，后续按 issue 判定是回收还是改造成服务客户端。
- **单测不受影响**：`tests/SideDesk.Tests` 里**非** `*E2ETests` 命名的用例（纯单测）照常本机跑，
  `dotnet test --filter "Category!=Integration"`。
- **Service 档也走服务，代价是失去本机并行**：服务的作业队列是**串行单车道**（桌面独占语义，
  #739），而 #707 当初让 Service 档（零窗口用例）在本机多会话**并行**。规则取「所有 E2E 经服务」
  后，Service 档也串行化——这是**有意的取舍**（统一入口与取证归档优先于本机并行度），
  不是遗漏；若将来并行度成为瓶颈，应在**服务侧**加并发配额（区分 Service/Desktop 档），
  而不是放开本机直跑。

### 回收（删）一个工作流

判定「不用了」的证据（周期审计 + 人工核对，二者取其一）：

- 连续 90 天 0 次运行（`gh api repos/<repo>/actions/workflows/<id>/runs` 的 `total_count`）；
- 职能被明确替代（如 #416 自托管迁移后，旧托管链即被替代）。

回收动作四件套：删 `.github/workflows/<name>.yml` 文件 + 删映射表对应行 + 若它跑托管作业则
**下调** `tools/cost-baseline.json`（棘轮只收紧不回弹）+ 全库 grep 路径清引用（防悬空，本仓
`docs/` 中英文与审计脚本都要查）。

⚠️ **第五件（#613 实测补上）：文件删了，GitHub 侧的条目还在。** 有运行史的工作流不会因为文件消失而消失——
`gh api /actions/workflows`（`gh workflow list` 同源）会一直列出它。2026-10-10 实测：列表 22 条，
而 dev 只剩 11 个文件、main 只剩 9 个（差额 = 一次性探针 + 被取代的旧工作流）。

- **删条目要 admin**：`DELETE /repos/{owner}/{repo}/actions/workflows/{id}` 对 push 权限的 token
  **一律 404**（按 id 与按文件名两种写法都是；同一个 id 的 `GET` 正常 → 不是"找不到"，是权限被 404 掩盖）。
  即**这一步 AI 会话做不了**，得 owner 在 Actions 界面删，或给具备 admin 的 token。
- **残留无害**（实测）：全库没有任何脚本枚举工作流列表（唯一两处按文件名的调用是
  `reclaim-stale-runs.ps1` 的白名单解析与 `dep-upgrade.ps1` 的 dispatch），所以残留条目不影响
  审计与回收判据。**结论：一次性探针"用后即删"只需删文件**，不必（也删不掉）去追条目。
- **待清清单**登记在 #613（三类分区 + 各自的运行史体量）——删条目会**连同运行史**一起删，
  保哪一段历史是 owner 的判断。

**首个实例**：`repo-to-public.yml`（dev→public 开源镜像）。2026-10-07 查运行历史 0 次执行——
public 分支 09-24 的推送是手工所为，工作流从未跑过。已随本批删除；`public` 分支保留（历史
开源快照，去留归 owner）。

### 一步一事（#605）

**问题**：GitHub 判**步骤结论**只取动作**最后一条**命令的退出码。一个 `run:` 块里塞多件独立的
事时，非最后一条失败会被后面的绿静默掩盖——同一家族还有 `run: ./foo.ps1` 被自定义 shell 吞码
（#595/#596）。2026-10-10 全仓审计（6 个 workflow 的每个 `run:` 块）的结论：

| workflow | 结论 |
|---|---|
| **verify.yml**（拆文件前在 ci.yml） | **1 处真哑绿（已修）**：`gates` 的「TS 边车类型检查 + 单测 + 契约漂移」四命令一步——`npm ci`/`npm run check`/`npm test` 的失败全被最后那条契约漂移的绿掩盖。已拆成四步 |
| 其余（package / reclaim / audit / prune / close-issues / notify 等） | 一步一事（Restore / Publish / Package / 上传×3 / 判定 / SDK 断言 / 集成测试 / 契约漂移×2 / 收尾清扫…）；`build-test` 的「构建 + 单测」原名就承诺了两件事，已拆成「构建（Debug）」+「单测（--no-build）」——编译失败与测试失败可归因 |
| close-issues / notify / release / issue-dedup / pr-body | **本来就合规**（各步一事）——别再按印象"整改"一遍 |

**规范**：一个 `run:` 块 = 一件事；一组同类的检查（门禁脚本、边车三查）由上一条清单拥有并由
脚本逐条执行 + 逐条上报（见上一节）。**有意丢弃某一步的结论必须显式声明**——写
`# 结论丢弃: <理由>`（`audit.yml` 的「飞轮健康审计」即此形态：审计脚本 `exit 1` 表示"有 finding"，
属正常态，与崩溃同码不可分）。

**机制**：判据 [7] 落在 `tools/check-cost.ps1`——它是唯一扫 `.github/workflows/**` 的门禁，
与 [1]/[5]/[6] 共用同一份词法扫描（[7a] 多命令掩盖失败 → ERROR；[7b] 末行 `exit 0` 丢弃结论且无
豁免标记 → ERROR）。**能力边界**：按"首 token 白名单 + 排除赋值/控制流/cmdlet"判定命令行，
不是 PowerShell 解析器；实测对当前树**零误报**（宁可窄也不宽——误报会逼人写豁免，豁免一多判据就死了）。

## 依赖升级环（#426）

Dependabot 有三件事，可替代性不同，结论是**补而不替**（「版本升级」换自研链，另两件留给它）：

| 职责 | 归谁 | 为什么 |
|---|---|---|
| 安全告警 / 自动安全修复 | **Dependabot alerts**（仓库 Settings → Code security） | 解析器与漏洞库是 GitHub 维护的，私有仓免费；自研要接 OSV 才等价 |
| Actions 版本升级 PR | **Dependabot**（`.github/dependabot.yml` 的 `github-actions` 段） | 自研链只覆盖 nuget/npm，这条没有重叠面 |
| nuget / npm 版本升级 PR | **自研链**（`dep-upgrade.yml` 的 `deps` 作业 → `tools/dep-upgrade.ps1`） | Dependabot 最弱的一环：只改版本号，`breaking change` 全靠人去翻 release notes |

机制要点：

- **载体是滚动 PR，不是每周一批 PR**：分支固定 `chore/dep-upgrade`，每次从最新 dev 重放检测，
  内容有变化才 `--force-with-lease` 覆盖。分支数与审查队列因此不随周数增长（见「分支生命周期」）。
- **覆盖面与原配置逐项对齐**：nuget 仍是 `src/SideDesk` / `plugins/SystemCleaner` /
  `tests/SideDesk.Tests`；npm 侧（`gateway`）是本次新补的（原 dependabot 未覆盖它）。
  对应的 `dependabot.yml` 三条 nuget 段已置 `open-pull-requests-limit: 0` —— 同一件事不开两份 PR。
- **检测不完整就不产出 PR**（不是「尽力而为」）：`dotnet list package --outdated` 在**还原失败时
  仍以退出码 0 返回合法 JSON**，内容是 `problems[].level=error`，直接找 `topLevelPackages` 会把
  「检测失败」读成「没有更新」。脚本显式读 `problems`，只要有工程读不到就中止并说明是哪几个——
  不完整的清单比没有清单更危险（会让人以为「就这些」）。
- **两条外部前置**（都不是脚本能自证的，故写进文档）：
  - `DEP_PR_TOKEN`（可选，细粒度 PAT：contents + pull-requests 写）。缺它时用 `GITHUB_TOKEN`
    建 PR，而 **`GITHUB_TOKEN` 引发的事件不会新建工作流 run** → PR 上一条 check 都没有，
    按「合并前置条件」不可合并。脚本的兜底是紧接着 dispatch 一次**验证链**（`verify.yml` + `package.yml`，`workflow_dispatch`
    不受该限制），让 check 落在同一 commit 上；PR 正文会写明这一点。配了 token 则自动触发。
  - `DEP_AI_API_KEY`（可选，配 `DEP_AI_BASE_URL` / `DEP_AI_MODEL` 两个 var）。缺它**不算失败**：
    正文降级为「版本变化表 + 各包变更记录链接」，并显式写明降级原因——不把「没生成」伪装成
    「没有破坏性变更」。
- **生效时点**：`schedule` 只跑**默认分支**上的工作流文件，故本作业要等 dev→main 晋升后才开始
  周期运行；在那之前手动跑：`gh workflow run dep-upgrade.yml --ref dev`（与审计同款注意）。
- **判据自检**：版本比较（`1.9 < 1.10` 这类字符串比较会判反的洞）、类别判定、`dotnet`/`npm` 输出
  解析、csproj 改写、模型降级路径由 `tools/dep-upgrade.ps1 -SelfTest` 逐条证伪，并在 verify.yml 的
  gates 作业里固定执行（同 `check-cost.ps1` / `close-issues-on-dev-merge.ps1` 的做法）。

## GitHub 资源生命周期（audit-flywheel.ps1 B 组，2026-09-20 补齐）

| 查什么 | 阈值 |
|---|---|
| open issue 无里程碑/无标签| 即时 |
| 里程碑完结但无回顾 issue| 即时 |
| stale PR（审查队列积压信号）| 开放超 14 天未更新 |
| 已合并未删分支 / 无 PR 挂靠孤儿分支| 即时 |
| 飞轮断链：open issue 无任何 PR 引用（僵尸候选）| 超 7 天 |
| 标签使用口径：有标签但优先级不恰好一个（0 个或多于一个）| 即时 |
| 里程碑使用口径：批次型超一个 / 池型超一个 / 命名不符两式| 即时 |
| 评审口径：非 Draft PR 开放超 3 天零评审 / 打回后未在原分支返工| 即时 |
| PR 正文结构：非 Draft PR 缺模板节（关联 issue / 变更说明 / 自查清单）| 即时 |
| PR 分类完整：类型非一个 / 优先级非一个 / 无里程碑归属（与 issue 侧的里程碑与标签判据对称，#612）；**含 Draft**——草稿不豁免分类| 即时 |
| 开放**非 Draft** PR 的 head SHA 上零 check-run——合并前置条件③的「安静的空白」（paths-ignore 支已由 change-scan 终结 #590；栈式 base / 冲突态仍可能零记录，本判据把它变红灯，#626）| 即时 |

⚠️ **本表刻意不带检查项编号**：脚本内部的 `# B<N>` 是 `tools/audit-flywheel.ps1` 的实现标识，不在文档复述——
复述就是第二份拷贝，会随脚本增删检查项而漂移（#702 实测漂过 6 组，#683 同病）。要按编号定位检查项，
以脚本注释为准；文档只回答「查什么、阈值多少」。此约定由 `tools/check-rules.ps1` 的判据钉住。

⚠️ 生效前提：scheduled workflow 只在**默认分支**生效——dev 未合并进 main 期间 cron 不跑
（#697 实测：该阶段审计 0 次自动运行，分支生命周期检查从未点名过 closed-unmerged 的孤儿分支）。补救两条路：
audit.yml 已加 `push: branches: [dev]` 触发（dev 每次合并推进即补跑一次，#697 起）；dev 长期
不晋升时仍可手动触发：`gh workflow run audit.yml --ref dev`（或本地 `powershell -File tools/audit-flywheel.ps1`）。

**而且「手动触发」这条补救对某些文件是失效的（#714 实测）**：`workflow_run` 同样要求文件在默认分支；
更狠的是，**从未在默认分支存在过的工作流不会被 GitHub 注册**——`gh workflow list` 里查不到，
`gh workflow run <file> --ref dev` 也 404。`prune.yml`/`reclaim.yml` 正是这个状态：零次运行、
够不着（#611 拆分后只落在 dev，而 main 停在拆分前的旧工作流集）。
审计工具自身须注入验证（曾两例静默失效：gh 字段名写错、jq 括号反致 stderr 被吞）。

## 绿灯即回收：PR 失败 run 的即时回收（#574）

周期回收（prune.yml）按「创建时间 > 14 天 + 始终保留最近 30 次运行」清，对**失败 run** 太慢：
PR 一旦转绿，此前的失败 run 就没有消费方了——结论被绿 run 取代、日志失去诊断价值，却继续
占着私有仓 GitHub Free 的 500 MB 共享额度。实测（2026-10-10 盘点）：`failure` **735 条**、
`cancelled` 140 条，多数挂在后来已经转绿的分支上。

**机制**：`.github/workflows/reclaim.yml` 的 `reclaim` 作业 → `tools/reclaim-stale-runs.ps1`。
判定时刻不必另造触发器——**「验证链全绿」本身就是「此前的失败已无价值」**（同一 PR 的绿 run 与
它的旧失败 run 一一对应，写文件/定时器都做不到这种精确）。

触发方式（#611 拆文件后的改动）：原来靠 `needs: [build, build-test, gates]` 全 success，而
`needs` **跨不了工作流** → 改为 `workflow_run` 监听验证链两个工作流（`workflows: [验证, 打包]`，
匹配的是 **name**），**任一完成即醒**；作业内再查两个工作流在该 `head_sha` 上的最新 run 是否都
`success`——**后完成的那次触发**看到两个都绿才动手，先完成的那次跳过。顺序无关。
⚠️ 因此 reclaim.yml 的 `workflows:` 必须逐字对上被引工作流的 `name:`，改 name 会**静默失效**
（check-cost [6] 专门校验这一条）。

判据（**全部**满足才删；判据集中在脚本里，`-SelfTest` 逐条阳性对照）：

| 判据 | 排除什么 | 为什么 |
|---|---|---|
| run id ≠ 本次 run | 绿 run 自身 | 它是本机制成立的前提 |
| `workflow_id` ∈ **验证链白名单**（`-WorkflowFile verify.yml,package.yml`） | 白名单外的工作流的 run | 只碰验证链，不越界（如 weekly 的回收 run、release 的发布 run）。#611 前是"= 本次 run 的工作流"——拆文件后回收**自己**在 reclaim.yml 里，不显式传白名单就会退化成"只删自己的 run"（等于不干活）或"越界删别的" |
| 结论属失败类（`failure` / `cancelled` / `timed_out` / `startup_failure`） | `success` / `neutral` / `skipped` / 未结束 | **绿 run 是合并与审计的依据，本机制不得制造任何「洗白」**——红着合并的证据链不能被它抹掉（`cancelled` 是 `cancel-in-progress` 顶替下来的，同样无诊断价值） |
| `created_at` 早于本次 run | 更新的 run | 可能正被重跑或人工排查 |
| `pull_requests` 含本 PR 号 | 同名分支复用时别人的 run | 删 run 不可逆，宁可不删 |

**边界（如实写清）**：只删失败 run，`success` 一律保留；无 PR 关联的 run（主干 push、schedule）
不触发；回收失败不判 PR 红——作业级 `continue-on-error`，回收是配角，节点出口抖动丢掉一次回收可以
（下一次绿 run 还会来），但它绝不能把「PR 已绿」这个事实弄脏；PR 关闭后 GitHub 可能清空 run 的
PR 关联字段，那类 run **跳过不删**，交周期回收兜底。本仓 artifact 只产在 dev/main
（package.yml 的上传带 ref 判定），PR 上的 run 没有 artifact，故本机制回收的主体是**日志**。

**本地用法**（改判据必看）：

```powershell
powershell -ExecutionPolicy Bypass -File tools/reclaim-stale-runs.ps1 -SelfTest   # 判据阳性对照（每条排除理由各一例）
powershell -ExecutionPolicy Bypass -File tools/reclaim-stale-runs.ps1 -PullNumber <N> -CurrentRunId <run id> -DryRun   # 预演，不删
```

## 门禁逐道上报为 PR check（#603）

**问题**：十道脚本门禁原先塞在门禁作业的**一个 step** 里串行跑（拆文件前在 ci.yml），PR 的 Checks 列表
上只留一条 `gates`。门禁一红，从列表看不出是**哪一道**，必须点进 job 日志翻 `::group::` 分区——
门禁的原子信息被一个 step 的聚合结论吞掉了，而门禁数量只会越长越贵（八道 → 十道 → …）。代价落在
三处：① 人要看日志定位 ② auto-fix / 审计拿到同一个粒度，无法按道归因 ③ 历史红灯无法按门禁归类做趋势。

**机制**：`tools/run-gates.ps1` 收拢「清单 / 执行 / 上报」三件事：

- **清单**：脚本内的 `$GateCatalog` 是门禁清单的**唯一出处**（workflow 不再硬编码脚本路径；道数以它为准，文档不再复述计数——#683 教训）。
  新增门禁 = 往清单加一行；`-SelfTest` 会断言每条脚本真实存在，改名漏改清单即变红。
- **执行**：逐道串行、`::group::` 分区、退出码每次显式归零防串味——语义与改动前的内联 step 一致，
  只是从 workflow 搬进了脚本。
- **上报**：逐道用 Checks API（`POST /repos/{owner}/{repo}/check-runs`）建独立 check run，
  名为 `门禁/<短名>`，挂 `github.sha`（PR 事件下即 merge commit，与原生作业的 check 同源，
  故与它们并列出现在同一个 PR Checks 列表里），`output.summary` 带该道门禁的尾部输出。
  于是 `gh pr checks` 能按道归因，红在哪道一眼可见。

**三条边界**（如实写清，不装作比实际更强）：

1. **上报是配角**：上报失败只 `::warning::`，既不把绿门禁判红，也不掩盖红门禁——脚本退出码**只**
   由门禁自身的退出码决定。首个上报失败即熔断（不再试余下各道，避免白等 9×6s 并刷 9 条同样告警）；
   `-SelfTest` 覆盖结论映射、触发条件与采集面。
2. **summary 是摘要不是证据**：只收 PowerShell 6 号信息流（`Write-Host`）的尾部输出并截尾；
   直接写 `[Console]::WriteLine` 的输出**不进** summary（绕开了 PowerShell 流），但日志里照常可见。
   完整输出在 job 日志——保留期由 `check-cost` 管。
3. **权限最小 + 令牌形态**：`checks: write` 只加在 `gates` 作业级（作业级 `permissions` 是**替换**
   而非叠加，故 `contents: read` / `pull-requests: read` 必须重列）。check run 只能由 GitHub App
   令牌创建，用户 PAT 会得到 `403 You must authenticate via a GitHub App.`——故上报走
   `${{ github.token }}`；本地裸跑（无 `GH_TOKEN`）自动跳过上报，不会误发 check。

**本地用法**：

```powershell
powershell -ExecutionPolicy Bypass -File tools/run-gates.ps1           # 一键跑全部门禁（无 token 则不上报）
powershell -ExecutionPolicy Bypass -File tools/run-gates.ps1 -SelfTest # 判据阳性对照
```

> 另注（#596 同根因）：CI 的自定义 shell 模板下 `run: ./foo.ps1` 的退出码**到不了进程**
> （实测 `rc=0`——与 #596 的 `dotnet` 同形），故 verify.yml 里调本脚本的步骤写成
> `& ./tools/run-gates.ps1` + `exit $LASTEXITCODE`。模板级修法见 #596，本 PR 不吃这个坑。

## issue 闭环与回收（dev 流程下的 `fixes #N`，#109）

**问题**：GitHub 的 `fixes/closes/resolves #N` 只在提交落进**默认分支（main）**时才关闭
issue，而本仓库日常合并走 `dev`——关键字全是空转。实测（2026-09-22）：一轮合入 16 个 PR、
引用 12 个 issue，自动关闭 **0** 个。代价是"每次都得人工补关"，而人工补关不留痕，于是
积下**看不见的遗留**：工作早已在 dev 里、issue 却还开着（2026-10-01 复核到的
#185/#187/#188/#189 即此类）。

**机制**：`.github/workflows/close-issues.yml` → `tools/close-issues-on-dev-merge.ps1`。
PR 合入 dev 的**那一刻**，取 PR 正文 + 全部 commit message 里的关闭关键字，对应 issue 仍
open 时留言（写明 PR 与合并提交）并关闭。

- **判据与 `check-pr.ps1` [3]/[4] 同源**：门禁放行的集合，就是自动关闭的集合——认
  `fixes/closes/resolves #N`，不认「关联 #N」（关联是引用，不是修复承诺）。
- **唯一例外**：PR 未合并（被放弃而关闭）时不关任何 issue——**关闭 ≠ 合并**。
- **判据只写一份**：脚本的 `-SelfTest`（10 个固定用例、不联网）由 verify.yml 的 gates 作业每次
  执行。这条正则是"写坏看不出来"的一类——少一个字符的表现恰好是"今天没有要关的 issue"。
- **gh 调用带重试**（#484，2026-10-08 批 5 连红）：出口对 api.github.com 的秒级抖动
  （EOF / TLS 握手断开）由 `tools/gh-invoke.ps1` 统一吸收——3 次退避重试，且调用期局部
  降 EAP 绕开 PS 5.1 下 `2>&1` + EAP=Stop 把 gh stderr 升级为终止性错误的陷阱。
  瞬态不再一次即红；重试耗尽的持久失败仍红（可见，不静默）。

### 四种状态：遗留到底在哪

| 状态 | 含义 | 看哪里 |
|---|---|---|
| issue 开着，工作已合入 dev | **遗留态**：自动闭环没生效（或历史漏关） | 审计的 issue 闭环对账检查逐条列出，核对后补关 |
| issue 已关，工作只在 dev | 正常：修复已验收进 dev，随 dev→main 晋升发布 | 里程碑 + dev→main 晋升 PR 正文 |
| issue 已关，已在 main/发布 | 完全闭环 | release 记录 |
| issue 开着，代码里找不到 | 真待办：未实现，或 deferred（须注明解锁条件） | 里程碑 |

「已合入 dev、未发布」在本仓库是**正常**状态而非遗留——它只在 dev 长期滞留不晋升 main 时
才变成风险（用户拿不到修复）。该判据是 dev 落后 main 的量，不是 issue 的开合。

### 回收规则（同一件事的另一半：分支与工作树）

- **分支**：合并即删（远端 `git push origin --delete` + 本地 `git branch -d`）。已合并分支
  删除零风险——commit 已在 dev。合并路径现有**两重**自动删除（reclaim.yml 的 auto-merge 带
  `--delete-branch`、人工合并同款命令）；仍出现已合并未删说明存在绕过自动回收的路径，审计会点名。
  ⚠️ **仓库级 `delete_branch_on_merge` 已于 2026-10-23 关闭**（原为 `true`）：它分不清「工作分支」
  与「长期分支」，会让晋升 PR（`base=main / head=dev`）合并时把 **dev 删掉**，并静默把开放 PR
  改基到 main（#757 的杀伤链，2026-10-18 触发过一次靠人工兜回）。剩下的两重都作用在**本次合并的
  head 分支**上，关掉仓库级开关不影响日常回收。
- **「已关闭未合并」PR 的分支**（堆叠载体完成使命 / 方案弃用）：上述两重都管不到（#697）。
  审计的分支生命周期检查以「无开放 PR 挂靠」列出；逐条核对关联 PR 与 issue 状态——已被取代或方案弃用即删，
  仍待办则补 PR 挂靠。判据是**PR 状态 + 内容是否经他路落地**，不是"本地是否已合并"。
- **工作树**：`git worktree list` 里指向已合并分支的用 `git worktree remove` 移除（先
  `git worktree prune` 清登记）；删目录前先确认里面没有未提交内容。
- **Actions 资源**：`.github/workflows/prune.yml` 每周一回收缓存、运行历史、artifact
  三类。此前只回收前两类，artifact 无人回收——2026-10-07 盘点时积压 3.64 GB（额度 500 MB），
  并撞上账号计费拦截（#372）。改任何 `retention-days` 或 `upload-artifact` 都要回到本表登记。
- **孤儿分支**（无任何 PR 记录）：同分支生命周期检查口径，确认为废弃后再删。
- **例外 `origin/public` 暂不删**：它是已回收的 `repo-to-public.yml`（0 次运行，#418 删除）的
  镜像目标分支，承载历史开源快照；去留归 owner 决定。

### 审计兜底

自动闭环会因 token 权限、workflow 被禁用、脚本报错而**静默失效**——issue 闭环对账检查每周核对最近 30 个
已合入 dev 的 PR × 其关闭关键字 × issue 当前状态，"声明了关闭却还开着"即 finding。
（教训：闭环是异步动作，异步动作必须有对账，否则失败与"无事发生"无法区分。）

### 什么时候**不**该写关闭关键字

自动闭环只认关键字、不判完整性——正文写了 `fixes #N` 就等于承诺关闭该 issue。所以：

- **路线图 / 多期 issue**：只做了其中一期时写「关联 #N」，不要写 `fixes #N`。否则机制会把没做完的
  issue 关掉，用新的失真替换旧的失真。
- **「关联 #N」的语义是"引用，不承诺关闭"**——本仓库沿用 GitHub 惯例，只有 `fixes/closes/resolves`
  才算承诺（`check-pr.ps1` [3]/[4] 与自动闭环同用这一条）。
- **转述别人的关闭关键字时，不得让关键字与编号相邻**（#609）：复盘 / 规划类正文天然要引用历史提交或
  他人 PR 的关键字（"那个提交声明关闭了 #X，但它其实没修"），而自动闭环的正则
  `(?i)(?:fixes|closes|resolves)\s+#(\d+)` 扫**整份正文与全部 commit message**，**不区分承诺与转述**
  ——写一句"`abc1234`（fixes #439）"就足以在合入那一刻关掉 #439。写法：**要么不出现关键字**
  （「其提交信息声明关闭 #439、#440」），**要么让它与编号分处两处**。
  **这条是纪律、不是门禁**：承诺与转述的区分是语义判断，机械判不了；机制能做的只有"合入前把将被关闭的
  issue 清单摆出来"（#609 的可选后续）。**越守规矩的正文越容易踩它**——复盘与规划恰恰最爱引用历史关键字。

实测（2026-10-01）：dev 已合并的 PR 里，#136 被 PR #137 声明关闭、#163 被 PR #171 声明关闭，
两者都有未完成的验收项——这正是"把关键字当关联用"的代价。注意 issue 闭环对账检查只报"声明了却还开着"，
**不报"声明了但没做完"**：后者只能靠 review 时对照验收标准发现，机制兜不住。

实测（2026-10-10，按 #606 补齐各 PR 正文时）：#599 原正文有两处转述（`da7a452` 的提交信息、`7b78595`
的提交信息各声明关闭两个 / 一个 issue），按现行正则会在它合入 dev 时**凭空关闭三个它并没有修的 issue**
——已改写为"其提交信息声明关闭 #N"的不相邻形态；#601（规划类 PR）此前踩过同一形态并自行规避。
两次都是**人工发现**，规范里当时一个字都没有——本条就是那个缺口（#609）。

## 里程碑完结自动回顾（飞轮自动升级——批次层）

里程碑内所有 issue 关闭时（`open_issues == 0`），**必须创建一个回顾 issue**：

```markdown
### 回顾：<里程碑名>

1. 本批次中哪些操作靠人肉记忆？（应升为 CI 门禁）
2. 哪些规则写进了文档但没有被执行？（需加 CI 检查或改流程）
3. 新发现了什么类型的问题？（需建新映射规则？）
4. 下个批次要改进什么？（创建改进 issue）
```

自动化：周期审计（audit.yml）检测到完结里程碑无回顾 issue → 自动创建。

### 周期审计覆盖（audit.yml → audit-flywheel.ps1，每周一 02:23 UTC；发现缺口自动转 P2 issue）

- 磁盘一致性（复用 registry / i18n 门禁）+ GitHub 内容健康（issue 里程碑与标签、里程碑回顾、PR 年龄、Environments）
- **PR CI 红灯检测**：open PR 存在失败/未完成 check → finding（[FLY-6] 教训：#53/#55 红灯 9 小时无感知——门禁全部正常，断的是"红灯 → 注意力"的信号链）
- **测试命令一致性**：AGENTS.md ↔ `/test` 技能的 dotnet test 过滤参数（漂移曾致集成测试未经声明跑上桌面）
- **issue 闭环对账检查**：近 30 个已合入 dev 的 PR 声明的 `fixes #N`，对应 issue 仍开着 → finding（自动闭环静默失效或历史漏关）
- **AI 协作声明检查**：规则生效日（2026-10-09）之后新建的 open issue 缺「模型 / AI 工具」声明 → finding（缺了它，缺口无法按工具归因）
- **会话消耗声明检查**：PR 正文出现会话消耗声明（如「本会话 token 消耗」）却缺「缓存命中 / 未命中 / 输出」字段 → finding（只判字段面；数值真伪 CI 无会话 transcript、判不了，不假装能判，见 conventions.md）
- **测试命令一致性**：AGENTS.md ↔ `/test` 技能的 dotnet test 过滤参数（漂移曾致集成测试未经声明跑上桌面）
- **E2E 冒烟（仅 CI 环境）**：显式执行 `Category=Integration` 防套件腐烂——"显式跑"若无周期执行点必然腐烂；#32（test-mode + CI 接入）合入后由常规 CI 接管

## issue 模板与标签规范（#582，2026-10-10）

issue 是飞轮的入口，而入口此前没有机制守着：模板只是"摆着"（正文写成什么样都没人红）、
标签没有事实源（改标签靠人在 UI 上点）、「`deferred` 必须注明解锁条件」只是文档里的一句话。
本节是这三件事的规范与机制。

### 模板与「必须选择模板」

| 模板 | 类型标签 | 必需小节（模板 frontmatter 的 `required`） |
|---|---|---|
| 缺陷报告 `bug.md` | `bug` | 要解决的问题 / 复现步骤 / 期望行为 / 实际行为 / 环境 / AI 协作声明 |
| 功能需求 `feature.md` | `enhancement` | 要解决的问题 / 方案设想 / 验收标准 / AI 协作声明 |
| 重构与结构改进 `refactor.md` | `refactor` | 要解决的问题 / 重构范围 / 行为不变的证据 / AI 协作声明 |
| 文档与规范缺口 `doc-gap.md` | `documentation` | 缺口在哪 / 影响 / 修正方案 / AI 协作声明 |

两条建 issue 的路径，两套强制机制——缺第二套就等于没有强制：

| 路径 | 机制 | 强制力 |
|---|---|---|
| Web（网页新建） | `.github/ISSUE_TEMPLATE/config.yml` 的 `blank_issues_enabled: false` | 只剩模板可选，没模板就建不出 issue |
| API/CLI（`gh issue create --body`——**AI 会话的主路径**） | `close-issues.yml` 的 `issue-guard` 作业 → `tools/check-issue-template.ps1` | 正文未命中任何模板 → 打 `needs-template` 标签 + 留言指出缺哪几节 + **红灯**；补齐后自动撤标签并更新留言 |

为什么第二套必须存在：gh 的 `--template` 与 `--body`/`--body-file` **互斥**（实测 create.go：
`--template is not supported when using --body or --body-file`），而本仓 issue 绝大多数由 AI
会话以 `--body` 建——模板选择器一次都没走到过。也刻意**不用 issue forms**：form 的必填校验只
存在于 Web 提交那一刻，命令行路径同样吃不到，而 guard 要的"小节齐 + 有实质内容"反而能做得更严。

判据三条：

1. 正文含**某个模板**的全部必需小节（标题文本包含即可，级别不限：`## 复现步骤` 与 `### 复现步骤` 等价）；
2. 每个必需小节有**实质内容**——整行占位符 `（…）`、空复选框 `- [ ]`、空序号 `1.`、以冒号结尾
   没有值的行（`- 版本：`）、模板自带的 HTML 注释都不算填（"标题还在、底下全是空壳"是最常见的绕过形态）；
3. 命中模板后类型标签应齐全（一个都没有时自动补——`gh --body` 路径不会自动带标签；与模板冲突时留言提醒）。

- **判据只写一份**：必需小节写在模板 frontmatter 里，guard 读模板本身——模板加一节，判据自动跟。
- **自检进 CI**：`tools/check-issue-template.ps1 -SelfTest`（7 个正文用例 + 模板清单 + 选优函数）
  随 verify.yml 的 gates 作业执行。判据写坏的典型表现恰好是"今天没有不合规的 issue"，与真合规外观相同。
- **豁免**：机器人作者（`*[bot]`，自动化建的 issue 有自己的结构）；生效日（2026-10-10）之前
  创建的存量 issue 不追认（与「AI 协作声明」同一条纪律，免得一次补跑把历史 issue 全打成 needs-template）。
- **建 issue 前自检**：`pwsh tools/check-issue-template.ps1 -BodyFile <草稿.md>`（只判不写，不联网）。
- **别指望 `gh issue create --template`**：它与 `--body` 互斥（见上）。按上方小节写正文即可。
- ⚠️ **生效时机**：`issues` 事件的工作流文件由**默认分支（main）**读取（`schedule` 事件同理；
  `push`/`pull_request` 才用分支自己的文件）。所以本校验与每周的标签同步都要等 dev→main 晋升
  之后才开始自动跑；在那之前手工用：
  `gh workflow run close-issues.yml --ref dev -f issue_number=<N>`（或直接
  `pwsh tools/check-issue-template.ps1 -IssueNumber <N>`）、`pwsh tools/sync-labels.ps1 -Apply`。

### 标签体系

**单一事实源是 `.github/labels.json`**（分组 / 名称 / 颜色 / 描述 / 来源）。改标签**改文件**再同步，
不要在 UI 上点——UI 上点出来的标签没有任何东西认它。

| 组 | 标签 | 规则 |
|---|---|---|
| 类型 | `bug` / `enhancement` / `refactor` / `documentation` | 每个 issue **恰好一个**；由模板自带，guard 缺则自动补 |
| 优先级 | `P0` 致命 / `P1` 重要 / `P2` 改进 / `P3` 低 | 每个 issue **恰好一个**，建时定；缺了 guard 会留言提醒 |
| 状态 | `deferred`（显式延后：正文必须注明解锁条件）/ `needs-template`（机器自动打） | `deferred` 不注明解锁条件 → guard 留言；`needs-template` 补齐模板后自动撤 |
| 来源 | `dependencies` | Dependabot 与其替代流程的依赖升级 PR 专用 |
| GitHub 默认 | `duplicate` / `invalid` / `wontfix` / `question` / `good first issue` / `help wanted` | 本仓流程**不使用**，保留占位（登记在清单里，免得每次对账都报"多余"） |

机制：

- **同步与对账**：`tools/sync-labels.ps1 -Check`（对账：清单有仓库无 / 颜色或描述漂移 / 仓库有清单无，
  三类都 ERROR）、`-Apply`（幂等收敛：`gh label create --force`）。**清单外标签一律不自动删除**
  ——删标签会从所有 issue/PR 上消失，属不可逆动作，由人决定登记还是删除。
- **消费方两处**：`weekly.yml` 的 `labels` 作业每周 `-Check` → `-Apply` 收敛；`audit-flywheel.ps1` 的
  **标签漂移检查**只报"清单外标签"这一类（自动收敛不了、必须人看一眼的）。该检查的判断向 sync-labels 要
  `-Json`，不自己再写一份比对——**判据漂移都是从"第二份实现"开始的**。
- **与 dependabot.yml 的交叉校验**：依赖配置里 `labels: [...]` 引用的标签必须都登记在清单里。
  这条针对的正是本规范诞生时的真实漂移：三处引用的 `dependencies` 在仓库里**根本不存在**
  （2026-10-10 实测 15 个标签中无此项），依赖 PR 一个标签都没打上，而"无标签"类检查只看 issue
  ——**看不见 PR**。清单已补建该标签并同步到位。
- **自检进 CI**：`tools/sync-labels.ps1 -SelfTest`（清单不变量 + 6 个坏清单用例 + 比对函数 +
  dependabot 交叉校验，不联网）随 verify.yml 的 gates 作业执行。

## issue 回复与核对规范（回复出口清单，#682，2026-10-14）

入口有模板门禁（#582），出口此前没有：回复/处置 issue 时核什么、怎么写，只存在于会话约定里。
#680/#681 处置实测踩了四个坑——回复只有结论没有证据链（提出者难入手）、引文档只读半截把**已登记
的临时态**误报成新缺口（grep 截断漏掉 ⚠️「生效时机」段）、漏判重（与 #657 的重叠面没指出）、漏标签
与单一职责核查——本节把清单成文。与「GitHub 使用规范」同一条纪律：**判得了 / 判不了分开写**，
语义判断不假装被机器管住。

### 回复前五项核对（缺一不发；建 issue 前同样适用 ③④⑤）

| # | 核对什么 | 判据出处 | 判得了？ |
|---|---|---|---|
| ① | **模板与实质内容**：缺哪节、每节是否有实质内容 | `tools/check-issue-template.ps1`（离线 `-BodyFile` 只判不写；guard 未生效期用 `-IssueNumber` 手工补跑兜底，见上节 ⚠️「生效时机」段） | ✅ 机器判 |
| ② | **标签**：类型 + 优先级各恰好一个，缺了**提醒提出者补**（优先级是需求侧判断，回复方不代打）；`needs-template` 机器专属，**人不要手动动它** | 本文档「标签体系」/「标签使用规范」；issue-guard 的 nits 会提醒缺优先级 | ✅ 部分（类型与 `needs-template` 机器管；优先级靠提醒） |
| ③ | **重复性**：对照 open/已闭环 issue、PR、ADR 判重；近亲列对照表，写清「**已兑现 / 未做**」边界；同病复发引用前例再立新 issue | `docs/issue-dedup.md`（向量相似度提示）+ 人工搜索 | ⚠️ 判不了语义——dedup 只给相似度，「重复还是关联」是评审判断 |
| ④ | **单一职责**：一个 issue 一件事；验收面/改动面不同的多件事建议**拆 issue 或分批立项**（#657 批 1/2/3 惯例） | 本文档「PR 拆分指引」（一个 PR = 一个 issue 或一小批紧密相关的 issue） | ⚠️ 判不了（同 check-cost [6] 对「单一职责」的边界声明：粒度是评审判断） |
| ⑤ | **引文档防漂移**：引规范下结论前**读全节**（含 ⚠️ 注记 / 生效时机 / 兜底段）——grep 截断不算读过；发现文档与实况不符走「修复方法论」：先反查机制为什么没拦住，修机制再补内容 | 本文档「修复方法论」节 | ⚠️ 判不了 |

### 回复怎么写（证据链格式）

- **结论先行，证据跟上**：机器输出原文（命令 + 原样输出块）、逐条判据对照（哪个文件哪一节）、
  可点击文件链接（blob 全链——只写路径让人自己找，等于没给）；
- **给入手路径**：缺什么、补什么、补完怎么复检（命令可直接复制执行）；
- **机制不生效时写根因与兜底命令**：不许只丢结论或「请联系维护者」；
- **待澄清单列**：指代不明、配图失效、方案内在张力（「升级 / 合并 / 保留旧有」三种策略混写这类）
  逐条列出请提出者定夺，不混进核查结论里。

### 落地面

- `tools/rules.json` 的 `issue-reply-checklist` 条目：enforcement 空 + humanReason（回复语义质量
  机器判不了；已机械化的部分分别由 `check-issue-template` / issue-guard nits / `issue-dedup.yml`
  兜底）；同批补登记 `check-issue-template.ps1`（此前漏登记，check-rules [4/5] 可见）。

## GitHub 使用规范（标签 / 里程碑 / 评审 / 合并方式，#606，2026-10-10）

issue 与 PR 的每个判断都用 GitHub 的某个机制承载，而它们此前只有零散记录：标签是一张 4 行表、
里程碑是一句"按验收批次归拢"、评审（review）除飞轮图里的"指定 reviewer"一词外没有任何规范。
本节把四件事一次写清，并把**判得了 / 判不了**分开写——规范里混进"看着像有门禁"的条款，
比没有规范更坏（判不了的写明靠什么兜底，不是假装它被管住了）。

### 标签使用规范

**issue 与 PR 都要分类**：每个 issue 与每个 PR 都要有**恰好一个类型标签 + 恰好一个优先级标签**
（#612）。PR 的分类通常**继承它所关联 issue 的类型与优先级**——PR 是那个 issue 的载体，两边的分类
理应一致；纯规划 / 盘点类 PR 没有单一关联 issue 时，按其内容自评。

**PR 侧不引入的只有"评审标签"**：评审状态用 GitHub 原生 review 状态
（Approve / Request changes / Comment）表达，再叠一层 `needs-review` 之类就是给同一件事造第二个事实源。

| 组 | 标签 | 谁在何时打 | 适用范围与用法 |
|---|---|---|---|
| 类型 | `bug` / `enhancement` / `refactor` / `documentation` | 模板自动带（Web）——issue-guard（#582 落地的模板校验作业）缺则补；PR 侧由人或会话按关联 issue 打 | issue **与 PR** 各恰好一个；它回答"这是哪类缺口"，决定走哪个模板的验收形态 |
| 优先级 | `P0` / `P1` / `P2` / `P3` | 建 issue / 开 PR 时定 | issue **与 PR** 各恰好一个：P0 立即（阻断使用/丢数据）、P1 本批次必修、P2 可排期、P3 空闲时做；拿不准选 P2 |
| 状态 | `deferred` | 人 | **只属 issue**。显式延后，**正文必须注明解锁条件**；解锁后撤标签。它与优先级**并存**——延后不等于"不评优先级" |
| 状态 | `needs-template` | issue-guard（机器） | **只属 issue**。正文未命中任何模板时自动打，补齐后自动撤。**人不要手动动它**——手动撤掉会掩盖真实的模板缺口 |
| 来源 | `dependencies` | Dependabot / 依赖升级流程 | **只属 PR**（依赖升级 PR 专用）。它是"来源"不是"分类"——**不代替**类型与优先级 |
| GitHub 默认 | `duplicate` / `invalid` / `wontfix` / `question` / `good first issue` / `help wanted` | — | 本仓**不使用**，保留占位（登记在清单里，免得每次对账都报"多余"）。`good first issue` / `help wanted` 是刻意的：本仓不对外招募贡献者 |

五条用法纪律：

1. **清单与用法分开**：标签的**存在**（名称/颜色/描述/来源）以 `.github/labels.json` 为单一事实源
   （#582 落地，同步与对账脚本随之进 gates）——**改标签改文件，不要在 UI 上点**；本节管的是**用法**：
   哪条标签什么时候该打、什么时候不该打。
2. **优先级不多不少**：「两个优先级」不是"更重视"，而是没人能判以哪个为准；「没有优先级」等于排期
   时把它当不存在——**PR 队列尤其吃这一条**：没有优先级，十几条在飞 PR 排不出谁先看。
3. **改标签要能说清为什么**：标签是除 diff 之外的第二条分类信息，评审时它替人先做了一次过滤；
   改它等于改判断。
4. **PR 分类缺失与打错同罪**：PR 建出来就要分类（`gh pr create` 不自动带），别留到"以后补"——
   分类缺失时，PR 在队列与批次看板上就是黑箱（#612）。
5. **Draft 不豁免分类**：**「Draft 起步」豁免的是评审与正文结构，不是分类**——Draft 说的是"还没做完、
   不进正式评审"，与"这条活在队列里该排第几"是两件事。分类（类型 + 优先级 + 归属）在 `gh pr create`
   的那一刻就该齐，`--draft` 建出来的同样齐。**实测复发点**：#612 盘点给 13 条 open PR 补齐分类后
   新开的 PR 又有漏网（2026-10-10 实测 #619 建出时零标签零归属，而它正是 Draft）——缺口不在"知不知道
   要分类"，在"以为草稿可以先欠着"。

**类型标签的判定口径**（`documentation` 的描述含"规则缺 CI 检查"，与 `bug` 会重叠——先给规则，再给人判）：
**有可复现的错误行为 → `bug`**（哪怕根因正是"缺一道门禁"）；**只是缺检查 / 缺登记 / 缺文档，且当前
没有错误行为 → `documentation`**；结构改善而外部行为不变 → `refactor`；新增能力或体验改进 →
`enhancement`。**已存在的类型标签不因口径澄清而被追改**——改标签就是改判断，要有理由（上面第 3 条）。

**口径生效与存量补齐**：本节口径 2026-10-10 生效；生效当日对存量 open issue **一次性补齐**
（类型 + 优先级 + 批次归属逐条判过，2026-10-10 实补 25 条），同日对 13 条 open PR 同样补齐
（类型 + 优先级 + 归属，按"继承所关联 issue 的分类"逐条判过，见 #612）。此后新建的按规范走。
这与「AI 协作声明」的"存量不追认"不矛盾：那条补不上（产出模型无法追溯，编造等于用失真换绿灯），
这条补得上（分类是当下就能做的判断）。

**机械面**：审计的标签完备检查报"issue 无任何标签"、**标签使用口径检查**报"**issue 有标签但优先级不恰好一个**"、
**PR 分类检查**报"**PR 分类不完整**（类型非一个 / 优先级非一个 / 无归属）"——issue 与 PR 两侧对称；
类型标签与模板的一致性由 issue-guard 在事件层管。
**判不了**：优先级定得对不对、`deferred` 的解锁条件写得实不实、类型标签选得准不准——属判断，靠 review 看。

### 里程碑使用规范

**一个里程碑 = 一个验收批次 = 一次主人验收**（本仓语义，不是"版本号容器"）。里程碑分两类，
由命名前缀区分——批次是排期，池是分类：

| 类型 | 命名 | 开放数量 | 装什么 |
|---|---|---|---|
| 批次型 | `v<版本> <主题>`（例：`v1.2 飞轮加固`） | **恰好一个** | 当期要交付、要被主人验收的 issue |
| 池型 | `backlog <说明>`（例：`backlog 待排期`） | **至多一个** | 批次之外的真待办——跨多期 umbrella、待定夺的遗留。它是"**已分类但未排期**"，不是垃圾场；多个池等于把"没归类"换个地方藏 |

| 环节 | 规则 |
|---|---|
| 创建 | 批次开始时建；**建 issue / 开 PR 时即归类**——归属在那一刻决定（进当期批次，或进待排期池），事后补归属等于没人知道批次边界。**PR 同样归里程碑**（#612）：只归 issue 的话，批次看板上看不见"哪些还在飞" |
| 完结 | 批次型内 issue 全部关闭（`open_issues == 0`）即完结 → 建**回顾 issue**（见「里程碑完结自动回顾」节）→ 关闭里程碑。**池型没有"完结"这个事件**，也就没有回顾（里程碑完结回顾检查已按此前缀排除） |
| 与发布的关系 | 里程碑≠发布批次：它的 issue 先在 `dev` 闭环，随 `dev→main` 晋升才到用户手上——里程碑完结 ≠ 用户拿到（四种状态见「issue 闭环与回收」节） |
| 滞留 | 批次型已完结而 dev 长期不晋升 = 修复已验收但用户拿不到；这时该催晋升，不是开新批次 |

**为什么要有池型**（#608 裁定，2026-10-10）：里程碑归属检查要求每个 open issue 都有归属，而"批次型恰好一个"
意味着批次之外的活无处可去——只能二选一：塞进当期批次（污染"一次主人验收"的语义，批次越滚越大），
或留空（里程碑归属检查永久报，finding 被噪声化）。池把这两个诉求分开：**每个 issue 都有分类（里程碑归属检查满足），
但只有当期批次才是验收对象**。存量归类由此有了落点（2026-10-10 补齐时 #361 / #443 进池）。

**机械面**：审计的里程碑归属检查（open issue 无里程碑——进池也算有归属）、里程碑完结回顾检查（批次型完结但无回顾 issue，
池型已排除）、**里程碑使用口径检查**（批次型超一个 / 池型超一个 / 命名不符两式之一）。
**判不了**：某条 issue 该进当期批次还是池——那是排期判断。

### 评审（review）规范

合并是"点一下"，**评审不是**：它是飞轮里唯一由人给出的信号，也是唯一无法被 CI 替代的一环。

| 动作 | 语义 | 之后做什么 |
|---|---|---|
| Comment | 提问或建议，不阻断 | 逐条处置：**要么对应一个改动，要么对应一句理由**——两者都算处置 |
| Approve | 同意合并，**不等于 CI 已绿**（合并另有硬前置，见「合并前置条件」节） | 等 CI 跑完再合 |
| Request changes | 打回：**在原 PR 的原分支继续提交**，不换分支不换 issue | 返工后 push；打回记录留在原 PR 里——换分支会丢掉"要求改什么"的上下文 |

- **谁评审**：`.github/CODEOWNERS` 自动 request 仓库主人（`* @gozhhu`）；合并 = 仓库主人的最终确认。
- **指定时机**：Draft → Ready 才进入正式评审（Draft 不拉 reviewer）——时机属纪律，CI 判不了。
- **评审对照什么**：issue 的验收标准**逐条** + PR 模板自查单 + 「能力 ↔ 文档 映射表」反查。
  逐条对照是重点：issue 闭环对账检查只能报"声明了关闭却还开着"，报不出"声明了但没做完"。
- **与 auto-fix 监控的配合**：review 评论会自动唤醒发起 PR 的 AI 会话（`address_comments`），
  会话据此继续修——评论不是挂在那里的待办清单，它是触发返工的输入。
- **评审不用标签**：三种状态 GitHub 原生可查（`gh pr view --json reviews,reviewDecision`），
  另加 `needs-review` 之类标签会产生第二事实源。（注意这只说"评审不用标签"，**不等于 "PR 不分类"**
  ——PR 的类型/优先级/归属见「PR 属性面」，那是分类，不是评审态。）

**机械面**：审计的**评审口径检查**（非 Draft PR 开放超阈值仍零评审 / 被打回后未在原分支返工 / PR 带类型或
优先级标签）。
**判不了**：该不该 Approve、review 认不认真——那是人的判断；机制只保证"没人评的 PR 会被看见"。

### PR 属性面（PR 该有什么、刻意不有什么）

2026-10-10 盘点（#606）撞上过一次**规范把现状当约定**的教训，也是本节存在的原因：当时的规范写着
"PR 不打标签"，依据只是"历史 100 个 PR 中 0 个挂过"——而那是**缺口**，不是约定。13 条 open PR
因此两项皆无：类型、优先级、归属一个都没有，队列排不出优先级、批次看板上看不见在飞的活。
**#612 已反向修正**：PR 与 issue 同款分类。下表是当前口径。

| 属性 | 规定 | 为什么 | 判据 |
|---|---|---|---|
| 标签 | **与 issue 同款分类**：一个类型标签 + 恰好一个优先级标签。`dependencies` 是"来源"不是"分类"，**不代替**两者。**Draft 同样适用** | 队列要能排优先级；批次看板要能看出哪些还在飞——PR 没有分类就是黑箱 | **PR 分类检查**（含 Draft） |
| 里程碑 | **与 issue 同款归属**：归当期批次或待排期池（见「里程碑使用规范」）；通常继承所关联 issue 的归属。**Draft 同样适用** | PR 不在看板上，批次就只剩半张真相 | **PR 分类检查**（含 Draft） |
| 评审 | **必须有**（三态语义见上节） | 它是唯一无法被 CI 替代的一环 | 评审口径检查（零评审 / 打回未返工） |
| 正文 | **模板三节齐全**：`## 关联 issue`（含 `fixes/closes #N`）· `## 变更说明` · `## 自查清单` | 正文是验收依据，缺节 = 主人看不到全貌 | **PR 正文结构检查**（非 Draft 起判） |
| 状态 | **Draft 起步**；自测通过 + CI 全绿才转 Ready | Draft 不进正式评审；红着转 Ready 等于把未验过的东西拉进评审队列 | 红/未完成由 CI 红灯无消费检查报（对全部 open PR）；"何时转 Ready"判不了（客户端行为） |
| auto-fix 监控 | 发起它的会话必开 | 见「开 PR 后」节 | 判不了（客户端能力） |

**Draft 的豁免边界（逐条写明，别让"草稿"变成一个笼统的免检牌）**：Draft 只豁免**评审**（评审口径检查）与
**正文结构**（PR 正文结构检查）——这两项的前提是"已经进入验收"，而 Draft 的定义就是还没到那一步。**分类与归属
（PR 分类检查）不在此列**：一条 Draft PR 同样占着队列的一个位置、同样属于某个批次，看不出它的类型与优先级，
主人照样排不出先看谁。豁免面写在这里而不是靠读者从各判据反推——**"哪条判据含 Draft"本身是规范的一部分**
（#619 实测的漏网点正是"以为草稿整体免检"）。

**刻意不用的只有"评审标签"**：评审状态用原生 review 状态表达（三态语义见上节），再叠 `needs-review`
之类就是给同一件事造第二个事实源。**这跟"PR 不分类"是两件事**——前者是"别造第二事实源"，
后者只是缺数据。

**为什么正文结构值得单列一条判据**：它是这张表里唯一"机械可判、却此前没人看"的一项——
`check-pr.ps1` 只认正文里的关键字（`[1]` 关联、`[3]`/`[4]` 与 commit 对账），不认结构；于是
**缺「关联 issue」节、缺「自查清单」的 PR 一路开到今天**（2026-10-10 实测：#553 非 Draft，已被 PR 正文结构检查报出；#599 同为缺节结构但仍是 Draft，按定义不判）。关键字与结构是两件事：前者防断链，后者防
"主人拿不到验收依据"。**判的是"有没有这一节"，不是"标题抄得准不准"**——标题文本包含即算，级别不限，
`变更记录` 这类同义标题也认（与模板校验同口径；实测 #601 用「变更记录」，被严格正则误报过一次）。

**判不了但要说清**：转 Ready 的时机、reviewer 是否已指定（CODEOWNERS 会自动 request）、
监控是否开启——三条都是客户端动作，写进本表只为让"谁负责"明确，不假装有门禁。

### 合并方式建议

- 大批次 PR（含返工吸收的 merge commit、多 issue）：**merge commit**——保留全程叙事与提交边界
- 单 issue 小 PR：**squash**——线性历史，一 issue 一提交
- 无论哪种：提交信息保留 `fixes #N` / `Closes #N`（squash 时写在 squash 信息里）

## PR 拆分指引

**原则**：一个 PR = 一个 issue 或一小批紧密相关的 issue。生命周期越短，正文越不会过时，审查越精准。

| 议题类型 | PR 规模 | 分支命名 |
|---|---|---|
| 单 bug 修复 | 1-3 个提交 | `fix/#N-描述` |
| 单功能 / 单改进 | 3-10 个提交 | `feat/#N-描述` |
| 一批相关重构 | ≤10 个提交，里程碑归组 | `refactor/#N-描述` |
| 飞轮冷启动（仅首次） | 不限（特例，此后不再有） | — |

**打回返工与拆分的关系**：主人打回 = 在原 PR 分支返工（不换分支）；如果打回原因是"这个 PR 太大了拆一下"，才另开新分支拆分。

**堆叠 PR 纪律**（[FLY-6] 与 #34 两条教训合并）：
- **基底 PR 必须 CI 全绿**再叠新层——红灯意味着审计/门禁有话说，先消费信号再继续；红链上叠新会把断链埋进更深的堆栈。
- **基底选 `dev`**（日常开发），不要选 `main`（除非是刻意的 dev→main 晋升 PR，正文须列出携带的全部 `fixes #N`）。
- **每层正文都要提及下层历史里的全部 `fixes #N`**（check-pr.ps1 [3] 按 commit 历史机械比对）。
- **从叠加链上新开独立议题的分支时，禁止从链顶切**——会继承整条链的 fixes 历史导致正文误报；应 `git rebase --onto origin/dev <链顶commit> <新分支>` 摘到 dev 基线上（实例：#34 曾因此红灯后改基修复）。

**分支生命周期（队列深度控制）**：
- 分支的终点是合并后删除。**仓库级自动删已关**（2026-10-23，`delete_branch_on_merge=false`）——它会在晋升 PR 合并时连带删掉 dev。改由 reclaim.yml 的 auto-merge 与人工合并命令里的 `--delete-branch` 承担，两者都只作用于本次合并的 head 分支。已关闭未合并的分支不在此机制覆盖范围，见「回收规则」节。
- **队列深度阈值**：开放未合并 PR ≥ **8** 时，后续同域工作不再新开分支/PR，改为向最近的同主题 PR **追加 commit**（正文同步更新）——分支数与审查队列一起受控。
- 叠加链例外：依赖性叠加（下游依赖上游代码）不受阈值限制，但每层 PR 正文必须提及下层 commit 历史里的全部 `fixes #N`。
- 本地卫生：远端分支删除后随手 `git branch -D` 本地副本；已合并分支删除零风险（commit 已在 dev）。
- 实例（2026-09-20）：分支一度 14 个 = 11 开放 PR（AI 产出速率 >> 合并速率，叠加链每层一分支放大）+ 已合并旧分支未删 + 本地副本堆积。
- 分叉代价（同日实例）：叠加纪律文本落在未合并的 #34 链上，导致 #37（dev 基线）找不到锚点——多条链各自改同一文档，合并顺序敏感、易漂移。规则：**仓库流程类文档改动尽量走 dev 基线独立小 PR**（它改动的是所有人共用的地板）。

## 合并 = 仓库主人的最终确认（核心语义）

- **合并前一切皆提案态**：分支上的代码、测试、文档都只是"提议"，不存在"已完成"——issue 保持 open，`fixes #N` 在**合并进 dev 时**由 `close-issues.yml` 闭环（进 main 为晋升，同样认关闭关键字；见「issue 闭环与回收」节）
- **合并的前置是 CI 已跑完且全绿**（见「合并前置条件」节）：review 通过 ≠ 可以合并；checks 还在跑就合，等于把没验过的东西钉进地板
- **打回返工是常态，不是异常**：仓库主人有权对任何 PR 要求返工；返工 = 在**原分支**继续提交后重新 push，不换分支不换 issue
- 协作者（不负责合并的一方）的自我定位：交付的是"待验收提案"，收到返工意见是正常工作流的一环

## 各环规范

| 环 | 规范 | 落点 |
|---|---|---|
| issue | 异步单独操作，禁止与代码提交捆绑；**必须按模板填写**（模板表见「issue 模板与标签规范」节：必需小节齐 + 有实质内容 + 模板自带验收标准，否则 issue-guard 打 `needs-template` 并留言指出缺哪几节）；**创建即归类**（当期批次或待排期池，见「里程碑使用规范」）+ **打一个类型标签 + 恰好一个优先级标签**（「标签使用规范」）；**正文写明产出它的模型与 AI 工具**（「AI 协作声明」节，模板已带，缺节即判不合规）；**回复/处置走「issue 回复与核对规范」五项核对 + 证据链格式** | `.github/ISSUE_TEMPLATE/`（+ config.yml 禁空白）+ `tools/check-issue-template.ps1` || 分支 | `feat/#N-xxx` / `fix/#N-xxx`（类型前缀白名单见「分支落点与 PR 生命周期」节），**从 dev 切**（日常开发合入 dev，稳定后 dev→main PR 最终验收）；**base 落点与命名由 `check-pr.ps1` [5]/[6] 机械校验** | `docs/workflow.md`（分支落点节）+ `tools/check-pr.ps1` |
| 实现 | AGENTS.md 红线（i18n/日志/命名空间/巨文件拆 partial） | `AGENTS.md` |
| 测试 | 分层：**单测**（tests/SideDesk.Tests，默认跑）/ **TestKit**（tests/SideDesk.TestKit，共享基建：TempEnv/WaitFor/ProcessHost（`--test-mode` 会话隔离数据目录 `--test-dir` + `--test-with-bars` 窗口级，见 ADR-0004；#707 起动态端口 + 进程归属标记，不再无差别杀 SideDesk）/WindowProbe（Z 序/topmost 断言+取证 Dump）/FakeGameWindow（模拟全屏游戏，issue #35 全屏让位 E2E）/E2e.Run+E2eSession+LogTail+FailureCapture（E2E 场景入口·真进程统一会话·日志等待通道·失败取证落盘，见 docs/observability.md「测试观测通道」）/E2eScheduler（多会话调度锁，#707））/ **集成测试**（tests/SideDesk.IntegrationTests，Trait=Integration；**集成/E2E 一律经 E2E 服务跑**（红线 12：#744——`tools/e2e-service/` + `tools/invoke-e2e-service.ps1`，见「E2E 测试执行」节；禁止本机直跑；CI 的 `build-test-integration` 为非桌面 runner，属例外）；**阶梯③（真 Windows）远程触发入口** `tools/e2e-service/`（环回 HTTP E2E 测试服务）+ `tools/provision-e2e-service.ps1`（guest 供给，见「新开一个工作流的清单」第 1 条阶梯③））；路径缝隙：五类 `internal DirOverride`（ADR-0003）；InternalsVisibleTo 已配；**运行结论判定见下「测试运行判定」** | `tests/`、ADR-0003/0004 |
| 文档 | 单文件单主题；行为变化同步对应篇目 | `docs/INDEX.md` |
| 提交 | 中文 conventional commits + `fixes #N`（dev 流程：合并进 dev 时由 close-issues.yml 先闭环；进 main 亦自动关）；**PR 正文也必须用 `fixes/closes #N` 列出全部应关 issue**（合并时以 PR 正文为关闭依据）；**每次 push 到已开 PR 的分支后同步更新 PR 正文变更说明**（过时的正文 = 主人看不到真实全貌） | `.github/PULL_REQUEST_TEMPLATE.md` |
| PR | 验收载体：模板自带自查单；CODEOWNERS 自动 request 仓库主人（**生效前提：CODEOWNERS 已进默认分支**——在那之前的 PR 需手动 `gh pr edit N --add-reviewer gozhhu`）；**Draft 起步**（方向先可见、不进正式评审），自测 + CI 绿后转 Ready 并指定 reviewer（时机属纪律，CI 判不了）；**三种 review 状态与评论处置见「评审（review）规范」节**；**PR 与 issue 同款分类**（一个类型 + 恰好一个优先级 + 归批次或池，**Draft 不豁免**，见「PR 属性面」）；**正文三节齐全（关联 issue / 变更说明 / 自查清单，PR 正文结构检查判）**；**保持小而短命**——大批量拆批次 PR，合并周期越短正文越不易过时 | `.github/PULL_REQUEST_TEMPLATE.md` / `CODEOWNERS` |
| CI | 验证与打包拆成两个工作流（#611 单一职责）：`verify.yml` 跑下面这些 + `package.yml` 出包；十六道脚本门禁（check-i18n / check-registry / check-style / check-wiring / check-ui-decoupling / check-theme-coupling / check-ui-yaml / check-module-manifest / check-silent-catch / check-cost / check-rules / check-naming / check-complexity / check-domain-direction / check-antipattern / check-ps1-encoding）——由 `tools/run-gates.ps1` 统一执行**并逐道上报为 PR 的独立 check**（`门禁/<短名>`，#603，见「门禁逐道上报为 PR check」节）+ 单测 / Release / 国际版构建 / TS 边车（tsc + node --test）/ **PR 联动审计**（check-pr，仅 PR 事件；gh 调用与「检测代码变更」的 API 调用均带重试，#484；产物上传带失败重试，#488） | `.github/workflows/verify.yml`（README 徽章） |
| 合并 | **仓库主人最终确认**；可打回返工（原分支继续提交）；**前置：CI 已跑完且全绿**（见「合并前置条件」节） | — |
| 发布 | 三环境：`v*-beta*`→staging（不签/prerelease）；`v*`→production（签名/正式条目）；生产审批门=Environments（待管理员启用） | `.github/workflows/release.yml` |
| 依赖 | nuget/npm 版本升级走自研链（`dep-upgrade.yml` 的 deps 作业 → `tools/dep-upgrade.ps1`，滚动 PR + 变更说明，判据由 `-SelfTest` 兜底）；安全告警与 Actions 版本仍归 Dependabot。详见「依赖升级环（#426）」节 | `tools/dep-upgrade.ps1` + `.github/dependabot.yml` |
| 贡献 | PR 界面自动展示贡献指引 | `CONTRIBUTING.md` |

### 测试运行判定（#660）：汇总行全过后的宿主崩溃不判测试失败

`run-wine.sh` 的退出码是两档 .NET 作业的唯一结论来源，但**退出码非零 ≠ 测试失败**。Wine 下实测存在
「用例全过、测试主机随后在 socket IO 完成回调里崩」的情形（#660：汇总行明写 `已通过! - 失败: 0，通过: 900`，
紧接着 `wine: Unhandled exception 0xe0434352` → 落盘退出码 1 → PR 无辜转红）。

**判据只写一份**：`tools/tests/assess-test-run.ps1`（纯函数，`-SelfTest` 不联网自检 18 个内置样例）。
把「vstest 汇总行 + 进程退出码 + 中止标记」机械映射成七种结论：

| 结论 | 条件 | 退出码语义 |
|---|---|---|
| `clean-pass` | 汇总行全过（失败 0、账目齐、无中止标记）+ 退出码 0 | 照常 |
| `test-failed` | 汇总行失败数 > 0 | **照常判红**（即便退出码 0） |
| `all-passed-then-host-crash` | 全过（失败 0、通过 > 0、账目齐、**无中止标记**）+ 退出码非 0 | **归 0**，打 `::warning::`——整轮跑完了，崩在收尾之后 |
| `run-aborted` | **有中止标记**（测试主机崩溃 / vstest 主动中止） | 强制非 0 |
| `incomplete-run` | 账目不齐（失败+通过+已跳过 ≠ 总计） | 强制非 0 |
| `empty-run` | 汇总行总计为 0 | 强制非 0（一条用例都没跑，不放行） |
| `no-summary` | 找不到汇总行 | 保持原退出码（构建调用/真挂死/被 timeout 杀） |

⚠️ **为什么必须先看中止标记**（实测 run `38816542227` / PR #712）：汇总行的「总计」是
**已完成数、不是发现总数**。单测全量约 1875 条，那次只跑 **1123** 条就崩，汇总行却写
`失败: 0，通过: 1123，总计: 1123`——自洽到**账目核对恒真、拦不住**。不看中止标记就会判
`all-passed-then-host-crash` 归 0，把 750 条没跑的用例静默吞成假绿。当时是 verify.yml 的
`min_total=1500` 护栏兜住的，**不是判据本身**——判据必须自己挡住这一类。

**账目核对**（失败+通过+已跳过 == 总计）挡的是「汇总行自身残缺」；挡不住上面那种
「整轮被截断但汇总自洽」，那是中止标记的职责。两道都要。

`run-wine.sh` 只取它的结论（细节 9）；**pwsh 缺失或自检不过时 fail closed**——不给结论、
保持原退出码，绝不让腐烂的判据静默放出假绿（本仓对假绿敏感，见 #596/#597）。

本地自检：`pwsh -NoProfile -File tools/tests/assess-test-run.ps1 -SelfTest`

## 功能接线闭环（新功能必须有消费方，#459）

背景：2026-10-07 审计捞出 16 个「后端落地、前端无入口」缺口（#430–#445），根因是登记了身份却没人追问消费方。闭环分三层，抓力不同：

| 层 | 机制 | 抓什么 |
|---|---|---|
| 门禁（自动） | `check-registry.ps1` [9] 孤儿检测：registry.services 类全库（src+plugins）零外部引用 = ERROR；存量豁免在 `tools/wiring-baseline.json` 棘轮（只减不增，每条须挂 issue 或写明处置方向） | 零引用真孤儿（#430 形态） |
| 规范（评审） | 用户可达的新功能，PR 必须含 ① 消费入口（UI 入口 / MCP 工具注册 / CLI——程序化入口也算）② IntegrationTests 冒烟（零打扰基建模板：`AIChatAgentE2ETests`，见 docs 之「UI 组件化」与 IntegrationTests 既有样板） | 接线遗漏与半接线（#431/#432/#434 形态——机械不可判，靠自查+评审） |
| 豁免（登记） | 合法无 UI 的后台服务（生命周期消费/定时任务）登记 wiring-baseline.json 并写明「谁在什么时机消费」 | 误报控制；豁免表不是垃圾场 |

新服务接入顺序：**先想入口再写实现**——实现 PR 里入口和实现一起落，或拆两个 PR 但入口 PR 先行挂 issue。

## CI 失败处置：归因建档，不只是重跑（2026-10-10 定规，#576）

CI 红的时候，默认动作是「重跑一下看看」。这条规范要对抗的正是这个默认——**归因不落进可追踪的地方，同一个病因就会被反复重新发现**。

**实测教训**：2026-10-10 一天之内，「DKY 节点缺 `gh`」这一条病因先后在 #560、#566、#571 三个 PR 上各撞一次，每次都要重新读日志、重新定位到 `check-pr.ps1:29`——因为第一次发现时只留在了某个会话的上下文里，而 `audit-flywheel.ps1` 只能看到「PR 带红灯合并」，看不到「红灯是什么、是否已知」。

### 三件事，缺一不可

**① 归因**——读失败日志，判定类别：

| 类别 | 判定 | 处置 |
|---|---|---|
| 本 PR 引入 | 失败步骤碰到本 PR 改动的文件或逻辑 | 当场修，不走本流程 |
| 已知病因复发 | 与某个 open issue 同因 | 走 ② 的「同因」分支 |
| 全新病因 | 两者都不是 | 走 ② 的「新因」分支 |

**② 查重**——建 issue **之前**先搜（`gh issue list --search "<关键词>"`），判定是否与既有 issue 同因：

- **同因 → 在已有 issue 上追加回复**，附本次证据（PR 号、节点名、失败原文、时间）。**不开新 issue**——重复 issue 会让「同一病因的实例数」失真，也让检索结果被稀释。
- **新因 → 开新 issue**，正文里链接相临近的 issue。

**③ PR 留回复**——无论走哪条，都在**该 PR 上**留一条评论，写明归因结论 + 指向的 issue。理由：

- 后来者看 PR 就知道这红灯是已知问题还是本 PR 的问题，不必重读 CI 日志；
- 病因修复后，能顺着 PR 上的链接找到所有受影响、等待解除的 PR。

**但不要重复刷屏**：同一个 PR 上**同一病因**再次出现时，不必再留一条同内容的评论——首条已经覆盖，重复只会把有效信息淹掉。只有**病因发生变化**（或新增了别的病因）时才补评。判据是「这条评论能否让读者得到首条没有的信息」，而不是「又红了一次」。

（这条是从实践里补的：同一天里同一个 PR 可能因同一基建病因红三四次，机械执行「每次都留评」会让 PR 评论区长满无差别副本，反而伤害本规范想要的可回溯性。）

### 为什么不做成门禁

判定对象是「会话有没有做归因」这个**动作**，不在代码仓库里，CI 无法机械判定。故登记进 `tools/rules.json` 时标为**人工兜底**（见该条目的 `humanReason`）。

与 auto-fix 的关系：auto-fix 管「CI 红了自动唤醒会话」，本规范管「唤醒之后必须留下什么」——同一环的触发端与归档端。

## PR 自查清单

- [ ] 新逻辑有对应测试（`dotnet test` 全绿）
- [ ] **新功能已接线**：有消费入口（UI/MCP/CLI），用户可达功能带 Integration 冒烟（#459 接线闭环）
- [ ] 用户可见文案走了 i18n 流程（keymap → gen-dicts → 补译）
- [ ] 日志用 RuntimeLog（禁止新增裸 Debug.WriteLine）
- [ ] **改动触发了「能力 ↔ 文档 映射表」的哪一行？对应文档已同步**
- [ ] **本 PR 若出现过 CI 红灯**：已按「CI 失败处置」归因，并在 PR 上留了回复（同因追加到已有 issue / 新因建档，均需指名）
- [ ] **已为该 PR 开启 auto-fix 监控**（`ccd_pr` 的 `set_monitor`，`auto_fix: true` + `address_comments: true`）——见「开 PR 后」节
- [ ] 提交信息含 `fixes #N`（或说明为何无关联 issue）

## 本地等价命令（提交前自查 = CI 同款门禁）

```powershell
dotnet test SideDesk.slnx -c Debug
dotnet build SideDesk.slnx -c Release
dotnet build src/SideDesk/SideDesk.csproj -c Debug -p:ApiRegion=en
powershell -ExecutionPolicy Bypass -File tools/run-gates.ps1           # 门禁一键跑（清单唯一出处；本地无 GH_TOKEN 则不上报 PR check）
powershell -ExecutionPolicy Bypass -File tools/i18n/check-i18n.ps1   # exit 0 才算过（ERROR/WARN 零容忍）
powershell -ExecutionPolicy Bypass -File tools/check-registry.ps1     # exit 0 才算过（双向孤儿检测；2026-10-02 起含 UI 层与 ADR 索引，段数以脚本内编号为准）
powershell -ExecutionPolicy Bypass -File tools/check-style.ps1        # exit 0 才算过（UI 视觉：主题键对称 + 资源键存在性）
powershell -ExecutionPolicy Bypass -File tools/check-wiring.ps1       # exit 0 才算过（接线：随包资源进包 + WebView2 宿主释放登记）
powershell -ExecutionPolicy Bypass -File tools/check-ui-decoupling.ps1  # exit 0 才算过（UI 解耦：巨类冻结 + 类聚合行数 + 领域扇出 + 计数只减不增，领域清单 docs/domains.json）
powershell -ExecutionPolicy Bypass -File tools/check-theme-coupling.ps1  # exit 0 才算过（皮肤耦合：骨架↔皮肤硬编码视觉值只减不增）
powershell -ExecutionPolicy Bypass -File tools/check-ui-yaml.ps1      # exit 0 才算过（YAML 声明：节点/令牌/预设白名单 + 样式聚合 lint G7）
powershell -ExecutionPolicy Bypass -File tools/check-module-manifest.ps1  # exit 0 才算过（模块清单：plugin.json 能力与图标声明一致性）
powershell -ExecutionPolicy Bypass -File tools/check-silent-catch.ps1    # exit 0 才算过（无痕 catch：无诊断的 catch 只减不增，基线 tools/catch-baseline.json）
powershell -ExecutionPolicy Bypass -File tools/check-issue-template.ps1 -BodyFile <草稿.md>  # 建 issue 前自检：正文是否按模板填（-SelfTest 不联网自检判据）
powershell -ExecutionPolicy Bypass -File tools/sync-labels.ps1 -Check    # 标签清单对账（-Apply 同步，-SelfTest 自检清单不变量）
powershell -ExecutionPolicy Bypass -File tools/tests/cleanup-test-processes.ps1  # 可选：测试后回收残留进程（MSBuild 节点/构建产物实例）
```

## 建议（需仓库管理员操作）

- 分支保护：main 禁 force-push、要求 CI 通过才能合并
- 配置 secret `VPK_SIGN_PARAMS` 启用发布签名（未配置时出未签名内测包）
