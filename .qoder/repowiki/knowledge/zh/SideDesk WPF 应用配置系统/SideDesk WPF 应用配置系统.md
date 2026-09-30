---
kind: configuration_system
name: SideDesk WPF 应用配置系统
category: configuration_system
scope:
    - '**'
source_files:
    - Framework/AppSettings.cs
    - Settings.cs
    - Models/WindowConfig.cs
    - Models/AIConfig.cs
    - App.xaml.cs
---

## 配置系统概述

SideDesk WPF 桌面应用采用**多文件 JSON 持久化 + 单例模式**的配置管理方案，将用户设置、窗口布局、AI 模型等配置分散到多个独立的 JSON 文件中，每个配置文件由对应的管理器类负责加载、保存和热重载。

## 核心配置架构

### 1. 应用级设置（AppSettings）
- **位置**: `Framework/AppSettings.cs`
- **存储路径**: `%LOCALAPPDATA%\SideDesk\settings.json`
- **特点**: 单例模式，实现 `INotifyPropertyChanged` 支持 UI 双向绑定
- **内容**: 通用设置（启动项、置顶、UI缩放）、显示设置（模块开关、时钟）、主题外观（颜色、字体、圆角）等
- **序列化**: 使用 Newtonsoft.Json，属性通过 `[JsonProperty]` 标记

### 2. 停靠布局设置（Settings）
- **位置**: `Settings.cs`
- **存储路径**: 应用程序目录 `settings.json`
- **特点**: 支持多显示器、虚拟桌面独立配置
- **内容**: 布局模式、面板宽度、悬浮设置、云同步、账户信息等
- **序列化**: 使用 System.Text.Json，支持配置迁移（旧版本兼容）

### 3. 窗口配置（WindowConfigManager）
- **位置**: `Models/WindowConfig.cs`
- **存储路径**: `%LOCALAPPDATA%\SideDesk\windows.json`
- **内容**: 窗口定义、面板类型、工具栏配置、编辑模式等
- **默认值**: 首次启动自动创建默认窗口和面板

### 4. AI 配置（AIConfigManager）
- **位置**: `Models/AIConfig.cs`
- **存储路径**: `%LOCALAPPDATA%\SideDesk\aiconfig.json`
- **内容**: AI 模型选择、API Key、自定义模型配置
- **线程安全**: 使用 lock 保证并发访问安全

## 配置加载流程

```mermaid
graph TD
    A[应用启动 App.OnStartup] --> B[加载 Settings.Load]
    B --> C[加载 WindowConfigManager.Load]
    C --> D[加载 ProgramRegistryManager.Load]
    D --> E[加载 ExtensionManager.Load]
    E --> F[应用主题 ApplyTheme]
    F --> G[初始化服务并启动]
```

## 配置分层策略

| 层级 | 文件 | 用途 | 存储位置 |
|------|------|------|----------|
| 用户偏好 | settings.json (AppSettings) | UI 主题、行为开关 | LocalAppData |
| 布局配置 | settings.json (Settings) | 停靠布局、显示器配置 | 应用目录 |
| 窗口数据 | windows.json | 窗口和面板定义 | LocalAppData |
| AI 配置 | aiconfig.json | AI 模型和密钥 | LocalAppData |
| 主题资源 | *.json | 预设主题配色 | resources/themes/ |
| 模板数据 | builtin-templates.json | 内置模板 | data-templates/ |

## 设计模式与约定

### 单例模式
所有配置管理器都采用静态单例或静态方法访问：
- `AppSettings.Instance` - 应用设置单例
- `AIConfigManager.GetConfig()` - AI 配置静态访问
- `WindowConfigManager.Load()` - 工厂方法模式

### 配置迁移
`Settings.Load()` 包含向后兼容逻辑：
- 检测旧版配置结构（PanelWidth vs LeftPanelWidth/RightPanelWidth）
- 自动迁移旧数据到新结构
- 处理缺失的 Monitors 列表

### 热重载机制
- `AppSettings.NotifyPropertyChanged()` 触发 UI 更新
- `App.RefreshAllNativePanels()` 动态刷新面板
- `App.ReloadHoverSettings()` 重新读取悬浮配置

### 错误处理
- 配置加载失败时返回默认对象
- 文件读写异常被捕获并记录到调试输出
- 支持配置损坏时的降级恢复

## 开发者规范

1. **新增配置项**: 在对应配置类中添加属性，使用 `[JsonProperty]` 标记
2. **默认值设置**: 为新配置提供合理的默认值
3. **兼容性处理**: 考虑旧版本配置的迁移逻辑
4. **线程安全**: 多线程访问时使用锁保护
5. **错误处理**: 配置操作必须包含 try-catch 保护
6. **命名约定**: 布尔属性使用 Enable/Show/Is 前缀，数值属性带单位后缀