# ADR-0017：声明式 UI 层——YAML 描述布局，Schema 描述交互

- 日期：2026-09-28
- 状态：**P0 已落地**（门禁 + 两个注册表）；渲染器在 P1
- 关联：issue #136；ADR-0011（UI 组件化）、ADR-0012（接线基元与门禁）、ADR-0013（契约边界）
- 取代关系：**修订 ADR-0012**「不另起平行工程」的结论；**兑现 ADR-0012 §1 挂账未做的 `ThemeTokens` 单一出口**

## 背景

界面**不是声明式的**：XAML 3,865 行 vs code-behind 26,226 行（678%），`Controls/NativeModePanel.xaml.cs` 11,142 行、21 个 `Build*Widget` 用 `new` 手搓控件树。要把它变成 YAML 声明 + 宿主渲染。

**做之前先量了三件事，它们决定了本 ADR 的形状**：

1. **`Build*Widget` 21 个方法体合计 1,815 行 = 该文件的 16.3%**（24 个 builder 全算 2,167 行）。它们多是薄壳，真正体量在 helper 里（FileArea 的 helper 约 1,350 行）。⇒ **声明面小，渲染器就小**；剩下 ~84% 是逻辑，属"模块进程化"（ADR-0018）的对象。
2. **24 个面板里纯数据型只有 2 个**（系统信息、每日活跃），交互型 10 个、混合 12 个。⇒ 渲染器**必须**支持自定义节点与宿主组件库，否则后 22 个表达不了。
3. **没有任何门禁读 YAML**：`check-i18n` 只遍历 `*.cs`/`*.xaml`，`check-registry` 是 `*.cs`+`*.md`，解耦/接线/主题只扫 `*.cs`，样式扫 `*.cs`+`*.xaml`。⇒ **直接搬 = 用"13 语言覆盖静默退化 + 主题字面量失控"换格式统一，且没有红灯。**

## 决策

### 1. YAML 只描述"长什么样"，交互交给 Schema

**YAML 管**：布局树、属性、数据绑定目标。
**YAML 不管**：事件处理、状态流转、条件渲染 —— 用它表达这些会迅速不可维护。
- `events: { click: toggle }` 里的 `toggle` 只是一个**动作名**，形状由该模块的 `actions.schema.json` 约束，逻辑在模块里。
- **条件仅允许布尔路径**（`if: "{stats.hasData}"`），**禁止比较与运算**，计算归后端。

### 2. 两个注册表是**唯一判据源**，门禁与渲染器共用同一份

| 文件 | 承载 |
|---|---|
| `src/SideDesk/resources/ui/nodes.v1.json` | 节点白名单：每个 `type` 允许哪些 `props`/`bind`/`events`，以及每类 prop 的**值契约**（`textToken`/`colorToken`/`sizeToken`/`radiusToken`/`number`/`bool`/`choice`） |
| `src/SideDesk/resources/ui/tokens.v1.json` | 语义名 → 主题资源键（键名逐字取自 `ThemeManager.ApplyTheme` 与 `Themes/Typography.xaml`） |

两者随包分发（`<Content Include="resources\ui\**\*" />`）—— 运行时也要按它们校验插件提交的 YAML，不只是 CI。

### 3. 文本槽位只接受 `@key` 或 `{path}`；`icon` 是唯一豁免

`@domain.key` 走 `Lang.T`；`{path}` 是数据绑定。裸字面量（含 ASCII）一律拒绝 —— 因为门禁无法区分"英文文案"与"忘了翻译的中文"。

### 4. 语义 token 替代字面量 —— 顺带偿清 ADR-0012 的挂账

ADR-0012 §1 承诺过一个"`ThemeTokens` 单一取色出口"，**至今未做**。本 ADR 用一张 JSON 表把它做成：
- YAML 里写 `color: text.muted`、`size: title`、`radius: card`，不写 `#FF0000` / `14` / `6`。
- 渲染器从表里取值，**代码里连一个 `"BrushTextMain"` 字面量都不出现** —— 这同时满足 `check-theme-coupling` 的「新文件耦合额度为 0」。

**这条不是形式主义**：`check-theme-coupling` 的 `[2/2]` 对不在基线里的新文件**额度就是 0**，一个 `FontSize = 14` 即 ERROR。把映射放进 JSON 是把那个约束变成设计，而不是绕着它走。

### 5. v1 **不开放插件自定义节点**

自定义节点 = 在渲染路径上跑插件代码，而渲染跑在宿主 UI 线程里 —— 与 ADR-0019 的"能力最小化 + 审计"直接冲突（参见 2026 年 LayerX 那类"扩展能力接口设计不当导致链式 RCE"的教训）。
**插件的扩展点是宿主节点 `PluginHost`**（对应今天 `ISideDeskPlugin.CreateUI()`）。新增宿主节点永远是宿主仓库的 PR，必须同时改 `nodes.v1.json` 与实现。

### 6. 门禁分两条道，且**如实声明快道的边界**

| 道 | 形态 | 能做到 | 做不到 |
|---|---|---|---|
| **快道** `tools/check-ui-yaml.ps1` | PowerShell **词法扫描，不解析 YAML** | 后缀扫描、CJK 与 hex 正则、按属性名的 token 解析、`type` 白名单、拼错的属性名报 WARN | 「某属性是否属于该节点」「根对象是否有未知键」—— 那需要真实解析 |
| **权威道**（P1） | 单元测试，YamlDotNet + 真实渲染器类型 | 结构化校验：逐节点的 props 集合、根对象未知键、节点注册表与代码工厂的漂移锁 | — |

**为什么不把解析塞进 PowerShell**：手写 YAML 解析器是 bug 温床，而门禁本身必须可信。计划明确不在 PowerShell 里写解析器。
**快道已做阳性对照**（`-SelfTest`）：CJK / 非 key 文本槽位 / hex / 非 token 字号 / 未知节点 —— 五条夹具**全部如期变红且指名 file:line**，同时一份合法样例**不被误报**。

### 7. 顺带补上一个既有缺口

`check-theme-coupling` 的 `hardcodedColor` 正则（`\bColors\.[A-Z]\w*` 或 `\bColor\.FromRgb\(`）**不匹配十六进制字符串**，所以 `"#FF0000"` 一直能溜过去。本 ADR 的 G2 在 YAML 侧把 hex 与 `rgb()` 一并拦住。
⚠️ **若将来把这条正则也补进 `check-theme-coupling`，会让该计数器上升**，而它是"只减不增" —— 那将是一次**有意的、必须在 PR diff 里可见**的基线变更，不是偷偷放水。

## 后果

**利好**
- 界面首次有"契约"：节点白名单 + 文本槽位 + token 表 —— 三者都可机器校验。
- `check-theme-coupling` 的"新文件额度 0"从障碍变成设计约束（token 表进 JSON）。
- 偿清 ADR-0012 挂账的 `ThemeTokens` 单一取色出口。
- 新增一个面板类型不再需要改 5 处 switch（P2 起由注册表驱动）—— 今天 `PanelType` 还被 switch 在同步/持久化层共 8 处。

**代价与边界**
1. **新增依赖**：采用 YAML 需 YamlDotNet（权威道与渲染器都要）。仓库无 YAML 解析器，且对依赖钉得极紧 —— 记账，不隐瞒。
2. **`resources/ui/**` 落在 `resources/` 下**，因而被该目录的 `.gitattributes`（`* -text -diff`）覆盖 —— **它的 diff 在评审里看不见**。这与 `tuning.json` 同病；两个注册表是本 ADR 的核心契约，**看不见 diff 是真实代价**，需要时单独给它们一条更具体的 attributes 规则。
3. **快道的能力边界**（见上表）是**明说的**，不假装覆盖。
4. 渲染器要满足"新文件 ≤800 行"与"新文件主题耦合 0"两条硬约束 —— 文件切分按此设计。

## 未决 / 延后

- **渲染器与宿主组件库**：P1。组件清单（`Meter`/`Repeat`/`Section`/…）会随 P1 的两张试点卡定型。
- **YAML 与 JSON 的取舍**：本 ADR 按用户指定采用 YAML（可读性优先，注释友好）。JSON 能省掉一个依赖 —— 若将来后悔，替换成本集中在那一个解析器文件里。
- **`planned` 节点**（`List`/`Badge`/`CalendarGrid`/`Carousel`/`FileDrop`/`WebView`/`PluginHost`）已在 `nodes.v1.json` 里列出但**尚未实现**，此刻用作 `type` 会被门禁拒绝 —— 这是有意的，避免"注册表说支持、实现还没有"。
