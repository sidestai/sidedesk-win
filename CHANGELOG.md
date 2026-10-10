# 更新日志（CHANGELOG）

本文件记录 SideDesk（元桌微屏）的重要变更，按**里程碑 / 阶段**组织。变更类型沿用 conventional commits 语义（`feat` / `fix` / `refactor` / `docs` / `chore` / `perf` / `test`），条目后括号为 GitHub issue / PR 号。

## 版本号口径

构建号由 csproj 自动生成：`1.0.<距 2025-01-01 天数>.<HHmm>`（见 [docs/build.md](docs/build.md)），**不采用语义化版本**，因此本日志不按 x.y.z 切版。安装包版本以 Velopack `packVersion`（exe FileVersion 前三段）为准；历史版本可查 GitHub [Releases](https://github.com/gozhhu/sidedesk-win/releases) 与 [PR 列表](https://github.com/gozhhu/sidedesk-win/pulls?q=is%3Apr+is%3Amerged)。

## 维护约定

- 面向用户或接入方的可见变更（新功能、行为修复、契约/配置变化）在**合并进 dev 的同一批**里补一条目；纯内部重构可归并到阶段小结，不逐条罗列。
- 顶部「未发布」段收已合并未发包的变更；随 `git tag` 发包时把该段落款为对应阶段。
- 文档、门禁、CI 类改动若改变**协作约定**（红线、门禁清单），也记入。

---

## 未发布

合并进 dev、尚未随正式安装包发出的变更。最近一次发包通道见 `docs/build.md`（staging/production 三环境分流）。

### 新增

- 便签卡片支持钉选到桌面：黄色悬浮窗、置顶、可调尺寸（#300，PR #302）
- 便签卡片 Markdown 预览（含 mermaid / KaTeX / Prism，随包前端库，见 `docs/markdown-preview.md`）（#296）
- 声明式 UI 四个 planned 节点落地：`List` / `Badge` / `CalendarGrid` / `FileDrop`（#238，PR #288）
- 不可信层 WASM 沙箱宿主 + 统一模块运行时契约 `IModuleRuntime` 与运行时池 `ModuleRuntimePool`（#286/#290/#291/#292，PR #289；见 ADR-0026/0027、`docs/wasm-sandbox.md`）
- 不可信层按信任层取值的出网白名单（#292）

### 修复

- 本地 WebSocket 桥（`127.0.0.1:19191`）改用原始 TCP 套接字自实现 RFC 6455，不再走 `HttpListener.AcceptWebSocketAsync` / Windows http.sys：Wine 下可用（集成档的桥端到端覆盖得以恢复），Windows 上也不再要求 URL ACL（#614）
- 便签打开时不再空白：预览绘出前用加载占位顶上，`ShowPreview` 提前退出回落编辑态（#298，PR #299）
- 记事卡片添加入口补全 XAML 右键菜单遗漏、节点注册与菜单文案（#297）
- 记事卡片补齐八道门禁缺口（i18n / 主题 token / 冻结夹具 / 渲染用例）（PR #303）
- `AgentGatewayClientTests` 消除本机配置依赖；`CustomModelTests` 配置持久化隔离并归一化 `chat/completions` URL 拼接（#301/#293，PR #304/#294）

### 文档

- issue 模板与标签规范体系：4 个模板加 `required` 必需小节清单（含「AI 协作声明」节），新增「重构与结构改进」「文档与规范缺口」两个模板；`.github/labels.json` 成为标签单一事实源（17 条，`tools/sync-labels.ps1 -Check/-Apply` 对账与收敛，清单外标签一律不删）；`tools/check-issue-template.ps1` 判「小节齐 + 有实质内容」，不合规由 `pr-merge.yml` 的 `issue-guard` 作业打 `needs-template` 并留言；审计新增 B14（#582）
- GitHub 使用规范补齐：标签使用口径（标签只打 issue、优先级恰好一个、按"有无错误行为"区分 `bug`/`documentation`、存量一次性补齐）、里程碑使用规范（批次型 `v<版本> <主题>` 恰好一个 + 池型 `backlog <说明>` 至多一个）、评审（review）规范、**PR 属性面**（PR 刻意不挂标签与里程碑、正文须含模板三节、Draft 起步）+ 审计 B15/B16/B17/B18 四条判据（#606，并裁定 #608 的批次语义冲突）
- 全量文档审计整改：修路径 / 分支名 / 门禁清单 / 组件覆盖 / 统计数字（#305，PR #306）
- 历史记录交叉审计整改：修过时统计、已落地功能表述、ADR 状态脱节与自相矛盾（#307，PR #308）

---

## v1.1 持续改进（2026-09-21 ～ 2026-10-03）

里程碑「v1.1 持续改进」（45 项已关闭）：在重组后的骨架上按批次补齐能力、门禁与架构决策。

### 声明式 UI 与模块运行时（2026-09-28 ～ 10-01）

架构改造主线（#136，ADR-0017～0023）：

- **声明式 UI**：YAML 节点 / 令牌 / 预设三表（`resources/ui/*.v1.json`）+ 渲染器 + `check-ui-yaml` 门禁（G1–G7）；25 张存量卡片分 12 批迁入（Stage 4e，#237～#255），宿主自绘节点与 WebView 节点上线
- **样式聚合**（ADR-0022）：默认值单源、`Text.style` 语义类、`listRow` 布局预设（#143）
- **模块 Sidecar**（ADR-0018/0020）：stdio NDJSON 上的 JSON-RPC 2.0、失败分类 / 退避熔断 / 空闲退出、契约 codegen 与 CI 漂移检查；番茄钟与 DSH 两模块端到端接入（#139/#142/#154～#160）
- **能力白名单**（ADR-0019）：`capabilities.v1.json` + 握手期校验 + API Bus 路由 + 安装期授权与 supersede（#152/#169/#171/#163）
- **受限出站**：`http.fetch` 能力按信任层出网（ADR-0023，#173）
- 模块清单门禁 `check-module-manifest`、事件订阅 topic 过滤与退订（#182）

### UI 组件化收口（2026-10-02 ～ 10-03）

- **Stage 4d 设置页迁移**：16 个设置页全部迁 `UserControl` + XAML + ViewModel（#217～#236）
- **Stage 5 组合根**（ADR-0025）：`AppContainer` 建立并分 7 批迁移存量静态单例，`.Instance` 从 483 处降到约 70 处（#259～#269、#273～#282）
- 计时器 / 倒计时 / 快捷分组统一走主面板 `TimerBoardNode` 渲染，删服务层重复实现（#256/#280）

### 图标矢量化（2026-09-30 ～ 10-03）

红线 10：图标一律 SVG（Path/Geometry），禁止 emoji 作图标（#252）：

- 品牌图标进 `Controls/BrandIcons.cs`，随主题填色；插件 manifest icon 支持 SVG 渲染（#204）
- 添加卡目录、团队库、剪贴板选择框、文件区、文件类型图标表、指标与状态栏等存量彩色 emoji 分 4 批迁完，`check-style` 加 emoji 基线门禁

### 插件生态（2026-10-01 ～ 10-02）

- 酒馆 AI 游戏 HTML 插件 + 宿主桥 `aiChat` 代理（#190）
- DeskPet 桌宠插件：形象随选中模型换装 + 宿主桥 `aiInfo`（#188/#191）
- DeepSeek DSH ACP 通道：双路安装解析 + 权限自动应答（#177/#181）
- 插件清单通用守卫；隐藏浏览器普通 UA；HTML 插件上架/分发路径待定义（#197/#196）

### 测试与 CI 飞轮（2026-09-22 ～ 10-02）

- 单测从 76 起步，经覆盖率三批 + 数据层/E2E 五阶段扩到 1300+（[Fact]/[Theory]）；E2E 进程测试模式 `--test-mode`（#27～#32）
- 八道脚本门禁成形：i18n / registry / style / wiring / ui-decoupling / theme-coupling / ui-yaml / module-manifest（#24/#129/#211）
- PR 联动审计 `check-pr.ps1`（正文关联 issue、fixes 虚报检测）（#18/#37）
- Actions 资源生命周期：dev 主干门禁、产物只留主干、自动删分支、定期回收（#104/#105）
- 接缝类全量串行化、Bus E2E 重试窗、词典重复键真检出（#212）

### 语音与便签（2026-09-21 ～ 09-28）

- Foundry Local + Whisper 本地语音识别双引擎兜底，模型随包分发（#44，PR #45；见 ADR-0006/0014）
- 语音流式打字链路收尾：拆缝、格式契约、假绿缺陷修复（#44，PR #133）
- 便签 Markdown 渲染 + 语音圆钮 + 内聚/耦合整改（PR #92）
- Win+D 显示桌面时侧栏常驻置顶：多层守卫 + 看门狗自愈（#52，PR #53）

### 皮肤与主题（2026-09-22 ～ 09-24）

- 主题 v2 样式层 + 环境适应层（Codex 风格 + 系统偏好）（#46/#48，PR #47）
- 皮肤聚合：`App.xaml` 收缩为纯装配壳（#127，PR #128）；皮肤耦合门禁（骨架↔皮肤魔法字符串只减不增）（#129）
- 右键菜单隐式样式遮蔽修复（#125，PR #126）

### 工程卫生

- 编译警告 269 → 0（PR #100）；依赖版本卫生 NU1603/NU1510 与 .NET 9 包对齐（PR #98）
  - *历史口径*：「269 → 0」为 PR #100 合并时点的全量编译警告清零；此后随功能迭代警告有回升（2026-10 一度回到 24 处），#315 二次清零（2026-10-07）
- 配置解耦 `RuntimeConfig` + 首次使用引导（#39/#40，PR #41）
- 语言切换后 C# 构建面刷新；i18n 日期契约对齐上游生成层（#150/#157/#168）
- TempEnv 双层生命周期回收；E2E 测试飞轮补 CI 清扫步骤（#33/#34/#148）

---

## 重组与飞轮 v1（2026-09-19 ～ 09-20）

里程碑「重组与飞轮 v1」（15 项已关闭）。PR #11 将原型代码整体重排为可协作工程形态：

- **目录整改**：`src/SideDesk` 布局 + AI Coding 脚手架（#15，ADR-0001）
- **可观察性基建**：`Framework.RuntimeLog` 分级日志（Release 可用）、crash 持久化、启动/插件计时、HTTP 关联 ID；全量迁移 691 处 `Debug.WriteLine`（OBS-1～4）
- **问题跟踪机制**：GitHub Issues 登记与状态闭环（后续演进为红线 7 的「异步单独操作」）
- **测试 / CI / 发布**：三层测试结构、门禁作业、staging/production 三环境发包通道（#10/#12）
- **代码对象注册表**：`docs/registry.json` + 双向孤儿检测门禁（#13）
- **i18n 门禁**：check-i18n ERROR/WARN 双指标零容忍（#9）
- **GitHub 平台接入**：PR 载体、依赖更新、状态可见；全屏让位跨屏缺陷修复（#14）

---

## 原型期（2026-06-05 ～ 2026-09-14）

直推成型的功能底座（无 PR 载体，提交信息多为功能清单式）：

- **侧边栏骨架**：AppBar 常驻、左侧/关闭恢复、拖放、Alt+F4、双屏 Docker 与 AB 屏、状态保存、多窗口切换
- **基础卡片**：WebView 切换与同 URL 缓存、编辑模式、剪贴板历史/收藏、文件区域与属性、数据模板 widget、快捷分组、TODO/rename/emoji
- **窗口形态**：浮动显示、分离窗口标题锁定、虚拟桌面独立配置、多显示器模式、拖拽改高度、全局隐藏边框
- **主题与外观**：yanzi 样式系统、主题色切换、JSON 主题配色、背景透明、边框颜色（团队/分享）
- **账号与云端**：登录、账户面板、导入/导出/备份、云同步（加密加盐）、云盘（含百度云盘）、变量系统与变量集
- **团队协作**：团队选择、团队组件库、好友/上线通知、团队同步逻辑
- **插件系统**：插件编辑器、WS 通讯与数据获取、网页市场、HTTP 服务器、MCP Tools 与定时规则
- **效率组件**：番茄钟、倒计时、日历、图像轮播、每日活跃、屏幕使用时长、数字员工、通知中心、小屏管理
- **AI 对话**：AIChat 客户端/网页双模式、API key 配置
- **多语言**：词典体系与基于英文的多语言、日志国际化（2026-08）
- **数据层**：迁 SQLite、本地库 userid 层级、行数据追踪（item→row→data）
