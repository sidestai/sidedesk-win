# ADR-0007：主题 v2——样式层激活（字体/圆角随主题切换）与 Codex 风格

- 日期：2026-09-20
- 状态：已接受
- 关联：issue #46；风格基准来源：`reCodex/reverse` + `reCodex/ui-harvest`（真实 Codex 应用采集）

## 背景

审计（issue #46）结论：
- **配色已统一解耦**：31 资源键集中 `Themes/*.xaml`；消费端 517 处 `DynamicResource`、0 处 `StaticResource`；
  `ThemeManager.ApplyTheme` 从 JSON 12 颜色字段派生 24 键；10 套内置主题。
- **样式（字体/圆角/间距）未解耦**：JSON 的 `font.*` 与 `layout.*` 是**死字段**（定义未应用）；
  `FontFamily` 未资源化；圆角为 172 处散落字面量（XAML 86 + C# 86）。
- 用户需求：现有风格与 **OpenAI/Codex UI 风格**可切换。

## 决策

### 1. 版本门控：v1 = 颜色，v2 = 颜色 + 样式（关键兼容设计）

`JsonTheme.Version` 升级语义：**v1 主题（历史 10 套）行为与外观完全不变**（死字段继续忽略）；
**v2 主题启用样式层**：`ApplyTheme` 版本 ≥2 时额外应用——
- `FontFamilyMain`（字体家族，经 App.xaml 隐式样式挂到所有 Window/ContextMenu/ToolTip）
- 11 个 `FontSize*` 键按 `font.size / 13` 等比缩放
- 圆角四档 `CornerRadiusSmall/Medium/Large/XLarge`：以 `layout.cornerRadius` 为 Medium，上下各推一档

不采用"激活全部主题字段"：历史主题的 `cornerRadius`（4~12 各异）一旦应用会改变现有 10 套外观，
违背零回归要求。

### 2. 圆角令牌化（4 档，默认值 = 现状主力值）

`CornerRadiusSmall/Medium/Large/XLarge` 默认 4/6/8/10，与历史字面量主力值精确对应；
sweep 130 处字面量（XAML→`{DynamicResource}`、C#→`Services.ThemeTokens.Radius(字面量)` 助手，
取不到资源时回落字面量保证单测/设计器行为不变）。特殊值（2/14/15/32/36 等形状）保持字面量。

### 3. Codex 主题用真实提取值（非凭印象）

风格基准来自 reCodex 逆向工程采集的真实 Codex 应用样式（Chromium 151 CSS，`ui-harvest/output/asar-src`）：

| 维度 | 值 | 来源 |
|---|---|---|
| 背景/浮层 | `#181818`(gray-900) / `#212121`(gray-800) | `--color-background-surface` |
| 前景 | `#DFDFDF`(gray-150，非纯白) | `--color-text-foreground` |
| 边框 | 半透明白 hairline（8~16% 白） | `--color-border: #ffffff14` |
| 强调 | blue `#339CFF` / 辅助 blue-100 `#99CEFF` / green `#40C977` / orange `#FF8549` / purple `#AD7BF9` / red `#FA423E` | 色阶令牌 |
| 字体 | `Segoe UI` + CJK 回落，基准 **14px** | `--font-sans-default` / `.875rem` 基准 |
| 圆角 | 6px 基准（真实令牌 xs2/sm6/md8/lg10） | `--radius-*` |

### 4. 有意不激活的字段

- `backgroundOpacity`：侧栏透明度是用户在设置里的**个人偏好**（Settings.BackgroundOpacity），
  主题不应夺权覆盖——继续不消费该字段。

## 后果

- 正面：风格级切换（颜色+字体+圆角整体变化）；C# 动态控件圆角首次随主题；主题系统成为完整样式系统
- 负面：间距（padding/spacing 字面量）未令牌化——Codex 的"紧凑感"主要由字体+圆角+配色承载；
  间距 sweep 留作后续（issue #46 遗留项）
- 零回归：v1 主题 + 无主题默认路径外观不变（门控 + 默认令牌值双重保证）
