# 代码约定

## C#

- 命名空间 `SideDesk.*`（插件工程用自己的根命名空间，如 `SystemCleaner`）
- **新代码一律 file-scoped namespace**：`namespace SideDesk.Services;`
- 注释用中文（`///` XML 注释与行内注释），公共 API 必须有 `///` 摘要
- `Nullable` + `ImplicitUsings` 已全局启用，新代码不写冗余 using
- 4 空格缩进；UTF-8（详见 `.editorconfig`）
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

审计强制：audit-flywheel.ps1 B7 检测最近 issue/PR 标题非中文（含自动生成内容），
发现即列入 [AUDIT] 报告。AI 协作者注意：默认输出常是英文，生成任何上述场景内容前自查。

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
- 只约束 issue；PR 侧的产出信息由 commit 尾部的 `Co-Authored-By` trailer 承载

**审计**：`tools/audit-flywheel.ps1` 的「B13 AI 协作声明」检测规则生效日（2026-10-09）之后新建的 open issue，缺字段即 finding。
