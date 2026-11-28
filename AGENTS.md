# AGENTS.md — SideDesk（微屏）

Windows 桌面侧边栏工具：AppBar 常驻侧栏 + 便签/待办/数据看板/AI 助手/云盘 + 双模式插件系统（native DLL + HTML/WebView2）。
技术栈：**WPF, net10.0-windows10.0.19041**（混用 WinForms）、WebView2、SQLite、Roslyn（运行时插件编译）、Velopack（自动升级）。测试见 `tests/` 三层结构。

## AI 会话启动检查（每次新会话必须执行）

1. 读 `docs/registry.json`——获取全量对象索引（替代全库扫描）
2. 读 `docs/workflow.md` 映射表——了解当前能力↔文档绑定
3. 查 GitHub open issues——了解当前待办与 deferred 项
4. **如发现缺口（文档过时/对象未注册/规则缺 CI 检查）→ 先建 issue，再开始干活**
5. **建 issue 必须按模板填写**（4 个模板与必需小节见 `docs/workflow.md`「issue 模板与标签规范」节）：
   正文缺小节 / 只留占位符 → issue-guard 会自动打 `needs-template` 并留言（红灯）。建前可离线自检：
   `powershell -ExecutionPolicy Bypass -File tools/check-issue-template.ps1 -BodyFile <草稿.md>`

这一步确保每次会话从当前最新状态出发，不重复旧错、不遗漏已知缺口。

## 常用命令（仓库根执行）

```powershell
dotnet build SideDesk.slnx -c Debug                    # 4 源工程 + 3 测试工程
dotnet test SideDesk.slnx -c Debug --filter "Category!=Integration"  # 单测（E2E 禁止本机跑，一律经 E2E 服务，见红线 12）
dotnet build src/SideDesk/SideDesk.csproj -p:ApiRegion=zh   # 后端区域开关 zh|en（见 Constants.cs）
powershell -ExecutionPolicy Bypass -File tools/run-gates.ps1            # 门禁一键跑（清单唯一出处 tools/run-gates.ps1；道数以它为准，文档不复述；CI 里逐道上报为 PR check，#603）
powershell -ExecutionPolicy Bypass -File tools/i18n/check-i18n.ps1   # i18n 门禁（ERROR/WARN 任一>0 即失败）
powershell -ExecutionPolicy Bypass -File tools/check-registry.ps1       # 注册表门禁（新对象未登记即失败）
powershell -ExecutionPolicy Bypass -File tools/check-style.ps1          # UI 视觉门禁（主题键对称 + 资源键存在性）
powershell -ExecutionPolicy Bypass -File tools/check-wiring.ps1         # 接线门禁（随包资源进包 + WebView2 宿主释放登记）
powershell -ExecutionPolicy Bypass -File tools/check-ui-decoupling.ps1  # UI 解耦门禁（巨类冻结 + 类聚合行数 + 领域扇出 + 计数只减不增，领域清单 docs/domains.json，基线 tools/ui-baseline.json）
powershell -ExecutionPolicy Bypass -File tools/check-theme-coupling.ps1 # 皮肤耦合门禁（骨架↔皮肤魔法字符串/硬编码视觉值只减不增，基线 tools/theme-baseline.json）
powershell -ExecutionPolicy Bypass -File tools/check-ui-yaml.ps1         # YAML 声明门禁（节点/令牌/预设白名单 + 样式聚合 lint G7，ADR-0021/0022）
powershell -ExecutionPolicy Bypass -File tools/check-module-manifest.ps1 # 模块清单门禁（plugin.json 的能力与图标声明一致性）
powershell -ExecutionPolicy Bypass -File tools/check-silent-catch.ps1    # 无痕 catch 门禁（无诊断的 catch 只减不增，基线 tools/catch-baseline.json）
powershell -ExecutionPolicy Bypass -File tools/check-cost.ps1           # 成本审计门禁（artifact 保留期 / Git LFS / 托管作业棘轮 / 工作流登记 / 单一职责面 [6] / 步骤解耦 [7] / 冲突标记 [8]；-Api 查实际占用）
powershell -ExecutionPolicy Bypass -File tools/check-rules.ps1          # 规范↔门禁一致性门禁（登记表 tools/rules.json；双向校验，见红线 2）
powershell -ExecutionPolicy Bypass -File tools/check-naming.ps1         # 命名↔目录一致性门禁（*Service→Services/ 等后缀落点，判据见 docs/ui-componentization.md）
powershell -ExecutionPolicy Bypass -File tools/check-complexity.ps1     # 方法圈复杂度门禁（超阈值记违规，基线 tools/complexity-baseline.json 只减不增）
powershell -ExecutionPolicy Bypass -File tools/check-domain-direction.ps1  # 领域依赖方向门禁（底层/服务不得反向依赖 UI；扇出看数量，这里看方向）
powershell -ExecutionPolicy Bypass -File tools/check-antipattern.ps1    # 反模式门禁（循环内物化集合 / 三层嵌套循环 / 循环内字符串累加；基线 tools/antipattern-baseline.json）
powershell -ExecutionPolicy Bypass -File tools/check-issue-template.ps1 -BodyFile <草稿.md>  # 建 issue 前自检：正文是否按模板填（-SelfTest 不联网自检判据）
powershell -ExecutionPolicy Bypass -File tools/sync-labels.ps1 -Check   # 标签清单对账（-Apply 同步，-SelfTest 自检清单不变量）
powershell -ExecutionPolicy Bypass -File tools/tests/cleanup-test-processes.ps1   # 测试后回收残留进程（MSBuild 节点/构建产物实例；TestKit 进程已由作业内核兜底）
```

## 红线（违反即返工）

1. **禁止硬编码用户可见文案**：C# 用 `Lang.T/TF`，XAML 用 `{l:T}`；流程见 `docs/i18n.md`。
2. 提交前必须过 CI `gates` 作业的**全部**脚本门禁（清单与用法见「常用命令」；道数以 `tools/run-gates.ps1` 的 `$GateCatalog` 为准，文档不复述；两条第九道在 2026-10-07 同日落地——空 catch（#379）与成本审计（#375），第十一道「规范↔门禁一致性」于 #570 落地，第十二至十五道「命名 / 圈复杂度 / 领域依赖方向 / 反模式」于 #567 落地）：`check-i18n.ps1`（ERROR/WARN 零容忍）、`check-registry.ps1`（注册表双向一致；段数以脚本内编号为准，文档不复述）、`check-style.ps1`、`check-wiring.ps1`、`check-ui-decoupling.ps1`、`check-theme-coupling.ps1`、`check-ui-yaml.ps1`、`check-module-manifest.ps1`、`check-silent-catch.ps1`（无痕 catch 只减不增）、`check-cost.ps1`（成本审计）、`check-rules.ps1`（规范↔门禁双向一致，登记表 `tools/rules.json`）、`check-naming.ps1`（命名↔目录一致）、`check-complexity.ps1`（方法圈复杂度）、`check-domain-direction.ps1`（领域依赖方向）、`check-antipattern.ps1`（反模式）、`check-ps1-encoding.ps1`（含非 ASCII 的 .ps1 必须带 BOM，0容忍）、`check-selftest.ps1`（门禁脚本必须带 -SelfTest，且阳性+阴性对照齐备）——任一 ERROR 即失败。CI 侧由 `tools/run-gates.ps1` 统一执行这些门禁**并逐道上报为 PR 的独立 check**（`门禁/<短名>`，#603——红在哪道从 PR 的 Checks 列表直接可见；脚本是该清单的唯一出处）。另有 `check-pr.ps1`（PR 联动审计）只在 CI 的 PR 事件跑，需 GH_TOKEN 与 PR 号。

3. 插件工程引用主工程必须 `Private=false` + `ExcludeAssets=runtime`（插件从宿主解析依赖）。
4. 新代码用 file-scoped namespace（`namespace SideDesk.X;`），注释用中文。
5. 日志一律 `Framework.RuntimeLog`（Release 可用）；**禁止新增裸 `Debug.WriteLine` 作为唯一日志**（它 Release 下被编译剔除）。
6. **新对象必须注册**：新增 Settings 设置项 / Services 公有类 / **`src/SideDesk/UI/` 下的公有 class/record/struct** / RuntimeLog 分类，必须同步登记 `docs/registry.json`（AI 感知入口 + CI 门禁 `tools/check-registry.ps1` 强制，该门禁 2026-10-02 起含 UI 层与 ADR 索引检测（段数见脚本内编号））；注册表只登记身份与指针，不登记体量等必腐状态。各节口径差异见 `docs/registry.md`。
7. 问题跟踪走 **GitHub Issues，异步单独操作**：发现问题先建 issue（不与代码提交捆绑）；修复提交用 `fixes #N` 关联；**禁止在代码提交里新增/更新问题登记文件**（docs/issues.md 已废除，教训：跟踪与变更同流 = 先射箭后画靶）。**建 issue 必须按模板填写**（小节齐 + 有实质内容，`close-issues.yml` 的 issue-guard 强制：不合规打 `needs-template` + 留言 + 红灯；模板与判据见 `docs/workflow.md`「issue 模板与标签规范」节）。**issue 正文须写明产出它的模型与 AI 工具**（issue 模板已带该节，纯人工编写填「无」；见 `docs/conventions.md`「AI 协作声明」节）。**标签以 `.github/labels.json` 为单一事实源**（`tools/sync-labels.ps1 -Check/-Apply`；改标签改文件，别在 UI 上点）。**回复/处置 issue 按 `docs/workflow.md`「issue 回复与核对规范」五项核对 + 证据链格式**（模板实质内容 / 标签 / 重复性 / 单一职责 / 引文档读全节防漂移；回复带机器输出原文、判据对照与入手命令）。
8. 巨型类改动按**领域×职责聚类审查**（方法见 `docs/domains.md` 聚类审查法）：拆的是职责不是切片——新建 partial 只解决文件大小，跨领域的活要还给该领域（扇出棘轮 `check-ui-decoupling [6/6]`）；不要继续膨胀主文件。
9. **仓库协作内容必须中文**：commit / issue / PR 标题与正文、文档、注释、workflow 名——含**脚本与 CI 自动生成的内容**（场景清单见 `docs/conventions.md` 语言规范节）；分支名/代码标识符/日志消息不强制。AI 默认英文输出，生成前自查。改中文主题文档/ADR 时同步 `docs/en/` 对应英文版（中文为单一事实源，见 #392）。
10. **图标一律 SVG（Path/Geometry），禁止 emoji 作图标**（2026-09-30 定）：品牌图标进 `Controls/BrandIcons.cs`（矢量 path，随主题填色）；存量 emoji 图标（番茄 🍅 状态行等）随触批迁移，不新增。
11. **工作流按单一职责拆、且有生命周期**（#418/#611，机制见 `docs/workflow.md` 工作流生命周期节）：一个 `.github/workflows/*` 文件 = 一个职责（能一行 `name:` 说清）；#611 起撤销了 #427 的「同触发器即合并」，改为 `check-cost [6]` 管三件事——总数棘轮 `tools/cost-baseline.json`、**name 必须唯一**、**`workflow_run.workflows` 每项必须匹配某个 name**（改 name 会让引用静默失效）。新开文件必须登记 `docs/workflow.md` 映射表（[5] 强制）+ 默认自托管（托管作业数棘轮，只减不增）+ 产物设 `retention-days` ≤ 7 + 周期任务错峰；废弃工作流按 90 天 0 运行或职能替代判定后四件套回收（删文件 + 删映射行 + 下调基线 + 清全库路径引用）。探针/一次性工作流用后即删。**步骤按「一步一事」写**（#605，check-cost [7] 强制）：一个 `run:` 块塞多件事时，GitHub 只取**最后一条**的退出码，非最后一条失败会被掩盖；有意丢弃某步结论（末行 `exit 0`）必须写 `# 结论丢弃: <理由>` 显式豁免。

12. **E2E 测试一律经 E2E 服务跑，禁止本机直跑**（2026-10-16 定，#739/#744）：任何 E2E（`Category=Integration` 的集成用例，以及 `SideDesk.Tests` 里 `*E2ETests` 命名的真进程用例）**必须经 `tools/e2e-service/` 部署的环回 HTTP 服务触发**，不得在开发机/开发会话的桌面上直接 `dotnet test` 跑。理由：E2E 会拉起真实 SideDesk.exe（AppBar 窗口、全局键盘钩子、桌面 Z 序），直跑会污染开发者的活桌面（`FullscreenYieldTests` 类注释已记「本机跑时需无全屏游戏占用」），且结果与取证散落在本机无处归档、无法回传 CI。**CI 例外**：`verify.yml` 的 `build-test-integration` 跑在**非桌面**自托管 runner 上（三级阶梯②，受 #635 约束），不在本红线约束范围内；`tools/run-e2e.ps1` 的本机调度入口随之废止（保留文件仅作 `-Status` 查锁）。触发方式与部署见 `docs/workflow.md`「E2E 测试执行」节；节点供给见 `tools/provision-e2e-service.ps1`。

## 目录速览

```
├── SideDesk.slnx              解决方案（3 源工程：SideDesk + SystemCleaner + PomodoroSidecar；3 测试工程）
├── src/SideDesk/              主工程全部源码（csproj 在此；根仅入口+基建 ~14 文件）
│   ├── Views/                 设置页/对话框/业务子窗口（128 文件；目录职责判定见 docs/ui-componentization.md「UI 目录职责边界」）
│   ├── UI/                    卡片域：CardCatalog + Yaml 声明式卡片源（数据看板子系统）
│   ├── ViewModels/            MVVM ViewModel（check-registry 不扫此目录）
│   ├── Framework/             基础设施：Lang(i18n核心) AppSettings
│   ├── Services/              76 个服务（顶层 .cs）；Plugins/ 子目录为插件全链路
│   ├── Models/ Controls/ Windows/ Themes/
│   ├── langs/ resources/ data-templates/    运行时资源（CopyToOutput）
├── contracts/                 模块契约：dsh/pomodoro v1 JSON Schema + 生成 C#（模块实现判据，见 docs/plugins.md）
├── gateway/                   Agent 网关边车（Node/TS：ACP/MCP/CLI 三通道调用 + 任务路由，宿主经 HTTP+SSE）
├── plugins/                   6 个插件（三身份分发判定见 docs/plugins.md「分发路径判定」；SystemCleaner 进宿主 bin；DeskClock/DeskPet/HelloWorld 进 _PACK 市场样例；HelloWorldHtml/TavernAI 无 csproj，后者为 aiChat 桥参考实现）
├── sidedesk-admin-backend/    git 子模块：管理后台后端（NestJS）
├── sidedesk-admin-frontend/   git 子模块：管理后台前端（Vue）
├── Vcode/                     git 子模块：微屏后端宿主模块 sidecar
├── KTH/                       git 子模块：企业级 LLM API 网关（Rust）
├── tools/i18n/                词典生成与校验脚本
└── docs/                      领域文档（见下表；英文版 docs/en/，中文为单一事实源）
```

四个 git 子模块（#686）是生态配套仓库：**不参与主机构建、不在门禁扫描面**；首次检出 `git submodule update --init`，gitlink 固定到各自 main 提交。

## 文档地图（按需读取，不要全量加载）

| 任务场景 | 先读 |
|---|---|
| 改构建/打包/发布 | `docs/build.md` |
| 改 UI 文案、新增多语言键 | `docs/i18n.md` |
| 写插件或改插件宿主 | `docs/plugins.md`、`docs/html-plugin-spec.md`（HTML 插件规范全文） |
| 改 WASM 沙箱 / 不可信模块 / 模块运行时契约与池 | `docs/wasm-sandbox.md`（ADR-0027：统一契约 `IModuleRuntime` + 运行时池 `ModuleRuntimePool`） |
| 改便签 Markdown 渲染 / 随包前端库 | `docs/markdown-preview.md`（含 mermaid/KaTeX/Prism 的取用与契约） |
| 代码风格/命名/提交规范 | `docs/conventions.md` |
| 建/改/回 issue（回复核对清单）、issue 查重（向量相似度） | `docs/workflow.md`「issue 回复与核对规范」+ `docs/issue-dedup.md` |
| 写/改界面、拆组件、加 ViewModel | `docs/ui-componentization.md` |
| 找功能入口、巨文件导航 | `docs/file-map.md` |
| 审巨类 / 拆类 / 职责聚类审查 | `docs/domains.md`（领域清单 + 聚类审查法，不按行数排序） |
| 理解整体分层与数据流 | `docs/architecture.md` |
| 历史决策 | `docs/decisions/`（ADR） |
| 开发飞轮/PR 流程 | `docs/workflow.md`（issue→分支→测试→CI→合并） |
| 对象注册表 / 新对象如何被感知 | `docs/registry.md` + `docs/registry.json` |

## 提交规范

中文 conventional commits：`feat:` / `fix:` / `docs:` / `refactor:` / `chore:` + 中文描述。
### 分支基点三查（建 PR 前必做）

`git checkout -B <branch> origin/dev` **可能失败而你不自知**——工作区脏、rebase 残留等都会让它
中止，但随后的 `git commit` 照样成功。若此时用 `git branch -f <branch> HEAD` 补救，
基点就落在**上一个分支的尖端**而非 `origin/dev`。

后果不是「PR 多带了几个提交」那么简单：基点错了意味着**目标分支上最新落地的修复不在你的 PR 里**。
2026-10-23 实测——#790 的分支基在 #818 之前，CI 跑的是 #660 修复前的 `ModuleSidecarHost`，
测试主机照旧崩在 `RegisteredWaitHandle.PerformCallback`。**若那个 PR 被合并，#660 的修复会被静默回退。**

建 PR 前逐项确认，三条都过才推：

```bash
git branch --show-current                      # ① 真的在目标分支上（不是上一条）
git rev-list --count origin/dev..HEAD          # ② 提交数 = 你这次实际做的（多出来就是基点错了）
git diff --stat origin/dev...HEAD              # ③ 改动面 = 你这次改的文件（混进无关文件即基点错了）
```

②③ 跑完再 `git push`。**`git checkout -B` 之后任何一次「正在中止」的提示都不许忽略。**

### 暂存区只放该放的

`git add -A` 会把你调试用的临时脚本（`.py` / `.ps1` / 草稿 `.md`）一并带上。提交前用
`git status --short` 逐行看一遍；rebase / amend 之后尤其要看——上一轮的未跟踪文件会在
`rebase --continue` 时被顺手收进提交。临时文件用 `.` 前缀命名，并在同一会话内删掉。

