# open issue 盘点与实现计划（2026-10-10）

**性质：快照，不是长期维护文档。** 本文件记录 2026-10-10 这一刻的 23 个 open issue 与 12 个 open PR 的对应关系、实施批次与依赖，供排批次与将来的会话对照。下一轮盘点另出文件（或就地更新本文并改日期），不要把它当成实时看板——实时状态看 GitHub。

**产出**：Claude Sonnet 5 ／ Claude Code（定时任务 `gitub-issues-open-pr`）。承载 PR 为纯规划 Draft（无代码改动），实现按下方批次另开分支。

## 一、总览

| 维度 | 数 | 说明 |
|---|---|---|
| open issue | 23 | 其中 9 条无任何 PR 引用（审计 飞轮断链检查的僵尸候选） |
| open PR | 12 | Draft 7 ／ Ready 5；3 条为堆叠 PR（#573→#571、#578→#573、#593→#591） |
| 本次新开 PR | 1 | 只承载本计划，不含实现 |

**队列深度约束**：`docs/workflow.md`「分支生命周期」规定——开放未合并 PR ≥ **8** 时，同域工作不再新开分支，改为向最近的同主题 PR 追加提交。当前 12 条已越线，因此**本会话不新开任何实现分支**；实现按「七、批次与排序」在队列回落到 8 以下后开分支，或并入同类在飞 PR。

**查重结论**：用 `gateway/src/dedup/cli.ts scan`（`local` 档，阈值 0.52）扫全部 open issue——**未发现重复簇**。注意该档只抓词面重合，对「同因不同词」近乎零分（见 `docs/issue-dedup.md` 能力边界），此结论不能替代人工判断；本次人工核对发现的同因条目列在「六、关键发现」。

## 二、已有在飞 PR 承载（12 条，不新开 PR）

合并才闭环（`docs/workflow.md`「合并 = 仓库主人的最终确认」），下面这些**不因本计划而关闭**。

| issue | 主题 | 承载 PR | PR 状态 | 剩余 |
|---|---|---|---|---|
| #426 | 自研依赖升级链（人工摘要） | #572 | Draft（关联，非 fixes） | 第 2 条验收里的「自有模型生成变更摘要」部分（PR #572 正文自称仅差此项） |
| #549 | win-ci 坏节点 + 零 Windows 依赖作业未迁 Linux | #553 | Ready（关联） | 代码半边随 #553；池侧（摘标签/修出口）属运维 |
| #565 | check-registry 孤儿基线过期 | #566 | Ready | — |
| #567 | CI 审查维度扩充（四道质量门禁） | #573 | Ready（堆叠 base=`feat/570-rules-consistency-gate`） | — |
| #570 | 规范 ↔ 门禁一致性机制 | #571 | Ready | — |
| #575 | dsh 权限确认未接线 | #580 | Draft | — |
| #576 | CI 失败必须归因建档 | #578 | Ready（堆叠 base=`feat/567-quality-gates`） | — |
| #582 | issue 模板与标签规范体系 | #587 | Draft | 存量 23 条的标签/里程碑补挂（属仓库配置，非 PR 内容） |
| #584 | Wine 下 AIChatAgentE2ETests 必红 | #591 | Draft | — |
| #592 | Agent 会话持久化/恢复（#361 第 4 条） | #593 | Draft（关联，第一批） | 宿主 `AgentSessionStore` + 会话列表/恢复 UI |
| #596 | build-test 吞掉退出码（假绿） | #600 | Draft | — |
| #597 | 测试替身未同步接口成员 | #599 | Draft | 与 #600 内的替身改动**内容重复**，落地时任选其一 |

## 三、需要实现、当前无 PR（6 条）

每条给出落点、改法、验收与依赖。事实均已在本会话逐个核验（命令见文末「附」）。

### 3.1 #585 `/test` 技能与门禁清单漂移（P3）

- **事实（已更新，与 issue 原文不同）**：`.claude/commands/test.md:2` 现在写的是「**九道**门禁」，并列了 9 条脚本；**缺 `tools/check-silent-catch.ps1`**。`AGENTS.md` 红线 #2 与 `ci.yml` 的 `$gates` 是**十道**。即：漂移仍在，但形态从「四道 vs 十道」变成「九道 vs 十道」。
- **改法**：① 技能描述与清单补齐第十道；② 修机制——给门禁清单一个共同事实源（`ci.yml` 的 `$gates` 数组），在 `tools/audit-flywheel.ps1` 的 C 组加判据 **C4**：解析 `$gates`，断言每个脚本同时出现在 `AGENTS.md` 与 `.claude/commands/test.md`。
- **依赖**：#571（`rules.json` + `check-rules.ps1`）落地后，C4 应读 `rules.json` 而不是解析 YAML，避免再造一份清单。
- **验收**：故意删掉技能里的一条门禁 → C4 报 finding；补齐后无 finding。

### 3.2 #577 文档引用已改名/合并的 workflow 路径无人校验（bug）

- **事实（已核验）**：`docs/workflow.md:240` 教人敲 `gh workflow run audit.yml --ref dev`，而 `.github/workflows/` 现只有 `ci/dependabot-pr-body/issue-dedup/pr-merge/release/weekly` 六个——该命令必失败；同文件 `:419`/`:433` 仍把闭环机制指向 `issue-close-on-dev-merge.yml`（现为 `pr-merge.yml` 的作业）。`docs/en/workflow.md` 更严重：映射表 5 行**全部**指向已消失的工作流，且整表停留在 #427 之前的形态。
- **改法**：① 清存量引用（中英文两版；历史叙述按豁免写法保留）；② 加反向门禁——扫 `docs/**/*.md` 里形如 `.github/workflows/<x>.yml` 的引用，断言文件存在，不存在即 ERROR；③ 给「历史叙述/已删除工作流」一个显式豁免写法。
- **落点**：`tools/check-cost.ps1` 新增判据（该脚本已声明只做词法扫描，不解析 YAML；[5] 现有的是**单向**登记校验，本项是它的反向）。
- **验收**：`-SelfTest` 加阳性对照夹具；现有存量清零；英文映射表与中文对齐。

### 3.3 #594 `audit-flywheel.ps1:327` 检查已废弃的 workflow 文件名（bug／假阳性）

- **事实（已核验）**：`tools/audit-flywheel.ps1:327` 用 `Test-Path ... issue-close-on-dev-merge.yml` 判定闭环机制是否存在 —— 恒为假 → 每次审计都打一条假告警。同文件 `:386` 建议里还写着 `maintenance.yml`（现 `weekly.yml`）。
- **代价**：#564 的作者**正是引用这条假告警**写下「闭环机制不存在、机制是坏的」的错误结论（实际闭环在跑，那次没关成是死在 `actions/checkout` 出口故障，属 #501）。
- **改法**：最小修——改判据指向**脚本本体** `tools/close-issues-on-dev-merge.ps1`；完整修——同 #577/3.2，改读 #571 落地的 `rules.json` 单一出处。
- **依赖**：完整修依赖 #571 落地 `rules.json`；未落地前先做最小修，不留假阳性。

### 3.4 #588 构建产物可被误提交且无门禁（bug）

- **事实（已核验）**：`.gitignore` 有 `bin/`、`obj/`，**没有** `publish/`、`artifacts/`；dev 上 `publish` 已跟踪数 **0**（127MB／194 文件那次误提交只存在于 #553 的分支历史 `97d5d61`）；`tools/check-cost.ps1` 只看 `.github/workflows/**` 与 `.gitattributes`，**不看仓库树**——所以「提交 127MB 产物」不会有任何一盏灯亮。
- **改法**：① `.gitignore` 补 `publish/`、`artifacts/` 并注明原因（自托管工作区持久 = `git add -A` 会扫进上一次 CI 的产物）；② 加门禁判据：按**已跟踪文件**扫，命中 `^(publish|bin|obj|artifacts)/` 或单文件 > 5MB 即 ERROR，报路径与体积；③ 存量自查为零命中。
- **落点取舍**：并入 `tools/check-cost.ps1`（同属「仓库/工作流卫生」口径）还是新开一道——**建议并入**：新开一道会把门禁总数从十道变成十一道，牵动 AGENTS.md／`test.md`／`workflow.md` 三处清单（正是 3.1 要治的漂移），并入则不动清单。
- **验收**：`-SelfTest` 阳性对照（造一个假的已跟踪 `publish/x.dll` → 报 ERROR）。

### 3.5 #590 纯文档 PR 零 CI 记录，合并前置条件③永不成立（bug）

- **事实（已核验）**：`ci.yml:9,12` 对 `pull_request` 与 `push` 都是 `paths-ignore: ['**.md','docs/**']` → 纯文档 PR **一条 check 都跑不起来**，与 `docs/workflow.md`「合并前置条件③：有 CI 记录」直接冲突；这也是**分支保护至今没开**的原因之一（开了会把文档 PR 卡在 "Expected — Waiting for status to be reported"）。先例：#563（4 个 `.md`）实际执行的 check 数 = 0；#526 同类；#539 因顺带改了 `.ps1` 才跑起全套。
- **改法（二选一，`workflow.md` 已列）**：① `paths-filter` + 一个常绿空作业，让文档 PR 也能凑齐必需项；② 把只在 src/tests 变更时才跑的作业从必需列表去掉，只留对所有 PR 必然运行的检查。
- **落点**：`.github/workflows/ci.yml` + `docs/workflow.md`（映射表 + 合并前置条件节 + 分支保护待办）+ `docs/en/workflow.md`；注意 `check-cost` [5] 的工作流登记规则与 [6] 同触发器检测（**不新开工作流**，只在 `ci.yml` 内加作业是安全的）。
- **依赖**：与 owner 的「分支保护」操作互为前置——先落地常绿检查，才能开 Require status checks。**注意本 PR 自身就是纯文档 PR**，落地前仍会零 check（见「八」）。

### 3.6 #443 `DeskNoteService` 孤岛存储：唯一写入方的数据无人读取

- **事实（已核验，行号已更新）**：`Composition/AppBootstrap.cs:119` 注册 DI，**唯一调用点** `Controls/DeskNotePanel.cs:464` 只调 `Update(...)`；`GetAll / Add / Delete / GetById` 全仓零调用；UI 里的桌面记事实际存 `PanelItem.DeskNotes`（`NativeModePanel.DeskNoteCard.cs`、`MyDataSeam.Items.cs`、`QuickGroupWidgetBuilder.cs` 直接增删），**不经该服务**；服务自己的 SQLite 表／旧 json 无人读。
- **两条路（需 owner 定夺，本计划建议第 2 条）**：
  1. 服务层做真相源 → 把 `PanelItem.DeskNotes` 的增删改收编进服务，消除双写（改动面大，触及便签 UI 主链）；
  2. 判为 #339 重构遗留 → **删除**服务与其存储表，`docs/registry.json` 摘除，`DeskNotePanel.cs:464` 改为直接写 `PanelItem`（改动面小，且它不会丢数据——没有读方）。
- **判断依据**：`wiring-baseline.json` 的接线闭环口径是「零外部引用 = 真孤儿」；本条比零引用更差——**有写无读**。
- **验收**：删除路线需确认无注册表／i18n／表迁移引用；接线路线需有 UI 入口 + Integration 冒烟。

## 四、残余收尾：修复已在在飞 PR 内，但正文未声明关闭关键字（2 条）

这两条**不新开 PR**，只欠一个声明或一次收尾动作。按仓库规矩，没有 `fixes #N` 就不会自动闭环，issue 会一直挂着。

| issue | 现状 | 收尾动作 |
|---|---|---|
| #598 | `WindowConfig.EnabledTools` 初始值 `new() { "AIChat" }`（`Models/WindowConfig.cs:349`）+ 两处 `JsonConvert.DeserializeObject<WindowConfigManager>`（`Models/WindowConfig.cs:473`、`Services/LocalDbService.cs:1512`）导致反序列化追加而非替换 —— 该真缺陷**已包含在 PR #600 内**，但 #600 正文只声明了 `fixes #596` | 在 #600 正文补 `fixes #598`（本会话已在 issue 留言说明） |
| #561 | 门禁脚本反斜杠路径正则跨平台失效。**核验结果：PR #553 已覆盖绝大多数**——`check-registry / check-style / check-ui-yaml / check-module-manifest / check-wiring / check-ui-decoupling / check-i18n / replace-cs / replace-xaml / pack-plugins` 均已改为 `[\\/]`；**只剩 `tools/check-silent-catch.ps1:216,217` 两行** | 那 2 行与 #553 同批落地（同一类改动、同一个 PR 面），或在 #600 之后另开 2 行小 PR |

**依赖警示（#561）**：PR #553 把 `gates` 迁到 `[self-hosted, Linux]`，而其 `$gates` 数组**仍含第十道 `check-silent-catch.ps1`**。也就是说 #553 一旦合入，`check-silent-catch` 会成为**唯一还在用 Windows-only 排除正则的门禁**：Linux 下 `obj/` 不被排除，持久工作区里上一次构建的生成文件会被计入无痕 catch 基线 → 误红或误扫。**建议这 2 行与 #553 同批，不要留到之后。**

## 五、不需要 PR 的 issue（原因与处置）

| issue | 判定 | 处置 |
|---|---|---|
| #564 | **审计产出即结论**：12 个「红着合并」PR 已逐个核实完毕（无一假修复），结论写在 issue 正文里，不需要代码改动 | **本会话已关闭**并留言说明；两条残余建议的落点见下 |
| #361 | **umbrella／多期**：4 条验收里 3 条已交付，第 4 条 = #592（有自己的 issue 与 PR）。按 `workflow.md`「路线图/多期 issue 只做一期时不写关闭关键字」，它**不因 #592 而关闭** | 保持 open，由 #592 推进 |
| #501 | **运维，不是仓库代码**：自托管节点出口抖动（代理/直连双断）——仓库内没有可改的东西，且问题**未解决**（今日仍在复发） | 保持 open；关闭会丢掉唯一的跟踪 |
| #549 | 同上：代码半边已由 #553 承载，池侧（摘 `win-ci` 标签 / 修节点出口）是 owner 在机器上的动作 | 保持 open |

> **#564 两条残余建议的去处**：① 开分支保护 → #590（它正是分支保护的前置）；② 「PR 正文声明必须与 `gh pr checks` 实况一致」→ 归入下方**批次 2**（文档/规范一致性），落点是 `docs/workflow.md` 的 PR 自查清单与 `.github/PULL_REQUEST_TEMPLATE.md`。

**为什么不开 PR 也不关**：#501／#549 属「问题存在但解不在代码里」。把它们关掉等于用「关单」替换「解决」——这正是 `docs/workflow.md` 反复警告的失真。

## 六、关键发现（跨 issue，逐条可复核）

1. **#561 已被 #553 悄悄覆盖 95%**，只剩 2 行；而 #553 恰是把门禁搬去 Linux 的那个 PR —— **一条 issue 的修复与它的致害条件同时到达**。若不做这次核对，最可能的结果是 #553 合入后 `check-silent-catch` 在 Linux 上误红，然后被当成「新 bug」再开一条 issue。
2. **修复在 PR 内但没声明关键字（#598 形态）不会闭环**：`fixes #N` 是本仓库唯一机械闭环路径（`check-pr` [3]/[4] 与 `close-issues-on-dev-merge.ps1` 同源）。「正文说了、关键字没写」= 合入后 issue 仍开着，下次盘点再花一次成本。
3. **#585 的证据过时但缺口仍在**：issue 写的是「四道 vs 十道」，实际已是「九道 vs 十道」（技能补到了 9 条，漏了 `check-silent-catch`）。**按 #576 的归因纪律追加到原 issue，不另开重复 issue**——本会话已在 #585 留言更新证据。
4. **门禁清单有四个事实源**：`ci.yml` 的 `$gates`（权威）、`AGENTS.md` 红线 #2（十道）、`.claude/commands/test.md`（九道）、`docs/workflow.md` CI 环（十道）。#585 要的 C4 判据与 #571 的 `rules.json` 是同一件事的两种答案，应合并成一个单源。
5. **#594 与 #577 是同一失效模式的两个实例**：写死的路径引用没有任何反向校验。#594 还造成过**一次真实误判**（骗到人推断「闭环机制不存在」）——审计工具失真比它想检出的问题更隐蔽。
6. **「红着合并」的因果链已被 #595/#596 解释**：不是纪律差，是 `build-test` 的失败信号被自定义 shell 物理抹掉（#564 的 12 条里有 8 条属继承基线红／环境故障）。#600 修的是信号层，比任何纪律条款都根本。
7. **仓库卫生类判据该归口**：#577（文档引用存在性）与 #588（已跟踪构建产物）都要新增判据，两者都建议落 `check-cost.ps1`。**都并入**可避免门禁总数变化引发的三处清单同步（见 3.1）。
8. **大量 issue 无标签/里程碑**：23 条里只有 #582（`enhancement,P2`）、#585（`documentation,P3`）、#577/#584/#588（`bug`）有标签，其余为 0 —— 这正是周期审计 里程碑归属检查/标签完备检查的 finding，归 #582／PR #587 的存量收尾，不属本计划的 PR 内容。

## 七、实施批次与排序

**总原则：队列深度 12 ≥ 8，暂时不开实现分支。** 下列批次在① #553／#571／#573／#578 等合入、队列回落，或② owner 指定优先时启动；每条都已带落点与验收，可直接照做。

| 批次 | 内容 | 关联 issue | 前置／依赖 | 建议落点 |
|---|---|---|---|---|
| **0（立即，0 代码）** | 补声明／收尾：`fixes #598` 补进 #600 正文；#561 剩余 2 行与 #553 同批 | #598、#561 | #600／#553 在飞 | 改 PR 正文 + 2 行脚本 |
| **1（门禁卫生，最小切口）** | `check-silent-catch.ps1` 两行 `[\\/]`；`audit-flywheel.ps1:327` 假阳性改指脚本本体；`check-cost.ps1` 增「已跟踪构建产物」判据 + `-SelfTest` | #561、#594、#588 | #594 完整修依赖 #571 | `tools/*.ps1`、`.gitignore` |
| **2（文档／规范一致性）** | 清 workflow 路径存量引用（中英）+ `check-cost.ps1` 反向判据；`/test` 技能补第十道 + C4 判据；PR 自查清单加「正文声明须与 `gh pr checks` 实况一致」 | #577、#585、#564（残余建议） | #571 落地则 C4／#594 改读 `rules.json` | `docs/workflow.md`、`docs/en/workflow.md`、`.claude/commands/test.md`、`tools/audit-flywheel.ps1` |
| **3（CI 流程）** | 纯文档 PR 的常绿检查（`paths-filter` + 空作业，或调整必需检查） | #590 | 与 owner 开分支保护互为前置；不新开工作流（避 check-cost [6]） | `.github/workflows/ci.yml` |
| **4（产品侧，需 owner 定夺）** | `DeskNoteService` 孤岛：建议删除路线 | #443 | 需先确认无表迁移／注册表引用 | `Services/DeskNoteService.cs`、`Composition/AppBootstrap.cs`、`Controls/DeskNotePanel.cs`、`docs/registry.json` |

**批次内的排序理由**：

- 批次 1 先做：全是**几行到几十行**的确定性改动，且其中 #561 有「不修就会在 #553 合入后误红」的硬期限。
- 批次 2 与批次 1 共享同一批文件（`check-cost.ps1`、`audit-flywheel.ps1`），一次改完比分两次少一轮 CI。
- 批次 3 需 owner 决策（是否开分支保护），不宜与代码批次捆绑——它改的是所有人的地板。
- 批次 4 是唯一「改产品行为」的，需先决；不要与其他批次混在一个 PR（`workflow.md` PR 拆分指引）。

**跨批依赖图**：

```
#571(rules.json) ──→ #594 完整修 / #585 的 C4 判据（改读单源）
#553(合入) ──→ #561 剩余 2 行若不先修 → check-silent-catch 在 Linux 误红
#590 落地 ──→ owner 才能开分支保护 ──→ #564 建议①闭环
#600 合入 ──→ #596 / #597 / #598 三条真缺陷闭环（#599 二选一）
```

## 八、本会话已执行的 GitHub 动作

| 动作 | 对象 | 说明 |
|---|---|---|
| 开 Draft PR（纯规划） | 本计划文档 | base=`dev`；正文列出全部 23 条 issue 的对应关系；不含代码；按本文「一」的队列约束不声明关闭任何 issue |
| 关闭 issue | #564 | 留言写明「审计产出即结论、无需代码 PR」+ 两条残余建议的落点，可与 owner 复开 |
| 留言 | #598 | 修复已在 PR #600 内但未声明 `fixes`，建议补关键字 |
| 留言 | #585 | 更新证据：漂移已变为「九道 vs 十道」（漏 `check-silent-catch`），按 #576 追加而非另开 issue |
| 留言 | #561 | 核验结果：已由 #553 覆盖 95%，仅剩 `check-silent-catch.ps1` 2 行；与 #553 同批的依赖警示 |

**未做（明确记录）**：不改任何在飞 PR 的正文（含 #600 的 `fixes #598`——属他人会话的 PR，留言而非代改）；不给 23 条 issue 补标签/里程碑（属仓库配置，归 #582/PR #587，且非本任务授权范围）；不实现任何代码。

**未能做（环境限制）**：本 PR 的 **auto-fix 监控没能开**——`ccd_pr` 的 `set_monitor` 在**无人值守会话**（定时任务触发的这次运行）里被 hook 拦下（`This tool is unavailable in unattended sessions`），属客户端能力而非仓库配置。按 `docs/workflow.md`「开 PR 后」节的自查项，这条在本 PR 上是**未满足**的：CI 转红／冲突／review 评论不会自动唤醒本会话。**下次定时盘点前，请人工为该 PR 开监控，或改由有人值守的会话发起。**

## 附：盘点方法与可复现命令

```bash
gh issue list --repo gozhhu/sidedesk-win --state open  --limit 200      # open issue 清单
gh pr    list --repo gozhhu/sidedesk-win --state open  --limit 100      # open PR 与 base/head/draft
GH_TOKEN=$(gh auth token) GITHUB_REPOSITORY=gozhhu/sidedesk-win \
  node gateway/src/dedup/cli.ts scan --repo gozhhu/sidedesk-win        # 查重（local 档）
git grep -n -E "(notmatch|-match) '\\\\\\\\" origin/ci/self-hosted-wine-split -- tools/   # 跨平台正则残余
git show origin/ci/self-hosted-wine-split:.github/workflows/ci.yml | grep -A16 '\$gates = @('  # 门禁清单事实源
grep -rn "audit\.yml\|build\.yml\|maintenance\.yml\|issue-close-on-dev-merge" docs/*.md docs/en/*.md
grep -n "paths-ignore" .github/workflows/ci.yml            # 纯文档 PR 是否触发 CI
```

判定口径：一条 issue 算「有 PR 承载」的依据是**该 issue 号出现在某 open PR 的正文/标题中**（本次用 `gh pr list --json body` 逐条匹配）；「承载」不等于「承诺关闭」——只有 `fixes/closes/resolves` 才承诺，本计划对在飞 PR 一律按实际声明归类。
