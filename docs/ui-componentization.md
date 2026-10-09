# UI 组件化规范

界面代码的统一写法。**新界面一律照此写；改旧界面时按 `#72` 路线图逐簇迁移。**

参考实现（照抄它即可）：`src/SideDesk/Views/EnvScanWindow.xaml` + `src/SideDesk/Views/EnvScanWindow.xaml.cs` + `src/SideDesk/ViewModels/EnvScanViewModel.cs`。

## UI 目录职责边界（新界面落点速查，#390）

四个 UI 目录各管一类界面单元，新类型按下表判定落点：

| 目录 | 定位 | 典型对象 | 判定 |
|---|---|---|---|
| `Views/` | 与设置/业务流程绑定的界面单元 | 设置页（`XxxSettingsPage`）、对话框（`XxxDialog`）、业务子窗口（`AddWindowDialog`、`BaiduPanWindow`） | 随某条用户流程打开/关闭的页、对话框、子窗口 |
| `Windows/` | 宿主级独立窗口 | `MarketWindow`、`NotificationCenterWindow`、`AIChatWebWindow`（WebView2 壳） | 有独立入口（托盘/热键/市场直接唤起）、不隶属任何设置流程 |
| `UI/` | 卡片域（数据看板子系统） | `CardCatalog`、`Yaml/Cards/*Source` 声明式卡片源 | 数据看板卡片及其数据源 |
| `Controls/` | 挂在侧栏的可复用面板控件 | `NativeModePanel`、`SidebarPanel`、`StickyNotePanel` | 嵌入 MainWindow 侧栏的模块面板 |

边界判定两条：

- "业务子窗口 vs 宿主窗口"拿不准时：只能从某流程内打开 → `Views/`；有独立唤起入口 → `Windows/`。
- 巨类（App / SettingsWindow / MainWindow）改动拆 partial 留在原处（红线 8），不另开目录。

## 分工

| 层 | 职责 | 不做什么 |
|---|---|---|
| XAML | 布局、样式、绑定表达式 | 不放逻辑 |
| code-behind | 装配 `DataContext`、生命周期（`Loaded` 等） | 不调服务、不碰业务数据 |
| ViewModel | 状态、命令、数据变换 | 不引用任何 `System.Windows.Controls` 类型 |

**判据**：如果 `code-behind` 里出现了 `XxxService.Instance`、`SqliteConnection`、`HttpClient`，或超过 ~50 行，说明逻辑放错层了。

## 代码落点（门禁决定的硬规则）

| 落点 | 门禁代价 |
|---|---|
| `src/SideDesk/ViewModels/` | ✅ 零代价（`check-registry.ps1` 不扫此目录） |
| `src/SideDesk/Controls/`、`Views/`、`Windows/`、`Models/` | ✅ 零代价 |
| `src/SideDesk/Services/**` | ⚠️ 每个公有类须登记 `docs/registry.json`（红线 #6） |
| `src/SideDesk/Framework/**` | ⚠️ 改动的 PR 必须附 ADR（`tools/check-pr.ps1`） |

**结论**：ViewModel 放 `ViewModels/`，别放 `Services/` 或 `Framework/`。

## ViewModel 写法

继承 `src/SideDesk/ViewModels/ViewModelBase.cs`（INPC + `SetProperty` + `CallerMemberName`）：

```csharp
private string _status = "";
public string Status
{
    get => _status;
    private set => SetProperty(ref _status, value);   // 值未变则不发通知
}
```

### 只暴露语义，不暴露表现

ViewModel 的属性描述**是什么**，不描述**长什么样**。字重、颜色、间距由 XAML 的 `DataTemplate` + `DataTrigger` 决定。

```csharp
// ✅ 语义
public bool IsMissing { get; init; }
// ❌ 表现 —— 换肤/改版要动 ViewModel
public Brush Foreground { get; init; }
```

见 `src/SideDesk/ViewModels/EnvScanLine.cs` 与 `src/SideDesk/Views/EnvScanWindow.xaml` 里 `ReportLineTemplate` 的对照。

### 依赖经构造注入

服务、剪贴板、时间等外部依赖一律走构造参数，默认值指向真实实现——这样单测可注入替身，**脱离 WPF 与真实设备**：

```csharp
public EnvScanViewModel(
    Func<Task<HardwareInfo>>? scanHardware = null,   // 默认 EnvScanService.ScanHardwareAsync
    Action<string>? copyToClipboard = null)          // 默认 Clipboard.SetText
```

### 命令

用 `src/SideDesk/ViewModels/RelayCommand.cs` 与 `AsyncRelayCommand.cs`（不要自己实现 `ICommand`）：

- 同步 → `RelayCommand`；异步 → `AsyncRelayCommand`（自带防重入 + `async void` 异常兜底）
- 可用性走 `canExecute` 委托，WPF 的 `Button` 会自动置灰，**不需要手写 `IsEnabled` 绑定**

```csharp
ScanCommand = new AsyncRelayCommand(ScanAsync);          // 执行中自动禁用，防双击
CopyCommand = new RelayCommand(Copy, () => _hw is not null);
```

## XAML 写法

### 用绑定，不要手工塞控件

```xml
<!-- ✅ 声明式 -->
<ItemsControl ItemsSource="{Binding HardwareLines}" ItemTemplate="{StaticResource ReportLineTemplate}" />

<!-- ❌ 命令式：code-behind 里 panel.Children.Add(new TextBlock { ... }) -->
```

### 复用现有样式，不要新造控件样式

`src/SideDesk/Themes/Styles.xaml` 已有 28 个具名样式 + 4 个隐式样式（`Button`/`TextBox`/`ComboBox`/`DatePicker`/`Calendar`/`ScrollBar`/`ListBoxItem`/`CheckBox`/`RadioButton` 的 `ControlTemplate` 均已重写）：

- 按钮：`StandardButtonStyle` / `PrimaryButtonStyle` / `GhostButtonStyle`
- 输入：`GlobalTextBoxStyle` / `GlobalPasswordBoxStyle` / `GlobalComboBoxStyle`
- 卡片：`ModuleBorder` / `ModuleHeaderTitle` / `ModuleMenuButton` / `ModuleResizeGrip`

颜色一律 `{DynamicResource Brush*}`，字号 `{DynamicResource FontSize*}`——**不要写死色值**（写死会在换肤时破相，`tools/check-style.ps1` 会记一笔）。

## 颜色与主题（C# 构造 UI 同样适用）

面板大量界面是 code-behind 命令式构造的（NativeModePanel / QuickGroupUIService / 各 Dialog），
XAML 侧的 `{DynamicResource}` 规则在这里没有等价物，靠自觉必然复发。2026-09-21 一天内两次实例：
弹层里文字落系统默认黑（#80）、语音面板热键行脱离配色（#83）。规则如下：

1. **取色只用主题键，且用动态引用**：`el.SetResourceReference(TextBlock.ForegroundProperty, "BrushTextMain")`。
   `FindResource` 是快照（换肤不跟随），仅在必须立即取值的场合用；`TryFindResource` 取不到会静默给 null。
2. **前景色的语义按底而定**，别按"哪个亮用哪个"：
   - `BrushAccentText`（白）**只用于 accent 色底之上**（蓝底按钮、徽标）
   - 面板/对话框底色之上用 `BrushTextMain`（正文）/ `BrushTextSec`（次要）/ `BrushTextMuted`（弱化）
   - 把蓝底上的元素搬到普通底上时，前景色要跟着换——**这是最容易漏的一步**（#83 即此）
3. **Popup 内容不在视觉树**，前景继承断链，必须显式挂前景（#80）。
4. **不要新造色值**：`Brushes.X` / `Color.FromRgb` / `#RRGGBB` 只允许出现在 `Themes/` 与主题 JSON 里。
5. 新增主题键：`DarkTheme.xaml` 与 `LightTheme.xaml` **必须同时加**（`check-style.ps1` 强制对称），
   `resources/themes/*.json` 的自定义主题按需补。

### 门禁与自查

`tools/check-style.ps1`（CI + `/test` 同款）：

- ERROR：主题键 Dark↔Light 不对称；代码引用的资源键在仓库 XAML 中不存在（键名笔误 → null → 不跟随主题）
- WARN（报告级）：C# 构造的 `TextBlock` 未显式设置前景色——多数是靠宿主窗口继承的合法写法，
  但**宿主底色一变就破相**，改动这类元素的宿主时先看这个计数有没有涨

**换肤自查**：新增/改动界面后，浅色与深色主题各看一眼（命令式赋值的文本本就无法实时刷新，
换主题要重建控件才准），这是机制之外的唯一兜底。

### 值转换器

`src/SideDesk/Converters.cs` 已注册 9 个（`IntToString` / `Percent` / `BoolInverse` / `MetricLabel` / `FontToSpace` / `BoolToFontWeight` / `IntToCornerRadius` / `IntToThickness` / `StringToSolidColorBrush`）。优先用 `DataTrigger` 表达条件样式，转换器用于数值/格式映射。

## 对话框

继承 `src/SideDesk/Controls/ThemedWindow.cs`（自动处理 DWM 标题栏深浅色 + 主题切换实时同步），替代逐对话框手写的 `SourceInitialized += (s,e) => App.UpdateWindowDwmTheme(this);`。

XAML 侧改根元素即可：

```xml
<controls:ThemedWindow x:Class="SideDesk.XxxDialog"
        xmlns:controls="clr-namespace:SideDesk.Controls" ...>
```

需要 ESC 关闭时设 `CloseOnEscape = true`（默认关闭，避免改变现有交互）。

调用方走 `src/SideDesk/Services/UI/DialogService.cs`，由它统一解析 owner：

```csharp
_dialogs.ShowDialog(new RenameDialog(title, current));   // owner 自动补
_dialogs.ShowMessage(...);  _dialogs.Confirm(...);       // 转 ThemedMessageBox
```

### 键盘语义（Esc / Enter，2026-10-09 成文 #473）

**Esc —— 分层回退**。窗口有几个语义层，Esc 一律只退一层，退到最外层才是关闭：

| 形态 | 行为 | 参照实现 |
|---|---|---|
| 单态对话框 | Esc = 取消关闭（`ThemedWindow.CloseOnEscape="True"`） | `TodoDialog` |
| 预览/编辑两态 | 预览态 Esc 先回编辑，编辑态 Esc 才关闭 | 便签 `StickyNote`、记事 `DeskNotePanel` |
| 全屏/沉浸交互 | 独立钩子全局 Esc（挂起期间吞键防漏） | `AIChatDialog`（Agent 会话） |

新对话框默认挂 `CloseOnEscape="True"`（单态）；两态窗口自管分层，不吞最外层之外的键。

**Enter —— 分域提交**：对话输入框 Enter = 发送（`AIChatDialog`）；表单 Enter = 确认（`ServiceDialogs`、`TodoDialog` 时间框回车提交同理）；多行文本编辑 Ctrl+Enter = 保存（便签/记事 `Ctrl+Enter` 显式保存）。**多行编辑域禁裸 Enter 提交**（会与换行冲突）。

## i18n

- C#：`Lang.T("键")` / `Lang.TF("键", args...)`；XAML：`{l:T 键}`
- **新增键**必须走工具链，不要手写中文：
  `tools/i18n/add-new-keys.ps1`（读 `new-keys.json`）→ `tools/i18n/gen-dicts.ps1` → `tools/i18n/check-i18n.ps1`
- 新 DependencyProperty 可用 `Lang.Register(dp, key)` 白拿语言实时切换
- 改绑定时注意：`check-i18n.ps1` 对 `{` 开头的绑定表达式跳过硬编码扫描，对 `.Text=` 赋值行则报 WARN——**改成绑定后门禁更松，不是更紧**

## 提交前自查

```powershell
dotnet build SideDesk.slnx -c Debug
dotnet test SideDesk.slnx -c Debug --filter "Category!=Integration"
powershell -ExecutionPolicy Bypass -File tools/i18n/check-i18n.ps1    # ERROR/WARN 均须为 0
powershell -ExecutionPolicy Bypass -File tools/check-registry.ps1     # ERROR 须为 0
```

- 新增 `Services/` 公有类 → 已在 `docs/registry.json` 登记？
- 新增 `RuntimeLog` 分类 → 已登记？
- 新增/改动用户可见文案 → 已过 `check-i18n.ps1`？
- 新增 ViewModel → 有对应单测？（认领判据：测试能否脱离 WPF 跑）

## 单测

ViewModel 应能在无 WPF、无真实设备、无词典的测试宿主里跑。参考 `tests/SideDesk.Tests/EnvScanViewModelTests.cs`。

注意测试宿主**不加载语言词典**，`Lang.T(key)` 回退返回键本身——断言走结构与标志，不要断言具体译文（译文由 `check-i18n` 保障）。
