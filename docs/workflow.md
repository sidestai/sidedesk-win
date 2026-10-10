﻿﻿# 开发飞轮（issue → AI 实现 → 文档 → 代码 → 测试 → CI → 回到 issue）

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
│ ⑦ CI 门禁（ci.yml）：单测全量 / Release / 国际版构建 / 十道门禁 │
│                    ↓ CI 跑完且全绿（不是 pending、不是红灯）   │
│ ⑧ 自测+CI 绿 → Draft 转 Ready、指定 reviewer → 仓库主人 review   │
│                    ↓ 打回则回 ③（原分支继续提交）              │
│ ⑨ 合并（前置：CI 已跑完且全绿）= 仓库主人最终确认 → issue 自动关闭 │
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
8 个在 CI 未跑完时就合并、7 个一条 CI 记录都没有**（`audit-flywheel.ps1` B11 逐条
列出）。门禁本身没坏，坏的是"门禁结果与合并动作之间的顺序"：CI 在 PR 上跑，
而合并没等它。

**硬门禁（owner 待办，比纪律更可靠）**：仓库 Settings → Branches → 给 `main` 与
`dev` 加保护规则，勾选 **Require status checks to pass before merging**，把
`build` / `build-test` / `gates` 设为必需。规则写在文档里靠自觉，分支保护是
GitHub 侧拒绝合并——两者要一起上（本条与「Automatically delete head branches」
一样，是 owner 一劳永逸的一次操作）。

⚠️ **开分支保护前要先补一件事**：ci.yml 对纯文档 PR（`**.md` / `docs/**`）是
`paths-ignore` 跳过的，一旦"必需检查"生效，这类 PR 会因为**没有任何 check**
而永远卡在 "Expected — Waiting for status to be reported"（各环规范表 CI 行
早已记下这条）。两种解法，二选一：

- 给必需检查配 **paths-filter + 一个常绿的空任务**（文档 PR 也能凑齐必需项）；
- 或者把 `gates` 这类**只在 src/tests 变更时才跑**的作业从必需列表里去掉，
  只留一个对所有 PR 都必然运行的检查。

**审计**：B11 按 `mergedAt` 与每个 check 的 `startedAt/completedAt` 对时间线反查
（同名 check 只算最后一次，避免 `cancel-in-progress` 顶掉的旧 run 造成假阳性）。

## 分支落点与 PR 生命周期（从 dev 切、Draft 起步，#579）

「dev 是集成分支、main 是发布线」这条边界不能只写在原则上——它要落在**每个 PR 的动作**上：

| 步骤 | 动作 | 抓力（谁在管） |
|---|---|---|
| ① | `git checkout dev && git pull && git checkout -b feat/#N-简述`——**从 dev 切** | CI ERROR（分支命名）+ WARN（落后 base 超阈值提示 rebase） |
| ② | 推分支、开 **Draft PR**：base 选 `dev`，正文写关联 issue + 验收标准 | CI ERROR（落点 + 正文关联，`check-pr` [1]/[5]）；**「以 Draft 起步」本身 CI 判不了** |
| ③ | 边实现边 push；CI 针对「合并到 dev」跑 | CI 常态 |
| ④ | 定期 `git fetch origin && git rebase origin/dev` 减少最后冲突 | CI WARN（落后 base 超 100 个提交即提示） |
| ⑤ | 自测通过 + CI 绿 → Draft 转 **Ready for review**，指定 reviewer | **纪律**（客户端动作，CI 判不了「何时」） |
| ⑥ | review → 合并回 dev → 删 feature 分支 | 合并前置条件节 + 周期审计 B5（已合并未删分支） |
| ⑦ | 发布才从 dev 开 PR 到 `main` / `release/*` | CI ERROR（base=main 只收 `dev` / `release/*` / `hotfix/*`） |

**为什么 Draft 起步**：让协作者能提前看到方向与拆分（不必等「全部做完」才暴露），但**不进入正式评审**——Draft ≠ Ready，reviewer 不会被拉进来。这是「PR 小而短命」的配套：做一半的思路也能早暴露，避免最后一次性砸出大 PR。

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
| 合并没等 CI 跑完（近 7 天：6 带红灯 / 8 未跑完 / 7 无记录） | 口头强调"绿灯再合" | 飞轮图把 CI 完成写成合并的前置箭头 + 「合并前置条件」节 + audit B11 按 mergedAt 反查 + owner 上分支保护 |
| issue 不写模型/AI 工具（缺口无法按工具归因，2026-10-09 提出） | 口头提醒 | `docs/conventions.md` 新增「AI 协作声明」节 + issue 模板带该节 + 审计 B13 |

## 能力 ↔ 文档 映射（入口反查表）

改了左列的能力，**必须**同步右列文档——PR 自查时按此表反查。发现文档与实况不符时，修复方式不是手动补内容了事：**先用本表反查为什么没及时更新**（缺映射？缺检查项？），修机制，机制修完再补内容。

| 能力（改动触发点） | 归属文档 |
|---|---|
| `.github/workflows/ci.yml` / `tools/check-pr.ps1` | 本文档（CI 环，含触发策略与 PR 联动审计）+ `AGENTS.md` 常用命令——#427 起含 build job（出口赛马/publish/打包/上传）；#574 起含收尾作业 `reclaim`（PR 转绿即回收失败 run）；#579 起 `check-pr` 增 [5]/[6]（分支落点/命名/基点），两者分别见「绿灯即回收」与「分支落点与 PR 生命周期」节 |
| `.github/workflows/pr-merge.yml` / `tools/close-issues-on-dev-merge.ps1` / `tools/check-issue-template.ps1` | 本文档（issue 闭环与回收节 + 通知环 + issue 模板与标签规范节）——合并进 dev 即闭环（#109）+ PR 清零通知（#140，凭据 secret `WECOM_WEBHOOK`）+ issue 模板校验（#582，issue-guard 作业） |
| `.github/workflows/weekly.yml` / `tools/audit-flywheel.ps1` | 本文档（飞轮自动升级节 + 回收规则节 + issue 模板与标签规范节）——周期审计（#103）+ 资源回收（缓存/artifact/运行历史）+ 标签对账与同步（#582，labels 作业） |
| `tools/check-cost.ps1` / `tools/cost-baseline.json` | 本文档（CI 环 + 工作流生命周期节）——计费面判据单源（artifact 保留期 / LFS / 托管作业棘轮 / 工作流登记 / 总数棘轮+同触发器 / `-Api` 实际占用） |
| `.github/workflows/dependabot-pr-body.yml` | 本文档（依赖环）——给 Dependabot PR 机器代写「关联 #N」正文锚点（#201），防 gates 误红 |
| `.github/workflows/release.yml` | `docs/build.md` 发布节 + 本文档（发布环） |
| `.github/workflows/issue-dedup.yml` | `docs/issue-dedup.md`（issue 查重：事件层自动评论；#583） |
| `.github/dependabot.yml` | 本文档（依赖环） |
| `.github/CODEOWNERS` / PR 模板 / `.github/ISSUE_TEMPLATE/`（+ `tools/check-issue-template.ps1`） / `.github/labels.json`（+ `tools/sync-labels.ps1`） / 里程碑 | 本文档（issue 模板与标签规范节 + 含下方能力速查） |
| 网址图标抓取/渲染（favicon，含反爬兜底） | `docs/decisions/0009-favicon-cdp-fallback.md`（降级链与 CDP 取证） |
| `Framework/RuntimeLog` / `RuntimeMode` | `docs/observability.md` |
| `tests/` 测试基建行为（TestKit：TempEnv/ProcessHost/ProcessReaper） | 本文档（测试环） |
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

## 工作流生命周期（新开与回收，#418/#427）

#372 事故（托管作业被计费拦截全部「未启动」+ 存储超配额 7 倍）暴露的不只是回收缺失，
而是**工作流没有任何生命周期管理**：新开没有门槛（托管 runner 随手用）、存续没有登记
（映射表漏了 build.yml / dependabot-pr-body.yml 两个存量）、废弃没有判定（repo-to-public.yml
挂了 0 次运行直到人工盘点才发现）。#427 进一步收敛：三组同触发器工作流合并（8→5），
并加总数棘轮 + 同触发器检测。强制点在 `tools/check-cost.ps1`（判据 [4]~[6]）。

### 新开一个工作流的清单

1. **默认自托管**：`runs-on: [self-hosted, Windows, win-ci]`——免费、不受账号计费拦截影响。
   托管标签（`windows*` / `ubuntu*` / `macos*`）是**例外**：托管作业数超基线（`tools/cost-baseline.json`）
   直接 ERROR；确需新增须显式上调基线并在 PR 里附 issue 论证——diff 可见，评审能拦。
2. **登记映射表**：`.github/workflows/<name>.yml` 的完整路径必须出现在上方「能力 ↔ 文档 映射」表
   （check-cost [5] 强制，未登记即红）。没有登记就没有回收入口。
3. **先查同触发器**：已有工作流触发器相同时**先合并再开新**（check-cost [6] 检测，同触发器即 ERROR）。
   工作流总数也有棘轮（`maxWorkflows`）。
4. **产物设 `retention-days` ≤ 7**（check-cost [1]/[2]；缺省即继承仓库默认 90 天）。
5. **低频错峰**：cron 避开整点、与其他周期工作流错开（weekly 02:23 既定）。
6. **脚本用 Windows PowerShell 5.1**：自托管节点无 pwsh、无 bash；shell 包装模板见
   `ci.yml` 的 `defaults.run.shell`（UTF8 读入 + Invoke-Expression，一次绕开策略与编码两层坑），
   内联脚本保持 ASCII。
7. **探针 / 一次性工作流用后即删**：这类最容易变成 0 运行的僵尸——探针分支也随用随清。

### 回收（删）一个工作流

判定「不用了」的证据（周期审计 + 人工核对，二者取其一）：

- 连续 90 天 0 次运行（`gh api repos/<repo>/actions/workflows/<id>/runs` 的 `total_count`）；
- 职能被明确替代（如 #416 自托管迁移后，旧托管链即被替代）。

回收动作四件套：删 `.github/workflows/<name>.yml` 文件 + 删映射表对应行 + 若它跑托管作业则
**下调** `tools/cost-baseline.json`（棘轮只收紧不回弹）+ 全库 grep 路径清引用（防悬空，本仓
`docs/` 中英文与审计脚本都要查）。

**首个实例**：`repo-to-public.yml`（dev→public 开源镜像）。2026-10-07 查运行历史 0 次执行——
public 分支 09-24 的推送是手工所为，工作流从未跑过。已随本批删除；`public` 分支保留（历史
开源快照，去留归 owner）。

## GitHub 资源生命周期（audit-flywheel.ps1 B 组，2026-09-20 补齐）

| 检查 | 发现什么 | 阈值 |
|---|---|---|
| B1/B2 | open issue 无里程碑/无标签 | 即时 |
| B3 | 里程碑完结但无回顾 issue | 即时 |
| B4 | stale PR（审查队列积压信号） | 开放超 14 天未更新 |
| B5 | 已合并未删分支 / 无 PR 挂靠孤儿分支 | 即时 |
| B6 | 飞轮断链：open issue 无任何 PR 引用（僵尸候选） | 超 7 天 |

⚠️ 生效前提：weekly.yml 的 cron 只在**默认分支**生效——dev 未合并进 main 期间每周审计不跑，
需手动触发：`gh workflow run audit.yml --ref dev`（或本地 `powershell -File tools/audit-flywheel.ps1`）。
审计工具自身须注入验证（曾两例静默失效：gh 字段名写错、jq 括号反致 stderr 被吞）。

## 绿灯即回收：PR 失败 run 的即时回收（#574）

周期回收（weekly.yml）按「创建时间 > 14 天 + 始终保留最近 30 次运行」清，对**失败 run** 太慢：
PR 一旦转绿，此前的失败 run 就没有消费方了——结论被绿 run 取代、日志失去诊断价值，却继续
占着私有仓 GitHub Free 的 500 MB 共享额度。实测（2026-10-10 盘点）：`failure` **735 条**、
`cancelled` 140 条，多数挂在后来已经转绿的分支上。

**机制**：`.github/workflows/ci.yml` 的收尾作业 `reclaim` → `tools/reclaim-stale-runs.ps1`。
判定时刻不必另造触发器——**「三个主作业（build / build-test / gates）全 success 的那一次运行」
本身就是「此前的失败已无价值」**（同一 PR 的绿 run 与它的旧失败 run 一一对应，写文件/定时器
都做不到这种精确）。

判据（**全部**满足才删；判据集中在脚本里，`-SelfTest` 逐条阳性对照）：

| 判据 | 排除什么 | 为什么 |
|---|---|---|
| run id ≠ 本次 run | 绿 run 自身 | 它是本机制成立的前提 |
| `workflow_id` = 本次 run 的 | 别的工作流的 run | 只碰 CI 自己，不越界 |
| 结论属失败类（`failure` / `cancelled` / `timed_out` / `startup_failure`） | `success` / `neutral` / `skipped` / 未结束 | **绿 run 是合并与审计的依据，本机制不得制造任何「洗白」**——红着合并的证据链不能被它抹掉（`cancelled` 是 `cancel-in-progress` 顶替下来的，同样无诊断价值） |
| `created_at` 早于本次 run | 更新的 run | 可能正被重跑或人工排查 |
| `pull_requests` 含本 PR 号 | 同名分支复用时别人的 run | 删 run 不可逆，宁可不删 |

**边界（如实写清）**：只删失败 run，`success` 一律保留；`pull_request` 之外的事件（push dev/main、
schedule）不触发；回收失败不判 PR 红——作业级 `continue-on-error`，回收是配角，节点出口抖动
丢掉一次回收可以（下一次绿 run 还会来），但它绝不能把「PR 已绿」这个事实弄脏；PR 关闭后
GitHub 可能清空 run 的 PR 关联字段，那类 run **跳过不删**，交周期回收兜底。本仓 artifact 只产在
dev/main（ci.yml 的上传带 ref 判定），PR 上的 run 没有 artifact，故本机制回收的主体是**日志**。

**本地用法**（改判据必看）：

```powershell
powershell -ExecutionPolicy Bypass -File tools/reclaim-stale-runs.ps1 -SelfTest   # 判据阳性对照（每条排除理由各一例）
powershell -ExecutionPolicy Bypass -File tools/reclaim-stale-runs.ps1 -PullNumber <N> -CurrentRunId <run id> -DryRun   # 预演，不删
```

## issue 闭环与回收（dev 流程下的 `fixes #N`，#109）

**问题**：GitHub 的 `fixes/closes/resolves #N` 只在提交落进**默认分支（main）**时才关闭
issue，而本仓库日常合并走 `dev`——关键字全是空转。实测（2026-09-22）：一轮合入 16 个 PR、
引用 12 个 issue，自动关闭 **0** 个。代价是"每次都得人工补关"，而人工补关不留痕，于是
积下**看不见的遗留**：工作早已在 dev 里、issue 却还开着（2026-10-01 复核到的
#185/#187/#188/#189 即此类）。

**机制**：`.github/workflows/pr-merge.yml` → `tools/close-issues-on-dev-merge.ps1`。
PR 合入 dev 的**那一刻**，取 PR 正文 + 全部 commit message 里的关闭关键字，对应 issue 仍
open 时留言（写明 PR 与合并提交）并关闭。

- **判据与 `check-pr.ps1` [3]/[4] 同源**：门禁放行的集合，就是自动关闭的集合——认
  `fixes/closes/resolves #N`，不认「关联 #N」（关联是引用，不是修复承诺）。
- **唯一例外**：PR 未合并（被放弃而关闭）时不关任何 issue——**关闭 ≠ 合并**。
- **判据只写一份**：脚本的 `-SelfTest`（10 个固定用例、不联网）由 ci.yml 的 gates 作业每次
  执行。这条正则是"写坏看不出来"的一类——少一个字符的表现恰好是"今天没有要关的 issue"。
- **gh 调用带重试**（#484，2026-10-08 批 5 连红）：出口对 api.github.com 的秒级抖动
  （EOF / TLS 握手断开）由 `tools/gh-invoke.ps1` 统一吸收——3 次退避重试，且调用期局部
  降 EAP 绕开 PS 5.1 下 `2>&1` + EAP=Stop 把 gh stderr 升级为终止性错误的陷阱。
  瞬态不再一次即红；重试耗尽的持久失败仍红（可见，不静默）。

### 四种状态：遗留到底在哪

| 状态 | 含义 | 看哪里 |
|---|---|---|
| issue 开着，工作已合入 dev | **遗留态**：自动闭环没生效（或历史漏关） | 审计 B12 逐条列出，核对后补关 |
| issue 已关，工作只在 dev | 正常：修复已验收进 dev，随 dev→main 晋升发布 | 里程碑 + dev→main 晋升 PR 正文 |
| issue 已关，已在 main/发布 | 完全闭环 | release 记录 |
| issue 开着，代码里找不到 | 真待办：未实现，或 deferred（须注明解锁条件） | 里程碑 |

「已合入 dev、未发布」在本仓库是**正常**状态而非遗留——它只在 dev 长期滞留不晋升 main 时
才变成风险（用户拿不到修复）。该判据是 dev 落后 main 的量，不是 issue 的开合。

### 回收规则（同一件事的另一半：分支与工作树）

- **分支**：合并即删（远端 `git push origin --delete` + 本地 `git branch -d`）。已合并分支
  删除零风险——commit 已在 dev。
- **工作树**：`git worktree list` 里指向已合并分支的用 `git worktree remove` 移除（先
  `git worktree prune` 清登记）；删目录前先确认里面没有未提交内容。
- **Actions 资源**：`.github/workflows/weekly.yml` 每周一回收缓存、运行历史、artifact
  三类。此前只回收前两类，artifact 无人回收——2026-10-07 盘点时积压 3.64 GB（额度 500 MB），
  并撞上账号计费拦截（#372）。改任何 `retention-days` 或 `upload-artifact` 都要回到本表登记。
- **孤儿分支**（无 PR 挂靠）：审计 B8 列出，确认为废弃后再删。
- **例外 `origin/public` 暂不删**：它是已回收的 `repo-to-public.yml`（0 次运行，#418 删除）的
  镜像目标分支，承载历史开源快照；去留归 owner 决定。

### 审计兜底

自动闭环会因 token 权限、workflow 被禁用、脚本报错而**静默失效**——B12 每周对账最近 30 个
已合入 dev 的 PR × 其关闭关键字 × issue 当前状态，"声明了关闭却还开着"即 finding。
（教训：闭环是异步动作，异步动作必须有对账，否则失败与"无事发生"无法区分。）

### 什么时候**不**该写关闭关键字

自动闭环只认关键字、不判完整性——正文写了 `fixes #N` 就等于承诺关闭该 issue。所以：

- **路线图 / 多期 issue**：只做了其中一期时写「关联 #N」，不要写 `fixes #N`。否则机制会把没做完的
  issue 关掉，用新的失真替换旧的失真。
- **「关联 #N」的语义是"引用，不承诺关闭"**——本仓库沿用 GitHub 惯例，只有 `fixes/closes/resolves`
  才算承诺（`check-pr.ps1` [3]/[4] 与自动闭环同用这一条）。

实测（2026-10-01）：dev 已合并的 PR 里，#136 被 PR #137 声明关闭、#163 被 PR #171 声明关闭，
两者都有未完成的验收项——这正是"把关键字当关联用"的代价。注意 B12 只报"声明了却还开着"，
**不报"声明了但没做完"**：后者只能靠 review 时对照验收标准发现，机制兜不住。

## 里程碑完结自动回顾（飞轮自动升级——批次层）

里程碑内所有 issue 关闭时（`open_issues == 0`），**必须创建一个回顾 issue**：

```markdown
### 回顾：<里程碑名>

1. 本批次中哪些操作靠人肉记忆？（应升为 CI 门禁）
2. 哪些规则写进了文档但没有被执行？（需加 CI 检查或改流程）
3. 新发现了什么类型的问题？（需建新映射规则？）
4. 下个批次要改进什么？（创建改进 issue）
```

自动化：周期审计（weekly.yml）检测到完结里程碑无回顾 issue → 自动创建。

### 周期审计覆盖（weekly.yml → audit-flywheel.ps1，每周一 02:23 UTC；发现缺口自动转 P2 issue）

- 磁盘一致性（复用 registry / i18n 门禁）+ GitHub 内容健康（issue 里程碑与标签、里程碑回顾、PR 年龄、Environments）
- **PR CI 红灯检测**：open PR 存在失败/未完成 check → finding（[FLY-6] 教训：#53/#55 红灯 9 小时无感知——门禁全部正常，断的是"红灯 → 注意力"的信号链）
- **测试命令一致性**：AGENTS.md ↔ `/test` 技能的 dotnet test 过滤参数（漂移曾致集成测试未经声明跑上桌面）
- **issue 闭环对账（B12）**：近 30 个已合入 dev 的 PR 声明的 `fixes #N`，对应 issue 仍开着 → finding（自动闭环静默失效或历史漏关）
- **AI 协作声明（B13）**：规则生效日（2026-10-09）之后新建的 open issue 缺「模型 / AI 工具」声明 → finding（缺了它，缺口无法按工具归因）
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
| API/CLI（`gh issue create --body`——**AI 会话的主路径**） | `pr-merge.yml` 的 `issue-guard` 作业 → `tools/check-issue-template.ps1` | 正文未命中任何模板 → 打 `needs-template` 标签 + 留言指出缺哪几节 + **红灯**；补齐后自动撤标签并更新留言 |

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
  随 ci.yml 的 gates 作业执行。判据写坏的典型表现恰好是"今天没有不合规的 issue"，与真合规外观相同。
- **豁免**：机器人作者（`*[bot]`，自动化建的 issue 有自己的结构）；生效日（2026-10-10）之前
  创建的存量 issue 不追认（与 B13「AI 协作声明」同一条纪律，免得一次补跑把历史 issue 全打成 needs-template）。
- **建 issue 前自检**：`pwsh tools/check-issue-template.ps1 -BodyFile <草稿.md>`（只判不写，不联网）。
- **别指望 `gh issue create --template`**：它与 `--body` 互斥（见上）。按上方小节写正文即可。
- ⚠️ **生效时机**：`issues` 事件的工作流文件由**默认分支（main）**读取（`schedule` 事件同理；
  `push`/`pull_request` 才用分支自己的文件）。所以本校验与每周的标签同步都要等 dev→main 晋升
  之后才开始自动跑；在那之前手工用：
  `gh workflow run pr-merge.yml --ref dev -f issue_number=<N>`（或直接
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
  **B14** 只报"清单外标签"这一类（自动收敛不了、必须人看一眼的）。B14 的判断向 sync-labels 要
  `-Json`，不自己再写一份比对——**判据漂移都是从"第二份实现"开始的**。
- **与 dependabot.yml 的交叉校验**：依赖配置里 `labels: [...]` 引用的标签必须都登记在清单里。
  这条针对的正是本规范诞生时的真实漂移：三处引用的 `dependencies` 在仓库里**根本不存在**
  （2026-10-10 实测 15 个标签中无此项），依赖 PR 一个标签都没打上，而"无标签"类检查只看 issue
  ——**看不见 PR**。清单已补建该标签并同步到位。
- **自检进 CI**：`tools/sync-labels.ps1 -SelfTest`（清单不变量 + 6 个坏清单用例 + 比对函数 +
  dependabot 交叉校验，不联网）随 ci.yml 的 gates 作业执行。

## GitHub 能力速查（标签 / 里程碑 / 合并方式）

### 标签体系

见上方「issue 模板与标签规范」节——单一事实源 `.github/labels.json`，`tools/sync-labels.ps1`
负责同步与对账（**改标签改文件，别在 UI 上点**）。

### 里程碑

按验收批次归拢 issue（如「重组与飞轮 v1」）——**合并范围可视**：一个里程碑 = 一个 PR 批次 = 一次主人验收。批次合并完、issue 清空，里程碑关闭。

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
- 分支的终点是合并后删除。owner 侧最省事：仓库 Settings → General → Pull Requests 勾选 **Automatically delete head branches**（admin 待办）。
- **队列深度阈值**：开放未合并 PR ≥ **8** 时，后续同域工作不再新开分支/PR，改为向最近的同主题 PR **追加 commit**（正文同步更新）——分支数与审查队列一起受控。
- 叠加链例外：依赖性叠加（下游依赖上游代码）不受阈值限制，但每层 PR 正文必须提及下层 commit 历史里的全部 `fixes #N`。
- 本地卫生：远端分支删除后随手 `git branch -D` 本地副本；已合并分支删除零风险（commit 已在 dev）。
- 实例（2026-09-20）：分支一度 14 个 = 11 开放 PR（AI 产出速率 >> 合并速率，叠加链每层一分支放大）+ 已合并旧分支未删 + 本地副本堆积。
- 分叉代价（同日实例）：叠加纪律文本落在未合并的 #34 链上，导致 #37（dev 基线）找不到锚点——多条链各自改同一文档，合并顺序敏感、易漂移。规则：**仓库流程类文档改动尽量走 dev 基线独立小 PR**（它改动的是所有人共用的地板）。

## 合并 = 仓库主人的最终确认（核心语义）

- **合并前一切皆提案态**：分支上的代码、测试、文档都只是"提议"，不存在"已完成"——issue 保持 open，`fixes #N` 在**合并进 dev 时**由 `issue-close-on-dev-merge.yml` 闭环（进 main 为晋升，同样认关闭关键字；见「issue 闭环与回收」节）
- **合并的前置是 CI 已跑完且全绿**（见「合并前置条件」节）：review 通过 ≠ 可以合并；checks 还在跑就合，等于把没验过的东西钉进地板
- **打回返工是常态，不是异常**：仓库主人有权对任何 PR 要求返工；返工 = 在**原分支**继续提交后重新 push，不换分支不换 issue
- 协作者（不负责合并的一方）的自我定位：交付的是"待验收提案"，收到返工意见是正常工作流的一环

## 各环规范

| 环 | 规范 | 落点 |
|---|---|---|
| issue | 异步单独操作，禁止与代码提交捆绑；**必须按模板填写**（模板表见「issue 模板与标签规范」节：小节齐 + 有实质内容，否则 issue-guard 打 `needs-template` 并留言指出缺哪几节）；**创建时归入当前里程碑**（批次可视）+ 打一个优先级标签（P0~P3）；**正文写明产出它的模型与 AI 工具**（「AI 协作声明」节，模板已带，缺节即判不合规） | `.github/ISSUE_TEMPLATE/`（+ config.yml 禁空白）+ `tools/check-issue-template.ps1` |
| 分支 | `feat/#N-xxx` / `fix/#N-xxx`（类型前缀白名单见「分支落点与 PR 生命周期」节），**从 dev 切**（日常开发合入 dev，稳定后 dev→main PR 最终验收）；**base 落点与命名由 `check-pr.ps1` [5]/[6] 机械校验** | `docs/workflow.md`（分支落点节）+ `tools/check-pr.ps1` |
| 实现 | AGENTS.md 红线（i18n/日志/命名空间/巨文件拆 partial） | `AGENTS.md` |
| 测试 | 分层：**单测**（tests/SideDesk.Tests，默认跑）/ **TestKit**（tests/SideDesk.TestKit，共享基建：TempEnv/WaitFor/ProcessHost（`--test-mode` 数据隔离+`--test-with-bars` 窗口级，见 ADR-0004）/WindowProbe（Z 序/topmost 断言+取证 Dump）/FakeGameWindow（模拟全屏游戏，issue #35 全屏让位 E2E））/ **集成测试**（tests/SideDesk.IntegrationTests，Trait=Integration，显式跑：`dotnet test --filter Category=Integration`）；路径缝隙：五类 `internal DirOverride`（ADR-0003）；InternalsVisibleTo 已配 | `tests/`、ADR-0003/0004 |
| 文档 | 单文件单主题；行为变化同步对应篇目 | `docs/INDEX.md` |
| 提交 | 中文 conventional commits + `fixes #N`（dev 流程：合并进 dev 时由 issue-close-on-dev-merge.yml 先闭环；进 main 亦自动关）；**PR 正文也必须用 `fixes/closes #N` 列出全部应关 issue**（合并时以 PR 正文为关闭依据）；**每次 push 到已开 PR 的分支后同步更新 PR 正文变更说明**（过时的正文 = 主人看不到真实全貌） | `.github/PULL_REQUEST_TEMPLATE.md` |
| PR | 验收载体：模板自带自查单；CODEOWNERS 自动 request 仓库主人（**生效前提：CODEOWNERS 已进默认分支**——在那之前的 PR 需手动 `gh pr edit N --add-reviewer gozhhu`）；**Draft 起步**（方向先可见、不进正式评审），自测 + CI 绿后转 Ready 并指定 reviewer（时机属纪律，CI 判不了）；**保持小而短命**——大批量拆批次 PR，合并周期越短正文越不易过时 | `.github/PULL_REQUEST_TEMPLATE.md` / `CODEOWNERS` |
| CI | 十道脚本门禁（check-i18n / check-registry / check-style / check-wiring / check-ui-decoupling / check-theme-coupling / check-ui-yaml / check-module-manifest / check-silent-catch / check-cost）+ 单测 / Release / 国际版构建 / TS 边车（tsc + node --test）/ **PR 联动审计**（check-pr，仅 PR 事件；gh 调用与「检测代码变更」的 API 调用均带重试，#484；产物上传带失败重试，#488）/ **判据自检**（close-issues / check-issue-template / sync-labels 三个 `-SelfTest`，不联网） | `.github/workflows/ci.yml`（README 徽章） |
| 合并 | **仓库主人最终确认**；可打回返工（原分支继续提交）；**前置：CI 已跑完且全绿**（见「合并前置条件」节） | — |
| 发布 | 三环境：`v*-beta*`→staging（不签/prerelease）；`v*`→production（签名/正式条目）；生产审批门=Environments（待管理员启用） | `.github/workflows/release.yml` |
| 依赖 | Dependabot 每周检查 nuget/actions，更新 PR 同样过 CI 门禁 | `.github/dependabot.yml` |
| 贡献 | PR 界面自动展示贡献指引 | `CONTRIBUTING.md` |

## 功能接线闭环（新功能必须有消费方，#459）

背景：2026-10-07 审计捞出 16 个「后端落地、前端无入口」缺口（#430–#445），根因是登记了身份却没人追问消费方。闭环分三层，抓力不同：

| 层 | 机制 | 抓什么 |
|---|---|---|
| 门禁（自动） | `check-registry.ps1` [9] 孤儿检测：registry.services 类全库（src+plugins）零外部引用 = ERROR；存量豁免在 `tools/wiring-baseline.json` 棘轮（只减不增，每条须挂 issue 或写明处置方向） | 零引用真孤儿（#430 形态） |
| 规范（评审） | 用户可达的新功能，PR 必须含 ① 消费入口（UI 入口 / MCP 工具注册 / CLI——程序化入口也算）② IntegrationTests 冒烟（零打扰基建模板：`AIChatAgentE2ETests`，见 docs 之「UI 组件化」与 IntegrationTests 既有样板） | 接线遗漏与半接线（#431/#432/#434 形态——机械不可判，靠自查+评审） |
| 豁免（登记） | 合法无 UI 的后台服务（生命周期消费/定时任务）登记 wiring-baseline.json 并写明「谁在什么时机消费」 | 误报控制；豁免表不是垃圾场 |

新服务接入顺序：**先想入口再写实现**——实现 PR 里入口和实现一起落，或拆两个 PR 但入口 PR 先行挂 issue。

## PR 自查清单

- [ ] 新逻辑有对应测试（`dotnet test` 全绿）
- [ ] **新功能已接线**：有消费入口（UI/MCP/CLI），用户可达功能带 Integration 冒烟（#459 接线闭环）
- [ ] 用户可见文案走了 i18n 流程（keymap → gen-dicts → 补译）
- [ ] 日志用 RuntimeLog（禁止新增裸 Debug.WriteLine）
- [ ] **改动触发了「能力 ↔ 文档 映射表」的哪一行？对应文档已同步**
- [ ] **已为该 PR 开启 auto-fix 监控**（`ccd_pr` 的 `set_monitor`，`auto_fix: true` + `address_comments: true`）——见「开 PR 后」节
- [ ] 提交信息含 `fixes #N`（或说明为何无关联 issue）

## 本地等价命令（提交前自查 = CI 同款门禁）

```powershell
dotnet test SideDesk.slnx -c Debug
dotnet build SideDesk.slnx -c Release
dotnet build src/SideDesk/SideDesk.csproj -c Debug -p:ApiRegion=en
powershell -ExecutionPolicy Bypass -File tools/i18n/check-i18n.ps1   # exit 0 才算过（ERROR/WARN 零容忍）
powershell -ExecutionPolicy Bypass -File tools/check-registry.ps1     # exit 0 才算过（八段双向孤儿检测，2026-10-02 起含 UI 层与 ADR 索引）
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
