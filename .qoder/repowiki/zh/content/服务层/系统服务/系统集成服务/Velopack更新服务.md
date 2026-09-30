# Velopack更新服务

<cite>
**本文引用的文件**   
- [VelopackUpdateService.cs](file://Services/VelopackUpdateService.cs)
- [Constants.cs](file://Constants.cs)
- [App.xaml.cs](file://App.xaml.cs)
- [SettingsWindow.xaml.cs](file://SettingsWindow.xaml.cs)
- [MainWindow.xaml.cs](file://MainWindow.xaml.cs)
- [SideDesk.csproj](file://SideDesk.csproj)
</cite>

## 更新摘要
**所做更改**
- 更新了更新源配置，从GitHub releases迁移到自托管服务器
- 添加了SimpleWebSource配置说明
- 更新了网络诊断和错误处理逻辑
- 增强了离线支持和故障恢复机制

## 目录
1. [简介](#简介)
2. [项目结构](#项目结构)
3. [核心组件](#核心组件)
4. [架构总览](#架构总览)
5. [详细组件分析](#详细组件分析)
6. [依赖关系分析](#依赖关系分析)
7. [性能考虑](#性能考虑)
8. [故障排查指南](#故障排查指南)
9. [结论](#结论)
10. [附录](#附录)

## 简介
本文件为 Velopack 更新服务在 SideDesk 应用中的实现提供完整、可操作的文档。内容涵盖：
- 自动更新机制：版本检查、增量更新、回滚与更新验证
- **更新的自托管服务器配置**：使用 SimpleWebSource 指向 sidedesk.desktxp.com/updates
- 安全性保障（签名校验、完整性校验）
- 更新策略配置、离线更新支持与故障恢复
- 完整的更新流程示例与常见问题解决方案

## 项目结构
本项目采用按功能域划分的目录组织方式，更新相关逻辑集中在 Services 层，UI 入口位于 Windows 与 App 启动流程中。关键文件包括：
- Services/VelopackUpdateService.cs：更新服务的核心实现
- Constants.cs：包含更新服务器URL配置
- App.xaml.cs：应用启动时初始化更新服务与后台任务
- SettingsWindow.xaml.cs：用户界面中配置更新源与策略
- MainWindow.xaml.cs：主窗口中触发检查更新、显示状态
- SideDesk.csproj：项目依赖与打包配置（含 Velopack 集成）

```mermaid
graph TB
subgraph "应用层"
A["App.xaml.cs<br/>应用启动"]
B["MainWindow.xaml.cs<br/>主窗口"]
C["SettingsWindow.xaml.cs<br/>设置窗口"]
end
subgraph "服务层"
S["Services/VelopackUpdateService.cs<br/>更新服务"]
D["Constants.cs<br/>更新源配置"]
end
subgraph "外部系统"
U["自托管更新服务器<br/>sidedesk.desktxp.com/updates"]
V["文件系统/包缓存"]
end
A --> S
B --> S
C --> S
D --> S
S --> U
S --> V
```

**图表来源**
- [App.xaml.cs](file://App.xaml.cs)
- [MainWindow.xaml.cs](file://MainWindow.xaml.cs)
- [SettingsWindow.xaml.cs](file://SettingsWindow.xaml.cs)
- [VelopackUpdateService.cs](file://Services/VelopackUpdateService.cs)
- [Constants.cs](file://Constants.cs)

**章节来源**
- [App.xaml.cs](file://App.xaml.cs)
- [MainWindow.xaml.cs](file://MainWindow.xaml.cs)
- [SettingsWindow.xaml.cs](file://SettingsWindow.xaml.cs)
- [VelopackUpdateService.cs](file://Services/VelopackUpdateService.cs)
- [Constants.cs](file://Constants.cs)

## 核心组件
- 更新服务（VelopackUpdateService）
  - 职责：封装版本检查、增量下载、安装前校验、回滚策略、事件通知
  - 关键能力：
    - 版本检查：对比本地与远端版本，支持强制/可选更新
    - 增量更新：仅下载差异包，减少带宽与时间
    - 更新验证：校验签名与哈希，确保完整性与可信性
    - 回滚机制：失败自动回滚到上一稳定版本
    - 进度回调：下载与安装阶段的事件上报
    - 离线支持：预缓存包后离线安装
- **自托管更新源配置**
  - 使用 SimpleWebSource 指向自托管服务器
  - 服务器地址：https://sidedesk.desktxp.com/updates
  - 支持标准的 Velopack 发布格式（RELEASES 文件和 packages 目录）
- UI 集成点
  - 主窗口：触发"检查更新"、展示进度与结果
  - 设置窗口：配置更新源地址、策略（静默/提示）、是否启用自动更新等
- 启动集成
  - 应用启动：初始化更新服务、注册事件、必要时执行后台检查

**章节来源**
- [VelopackUpdateService.cs](file://Services/VelopackUpdateService.cs)
- [Constants.cs](file://Constants.cs)
- [App.xaml.cs](file://App.xaml.cs)
- [MainWindow.xaml.cs](file://MainWindow.xaml.cs)
- [SettingsWindow.xaml.cs](file://SettingsWindow.xaml.cs)

## 架构总览
下图展示了从 UI 触发到更新落盘与重启的端到端流程，以及安全校验与回滚的关键节点。

```mermaid
sequenceDiagram
participant UI as "主窗口/设置窗口"
participant App as "应用启动(App)"
participant Service as "更新服务"
participant Source as "自托管更新服务器<br/>sidedesk.desktxp.com/updates"
participant FS as "文件系统/缓存"
App->>Service : "初始化并注册事件"
UI->>Service : "请求检查更新"
Service->>Source : "获取版本清单/元数据"
Source-->>Service : "返回最新版本信息"
Service->>Service : "比较版本与策略"
alt "需要更新"
Service->>Source : "下载增量包"
Source-->>Service : "分块数据流"
Service->>FS : "写入缓存并校验(签名/哈希)"
Service-->>UI : "上报下载进度"
Service->>Service : "准备安装(替换/迁移)"
Service-->>UI : "安装进度/完成"
opt "安装失败"
Service->>Service : "触发回滚"
Service-->>UI : "回滚完成/错误"
end
Service->>App : "请求重启以完成更新"
App-->>UI : "提示重启"
else "无需更新"
Service-->>UI : "已是最新"
end
```

**图表来源**
- [VelopackUpdateService.cs](file://Services/VelopackUpdateService.cs)
- [App.xaml.cs](file://App.xaml.cs)
- [MainWindow.xaml.cs](file://MainWindow.xaml.cs)
- [SettingsWindow.xaml.cs](file://SettingsWindow.xaml.cs)

## 详细组件分析

### 更新服务（VelopackUpdateService）
- 设计要点
  - 单例或集中管理：避免重复初始化与并发冲突
  - 事件驱动：通过事件上报下载进度、安装状态、错误信息
  - 幂等操作：重试与中断恢复需保证一致性
  - 安全优先：所有下载产物必须经过签名与哈希校验
- **自托管服务器集成**
  - 使用 SimpleWebSource 替代 GitHubReleaseSource
  - 服务器地址通过 Constants.URLs.VelopackUpdateUrl 配置
  - 支持标准 Velopack 发布格式
- 关键流程
  - 版本检查：拉取清单，解析可用版本与变更说明
  - 增量下载：基于差异算法，仅下载必要部分
  - 校验与缓存：写入临时目录，校验通过后移动至缓存
  - 安装与回滚：原子替换，失败则回滚到旧版本
  - 重启策略：建议最小化重启范围，保留用户会话

```mermaid
flowchart TD
Start(["开始"]) --> Check["检查更新"]
Check --> NeedUpdate{"是否需要更新?"}
NeedUpdate --> |否| EndNo["结束(已是最新)"]
NeedUpdate --> |是| Download["下载增量包"]
Download --> Progress["上报下载进度"]
Progress --> Verify["校验签名与哈希"]
Verify --> Valid{"校验通过?"}
Valid --> |否| Error["记录错误并提示"]
Valid --> |是| Install["执行安装"]
Install --> Success{"安装成功?"}
Success --> |是| Restart["请求重启完成更新"]
Success --> |否| Rollback["触发回滚"]
Rollback --> RollbackDone["回滚完成"]
Restart --> EndYes["结束(等待重启)"]
Error --> EndError["结束(错误)"]
RollbackDone --> EndRollback["结束(已回滚)"]
```

**图表来源**
- [VelopackUpdateService.cs](file://Services/VelopackUpdateService.cs)

**章节来源**
- [VelopackUpdateService.cs](file://Services/VelopackUpdateService.cs)

### 更新源配置（Constants.cs）
- **自托管服务器配置**
  - 服务器地址：https://sidedesk.desktxp.com/updates
  - 使用 HTTPS 协议确保传输安全
  - 支持标准 Velopack 发布结构
- 发布流程
  - 使用 vpk pack 命令生成发布包
  - 将 RELEASES 文件和 packages 目录上传到服务器
  - 客户端通过 SimpleWebSource 访问更新源

**章节来源**
- [Constants.cs:15-19](file://Constants.cs#L15-L19)

### 应用启动集成（App.xaml.cs）
- 职责
  - 初始化更新服务，订阅事件
  - 根据策略决定是否在启动时检查更新
  - 处理更新完成后重启流程
- 注意事项
  - 避免阻塞主线程，使用异步任务
  - 异常捕获与日志记录，便于问题定位
  - **已禁用自动更新检查**：为避免程序自动重启问题，启动时的静默更新检查已被注释

**章节来源**
- [App.xaml.cs:287-299](file://App.xaml.cs#L287-L299)

### 主窗口集成（MainWindow.xaml.cs）
- 职责
  - 提供"检查更新"入口
  - 展示下载进度与安装状态
  - 引导用户重启以完成更新
- 交互建议
  - 非阻塞式提示，允许用户继续工作
  - 明确区分"可选更新"和"强制更新"

**章节来源**
- [MainWindow.xaml.cs](file://MainWindow.xaml.cs)

### 设置窗口集成（SettingsWindow.xaml.cs）
- 职责
  - 配置更新源地址、证书/签名公钥
  - 设置更新策略（自动/手动、静默/提示）
  - 开关离线更新与缓存清理
- 配置项建议
  - 更新源 URL（当前固定为自托管服务器）
  - 是否启用自动检查
  - 检查频率
  - 是否允许回滚
  - 最大并行下载数
  - 超时与重试次数

**章节来源**
- [SettingsWindow.xaml.cs](file://SettingsWindow.xaml.cs)

### 项目依赖与打包（SideDesk.csproj）
- 职责
  - 引入 Velopack 相关包与工具
  - 配置输出目录与资源包含
  - 生成更新清单与签名信息
- 注意事项
  - 确保版本号与构建流水线一致
  - 签名密钥安全管理
  - Velopack 版本：1.2.0

**章节来源**
- [SideDesk.csproj:53](file://SideDesk.csproj#L53)

## 依赖关系分析
- 内部依赖
  - App.xaml.cs 初始化并持有更新服务实例
  - MainWindow.xaml.cs 与 SettingsWindow.xaml.cs 通过更新服务暴露的方法进行交互
  - Constants.cs 提供更新服务器URL配置
- 外部依赖
  - **自托管更新服务器**：sidedesk.desktxp.com/updates，提供版本清单与增量包
  - 文件系统：用于缓存与临时文件管理
- 潜在风险
  - 网络不稳定导致下载失败
  - 磁盘空间不足影响安装
  - 权限不足导致无法替换文件
  - 自托管服务器不可用时的降级处理

```mermaid
graph LR
App["App.xaml.cs"] --> Service["VelopackUpdateService.cs"]
Main["MainWindow.xaml.cs"] --> Service
Settings["SettingsWindow.xaml.cs"] --> Service
Constants["Constants.cs"] --> Service
Service --> Server["自托管更新服务器<br/>sidedesk.desktxp.com/updates"]
Service --> Disk["文件系统/缓存"]
```

**图表来源**
- [App.xaml.cs](file://App.xaml.cs)
- [MainWindow.xaml.cs](file://MainWindow.xaml.cs)
- [SettingsWindow.xaml.cs](file://SettingsWindow.xaml.cs)
- [VelopackUpdateService.cs](file://Services/VelopackUpdateService.cs)
- [Constants.cs](file://Constants.cs)

**章节来源**
- [App.xaml.cs](file://App.xaml.cs)
- [MainWindow.xaml.cs](file://MainWindow.xaml.cs)
- [SettingsWindow.xaml.cs](file://SettingsWindow.xaml.cs)
- [VelopackUpdateService.cs](file://Services/VelopackUpdateService.cs)
- [Constants.cs](file://Constants.cs)

## 性能考虑
- 增量更新
  - 仅下载差异部分，显著降低带宽与时间
  - 合理设置分块大小与并发度
- 缓存策略
  - 复用已校验的包，避免重复下载
  - 定期清理过期缓存，释放磁盘空间
- 异步与背压
  - 使用异步 IO，避免阻塞 UI
  - 限制并发下载数量，防止拥塞
- 内存占用
  - 流式处理大文件，避免一次性加载
  - 及时释放临时资源
- **自托管服务器优化**
  - 使用 CDN 加速全球分发
  - 支持 HTTP/2 提升传输效率
  - 合理的缓存策略减少服务器负载

## 故障排查指南
- 常见错误与解决
  - **网络连接问题**：检查代理与防火墙设置，确认能访问 https://sidedesk.desktxp.com/updates
  - **服务器不可用**：检查自托管服务器状态，查看 DNS 解析是否正常
  - **校验失败**：确认更新源签名与公钥配置正确，核对证书链
  - **磁盘空间不足**：清理缓存或扩展目标分区
  - **权限不足**：以管理员权限运行或调整目录权限
  - **回滚失败**：检查旧版本文件完整性，必要时重新安装
- **自托管服务器特定问题**
  - 服务器响应缓慢：检查服务器性能和网络延迟
  - 文件缺失：确认 RELEASES 文件和 packages 目录结构正确
  - SSL/TLS 错误：检查服务器证书配置
- 诊断步骤
  - 查看更新服务日志与事件上报
  - 验证更新清单与包的哈希值
  - 使用独立工具测试更新源可达性与响应速度
  - 逐步禁用功能（如增量更新）定位问题

**章节来源**
- [VelopackUpdateService.cs:258-289](file://Services/VelopackUpdateService.cs#L258-L289)

## 结论
Velopack 更新服务在本项目中提供了安全、可靠且高效的自动更新能力。通过迁移到自托管服务器，我们获得了更好的控制权和灵活性。结合增量更新、严格校验与回滚机制，以及灵活的策略配置与离线支持，能够满足生产环境的稳定性与用户体验要求。建议在部署时完善日志与监控，持续优化下载与安装体验。

## 附录
- 更新策略配置建议
  - 自动检查：开启并在启动时执行（当前已禁用以避免自动重启问题）
  - 静默模式：适用于企业内网环境
  - 提示模式：适用于个人用户，增强可控性
  - 强制更新：针对严重安全问题时使用
- 离线更新支持
  - 提前分发包到本地缓存
  - 离线安装时跳过网络校验，但仍需本地签名验证
- 安全最佳实践
  - 使用强签名与受信任的 CA
  - 定期轮换密钥与证书
  - 最小权限原则运行更新进程
- **自托管服务器部署指南**
  - 服务器要求：支持静态文件服务的 Web 服务器
  - 目录结构：根目录包含 RELEASES 文件，packages 子目录存放安装包
  - 发布流程：使用 vpk pack 命令生成并发布到服务器
  - 维护建议：定期备份更新文件，监控服务器健康状态