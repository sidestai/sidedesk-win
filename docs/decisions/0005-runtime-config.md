# ADR-0005:运行时配置层(配置与代码解耦)

- 日期:2026-09-20
- 状态:已接受
- 关联:issue #39、ADR-0003(路径缝隙同款 DirOverride 模式)

## 背景

运行参数散在三处:Constants.cs(编译期 URL,按 ApiRegion 分区——有意设计,保留)、
Settings.cs 66 项(用户级 UI 配置)、**服务内硬编码**(WebSocketServerService.Port=19191、
McpServerService.Port=19192 的 public const)。端口冲突时用户完全无解;默认值魔法数分散。

## 决策

新增 `Framework/RuntimeConfig`(静态配置层):

**读取优先级**:`环境变量 SIDESK_<KEY>`(. → _)`>` `runtime-config.json`(exe 旁)`>` 代码默认值。

- **首次启动写模板**:exe 旁无文件时写出当前全量默认键值(自文档化,用户直接改);已存在不覆盖
- **缺键回落**:升级新增键无需迁移旧文件,自动用代码默认
- **损坏容错**:JSON 解析失败全量回落默认,不阻断启动
- **默认值单一事实源**:`AllDefaults()` + 常量(WebSocketPortDefault/McpPortDefault),服务不再持有端口常量
- **测试缝隙**:DirOverride + ResetCacheForTests(ADR-0003 模式)

**与 Settings 分层**:RuntimeConfig 面向高级用户/运维(端口冲突自救、部署调优),无 UI;
Settings 面向普通用户(界面可改)。HttpServerPort(19195)已在 Settings 且有 UI,不迁移。

## 理由

- 环境变量最高优先:CI/容器/临时覆盖不动文件(与 SIDESK_DEV/SIDESK_LOG_LEVEL 既有约定同族)
- 模板自文档化 vs 纯文档说明:用户打开文件即见全部可调项,无需查文档
- 不引入热重载:运行参数启动读一次足够,热重载的复杂度不值

## 后果

- 正面:端口冲突 `SIDESK_WS_PORT=xxx` 或改文件即自救;新增运行参数只动 AllDefaults + 消费点
- 负面:配置来源多一层(环境变量可隐蔽地覆盖文件值,排障时需先查环境变量)
- 后续:更多运行参数(超时/阈值)迁入时在 AllDefaults 登记
