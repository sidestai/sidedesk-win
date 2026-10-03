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

## 修订（2026-09-29，P2 收尾）：格式契约唯一化 + 首批混合迁移的最终归宿

### 1. 只支持一种声明格式（YAML），不接受 XAML/JSON 双格式

**问题**：是否应该支持多种声明格式（如 XAML 与 JSON 并存）以"解决跨平台问题"？

**裁决：不做。跨平台靠的是契约中性，不是文件格式。**

- **XAML 是最不跨平台的选项**：XAML 不是数据格式，它是**对象图的序列化** —— 每个 XAML 方言
  直接实例化各自平台的类型（WPF/Avalonia/WinUI/MAUI 四家互不兼容）。把 XAML 当输入格式，
  等于把"实例化哪个平台的控件"写进声明 —— 这正是本 ADR 要移除的耦合本体。
- **本 ADR 的设计已经跨平台**：声明是**中性词汇表**（`nodes.v1.json` 节点 + `tokens.v1.json`
  语义 token，不含任何平台类型）；每平台只需移植**一个渲染器 + 一张语义名→资源键映射表**。
  YAML 与 JSON 是同构的序列化，谁都不比谁更"可移植"。
- **多格式的真实代价**：N 份解析器 × N 条门禁道（快道是按行扫 YAML 的，JSON 得另写）×
  同一张卡两种写法的**评审漂移**。违背 ADR-0013/0020 的单一事实源原则。
- **换格式的逃生舱保持在原处**：解析收敛在 `UiDocumentLoader` 一个文件里（本 ADR 未决事项
  早已记录"替换成本集中在那一个解析器文件"）。若将来出现机器生成卡片的场景，生成器直接
  产 YAML 即可 —— 人读人写、机器写机器读，同一格式。

### 2. P2 首批卡片最终归宿（代码读毕的证据版，取代计划里的预估表）

| 卡片 | 归宿 | 证据 |
|---|---|---|
| DailyActivity | **✅ 已迁（混合）**：三视图声明 + 数据源；菜单留宿主 | 异步动态填充的菜单经 WrapWidget 会复制丢失 |
| DataDashboard | **✅ 已迁（混合）**：项卡视觉声明 + 数据源订阅；每项右键菜单/点击留宿主 | 每项行为需要 DataDashboardItem 对象身份，静态动作名表达不了 |
| Calendar | **留命令式** | 悬停 Popup + 250ms 延时关闭计时器（纯宿主行为）；`FS(42)` 表外字号（阶梯顶到 hero=32，不为单卡发明 token）；活动小点管线 |
| ScreenTime | **留命令式，入宿主节点批次** | Pie 视图是 Canvas+Path/ArcSegment 自绘几何；List/Category 比例条需数据驱动的 Star 列宽拆分；4 视图 × 风格菜单。强迁需 2-3 个新节点，触发本 ADR §1 的"节点 >12 该停"绊线 |
| SignalLight | **留命令式，入宿主节点批次** | 三套条件引擎（闪烁/关/开 × All/Any 模式）+ 系统时钟算相位的闪烁定时器（动态启停）+ 1 秒监控定时器 + 状态优先级机 + 双定时器与订阅的卸载清理。塞进声明模型则节点=整个 builder，声明层什么都不剩 |

**"入宿主节点批次"不是无限期搁置**：SignalLight / ScreenTime-Pie 与 Pomodoro 环、
ImageCarousel 需要的是**同一种机制**（自绘宿主节点：C# 实现渲染、声明只给 props）。
一批做掉（一个渲染器扩展会话），比逐卡挤压便宜且安全 —— 那批的验收物沿用
tools/ui-render-harness（自绘节点出图后可与旧实现逐像素比对）。

### 3. 闸门 3（windows.json 冻结夹具）已落地（2026-10-02，#136）

issue #136 列了三条机器可验的闸门，前两条早已就位（巨类绊线走 `check-ui-decoupling` 的"只减不增"基线，比原定的"连续两期不降"更严；门禁阳性对照走 `check-ui-yaml.ps1 -SelfTest` 与权威道单测）。**第三条此前是空的**，本条把它补上：

- 夹具：`tests/SideDesk.Tests/fixtures/windows-frozen.json` —— 覆盖 `WindowConfigManager` 往下 15 个受检类型的**全部可读写字段**，以及 `PanelType` 的 25 个取值各一张面板。
- 断言（`WindowsFrozenFixtureTests`）：① 受检类型每个字段都在夹具里出现；② 反序列化→再序列化**逐路径比对，不丢字段也不改值**；③ 面板类型齐全。
- **为什么是冻结而不是按模型生成**：生成出来的夹具永远 100% 覆盖，等于没有守卫。冻结之后，给 `PanelItem` 加字段而夹具没补 → ① 立即变红并点名字段。

阳性对照已做：删掉夹具里的 `PanelHeight` → ① 如期报「PanelItem 有字段未进冻结夹具：PanelHeight」。

## 修订（2026-10-03，Stage 4e）：表达力缺口盘点与 `Text.emoji` 首个补丁

`[UI-2] #72` 的 Stage 4e 逐卡迁移时，把"声明式管线还差什么"盘点成四条，全文记在 **issue #238**（不复述）。本条只记录**已决的那一条**：

### `Text.emoji`（opt-in 彩色 emoji 文本）

- **缺口**：`RenderText` 一直建普通 `TextBlock`，而面板里文本类元素普遍用第三方包 `Emoji.Wpf.TextBlock`（面板相关文件 129 处使用点）。用户内容（便签、待办、剪贴板、倒计时名称）可含 emoji，迁到声明式会渲染成单色字形 —— 是**内容显示错**，不是外观微差。
- **决策**：声明 `emoji: true` 才换 `Emoji.Wpf.TextBlock`，**不做默认全量替换**。两条理由：① 已验收卡片（每日活跃 / 系统监控 / 屏幕时长…）的渲染路径必须逐像素不变；② 权威道用**精确类型**断言（`Assert.IsType<TextBlock>`）钉住这些卡片，全量替换会让一批已验收用例变红 —— 那是把"外观回归"伪装成"测试要更新"。
- **实现约束**：`Emoji.Wpf.TextBlock` **遮蔽**了 `Text` 依赖属性（自有同名 DP），写基类那个属性不会上屏。故 `RenderText` 拆出 `ApplyTextProps(..., Action<string> writeText)`：其余属性照旧作用于 `TextBlock` 基类，**只有文本由调用方指定写到哪个属性上**。
- **与 `wrap` / `trim` 同类**：`emoji` 是**构建期**属性（决定建哪个控件），走 `StructuralProp` —— 写成绑定会记日志，不静默退化成普通 `TextBlock`。
- **首个消费者留到下一批**：便签卡（用户内容确实含 emoji）。本批不动任何已落盘卡片，外观零变更。

其余三条缺口（`Text` 无装饰属性、`Toggle` 无 `bind`、`reserved.planned` 的 8 个节点）仍旧未决，按卡片批次逐个补。

### 便签卡：为什么不做 `Repeat` 化（2026-10-03，Stage 4e 同批）

逐行核对后，「`Repeat` + 通用节点」的路线**不成立**，改走宿主自绘节点（`StickyBoard`）：

- `RenderButton` 只写死 `Height 28 / Margin 0,3,0,3` 且**不调** `ApplyCommon`，`Button` 节点只声明 `label/color/size/enabled` —— 行尾那个 18×18、透明底、hover 才显形的 ✕ 表达不出来；
- `Text` 节点没有 `tip`，`Grid` / `Stack` 没有行高；
- 硬补这些等于让**通用**节点朝单卡外观生长，与 §5 的自绘节点定位、以及 `Repeat` 注释里「等真有卡片这么用再泛化」相悖。

于是：行视觉（22px 行 / hover 显隐 / 彩色 emoji 预览 / 200 字截断 tooltip）归 `Nodes/StickyBoardNode`；
每行的点击、删除、右键菜单归宿主，按 `Rows[i] ↔ notes[i]` 位置接线（与 SignalLightBoard 同一契约）。
`notes` 走类型直通（便签原对象，身份不能丢），`editMode` 由数据源给 —— 节点不读宿主状态。

**结论**：「列表卡一律 Repeat 化」不成立 —— 逐卡看行内交互密度再选形制（这正是缺口四要一张张补的原因）。

### 待办卡：自绘节点的第二例，以及「对话框留宿主」的边界（2026-10-03，Stage 4e 第四批）

待办卡按便签卡同形迁（`TodoBoard` 节点 + `TodoSource` + `todo.yaml` + 宿主分片），它同时验证了自绘路线
**能绕过缺口二与三**：完成态删除线、行内勾选状态都由节点自绘，不必给通用节点补装饰属性与双向绑定
（`Text.decoration` / `Toggle.bind` 因此暂挂 —— 只在多卡共用同一语义时才值得补）。

一条新增的边界判据（本批实测）：**跨卡片职责与高耦合对话框不出主文件**。

- `TodoReminderTick`（每 30 秒扫描**所有面板**的待办做提醒）留主文件 —— 它不是单卡职责；
- `ShowTodoDetail`（详情窗口，107 行、十余处主题键取用）留主文件 —— 搬进新分片会让新文件的
  主题耦合额度（0）当场爆掉。它属于 Views 层的后续批次，不是卡片迁移的范围。

另有一处分工值得记下：**复选框样式由宿主补**（节点只建裸 `CheckBox`，宿主 Wire 时套上样式）——
样式的键在 `NativeModePanel`（删掉旧行构建器后计数净额不增），而新文件的耦合额度必须为 0。

### `WebView` 节点上线：planned 名单开始兑现（2026-10-03，Stage 4e 第五批）

百度搜索卡迁声明式，同时把 `nodes.v1.json` 里**预规划**的 `WebView` 节点实现掉 —— 按 §6
「上线一个节点 = 同时改注册表与 `UiRenderer.RenderableTypes`」，本批同步把它从 `reserved.planned`
移除。`planned` 名单自 P0 起就是「注册表说支持、实现还没有」的护栏，这是它第一次被兑现。

两条形态决定：

- **url 只接受绑定**：文本槽位规则（§3）只允许 `@key` 或 `{path}`，而 URL 既不是词典键也不该翻译 ——
  绑定是唯一合规形态，也让「可配置起始页」将来只改数据源一个点；
- **释放语义与旧实现对等**：节点自持幂等 `Dispose`，但**驱动时点归宿主**（全量重绘前统一释放，
  与旧的 `_panelWebViews` 清单同一处）。刻意不挂 `Unloaded` —— 整块面板被暂时换出也会触发它，
  那时释放会让回来的卡片变死控件。宿主侧新增 `TrackPanelDisposable` 接缝承载这件事。

### 剪贴板收藏卡：行内耦合能不能 token 化，决定卡片的迁移顺序（2026-10-03，Stage 4e 第六批）

自绘节点路线到这里已是第四个列表卡（便签 / 待办 / 剪贴板收藏，加网页卡）。本批选卡时确立了
一条**排序依据**，值得写下来 —— 它同时解释了计时器卡为什么**被推迟**：

- 剪贴板收藏卡的行内有 3 处主题键取用 + 2 处写死字号，但**全部能映到 token**（`text.main` /
  `text.secondary` / `text.muted`；`small` / `smallPlus` / `tiny`，后者正是旧实现的 `FS(10)`）——
  于是行视觉可以整体进节点，新文件保持零耦合；
- 计时器卡的行内**没有可比配的 token**：开关圆钮的 `Brushes.IndianRed` 与 `rgb(52,152,219)` 是
  两态专用色，`CreateTimerCard` 另有 159 行、7 处主题键取用。硬搬进新文件会当场把零耦合额度顶爆，
  所以它必须**先做一轮主题 token 化**（或在节点里显式引入两态语义色），排在其后。

**判据**：一张卡能不能进自绘节点批次，先看它行内的颜色/字号/主题键能否一一映到
`tokens.v1.json`。能映 → 该批可做（新文件零耦合）；不能映 → 先补 token 或改用别处（宿主侧 helper、
基线显式变更），不要为了赶批次把耦合搬进新文件。
