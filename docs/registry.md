# 代码对象注册表（registry.json）

**它是什么**：全库一等公民对象的机器可读清单 + AI 感知入口。新会话读这一个文件即获得对象索引，无需重扫全库；CI 用 `tools/check-registry.ps1` 做**双向孤儿检测**——未注册的代码无法过门禁，指向已删对象的表项也无法过门禁。

**为什么**：i18n 键（keymap↔词典）与插件（plugin.json 自描述）早已证明"新对象必然登记"的范式；registry 把它推广到 Settings 设置项、Services 服务类、RuntimeLog 分类、环境资源。

## 登记规则

- **只登记身份与指针**：`name` / `file` / `summary`（一句话）/ `docRef`（相关文档，可空但填了必须存在）
- **不登记状态**：体量、行数、版本号等必腐数据不入表（教训：file-map 的体量列错过后才修）
- 新增 Settings 公有属性 / Services 公有类 / **UI 公有类型** / 新日志分类 → **同一次提交**登记 registry.json
- 删除/改名对象 → 同步清理表项（门禁双向检测会拦）

### 各节的口径差异（2026-10-02 新增 `uiTypes` 时明确）

`services` 收 `class`，`uiTypes` 收 `class` / `record` / `struct` —— 口径不同是**有意的**，不是疏漏：

- `services` 是「服务类」清单，class 是其唯一形态；
- `uiTypes` 是「声明式 UI 层的一等公民」清单（ADR-0017）。该层的契约面**大量由 `record` 承载**（`NodeSpec` / `PresetSpec` / `PropSpec` / `UiNode` / `PieSliceData` / `CardEntry`），只收 class 会让 registry 作为「AI 感知入口」在整层缺角——这正是本节点被补上的原因；
- 两节都**不收** `enum` / `interface`：它们不是可定位的对象，登记它们只增维护负担（实测 Services/ 下未登记的 `enum`/`interface`/`record` 共 19 个，本次刻意不动，避免顺带扩张既有基线）。

## 节结构

| 节 | 内容 | 门禁 |
|---|---|---|
| `settings` | Settings.cs 公有自动属性 | 双向孤儿检测 |
| `services` | Services/ 下公有类 | 双向孤儿检测 |
| `uiTypes` | `src/SideDesk/UI/` 下公有 class/record/struct | 双向孤儿检测 |
| `logCategories` | 代码实际使用的 RuntimeLog 分类（方括号标签或双参首参） | 双向孤儿检测 |
| `decisions` | `docs/decisions/` 下的 ADR 索引 | file 路径存在性 |
| `resources` | 域名 / 更新源 / secrets（只登名称）/ 发布环境 / 随包资源 / 跨进程契约 | source 路径存在性 |

## 校验

```powershell
powershell -ExecutionPolicy Bypass -File tools/check-registry.ps1   # CI 脚本门禁之一（清单见 AGENTS.md），exit 0 才算过
```

常见红因：新增对象未登记；对象删除后表未清理；docRef 指向已删/改名文档。

## 历史基线

初始表由 `tools/archive/gen-registry-bootstrap.py` 从代码自举生成（2026-09-20，[FLY-3]），此后人工维护、门禁强制。

孤儿检测（[9]，#459）：本节类做全库引用扫描（src+plugins，排除自身文件），零外部引用 = 接线缺口（ERROR）；存量豁免与后台类登记 `tools/wiring-baseline.json`（棘轮只减不增，每条挂 issue 或写明消费方）。只抓零引用真孤儿；「有服务间引用但无用户入口」的半接线归 docs/workflow.md「功能接线闭环」规范层。

