# ADR-0030：插件主题契约——native 经 PluginTheme 绑定，HTML 经 `--sd-*` 变量注入

- 日期：2026-10-07
- 状态：已接受（native 侧随 #362 落地；HTML 侧随 #364 落地）
- 关联：issue #362（native 插件契约）、#364（HTML 插件变量注入）；ADR-0017（tokens.v1.json 单一事实源）、ADR-0007（主题 v2 样式层）、ADR-0022（默认值/语义样式聚合）
- 无取代关系

## 背景

审计（2026-10-07）发现插件面的视觉值**完全没有契约**：

- **native DLL 插件**：宿主只给 `PluginHostInfo.Theme/Language` 两个字符串，UI 全靠插件直接 `new` WPF 控件或自写 XAML。最认真的 SystemCleaner 也只是逆向 `TryFindResource("BrushTextMain")` 取 4 个键的快照，不订阅变更，且进度条/按钮仍硬编码 6 处颜色；DeskClock/HelloWorld 全硬编码。
- **HTML 插件**：宿主只下发 `?theme=dark|light` 标识，三个插件各自在 `:root[data-theme]` 自造 `--bg/--accent` 变量，色值互不相同、与宿主色板无映射。

根因不是插件作者不自觉，而是**宿主没提供可遵循的契约**。而词汇表其实早已存在：`tokens.v1.json`（ADR-0017 §2）就是"语义名 → 主题资源键"的单一事实源，随包分发、CI 与运行时共用。

## 决策

### 1. 两条通道，同一份词汇表

| 通道 | 机制 | 实时性 |
|---|---|---|
| native DLL | `PluginTheme.Bind(el, prop, token)`（`Services/Plugins/PluginTheme.cs`），内部 `SetResourceReference` | **实时**（动态引用沿视觉树解析到 Application 资源，换肤自动刷新） |
| HTML | 宿主注入 `--sd-*` CSS 变量到 `:root`（`--sd-text-muted` 等，语义名 `.`→`-`），`themeChanged` 事件携带全量 map 更新 | **实时**（setProperty 即改） |

两侧 token 名逐字相同（`text.muted` ↔ `--sd-text-muted`），同读 `tokens.v1.json`，任一侧新增 token 另一侧自动获得。

### 2. Bind 优先，快照兜底

- `Bind` 是首选：插件不用订阅任何事件、不用处理换肤时机。
- 非依赖属性场景（自绘、DrawingContext、ProgressBar 告警态切换）用 `GetBrush`/`FontSize`/`Radius` 快照口径，文档明示须配合 `PluginHostInfo.Changed` 重取。
- **未知 token 一律静默回落**（Bind 跳过、快照回落 fallback），不抛异常——这是插件兼容旧版宿主的机制，与 ADR-0017 §1 的"不宽容"哲学不同：那边管的是宿主渲染路径上的声明，这边管的是插件进程外的二进制兼容。

### 3. 样式优先于模板

`PluginTheme.Style("button.primary")` 让插件直接挂宿主封装样式（含 hover/pressed/disabled 三态与圆角令牌），插件**不再自写 ControlTemplate**。SystemCleaner 改造实证：自定义按钮模板（3 个硬编码绿 + 圆角字面量）整体删除。

### 4. 词汇表扩充走常量段

插件需要的「状态良好/超限告警」语义色收进 tokens.v1.json 的 constant 段（`status.success`/`status.danger`，色值取 ADR-0007 的 Codex 色阶令牌），不开放插件自定义 token（与 ADR-0017 §5 的能力最小化一致）。

### 5. HTML 侧向后兼容

`data-theme` 属性保留下发；插件用 `var(--sd-bg, var(--bg))` 回落式引用，旧版宿主（无注入）与未改造插件行为均不变。

## 后果

- 正面：插件视觉首次可随宿主统一换肤；native/HTML 共用词汇表，契约文档（plugins.md / html-plugin-spec.md §7）可机器生成清单；SystemCleaner 成为参考实现
- 负面/边界：
  - `--sd-*` 注入清单是新契约面，定型后删改变量名贵——按 tokens.v1.json 全量注入避免挑挑拣拣
  - DeskClock/HelloWorld 等市场样例仍是硬编码旧写法，属教学样例的存量，随触批迁移（不阻塞本 ADR）
  - 宿主自有 WebView2 页（MarketWindow/LoginWindow 等）同机制收益，本次不做，待真实需求驱动
