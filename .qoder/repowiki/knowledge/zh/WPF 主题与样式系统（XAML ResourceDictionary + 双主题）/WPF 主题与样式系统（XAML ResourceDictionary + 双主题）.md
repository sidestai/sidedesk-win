---
kind: frontend_style
name: WPF 主题与样式系统（XAML ResourceDictionary + 双主题）
category: frontend_style
scope:
    - '**'
source_files:
    - App.xaml
    - Themes/Styles.xaml
    - Themes/DarkTheme.xaml
    - Themes/LightTheme.xaml
    - Themes/Typography.xaml
---

SideDesk 采用纯 WPF XAML 的 ResourceDictionary 体系构建前端样式，通过 `App.xaml` 作为资源入口，按职责拆分为四个核心文件：

**1. 主题配色（Themes/DarkTheme.xaml & LightTheme.xaml）**
- 定义两套完整配色方案：深色（#FF161616 背景、#FF3B82F6 强调色）与浅色（#FFF9FAFB 背景、#FF2563EB 强调色）
- 每个主题提供 Color → SolidColorBrush 的双层映射，命名规范统一为 `BrushBG`、`BrushBorder`、`BrushAccent`、`BrushTextMain/Sec/Muted`、`BrushInputBG` 等
- 额外提供按钮、列表项、对话框、上下文菜单等场景化 Brush 资源

**2. 排版系统（Themes/Typography.xaml）**
- 定义 10 级字号阶梯：FontSizeTiny(10) → FontSizeHero(32)，覆盖从标签到主标题的全场景

**3. 控件样式库（Themes/Styles.xaml）**
- 全局隐式样式：MenuItem（支持 Emoji.Wpf.TextBlock 彩色表情）、ScrollBar、ListBoxItem 等
- 显式命名样式：GhostButtonStyle、QuickItemButtonStyle、GlobalTextBoxStyle、GlobalComboBoxStyle、GlobalCalendarStyle、GlobalDatePickerStyle、RaycastSwitchStyle、TodoCheckBoxStyle、DarkCheckBoxStyle、StandardButtonStyle、PrimaryButtonStyle 等
- 所有样式通过 `{DynamicResource}` 引用主题 Brush，实现运行时主题切换

**4. App.xaml 应用级样式**
- 合并三个 ResourceDictionary 作为根资源
- 注册 Converters（MetricLabelConverter、BoolInverseConverter、StringToSolidColorBrushConverter 等）
- 定义应用专用样式：IconButton、MenuButton、SidebarActionButton、SidebarGroupBorder、AppText/DataText/AppTitle/AppIcon、WindowButton/SuccessButton/ErrorButton/NeutralButton 及其 _SM 变体、WindowButtons/SettingButtons 面板布局样式
- 自定义 ScrollBar 轨道与 Thumb 样式，实现细窄滚动条

**架构约定：**
- 颜色值一律通过 `{DynamicResource Brush*}` 引用，禁止硬编码十六进制色值
- 字体大小通过 `{DynamicResource FontSize*}` 引用 Typography 资源
- 圆角、边距等尺寸通过 IntToCornerRadiusConverter / IntToThicknessConverter 将 AppSettings 中的数值转换为 WPF 类型
- 主题切换通过替换 App.xaml 中 MergedDictionaries 的 DarkTheme.xaml/LightTheme.xaml 实现
- 组件样式遵循「基础样式 + 变体后缀」模式（如 WindowButton → WindowButton_SM）