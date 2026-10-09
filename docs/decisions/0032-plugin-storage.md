# ADR-0032：插件存储隔离（per-plugin SQLite .db）

- 日期：2026-10-07
- 状态：**S1 已落地（#406：sidecar store.* 持久化 + 卸载清理）；S2 已落地（#414：HTML json→.db 迁移 + native IPluginStorage）——存储隔离全部完成**
- 关联：issue #406、#414；ADR-0018（模块 Sidecar 运行时）、ADR-0025（组合根——本 ADR 沿用其「进程级独占资源」静态例外）、ADR-0031（命令总线——通信分层，与存储分层互补）

## 背景

用户定调（2026-10-07）：**每个插件一个 .db 文件，核心一个 .db；卸载直接删文件，隔离最干净；跨插件查询用 ATTACH DATABASE（跨库写事务小心）；表前缀只适合极少量自研插件。**

现状与之不符：

| 层 | 现状（S1 前） | 问题 |
|---|---|---|
| sidecar `store.*`（ModuleApiBus 内置） | 进程内 Dictionary + `moduleId/` 前缀 | 重启即失（代码注释自认「持久化另批」）；前缀=表前缀的变体 |
| HTML 插件 | `plugin-data/<id>.json` 整读整写 | 非 SQLite；S2 迁移 |
| native 插件 | 无宿主存储 API（自管文件） | 无卸载清理语义；S2 |
| 卸载链 | 只删插件目录 | **数据残留 bug**：重装同 ID 旧数据复活 |

## 决策

### 1. 库即命名空间

每个插件/模块一个独立 SQLite 文件：`%LocalAppData%\SideDesk\plugin-data\<id>.db`（`PluginDatabaseService`，KV 表 `plugin_kv(key, value, updated_at)`，短连接 + WAL + **Pooling=false**——池化句柄会让 Windows 下删文件失败，而「可删」正是本架构的立身之本）。

- **不用表前缀**：库文件天然隔离，同 key 不同插件互不可见
- **核心库不动**：`sidedesk.db`（15 张 local_* 表）与 `memory.db`（含跨进程只读共享）保持现状
- 静态类（与 LocalDbService / MemoryStoreService / ModuleApiBus.Default 同族「进程级独占资源」，ADR-0025 的既有例外口径）

### 2. 卸载即删文件

「删除插件」（PluginSettingsViewModel.Delete，经 IPluginAdminSeam.DeletePluginData）→ 删 `<id>.db`（含 -wal/-shm）与旧 `<id>.json`。**重装同 ID（PluginInstallPipeline）保留数据**——那是延续，不是残留。

### 3. store.* 能力族升级

`store.set/get` 从字典迁移到 per-plugin .db：**行为升级为持久化**（重启可见，ADR 写明不做兼容——原语义本就是「重启即失」的权宜）；key 不再拼前缀；新增 `store.delete` / `store.keys`（同受 `store.*` 能力声明覆盖）。参数缺失回 3001（不抛——handler 异常会炸帧泵）。

### 4. 跨插件查询：ATTACH 预留，暂不实现

需要跨插件只读查询时经 `ATTACH DATABASE`（WAL 下跨库**读**安全；**跨库写事务不做**——SQLite 跨库事务非原子，是明确禁区）。无消费场景前不建 API；届时挂 ModuleApiBus 新能力族（如 `db.attach`），授权闸复用 ModuleAuthorizationStore。

### 5. S2（#414）：HTML 迁移与 native 存储接口

- **HTML**：HtmlPluginDataStore 底层换 per-plugin .db（整份 JObject 存固定键 `html.config`，与 sidecar store.* 裸键同库不同键空间）；桥形状（getConfig/setConfig）零变化；旧 `<id>.json` 首次读入一次性导入 .db 后删除（数据不丢、不留双份）
- **native**：可选接口 `IPluginStorageUser`（同 ICommandProvider 先例，ISideDeskPlugin 契约零破坏）——宿主 OnLoaded 前注入锁死 pluginId 的 `IPluginStorage`（Get/Set/Delete/Keys），卸载时收回句柄

## 后果

- store.* 的模块侧语义变化：持久化（升级）、key 无前缀（透明——模块只见裸 key）
- 新公有类 PluginDatabaseService 登记 registry.json；logCategories 复用 PluginLoader
- 卸载链行为变化：删除插件连数据一起消失（用户预期内——「卸载直接删文件」的定调）
