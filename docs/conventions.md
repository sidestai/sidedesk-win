# 代码约定

## C#

- 命名空间 `SideDesk.*`（插件工程用自己的根命名空间，如 `SystemCleaner`）
- **新代码一律 file-scoped namespace**：`namespace SideDesk.Services;`
- 注释用中文（`///` XML 注释与行内注释），公共 API 必须有 `///` 摘要
- `Nullable` + `ImplicitUsings` 已全局启用，新代码不写冗余 using
- 4 空格缩进；UTF-8（详见 `.editorconfig`）
- **含非 ASCII 的 `.ps1` 必须带 UTF-8 BOM**：Windows PowerShell 5.1 读脚本**按 BOM 判编码**，
  没有 BOM 就按 ANSI（本机代码页）解，中文字面量与注释会变乱码——轻则文案花掉，重则**语法直接崩**
  （字符串引号被吃、块结构失配），进程起来即退。门禁 `tools/check-ps1-encoding.ps1`，零容忍。
  实测教训（2026-10-18）：`FakeVcodeAcpAgent.ps1` 因此崩在 `session/prompt` 段，表现为 Vcode 侧
  「`acpState=failed` / `initialize` 超时」——**看起来像模块的 ACP 客户端坏了**，实际是替身没起来；
  同日发现 `tools/run-gates.ps1` 等 9 个门禁脚本、`tools/provision-win-node.ps1` 同病，
  即文档里写的 `powershell -File tools/run-gates.ps1` 在 5.1 下**当场语法崩**。
- TODO 统一格式 `// TODO(上下文): 描述`（上下文=日期或关联功能域），禁止裸 TODO；修完即删，不用 TODO 记需求

## XAML

- 2 空格缩进
- 用户可见文案用 `{l:T 键}`（`xmlns:l="clr-namespace:SideDesk.Framework"`），禁止硬编码
- 主题资源引用走 `Themes/` 字典（DarkTheme/LightTheme/Styles/Typography），不要在控件里写死颜色

## 日志

- 一律 `Framework.RuntimeLog`（Release 可用）；**禁止新增裸 `Debug.WriteLine` 作为唯一日志**（Release 下被编译剔除 = 线上静默）
- 级别语义与 category 命名见 `docs/observability.md`；新代码用双参形态 `RuntimeLog.Info("category", "message")`
- 空 `catch { }` 禁止新增；存量触碰某文件时顺手补 `catch (Exception ex) { RuntimeLog.Warn(...); }`
  - **有门禁**：`tools/check-silent-catch.ps1`（棘轮只减不增）；确需静默的在 `catch` 行写 `// 静默: <理由>`（单行可加，对冻结巨类净增 0 行）
- 用户可见报错走 UI（ThemedMessageBox），日志是诊断面不是报错面

## 修复纪律：修机制，不补症状

适用于任何问题（bug / 文档不一致 / 流程断链 / 模板缺规则 / CI 配置错）：

- **禁止只手动修当前实例**——先反查"什么机制缺失让它能发生"（缺规则？缺检查项？缺映射？缺门禁？），**修机制，机制修完再补当前实例**
- 文档场景：用 `docs/workflow.md` 的「能力 ↔ 文档 映射表」反查
- 通用方法论与实例见 `docs/workflow.md` 的「修复方法论」节

## 门禁脚本必须有自检（2026-10-18 立：#769）

**每个门禁脚本必须实现 `-SelfTest`，且同时写阳性与阴性两类对照。**

| 对照 | 要求 | 缺了会怎样 |
|---|---|---|
| **阳性** | 合法输入必须**零报错** | 「判据恒返回错误」也会全绿——门禁看起来在工作，实际在误报 |
| **阴性** | 每类非法输入各一例，必须**被检出** | 「判据恒返回空」也会全绿——门禁看起来在工作，实际什么都没查 |

**两类必须同时写**，这是本条规则的核心。只写阴性的门禁在"判据写错但恒返回错误"时照样全绿；只写阳性的门禁在"判据恒返回空"时照样全绿。

### 为什么要有这条规则（连续三轮的同一个形状）

| 实例 | 形态 |
|---|---|
| #760 | 首版 `return ,$list` 让整个 List 当单个元素返回——「ADR 中文 1 份」（实际 36 份）|
| #760 | 报错文本变成 `List`1[System.String]` |
| #763 | `if/continue` 早退让第二条判据永远看不到样本，只报出第一条 |
| #602 | 孤儿检测在 Linux 下路径分隔符不归一，**恒为「零孤儿」静默全绿** |

共同点：**判据写错了，但它自己不会红**。#602 尤其说明问题——它静默全绿了很久，因为从来没人做过阳性对照。

### 执行

- 门禁：`tools/check-selftest.ps1`（第 17 道，`-SelfTest` 自身也带 1 阳性 + 3 阴性 + 1 边界）
- 登记：`tools/rules.json` 的 `gate-must-have-selftest`
- 参考实现：`tools/check-registry.ps1 -SelfTest`

### 判据边界（写清判不了什么）

- **判不了对照写得对不对**——源码里有断言，不代表断言的是真阳性。这层只能靠 review
- **判不了覆盖率**——10 条判据只给 1 条写对照也算过
- **只看形状不看语义**：阳性断言写成恒真也判不出来（要判这个只能执行并注入变异，会引入"跑门禁去跑门禁"的递归）

## 巨型文件策略

App.xaml.cs（~160KB）、SettingsWindow.xaml.cs（~330KB）、MainWindow.xaml.cs（~110KB）已按功能拆出 partial（如 `SettingsWindow.MyData.cs`）；像设置页这种「整页」级改动，则新建 `Views/XxxSettingsPage.xaml` + `ViewModels/XxxSettingsViewModel.cs`（[UI-2] #72）。**在这些类上新增功能时，新建 partial 文件**而不是写回主文件；partial 命名：`<类>.<功能域>.cs`。

拆 partial **不解除** `check-ui-decoupling` 的**类聚合**棘轮（`classLines`）：按 partial 归并后的类行数同样只减不增。切分片能让「单文件冻结」好看，但类本身没变小——那叫切片，不叫拆分。

行数与耦合是两道独立的棘轮（`classDomainFanout`，#385）：一个类横跨的**领域数**（清单见 `docs/domains.json`）同样只减不增——哪怕行数没涨，把别的领域的活引进来也会红。真正的拆分方向是「把该领域的活还给该领域」；动手前先按 `docs/domains.md` 的聚类审查法给成员分组，按组迁移，不要按文件行数切。

## 提交

- 中文 conventional commits：`feat:` `fix:` `docs:` `refactor:` `chore:` `perf:` `test:`
- 一次提交一件事；改文案的提交必须先过 `check-i18n.ps1`

## 行尾纪律（2026-09-20 立：autocrlf 三连坑后）

仓库 C# / 词典 JSON 等基线 blob 为 **CRLF**，而本机 `core.autocrlf=true` 会在 `git add` 时把工作区 CRLF 转成 **LF 入库** → 与基线全文件 diff（PR #41/#43 各中招一次，22k/7.6k 行假 diff）。

- **程序化修改文件**（python/脚本）必须字节级读写，保留原行尾与 BOM——禁止"读文本→重写"丢行尾
- **绕过转换入库**：`git -c core.autocrlf=false add <files>`（工作区 CRLF 原样入库 == 基线）
- 提交前自查：`git show --stat` 出现全文件级 +/-（数百上千行）即行尾事故，停下修复而非推送

## 分支

- 主开发分支 `dev`；稳定后 dev→main 晋升发布；大改动走特性分支（如 `restructure/ai-coding-layout`）

## 语言规范（2026-09-20 立：#38 英文标题教训）

**面向人的仓库协作内容必须中文**——无论是人写的还是脚本/CI 自动生成的：

| 场景 | 要求 | 说明 |
|---|---|---|
| commit message | 中文（见提交节） | 已有规范 |
| issue 标题/正文 | **中文** | 含自动化创建的（如 [AUDIT]——前缀可英文，描述必须中文） |
| PR 标题/正文 | **中文** | |
| 文档（docs/、README、ADR） | 中文 | |
| 代码注释 | 中文（红线 #4） | |
| workflow/步骤名 | 中文 | |

**不强制中文**（技术标识符，英文是惯例）：分支名、代码标识符（类/方法/变量）、文件名、
日志消息（RuntimeLog 输出，混合现状可接受——日志面向诊断不面向协作审查）。

审计强制：audit-flywheel.ps1 标题语言检查检测最近 issue/PR 标题非中文（含自动生成内容），
发现即列入 [AUDIT] 报告。AI 协作者注意：默认输出常是英文，生成任何上述场景内容前自查。

### 英文版文档的覆盖策略（2026-10-18 立：#392 定案落地）

`docs/en/` 是**按需补齐**，不是全量镜像——**不追求逐篇同步**（#392 的方案第 4 条）。
判据只要求**子集关系**：

| 判据 | 含义 |
|---|---|
| `docs/en/` ⊆ `docs/` | 英文版只能翻译"中文里确实存在"的文档。**反向不要求**：中文有、英文没有是正常状态（尚未翻译） |
| 文件的 `NNNN` 编号在两侧一致 | ADR 改号时英文版跟着改名，否则会出现"英文 0035 / 中文 0036"的错位 |

**为什么不做全量对账**：中文是单一事实源，英文跟随式更新；把"缺哪几篇"做成红门禁等于逼着每篇内容改动都去同步翻译，而翻译质量不随自动化提升——结果是抄一份机翻凑数，比缺着更糟。

**这条策略此前只存在于 issue #392 的正文里，没有写进任何常驻文档**——于是"要不要对账英文目录"这个问题一度无从回答。现在写在这里，判据与文档同源。

## AI 协作声明（2026-10-09 立）

**每个 issue 的正文必须写明产出它的模型与 AI coding 工具**——纯人工编写的填「无」。统一格式（issue 模板已带此节，审计按字段名机械匹配）：

    ## AI 协作声明

    - 模型：
    - AI 工具：

| 字段 | 写什么 | 例 |
|---|---|---|
| 模型 | 产出/修改内容所用的大模型；多模型协作时写主要那个 | `Claude Fable 5.1`、`GPT-5`、`Qwen3-Coder` |
| AI 工具 | 承载它的 coding agent / IDE 插件 | `Claude Code`、`Qoder`、`Cursor`、`Copilot`、`无（人工编写）` |

**为什么**：issue 是缺口的归因入口。不写模型/工具，「这类漏是不是某个工具特有的」「换了模型之后这类漏少了没有」就永远问不出来——归因只能靠回忆，而回忆不可审计。

**适用范围**：

- 新建 issue；脚本/CI 自动创建的同样适用，写生成它的脚本与模型（如「模型：无（脚本生成）／AI 工具：audit-flywheel.ps1」）
- 存量 issue 不追认；被再次编辑或关联新 PR 时顺手补上
- 只约束 issue；PR 侧的产出信息由 commit 尾部的 `Co-Authored-By` trailer 承载。**例外**：PR 正文／评论里的「会话消耗声明」同样受本节约束，见下方子节

**审计**：`tools/audit-flywheel.ps1` 的「AI 协作声明」检测规则生效日（2026-10-09）之后新建的 open issue，缺字段即 finding。

### 会话消耗声明（2026-10-10 立，教训见 #621）

定时任务与 AI 会话在 PR 正文／评论里声明「本会话消耗多少 token」时（`gitub-*` 类定时任务 skill 强制要求），**写的必须是真实消耗**，且按输入／输出拆开：

| 口径 | 取法 |
|---|---|
| 输入缓存命中 | Σ `message.usage.cache_read_input_tokens` |
| 输入未命中 | Σ `message.usage.input_tokens` + `message.usage.cache_creation_input_tokens` |
| 输出 | Σ `message.usage.output_tokens` |

- 数据源：本会话 transcript（`~/.claude/projects/<项目目录>/<sessionId>.jsonl`），逐条 assistant 消息的 `message.usage`，**按 `message.id` 去重**（同一次 API 响应会重复写多条）后累计。
- **禁止**拿 `get_usage` 的「上下文占用」充当消耗——那是写作时刻的窗口填充量，与累计消耗差 1~2 个数量级（#621 实测：第五轮正文写 98,031，真实消耗 3,039,402）。窗口占用不是不能写，但要**标明是窗口占用**，与消耗分列，不得混称「token 消耗」。
- 命中量级常远大于上下文窗口，属正常：每次请求都重发完整上下文，缓存命中部分按折扣计费但 token 数照计。这正是「消耗」与「窗口占用」的量纲差异。
- 声明格式：`本会话 token 消耗：缓存命中输入 X／未命中输入 Y／输出 Z，合计 N（会话内 M 次请求）`

**审计**：机器只能判**字段完整性**——PR 正文出现会话消耗声明时须同时含「缓存命中／未命中／输出」三类字段（`tools/audit-flywheel.ps1` 会话消耗声明检查）；数值真伪判不了（CI 里没有会话 transcript，判据不假装能判），如实写明。
