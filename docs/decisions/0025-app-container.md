# ADR-0025：组合根（AppContainer）与静态单例的退场纪律

- 日期：2026-10-03
- 状态：**已落地**（组合根 `AppContainer` + 存量单例分批迁移收尾（#270 第 7 批完成，`.Instance` 从 483 降到约 70 处））
- 关联：issue #72（UI 层组件化整改，本 ADR 是其 Stage 5 的架构配套）；ADR-0001（src 布局）、
  ADR-0017（声明式 UI，Stage 4e 的卡片迁移）

## 背景

`#72` 的审计量到：全库 `XxxService.Instance` **483 处**（门禁 `uiInstance` 计数的 151 处只是 UI 层子集），
而路线图 Stage 1 列出的 `AppContainer` 组合根**从未落地** —— `App.xaml.cs` 的 `OnStartup` 至今是散装装配：

```csharp
WebSocketServerService.Instance.MessageReceived += OnWebSocketMessageReceived;
WebSocketServerService.Instance.Start();
…
Services.McpServerService.Instance.Start();
Services.WindowUsageService.Instance.Start();
Services.CloudSyncService.Instance.Start();   // 另有 575 / 686 两处重复
```

同一服务的 `Start()` 分散在多个**各有条件**的调用点（例如 `CloudSyncService.Instance.Start()` 在
启动装配、登录后、以及「本次刚默认开启云同步」三处各自判断条件），没有一处知道「谁该启动什么、
是否已启动」—— 这正是缺组合根的典型症状：装配知识散落在调用点，而非集中在一处。

## 决策

### 1. 建一个**手写**的组合根，不引第三方 DI 框架

`src/SideDesk/Composition/AppContainer.cs`：注册（实例或工厂）+ 解析 + 诊断，约百行。

不引包的两条理由：

- 需求只有「启动装配 + 取用」两件事 —— 无作用域、无拦截、无构造注入图，DI 框架的其余部分都是负担；
- 宿主程序集被 `PluginBuildService` 作为**元数据引用**给插件作者，多一个第三方依赖就多一份插件侧耦合面。

### 2. 落点选 `Composition/`，**不**放 `Framework/`

`docs/architecture.md` 的分层是 `Program → App → MainWindow → Controls/Windows → Services → Models/Framework`，
依赖**单向向下**。`Framework/`（Lang / AppSettings / RuntimeLog）是无依赖的基建层；组合根**依赖所有服务**，
放进去会把依赖方向反过来、破坏该层的「零依赖」性质。故新开 `Composition/`，位于 `App` 与各层之间。

（门禁层面顺带确认：`check-registry` 只扫 `Settings.cs`、`Services/`（公有类）、`UI/`（公有类型）、
`RuntimeLog` 分类、`.md` 路径与插件 csproj，`Composition/` 不在其中；`check-ui-decoupling` 的
「非基线文件 800 行上限」仍适用。）

### 3. 三条纪律

1. **`AppContainer` 是全库唯一被允许的静态入口** —— 它的存在正是为了让其余服务不再是静态单例。
2. **新增代码不得再用 `XxxService.Instance`**，一律经容器取用。这条已有门禁：
   `check-ui-decoupling` 的 `uiInstance` 计数**只减不增**。
3. **登记只发生在 `App.OnStartup` 一处**。业务代码不得 `Register`（否则等于换了个名字的服务定位器）。

### 4. 例外：被 XAML 静态绑定的**数据对象**保留静态实例

`AppSettings` **不迁容器**。它有 9 处以上这样的绑定：

```xml
<Setter Property="Foreground" Value="{Binding Source={x:Static framework:AppSettings.Instance},
                                        Path=FontColor, Mode=OneWay, Converter=...}" />
```

（换肤与外观管线，见 `Themes/Controls.xaml` 与 `Controls/NativeModePanel.xaml`。）`x:Static` 要求
**静态可访问**的成员，把实例藏进容器会让这些绑定无处落笔 —— 而这条绑定链是已投产的。

**判据**（不是「配置对象一律豁免」，而是看消费方形态）：

- 该静态成员的**消费方是 XAML 绑定**，且它承担的是「绑定源（应用级数据）」职责 → **保留**静态实例，
  并在声明处写一句为什么（如「换肤管线经 `{x:Static}` 绑定本实例，见 ADR-0025 §4」）；
- 消费方是 **C# 代码**（哪怕是配置读取）→ 按本 ADR 迁容器，例如 `ApiKeyService` 的 token 读取走的是
  `Application.Current as App).AppSettings`，与容器无关，不需要额外处理；
- **服务**（有行为、有生命周期）→ 一律迁容器，不存在例外。

换言之：这条纪律针对的是「服务定位」，不是「数据可达性」。`AppSettings` 属后者。
### 5. 迁移顺序（分批，不一次性重构）

按「改造风险从低到高」推进：

1. **无状态服务**（如 `DialogService`：无字段、无生命周期）—— 纯替换调用点，零行为风险；
2. **有状态服务**（如 `SystemMetricsService` / `ScreenTimeHourlyService`：持定时器）—— 需保证
   「容器里的实例唯一」这一前提，并把 `private` 构造放宽到 `internal` 供装配方构造；
3. **跨层服务**（`DataPollingService` / `CloudSyncService` 等 30+ 引用点的大户）—— 需连带解决
   「谁负责 Start/Stop」的重复启动问题（背景里那三处 `CloudSyncService.Start()`）。

每批一个 PR，用 `uiInstance` 计数的下降量作为「净效果」的客观指标。

## 后果

- **正面**：装配知识集中到一处；替换实现（测试替身、未来换实现）不再需要改调用点；重复 `Start()`
  这类问题在装配处一眼可见；新增服务的「该在哪注册」有唯一答案。
- **代价**：多一层间接（`Resolve<T>()` 找不到时抛异常而不是编译期报错）；因此
  **未登记必须抛错并点名类型**（本实现如此），把问题暴露在启动路径而不是运行时深处。
- **不做的事**：不引入 `IServiceProvider` 兼容层、不做作用域/生命周期管理、不在本 ADR 范围内
  迁移全部 483 处引用 —— 那是分批工作，本 ADR 只定纪律与顺序。
- **测试**：`AppContainer.Clear()` 供用例隔离；容器本身有单测（注册/解析/未注册抛错/工厂延迟构造）。
