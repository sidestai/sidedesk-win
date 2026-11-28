# ADR-0008：环境适应层——系统偏好（无障碍）× 尺寸档位

- 日期：2026-09-20
- 状态：已接受
- 关联：issue #48；基准来源：reCodex 采集的真实 Codex 响应式体系；承接 ADR-0007（主题 v2）

## 背景

用户提问"Codex 的分辨率适应是否值得借鉴"。审计两侧（issue #48 全量数据）：

**Codex 实际做法**（Chromium 151 CSS 实测）：容器查询 ×95（按组件容器宽度而非视口）>
媒体查询断点；`forced-colors` ×16（高对比度）、`prefers-reduced-motion` ×72、`reduced-transparency`、
`hover` 能力检测；`browser:` 桌面壳变体；`--corner-radius-scale` 缩放因子。

**本仓现状**：DPI 缩放系统级白拿（Per-Monitor V2 + WPF DIP，无需借鉴）；
**高对比度/减少动效/文本缩放全缺**（实测零命中）；尺寸自适应零命中（面板宽度固定 DIP）。

## 决策

### L1 无障碍三件套（`Framework/SystemPreferences` + `Framework/Motion`）

| 项 | 检测 | 应用 |
|---|---|---|
| **高对比度** | `SystemParameters.HighContrast`（`StaticPropertyChanged` 实时） | `ThemeManager.ApplyHighContrast()`：SystemColors 覆盖 20 个可见色键；**背景强制不透明**（半透明稀释对比度）；`RaiseThemeChanged` 驱动窗口重绘（窗口背景是快照式 SolidColorBrush 非 DynamicResource）；优先级最高（在主题恢复之后应用），关闭时恢复用户主题 |
| **减少动效** | `SystemParameters.ClientAreaAnimation`（实时） | `Motion.Fade(ms)` 助手（减少动效→0，C# 3 处动画）+ `UiAnimDuration` 资源键（XAML Storyboard 2 处，类型 Duration——DynamicResource 不做类型转换） |
| **文本缩放** | `HKCU\...\Accessibility\TextScaleFactor`（100~225 → 1.0~2.25，越界钳位；启动读取） | 并入字号合并管线（下） |

**E2E 缝隙**（ADR-0003 模式）：`SIDESK_FORCE_HC=1` / `SIDESK_FORCE_REDUCE_MOTION=1` / `SIDESK_TEXT_SCALE=150`——
不动系统设置即可验证（实机已用此验证三项）。

### L2 尺寸档位（Codex 容器查询的 WPF 等价物）

- **字号合并管线**：`base × 主题因子(v2) × 系统文本缩放 × 尺寸档位`
  （`ThemeManager.ApplyFontScale()`，任何一项变化后重调；v1/无主题时主题因子=1 管线仍生效）
- **档位取"停靠静息宽度"而非悬浮瞬态**（`ComputeTierScale(restingWidth)`）：
  `<90 → 0.92 紧凑 / 90–159 → 1.0 标准（历史默认外观，零变化）/ ≥160 → 1.08 宽松`
  —— 与 issue #42"宽度决定文本量"同一原则；避免悬停展开时字号抖动
- 更新时机：启动 + 布局重建（`UpdateTierFromSettings`，值未变免动）

## 后果

- 正面：三项系统级偏好从"零处理"到"完整适配"；Codex 的容器理念以侧栏宽度档位落地；
  所有色调/字号修改经合并管线（后续间距令牌化可挂同一管线）
- 负面（诚实边界）：文本缩放为启动读取（注册表无稳定变更事件，运行中改变需重启）；
  间距（padding）未令牌化——档位目前只驱动字号，密度全量控制待后续 sweep
- 零回归：默认环境（无 HC/无缩放调整/宽度 105）= 现有外观逐位不变（档位=1.0、缩放=1.0、动效=默认）
