# 待译清单（英文占位键）

由 gen-dicts.ps1 生成。各语言词典中这些键当前以英文值占位，翻译后写入 tools/i18n/translations-override.json 并重跑本脚本即可（键值覆盖、待译清单自动扣除）。

## de（167 条）

| 语义键 | 中文原文 | 英文 |
|---|---|---|
| `agent.install.body` | 将执行：{0} | Will run: {0} |
| `agent.install.claude` | 安装 Claude Code（npm -g） | Install Claude Code (npm -g) |
| `agent.install.done` | 安装完成，重发一次任务即可使用 | Installed — send the task again to use it |
| `agent.install.failed` | 安装失败（退出码 {0}）：{1} | Install failed (exit {0}): {1} |
| `agent.install.noNpm` | 未找到 npm：请先安装 Node.js（npm 随附），再重试 | npm not found: install Node.js first (npm ships with it), then retry |
| `agent.install.running` | 正在安装 {0}… | Installing {0}… |
| `agentMarket.catalogLoadFailed` | 工具目录加载失败：{0} | Tool catalog failed to load: {0} |
| `agentMarket.catalogLoaded` | 已加载 {0} 个工具 | Loaded {0} tools |
| `agentMarket.confirmInstallBody` | 将执行以下命令： {0} | The following command will be run: {0} |
| `agentMarket.confirmInstallTitle` | 确认安装 | Confirm install |
| `agentMarket.gatewayReady` | 已接入 | Connected |
| `agentMarket.homepage` | 官网 | Homepage |
| `agentMarket.installSuccess` | 安装成功：{0} | Installed: {0} |
| `agentMarket.installed` | 已安装 | Installed |
| `agentMarket.loading` | 正在加载工具目录… | Loading tool catalog… |
| `agentMarket.noNpm` | 未找到 npm，请先安装 Node.js | npm not found; please install Node.js first |
| `agentMarket.openHomepage` | 查看官网 | Visit homepage |
| `aiChat.agentConnecting` | 正在连接 {0}… | Connecting to {0}… |
| `aiChat.agentDisconnected` | Agent 会话已断开 | Agent session disconnected |
| `aiChat.agentEngineUnavailable` | 引擎 {0} 未安装或不支持会话 | Engine {0} is not installed or does not support sessions |
| `aiChat.agentFailed` | Agent 出错：{0} | Agent error: {0} |
| `aiChat.agentSuffix` | （Agent） |  (Agent) |
| `aiChat.agentToolCall` | 工具：{0} | Tool: {0} |
| `aiChat.agentUnavailable` | Agent 不可用：{0} | Agent unavailable: {0} |
| `common.copySuffix` | {0} 副本 | {0} (Copy) |
| `common.hideAllModuleFrames` | 全部隐藏卡片外框 | Hide all card frames |
| `common.liveScreenshot` | 实时截屏 | Live Screenshot |
| `common.todoItem` | 待办项 | To-do item |
| `liveShot.asIcon` | 作为图标 | As icon |
| `liveShot.captureFailed` | 无法截取该窗口，请重试 | Couldn't capture this window; please try again |
| `liveShot.confirmTitle` | 确认截屏区域 | Confirm Capture Regions |
| `liveShot.deleteRegion` | 删除区域 | Delete region |
| `liveShot.emptyHint` | 点击添加截屏区域 | Click to add a capture region |
| `liveShot.labelHint` | 描述标题 | Description |
| `liveShot.overlayHint` | 在窗口「{0}」上拖动鼠标框选，可框选多个区域 | Drag on window "{0}" to select regions; you can select several |
| `liveShot.previewUnavailable` | 预览暂不可用 | Preview unavailable |
| `liveShot.regionCount` | 已框选 {0} 个区域 | {0} region(s) selected |
| `liveShot.selectTitle` | 框选截屏区域 | Select Capture Regions |
| `liveShot.undo` | 撤销上一个 | Undo last |
| `liveShot.windowClosed` | 窗口已关闭 | Window closed |
| `liveShot.windowMinimized` | 窗口已最小化，暂显示最后一帧 | Window minimized; showing last frame |
| `login.accountSwitchedRestartConfirm` | 已切换账号。本地数据按账号隔离，需重启应用加载新账号的数据。是否立即重启？ | Account switched. Local data is isolated per account. Restart the app to load the new account's data. Restart now? |
| `login.loggedOutRestartConfirm` | 已退出登录。本地数据按账号隔离，需重启应用加载未登录（本地）数据。是否立即重启？ | Signed out. Local data is isolated per account. Restart the app to load the signed-out (local) data. Restart now? |
| `login.sessionExpiredRestartConfirm` | 登录已失效。本地数据按账号隔离，请重启应用后重新登录。是否立即重启？ | Your session has expired. Local data is isolated per account. Please restart the app and sign in again. Restart now? |
| `login.switchAccount` | 切换账号 | Switch Account |
| `market.imageLoadFailed` | 图片加载失败 | Failed to load image |
| `market.pluginHtmlLoadFailed` | HTML 插件包校验失败：缺少 plugin.json 中声明的 moduleHtml 文件 | HTML plugin package validation failed: the moduleHtml file declared in plugin.json is missing |
| `market.tabAgentTools` | Agent 工具 | Agent Tools |
| `market.tabModels` | 模型 | Models |
| `modelMarket.apply` | 使用该模型 | Use this model |
| `modelMarket.applyNeedsApiKey` | 已切换到「{0}」，但该厂商还未配置 API Key，请先到 AI 设置中配置 | Switched to "{0}", but this provider has no API Key yet — configure it in AI settings first. |
| `modelMarket.applySuccess` | 已切换到「{0}」 | Switched to "{0}" |
| `modelMarket.benchmarkLabel` | 跑分 | Benchmarks |
| `modelMarket.catalogLoadFailed` | 模型目录加载失败：{0} | Failed to load model catalog: {0} |
| `modelMarket.catalogLoaded` | 已加载 {0} 个模型 | Loaded {0} models |
| `modelMarket.contextLabel` | 上下文 | Context |
| `modelMarket.filterAllProviders` | 全部厂商 | All providers |
| `modelMarket.filterAllRegions` | 全部区域 | All regions |
| `modelMarket.loading` | 正在加载模型目录… | Loading model catalog… |
| `modelMarket.moreBenchmarks` | 等 {0} 项 | and {0} more |
| `modelMarket.perMillionTokens` | 每百万 token | per 1M tokens |
| `modelMarket.priceLabel` | 价格 | Price |
| `modelMarket.regionCn` | 国内 | China |
| `modelMarket.regionIntl` | 国际 | International |
| `modelMarket.sortBenchmark` | 跑分最高 | Highest benchmark |
| `modelMarket.sortDefault` | 默认排序 | Default order |
| `modelMarket.sortPriceInput` | 输入价最低 | Lowest input price |
| `modelMarket.sortPriceOutput` | 输出价最低 | Lowest output price |
| `modelMarket.sortThroughput` | 吞吐最高 | Highest throughput |
| `modelMarket.sortTtft` | 首 token 最快 | Fastest first token |
| `modelMarket.throughputLabel` | 吞吐 | Speed |
| `modelMarket.ttftLabel` | 首 token | TTFT |
| `modelMarket.updatedAt` | 数据更新于 {0} | Data updated {0} |
| `moduleInvoke.artifactMissing` | 模块已安装但入口产物缺失：{0} | Module installed but its entry file is missing: {0} |
| `moduleInvoke.badName` | 模块或方法名不合法：{0} | Invalid module or method name: {0} |
| `moduleInvoke.badScheme` | 不是模块调用词法：{0} | Not a module invocation: {0} |
| `moduleInvoke.badSyntax` | 模块调用词法格式错误（应为 {0}<id>::<method>） | Malformed module invocation (expected {0}<id>::<method>) |
| `moduleInvoke.empty` | 调用词法为空 | Invocation is empty |
| `moduleInvoke.failed` | 模块调用失败 | Module invocation failed |
| `moduleInvoke.moduleError` | 模块返回错误：{0}（错误码 {1}）{2} | Module returned an error: {0} (code {1}) {2} |
| `moduleInvoke.notInstalled` | 模块未安装：{0} | Module not installed: {0} |
| `moduleInvoke.ok` | 模块调用成功 | Module invocation succeeded |
| `moduleInvoke.spawnFailed` | 模块进程无法启动：{0}（{1}） | Module process failed to start: {0} ({1}) |
| `moduleUi.declarationRejected` | 模块 {0} 声明的界面未通过校验（已拒绝，详见日志）。 | The UI declared by module {0} failed validation (rejected; see the log). |
| `moduleUi.notInstalled` | 模块未安装或产物缺失：{0} | Module not installed or its files are missing: {0} |
| `moduleUi.notPicked` | 未选择模块——右键本卡选择已装模块。 | No module selected — right-click this card to pick an installed module. |
| `moduleUi.waitingDeclaration` | 等待模块声明界面… | Waiting for the module to declare its UI… |
| `nativePanel.addLiveShot` | 添加截屏区域 | Add capture region |
| `nativePanel.moduleUi` | 模块卡 | Module card |
| `nativePanel.openFullAiAssistant` | 打开满血 AI 助手 | Open Full-Powered AI Assistant |
| `notes.deleteNoteConfirm` | 确定删除笔记「{0}」？此操作不可撤销。 | Delete note "{0}"? This cannot be undone. |
| `notes.detailsTitle` | 笔记 · 详情 | Note · Details |
| `onboarding.step2.body` | 鼠标悬停侧栏可浮动展开加宽，右键侧栏打开菜单 | Hover the sidebar edge to expand it; right-click to open the menu |
| `onboarding.step2.title` | 侧栏这样用 | How the sidebar works |
| `onboarding.step3.body` | 右键侧栏添加模块：网页、便签、待办、数据看板，或从插件市场安装扩展 | Right-click to add panels: web pages, notes, to-dos, dashboards—or install extensions from the plugin market |
| `onboarding.step3.title` | 装点什么 | Add something |
| `onboarding.step4.body` | 设置里可切换深浅主题与 10 套配色，侧栏宽度随时可调 | Switch light/dark themes and 10 color schemes in settings; sidebar width is adjustable anytime |
| `onboarding.step4.title` | 调成你的样子 | Make it yours |
| `settings.diagnostics` | 诊断 | Diagnostics |
| `settings.diagnosticsBundleManifest` | 诊断包内容：版本、环境、日志、插件清单 | Bundle contents: version, environment, logs, plugin list |
| `settings.diagnosticsBundleSkipped` | 以下文件被占用或超长，未收入诊断包： | The following files were skipped (in use or too large): |
| `settings.diagnosticsExport` | 导出诊断包 | Export diagnostics |
| `settings.diagnosticsExportFailed` | 导出失败：{0} | Export failed: {0} |
| `settings.diagnosticsExported` | 已导出：{0} | Exported: {0} |
| `settings.diagnosticsHint` | 报障时一键导出日志、版本、环境与插件清单 | Export logs, version, environment and plugin list when reporting a problem |
| `settings.diagnosticsKeyboardLog` | 键盘事件日志 | Keyboard event log |
| `settings.diagnosticsKeyboardLogHint` | 记录按键的 VK 键名（不含输入内容），默认开启 | Records VK key names only, never what you type (on by default) |
| `settings.diagnosticsLogLevel` | 日志级别 | Log level |
| `settings.diagnosticsLogLevelApplied` | 日志级别已切为 {0}（SIDESK_LOG_LEVEL 环境变量优先时以其为准） | Log level set to {0} (the SIDESK_LOG_LEVEL environment variable takes precedence) |
| `settings.diagnosticsLogLevelHint` | 写入 app.log 的最低级别，排查问题时调低（默认 Info） | Minimum level written to app.log; lower it when troubleshooting (default Info) |
| `settings.diagnosticsOpenLog` | 打开日志目录 | Open log folder |
| `settings.moduleAuthConfirmSupersede` | 确认接管 | Confirm supersede |
| `settings.moduleAuthConsumes` | 消费能力 | Consumes |
| `settings.moduleAuthDenied` | 已拒绝（运行时恒拒） | Denied (denied at runtime) |
| `settings.moduleAuthGrant` | 授予 | Grant |
| `settings.moduleAuthGranted` | 已授权 | Authorized |
| `settings.moduleAuthHint` | 受信任模块的能力与授权状态。模块只能经能力 API 访问宿主，授权在每次调用时刻校验。 | Capabilities and authorization of trusted modules. Modules reach the host only through the capability API, and grants are checked on every call. |
| `settings.moduleAuthOpen` | 模块授权 | Module authorization |
| `settings.moduleAuthPrefix` | 授权：{0} | Authorization: {0} |
| `settings.moduleAuthProvides` | 提供能力 | Provides |
| `settings.moduleAuthRevokeSupersede` | 撤销接管 | Revoke supersede |
| `settings.moduleAuthSaved` | 授权决定已保存：{0} | Authorization saved: {0} |
| `settings.moduleAuthSupersedeConfirmed` | 接管已确认：{0}（原提供方 {1}） | Supersede confirmed: {0} (previous provider {1}) |
| `settings.moduleAuthSupersedeRevoked` | 接管已撤销：{0} | Supersede revoked: {0} |
| `settings.moduleAuthSupersedes` | 接管声明 | Supersede claims |
| `settings.moduleAuthUndecided` | 未决（运行时恒拒） | Undecided (denied at runtime) |
| `settings.moduleAuthorization` | 模块与授权 | Modules & authorization |
| `settings.moduleCapabilities` | 声明能力：{0} | Declared capabilities: {0} |
| `settings.moduleDirEmpty` | 暂无第三方模块 | No third-party modules |
| `settings.moduleImport` | 导入模块 | Import module |
| `settings.moduleImportFailed` | 模块导入失败：{0} | Module install failed: {0} |
| `settings.moduleImportOk` | 模块导入成功：{0} | Module installed: {0} |
| `settings.modulePickTitle` | 选择模块包 | Select module package |
| `settings.moduleSectionHint` | 从 zip 包安装第三方模块；安装前会列出它声明的能力。 | Install third-party modules from a zip package; the capabilities it declares are listed before install. |
| `settings.moduleSectionTitle` | 第三方模块 | Third-party modules |
| `settings.moduleUninstallConfirm` | 确认卸载模块「{0}」？ | Uninstall module "{0}"? |
| `settings.moduleUninstallHint` | 卸载后其授权记账一并抹除；重装不会继承旧授权。 | Uninstalling also clears its authorization record; reinstalling will not inherit the old grant. |
| `settings.moduleUninstalled` | 模块已卸载 | Module uninstalled |
| `settings.moduleZipFilter` | 模块包 (*.zip)\|*.zip | Module package (*.zip)\|*.zip |
| `settings.noNotes` | 暂无笔记 | No notes |
| `settings.noNotesAdd` | 暂无笔记。可在侧边栏添加「笔记」卡片创建。 | No notes. Add the "Notes" card in the sidebar to create one. |
| `settings.pluginSettings` | 插件设置 | Plugin Settings |
| `settings.pluginSettingsHint` | 打开该插件的 HTML 设置页 | Open this plugin's HTML settings page |
| `settings.s3AccessKeyId` | Access Key ID | Access Key ID |
| `settings.s3Bucket` | S3 存储桶 | Bucket |
| `settings.s3Endpoint` | S3 服务端点 | Endpoint |
| `settings.s3Prefix` | 存储根前缀（可选） | Root prefix (optional) |
| `settings.s3Region` | S3 区域 | Region |
| `settings.s3SecretKey` | Secret Access Key | Secret Access Key |
| `settings.s3SessionToken` | 会话令牌（可选） | Session token (optional) |
| `settings.voiceEngine` | 识别引擎 | Recognition engine |
| `settings.voiceEngineAuto` | 自动（推荐） | Auto (recommended) |
| `settings.voiceEngineSapi` | 系统语音 | System speech |
| `settings.voiceEngineWhisper` | 本地 Whisper | Local Whisper |
| `settings.voiceInjectMaxRetract` | 回改上限（退格数） | Max retract (backspaces) |
| `settings.voiceOutputHint` | 松手后粘贴：识别文字实时显示在浮动窗，松开热键才粘贴到焦点位置。边说边打字：文字边说边直接打进当前输入框（微信式），说话中途改口会自动回退重打；目标应用无法接收按键时（如以管理员权限运行）自动降级为松手后粘贴。 | Paste on release: recognized text shows live in the floating panel and is pasted to the focused field only when you release the hotkey. Type as you speak: text is typed straight into the focused input as you talk (WeChat style); if you change your mind mid-sentence it retracts and retypes. Falls back to paste-on-release if the target app rejects synthetic keystrokes (e.g. it runs elevated). |
| `settings.voiceOutputInject` | 边说边打字（微信式） | Type as you speak (WeChat style) |
| `settings.voiceOutputMode` | 出字位置 | Text output |
| `settings.voiceOutputPaste` | 松手后粘贴（默认） | Paste on release (default) |
| `settings.webdavPassword` | WebDAV 密码 | Password |
| `settings.webdavUrl` | WebDAV 服务器地址 | Server address |
| `settings.webdavUser` | WebDAV 用户名 | Username |
| `sticky.pasteImageFailed` | 图片插入失败，请重试 | Failed to insert image. Please try again. |
| `sticky.searchClear` | 清除搜索 | Clear search |
| `sticky.searchNoMatch` | 没有匹配的便签 | No matching notes |
| `sticky.searchPlaceholder` | 搜索便签… | Search notes… |
| `voice.polishText` | 整理文字 | Tidy up text |

## es（167 条）

| 语义键 | 中文原文 | 英文 |
|---|---|---|
| `agent.install.body` | 将执行：{0} | Will run: {0} |
| `agent.install.claude` | 安装 Claude Code（npm -g） | Install Claude Code (npm -g) |
| `agent.install.done` | 安装完成，重发一次任务即可使用 | Installed — send the task again to use it |
| `agent.install.failed` | 安装失败（退出码 {0}）：{1} | Install failed (exit {0}): {1} |
| `agent.install.noNpm` | 未找到 npm：请先安装 Node.js（npm 随附），再重试 | npm not found: install Node.js first (npm ships with it), then retry |
| `agent.install.running` | 正在安装 {0}… | Installing {0}… |
| `agentMarket.catalogLoadFailed` | 工具目录加载失败：{0} | Tool catalog failed to load: {0} |
| `agentMarket.catalogLoaded` | 已加载 {0} 个工具 | Loaded {0} tools |
| `agentMarket.confirmInstallBody` | 将执行以下命令： {0} | The following command will be run: {0} |
| `agentMarket.confirmInstallTitle` | 确认安装 | Confirm install |
| `agentMarket.gatewayReady` | 已接入 | Connected |
| `agentMarket.homepage` | 官网 | Homepage |
| `agentMarket.installSuccess` | 安装成功：{0} | Installed: {0} |
| `agentMarket.installed` | 已安装 | Installed |
| `agentMarket.loading` | 正在加载工具目录… | Loading tool catalog… |
| `agentMarket.noNpm` | 未找到 npm，请先安装 Node.js | npm not found; please install Node.js first |
| `agentMarket.openHomepage` | 查看官网 | Visit homepage |
| `aiChat.agentConnecting` | 正在连接 {0}… | Connecting to {0}… |
| `aiChat.agentDisconnected` | Agent 会话已断开 | Agent session disconnected |
| `aiChat.agentEngineUnavailable` | 引擎 {0} 未安装或不支持会话 | Engine {0} is not installed or does not support sessions |
| `aiChat.agentFailed` | Agent 出错：{0} | Agent error: {0} |
| `aiChat.agentSuffix` | （Agent） |  (Agent) |
| `aiChat.agentToolCall` | 工具：{0} | Tool: {0} |
| `aiChat.agentUnavailable` | Agent 不可用：{0} | Agent unavailable: {0} |
| `common.copySuffix` | {0} 副本 | {0} (Copy) |
| `common.hideAllModuleFrames` | 全部隐藏卡片外框 | Hide all card frames |
| `common.liveScreenshot` | 实时截屏 | Live Screenshot |
| `common.todoItem` | 待办项 | To-do item |
| `liveShot.asIcon` | 作为图标 | As icon |
| `liveShot.captureFailed` | 无法截取该窗口，请重试 | Couldn't capture this window; please try again |
| `liveShot.confirmTitle` | 确认截屏区域 | Confirm Capture Regions |
| `liveShot.deleteRegion` | 删除区域 | Delete region |
| `liveShot.emptyHint` | 点击添加截屏区域 | Click to add a capture region |
| `liveShot.labelHint` | 描述标题 | Description |
| `liveShot.overlayHint` | 在窗口「{0}」上拖动鼠标框选，可框选多个区域 | Drag on window "{0}" to select regions; you can select several |
| `liveShot.previewUnavailable` | 预览暂不可用 | Preview unavailable |
| `liveShot.regionCount` | 已框选 {0} 个区域 | {0} region(s) selected |
| `liveShot.selectTitle` | 框选截屏区域 | Select Capture Regions |
| `liveShot.undo` | 撤销上一个 | Undo last |
| `liveShot.windowClosed` | 窗口已关闭 | Window closed |
| `liveShot.windowMinimized` | 窗口已最小化，暂显示最后一帧 | Window minimized; showing last frame |
| `login.accountSwitchedRestartConfirm` | 已切换账号。本地数据按账号隔离，需重启应用加载新账号的数据。是否立即重启？ | Account switched. Local data is isolated per account. Restart the app to load the new account's data. Restart now? |
| `login.loggedOutRestartConfirm` | 已退出登录。本地数据按账号隔离，需重启应用加载未登录（本地）数据。是否立即重启？ | Signed out. Local data is isolated per account. Restart the app to load the signed-out (local) data. Restart now? |
| `login.sessionExpiredRestartConfirm` | 登录已失效。本地数据按账号隔离，请重启应用后重新登录。是否立即重启？ | Your session has expired. Local data is isolated per account. Please restart the app and sign in again. Restart now? |
| `login.switchAccount` | 切换账号 | Switch Account |
| `market.imageLoadFailed` | 图片加载失败 | Failed to load image |
| `market.pluginHtmlLoadFailed` | HTML 插件包校验失败：缺少 plugin.json 中声明的 moduleHtml 文件 | HTML plugin package validation failed: the moduleHtml file declared in plugin.json is missing |
| `market.tabAgentTools` | Agent 工具 | Agent Tools |
| `market.tabModels` | 模型 | Models |
| `modelMarket.apply` | 使用该模型 | Use this model |
| `modelMarket.applyNeedsApiKey` | 已切换到「{0}」，但该厂商还未配置 API Key，请先到 AI 设置中配置 | Switched to "{0}", but this provider has no API Key yet — configure it in AI settings first. |
| `modelMarket.applySuccess` | 已切换到「{0}」 | Switched to "{0}" |
| `modelMarket.benchmarkLabel` | 跑分 | Benchmarks |
| `modelMarket.catalogLoadFailed` | 模型目录加载失败：{0} | Failed to load model catalog: {0} |
| `modelMarket.catalogLoaded` | 已加载 {0} 个模型 | Loaded {0} models |
| `modelMarket.contextLabel` | 上下文 | Context |
| `modelMarket.filterAllProviders` | 全部厂商 | All providers |
| `modelMarket.filterAllRegions` | 全部区域 | All regions |
| `modelMarket.loading` | 正在加载模型目录… | Loading model catalog… |
| `modelMarket.moreBenchmarks` | 等 {0} 项 | and {0} more |
| `modelMarket.perMillionTokens` | 每百万 token | per 1M tokens |
| `modelMarket.priceLabel` | 价格 | Price |
| `modelMarket.regionCn` | 国内 | China |
| `modelMarket.regionIntl` | 国际 | International |
| `modelMarket.sortBenchmark` | 跑分最高 | Highest benchmark |
| `modelMarket.sortDefault` | 默认排序 | Default order |
| `modelMarket.sortPriceInput` | 输入价最低 | Lowest input price |
| `modelMarket.sortPriceOutput` | 输出价最低 | Lowest output price |
| `modelMarket.sortThroughput` | 吞吐最高 | Highest throughput |
| `modelMarket.sortTtft` | 首 token 最快 | Fastest first token |
| `modelMarket.throughputLabel` | 吞吐 | Speed |
| `modelMarket.ttftLabel` | 首 token | TTFT |
| `modelMarket.updatedAt` | 数据更新于 {0} | Data updated {0} |
| `moduleInvoke.artifactMissing` | 模块已安装但入口产物缺失：{0} | Module installed but its entry file is missing: {0} |
| `moduleInvoke.badName` | 模块或方法名不合法：{0} | Invalid module or method name: {0} |
| `moduleInvoke.badScheme` | 不是模块调用词法：{0} | Not a module invocation: {0} |
| `moduleInvoke.badSyntax` | 模块调用词法格式错误（应为 {0}<id>::<method>） | Malformed module invocation (expected {0}<id>::<method>) |
| `moduleInvoke.empty` | 调用词法为空 | Invocation is empty |
| `moduleInvoke.failed` | 模块调用失败 | Module invocation failed |
| `moduleInvoke.moduleError` | 模块返回错误：{0}（错误码 {1}）{2} | Module returned an error: {0} (code {1}) {2} |
| `moduleInvoke.notInstalled` | 模块未安装：{0} | Module not installed: {0} |
| `moduleInvoke.ok` | 模块调用成功 | Module invocation succeeded |
| `moduleInvoke.spawnFailed` | 模块进程无法启动：{0}（{1}） | Module process failed to start: {0} ({1}) |
| `moduleUi.declarationRejected` | 模块 {0} 声明的界面未通过校验（已拒绝，详见日志）。 | The UI declared by module {0} failed validation (rejected; see the log). |
| `moduleUi.notInstalled` | 模块未安装或产物缺失：{0} | Module not installed or its files are missing: {0} |
| `moduleUi.notPicked` | 未选择模块——右键本卡选择已装模块。 | No module selected — right-click this card to pick an installed module. |
| `moduleUi.waitingDeclaration` | 等待模块声明界面… | Waiting for the module to declare its UI… |
| `nativePanel.addLiveShot` | 添加截屏区域 | Add capture region |
| `nativePanel.moduleUi` | 模块卡 | Module card |
| `nativePanel.openFullAiAssistant` | 打开满血 AI 助手 | Open Full-Powered AI Assistant |
| `notes.deleteNoteConfirm` | 确定删除笔记「{0}」？此操作不可撤销。 | Delete note "{0}"? This cannot be undone. |
| `notes.detailsTitle` | 笔记 · 详情 | Note · Details |
| `onboarding.step2.body` | 鼠标悬停侧栏可浮动展开加宽，右键侧栏打开菜单 | Hover the sidebar edge to expand it; right-click to open the menu |
| `onboarding.step2.title` | 侧栏这样用 | How the sidebar works |
| `onboarding.step3.body` | 右键侧栏添加模块：网页、便签、待办、数据看板，或从插件市场安装扩展 | Right-click to add panels: web pages, notes, to-dos, dashboards—or install extensions from the plugin market |
| `onboarding.step3.title` | 装点什么 | Add something |
| `onboarding.step4.body` | 设置里可切换深浅主题与 10 套配色，侧栏宽度随时可调 | Switch light/dark themes and 10 color schemes in settings; sidebar width is adjustable anytime |
| `onboarding.step4.title` | 调成你的样子 | Make it yours |
| `settings.diagnostics` | 诊断 | Diagnostics |
| `settings.diagnosticsBundleManifest` | 诊断包内容：版本、环境、日志、插件清单 | Bundle contents: version, environment, logs, plugin list |
| `settings.diagnosticsBundleSkipped` | 以下文件被占用或超长，未收入诊断包： | The following files were skipped (in use or too large): |
| `settings.diagnosticsExport` | 导出诊断包 | Export diagnostics |
| `settings.diagnosticsExportFailed` | 导出失败：{0} | Export failed: {0} |
| `settings.diagnosticsExported` | 已导出：{0} | Exported: {0} |
| `settings.diagnosticsHint` | 报障时一键导出日志、版本、环境与插件清单 | Export logs, version, environment and plugin list when reporting a problem |
| `settings.diagnosticsKeyboardLog` | 键盘事件日志 | Keyboard event log |
| `settings.diagnosticsKeyboardLogHint` | 记录按键的 VK 键名（不含输入内容），默认开启 | Records VK key names only, never what you type (on by default) |
| `settings.diagnosticsLogLevel` | 日志级别 | Log level |
| `settings.diagnosticsLogLevelApplied` | 日志级别已切为 {0}（SIDESK_LOG_LEVEL 环境变量优先时以其为准） | Log level set to {0} (the SIDESK_LOG_LEVEL environment variable takes precedence) |
| `settings.diagnosticsLogLevelHint` | 写入 app.log 的最低级别，排查问题时调低（默认 Info） | Minimum level written to app.log; lower it when troubleshooting (default Info) |
| `settings.diagnosticsOpenLog` | 打开日志目录 | Open log folder |
| `settings.moduleAuthConfirmSupersede` | 确认接管 | Confirm supersede |
| `settings.moduleAuthConsumes` | 消费能力 | Consumes |
| `settings.moduleAuthDenied` | 已拒绝（运行时恒拒） | Denied (denied at runtime) |
| `settings.moduleAuthGrant` | 授予 | Grant |
| `settings.moduleAuthGranted` | 已授权 | Authorized |
| `settings.moduleAuthHint` | 受信任模块的能力与授权状态。模块只能经能力 API 访问宿主，授权在每次调用时刻校验。 | Capabilities and authorization of trusted modules. Modules reach the host only through the capability API, and grants are checked on every call. |
| `settings.moduleAuthOpen` | 模块授权 | Module authorization |
| `settings.moduleAuthPrefix` | 授权：{0} | Authorization: {0} |
| `settings.moduleAuthProvides` | 提供能力 | Provides |
| `settings.moduleAuthRevokeSupersede` | 撤销接管 | Revoke supersede |
| `settings.moduleAuthSaved` | 授权决定已保存：{0} | Authorization saved: {0} |
| `settings.moduleAuthSupersedeConfirmed` | 接管已确认：{0}（原提供方 {1}） | Supersede confirmed: {0} (previous provider {1}) |
| `settings.moduleAuthSupersedeRevoked` | 接管已撤销：{0} | Supersede revoked: {0} |
| `settings.moduleAuthSupersedes` | 接管声明 | Supersede claims |
| `settings.moduleAuthUndecided` | 未决（运行时恒拒） | Undecided (denied at runtime) |
| `settings.moduleAuthorization` | 模块与授权 | Modules & authorization |
| `settings.moduleCapabilities` | 声明能力：{0} | Declared capabilities: {0} |
| `settings.moduleDirEmpty` | 暂无第三方模块 | No third-party modules |
| `settings.moduleImport` | 导入模块 | Import module |
| `settings.moduleImportFailed` | 模块导入失败：{0} | Module install failed: {0} |
| `settings.moduleImportOk` | 模块导入成功：{0} | Module installed: {0} |
| `settings.modulePickTitle` | 选择模块包 | Select module package |
| `settings.moduleSectionHint` | 从 zip 包安装第三方模块；安装前会列出它声明的能力。 | Install third-party modules from a zip package; the capabilities it declares are listed before install. |
| `settings.moduleSectionTitle` | 第三方模块 | Third-party modules |
| `settings.moduleUninstallConfirm` | 确认卸载模块「{0}」？ | Uninstall module "{0}"? |
| `settings.moduleUninstallHint` | 卸载后其授权记账一并抹除；重装不会继承旧授权。 | Uninstalling also clears its authorization record; reinstalling will not inherit the old grant. |
| `settings.moduleUninstalled` | 模块已卸载 | Module uninstalled |
| `settings.moduleZipFilter` | 模块包 (*.zip)\|*.zip | Module package (*.zip)\|*.zip |
| `settings.noNotes` | 暂无笔记 | No notes |
| `settings.noNotesAdd` | 暂无笔记。可在侧边栏添加「笔记」卡片创建。 | No notes. Add the "Notes" card in the sidebar to create one. |
| `settings.pluginSettings` | 插件设置 | Plugin Settings |
| `settings.pluginSettingsHint` | 打开该插件的 HTML 设置页 | Open this plugin's HTML settings page |
| `settings.s3AccessKeyId` | Access Key ID | Access Key ID |
| `settings.s3Bucket` | S3 存储桶 | Bucket |
| `settings.s3Endpoint` | S3 服务端点 | Endpoint |
| `settings.s3Prefix` | 存储根前缀（可选） | Root prefix (optional) |
| `settings.s3Region` | S3 区域 | Region |
| `settings.s3SecretKey` | Secret Access Key | Secret Access Key |
| `settings.s3SessionToken` | 会话令牌（可选） | Session token (optional) |
| `settings.voiceEngine` | 识别引擎 | Recognition engine |
| `settings.voiceEngineAuto` | 自动（推荐） | Auto (recommended) |
| `settings.voiceEngineSapi` | 系统语音 | System speech |
| `settings.voiceEngineWhisper` | 本地 Whisper | Local Whisper |
| `settings.voiceInjectMaxRetract` | 回改上限（退格数） | Max retract (backspaces) |
| `settings.voiceOutputHint` | 松手后粘贴：识别文字实时显示在浮动窗，松开热键才粘贴到焦点位置。边说边打字：文字边说边直接打进当前输入框（微信式），说话中途改口会自动回退重打；目标应用无法接收按键时（如以管理员权限运行）自动降级为松手后粘贴。 | Paste on release: recognized text shows live in the floating panel and is pasted to the focused field only when you release the hotkey. Type as you speak: text is typed straight into the focused input as you talk (WeChat style); if you change your mind mid-sentence it retracts and retypes. Falls back to paste-on-release if the target app rejects synthetic keystrokes (e.g. it runs elevated). |
| `settings.voiceOutputInject` | 边说边打字（微信式） | Type as you speak (WeChat style) |
| `settings.voiceOutputMode` | 出字位置 | Text output |
| `settings.voiceOutputPaste` | 松手后粘贴（默认） | Paste on release (default) |
| `settings.webdavPassword` | WebDAV 密码 | Password |
| `settings.webdavUrl` | WebDAV 服务器地址 | Server address |
| `settings.webdavUser` | WebDAV 用户名 | Username |
| `sticky.pasteImageFailed` | 图片插入失败，请重试 | Failed to insert image. Please try again. |
| `sticky.searchClear` | 清除搜索 | Clear search |
| `sticky.searchNoMatch` | 没有匹配的便签 | No matching notes |
| `sticky.searchPlaceholder` | 搜索便签… | Search notes… |
| `voice.polishText` | 整理文字 | Tidy up text |

## fr（167 条）

| 语义键 | 中文原文 | 英文 |
|---|---|---|
| `agent.install.body` | 将执行：{0} | Will run: {0} |
| `agent.install.claude` | 安装 Claude Code（npm -g） | Install Claude Code (npm -g) |
| `agent.install.done` | 安装完成，重发一次任务即可使用 | Installed — send the task again to use it |
| `agent.install.failed` | 安装失败（退出码 {0}）：{1} | Install failed (exit {0}): {1} |
| `agent.install.noNpm` | 未找到 npm：请先安装 Node.js（npm 随附），再重试 | npm not found: install Node.js first (npm ships with it), then retry |
| `agent.install.running` | 正在安装 {0}… | Installing {0}… |
| `agentMarket.catalogLoadFailed` | 工具目录加载失败：{0} | Tool catalog failed to load: {0} |
| `agentMarket.catalogLoaded` | 已加载 {0} 个工具 | Loaded {0} tools |
| `agentMarket.confirmInstallBody` | 将执行以下命令： {0} | The following command will be run: {0} |
| `agentMarket.confirmInstallTitle` | 确认安装 | Confirm install |
| `agentMarket.gatewayReady` | 已接入 | Connected |
| `agentMarket.homepage` | 官网 | Homepage |
| `agentMarket.installSuccess` | 安装成功：{0} | Installed: {0} |
| `agentMarket.installed` | 已安装 | Installed |
| `agentMarket.loading` | 正在加载工具目录… | Loading tool catalog… |
| `agentMarket.noNpm` | 未找到 npm，请先安装 Node.js | npm not found; please install Node.js first |
| `agentMarket.openHomepage` | 查看官网 | Visit homepage |
| `aiChat.agentConnecting` | 正在连接 {0}… | Connecting to {0}… |
| `aiChat.agentDisconnected` | Agent 会话已断开 | Agent session disconnected |
| `aiChat.agentEngineUnavailable` | 引擎 {0} 未安装或不支持会话 | Engine {0} is not installed or does not support sessions |
| `aiChat.agentFailed` | Agent 出错：{0} | Agent error: {0} |
| `aiChat.agentSuffix` | （Agent） |  (Agent) |
| `aiChat.agentToolCall` | 工具：{0} | Tool: {0} |
| `aiChat.agentUnavailable` | Agent 不可用：{0} | Agent unavailable: {0} |
| `common.copySuffix` | {0} 副本 | {0} (Copy) |
| `common.hideAllModuleFrames` | 全部隐藏卡片外框 | Hide all card frames |
| `common.liveScreenshot` | 实时截屏 | Live Screenshot |
| `common.todoItem` | 待办项 | To-do item |
| `liveShot.asIcon` | 作为图标 | As icon |
| `liveShot.captureFailed` | 无法截取该窗口，请重试 | Couldn't capture this window; please try again |
| `liveShot.confirmTitle` | 确认截屏区域 | Confirm Capture Regions |
| `liveShot.deleteRegion` | 删除区域 | Delete region |
| `liveShot.emptyHint` | 点击添加截屏区域 | Click to add a capture region |
| `liveShot.labelHint` | 描述标题 | Description |
| `liveShot.overlayHint` | 在窗口「{0}」上拖动鼠标框选，可框选多个区域 | Drag on window "{0}" to select regions; you can select several |
| `liveShot.previewUnavailable` | 预览暂不可用 | Preview unavailable |
| `liveShot.regionCount` | 已框选 {0} 个区域 | {0} region(s) selected |
| `liveShot.selectTitle` | 框选截屏区域 | Select Capture Regions |
| `liveShot.undo` | 撤销上一个 | Undo last |
| `liveShot.windowClosed` | 窗口已关闭 | Window closed |
| `liveShot.windowMinimized` | 窗口已最小化，暂显示最后一帧 | Window minimized; showing last frame |
| `login.accountSwitchedRestartConfirm` | 已切换账号。本地数据按账号隔离，需重启应用加载新账号的数据。是否立即重启？ | Account switched. Local data is isolated per account. Restart the app to load the new account's data. Restart now? |
| `login.loggedOutRestartConfirm` | 已退出登录。本地数据按账号隔离，需重启应用加载未登录（本地）数据。是否立即重启？ | Signed out. Local data is isolated per account. Restart the app to load the signed-out (local) data. Restart now? |
| `login.sessionExpiredRestartConfirm` | 登录已失效。本地数据按账号隔离，请重启应用后重新登录。是否立即重启？ | Your session has expired. Local data is isolated per account. Please restart the app and sign in again. Restart now? |
| `login.switchAccount` | 切换账号 | Switch Account |
| `market.imageLoadFailed` | 图片加载失败 | Failed to load image |
| `market.pluginHtmlLoadFailed` | HTML 插件包校验失败：缺少 plugin.json 中声明的 moduleHtml 文件 | HTML plugin package validation failed: the moduleHtml file declared in plugin.json is missing |
| `market.tabAgentTools` | Agent 工具 | Agent Tools |
| `market.tabModels` | 模型 | Models |
| `modelMarket.apply` | 使用该模型 | Use this model |
| `modelMarket.applyNeedsApiKey` | 已切换到「{0}」，但该厂商还未配置 API Key，请先到 AI 设置中配置 | Switched to "{0}", but this provider has no API Key yet — configure it in AI settings first. |
| `modelMarket.applySuccess` | 已切换到「{0}」 | Switched to "{0}" |
| `modelMarket.benchmarkLabel` | 跑分 | Benchmarks |
| `modelMarket.catalogLoadFailed` | 模型目录加载失败：{0} | Failed to load model catalog: {0} |
| `modelMarket.catalogLoaded` | 已加载 {0} 个模型 | Loaded {0} models |
| `modelMarket.contextLabel` | 上下文 | Context |
| `modelMarket.filterAllProviders` | 全部厂商 | All providers |
| `modelMarket.filterAllRegions` | 全部区域 | All regions |
| `modelMarket.loading` | 正在加载模型目录… | Loading model catalog… |
| `modelMarket.moreBenchmarks` | 等 {0} 项 | and {0} more |
| `modelMarket.perMillionTokens` | 每百万 token | per 1M tokens |
| `modelMarket.priceLabel` | 价格 | Price |
| `modelMarket.regionCn` | 国内 | China |
| `modelMarket.regionIntl` | 国际 | International |
| `modelMarket.sortBenchmark` | 跑分最高 | Highest benchmark |
| `modelMarket.sortDefault` | 默认排序 | Default order |
| `modelMarket.sortPriceInput` | 输入价最低 | Lowest input price |
| `modelMarket.sortPriceOutput` | 输出价最低 | Lowest output price |
| `modelMarket.sortThroughput` | 吞吐最高 | Highest throughput |
| `modelMarket.sortTtft` | 首 token 最快 | Fastest first token |
| `modelMarket.throughputLabel` | 吞吐 | Speed |
| `modelMarket.ttftLabel` | 首 token | TTFT |
| `modelMarket.updatedAt` | 数据更新于 {0} | Data updated {0} |
| `moduleInvoke.artifactMissing` | 模块已安装但入口产物缺失：{0} | Module installed but its entry file is missing: {0} |
| `moduleInvoke.badName` | 模块或方法名不合法：{0} | Invalid module or method name: {0} |
| `moduleInvoke.badScheme` | 不是模块调用词法：{0} | Not a module invocation: {0} |
| `moduleInvoke.badSyntax` | 模块调用词法格式错误（应为 {0}<id>::<method>） | Malformed module invocation (expected {0}<id>::<method>) |
| `moduleInvoke.empty` | 调用词法为空 | Invocation is empty |
| `moduleInvoke.failed` | 模块调用失败 | Module invocation failed |
| `moduleInvoke.moduleError` | 模块返回错误：{0}（错误码 {1}）{2} | Module returned an error: {0} (code {1}) {2} |
| `moduleInvoke.notInstalled` | 模块未安装：{0} | Module not installed: {0} |
| `moduleInvoke.ok` | 模块调用成功 | Module invocation succeeded |
| `moduleInvoke.spawnFailed` | 模块进程无法启动：{0}（{1}） | Module process failed to start: {0} ({1}) |
| `moduleUi.declarationRejected` | 模块 {0} 声明的界面未通过校验（已拒绝，详见日志）。 | The UI declared by module {0} failed validation (rejected; see the log). |
| `moduleUi.notInstalled` | 模块未安装或产物缺失：{0} | Module not installed or its files are missing: {0} |
| `moduleUi.notPicked` | 未选择模块——右键本卡选择已装模块。 | No module selected — right-click this card to pick an installed module. |
| `moduleUi.waitingDeclaration` | 等待模块声明界面… | Waiting for the module to declare its UI… |
| `nativePanel.addLiveShot` | 添加截屏区域 | Add capture region |
| `nativePanel.moduleUi` | 模块卡 | Module card |
| `nativePanel.openFullAiAssistant` | 打开满血 AI 助手 | Open Full-Powered AI Assistant |
| `notes.deleteNoteConfirm` | 确定删除笔记「{0}」？此操作不可撤销。 | Delete note "{0}"? This cannot be undone. |
| `notes.detailsTitle` | 笔记 · 详情 | Note · Details |
| `onboarding.step2.body` | 鼠标悬停侧栏可浮动展开加宽，右键侧栏打开菜单 | Hover the sidebar edge to expand it; right-click to open the menu |
| `onboarding.step2.title` | 侧栏这样用 | How the sidebar works |
| `onboarding.step3.body` | 右键侧栏添加模块：网页、便签、待办、数据看板，或从插件市场安装扩展 | Right-click to add panels: web pages, notes, to-dos, dashboards—or install extensions from the plugin market |
| `onboarding.step3.title` | 装点什么 | Add something |
| `onboarding.step4.body` | 设置里可切换深浅主题与 10 套配色，侧栏宽度随时可调 | Switch light/dark themes and 10 color schemes in settings; sidebar width is adjustable anytime |
| `onboarding.step4.title` | 调成你的样子 | Make it yours |
| `settings.diagnostics` | 诊断 | Diagnostics |
| `settings.diagnosticsBundleManifest` | 诊断包内容：版本、环境、日志、插件清单 | Bundle contents: version, environment, logs, plugin list |
| `settings.diagnosticsBundleSkipped` | 以下文件被占用或超长，未收入诊断包： | The following files were skipped (in use or too large): |
| `settings.diagnosticsExport` | 导出诊断包 | Export diagnostics |
| `settings.diagnosticsExportFailed` | 导出失败：{0} | Export failed: {0} |
| `settings.diagnosticsExported` | 已导出：{0} | Exported: {0} |
| `settings.diagnosticsHint` | 报障时一键导出日志、版本、环境与插件清单 | Export logs, version, environment and plugin list when reporting a problem |
| `settings.diagnosticsKeyboardLog` | 键盘事件日志 | Keyboard event log |
| `settings.diagnosticsKeyboardLogHint` | 记录按键的 VK 键名（不含输入内容），默认开启 | Records VK key names only, never what you type (on by default) |
| `settings.diagnosticsLogLevel` | 日志级别 | Log level |
| `settings.diagnosticsLogLevelApplied` | 日志级别已切为 {0}（SIDESK_LOG_LEVEL 环境变量优先时以其为准） | Log level set to {0} (the SIDESK_LOG_LEVEL environment variable takes precedence) |
| `settings.diagnosticsLogLevelHint` | 写入 app.log 的最低级别，排查问题时调低（默认 Info） | Minimum level written to app.log; lower it when troubleshooting (default Info) |
| `settings.diagnosticsOpenLog` | 打开日志目录 | Open log folder |
| `settings.moduleAuthConfirmSupersede` | 确认接管 | Confirm supersede |
| `settings.moduleAuthConsumes` | 消费能力 | Consumes |
| `settings.moduleAuthDenied` | 已拒绝（运行时恒拒） | Denied (denied at runtime) |
| `settings.moduleAuthGrant` | 授予 | Grant |
| `settings.moduleAuthGranted` | 已授权 | Authorized |
| `settings.moduleAuthHint` | 受信任模块的能力与授权状态。模块只能经能力 API 访问宿主，授权在每次调用时刻校验。 | Capabilities and authorization of trusted modules. Modules reach the host only through the capability API, and grants are checked on every call. |
| `settings.moduleAuthOpen` | 模块授权 | Module authorization |
| `settings.moduleAuthPrefix` | 授权：{0} | Authorization: {0} |
| `settings.moduleAuthProvides` | 提供能力 | Provides |
| `settings.moduleAuthRevokeSupersede` | 撤销接管 | Revoke supersede |
| `settings.moduleAuthSaved` | 授权决定已保存：{0} | Authorization saved: {0} |
| `settings.moduleAuthSupersedeConfirmed` | 接管已确认：{0}（原提供方 {1}） | Supersede confirmed: {0} (previous provider {1}) |
| `settings.moduleAuthSupersedeRevoked` | 接管已撤销：{0} | Supersede revoked: {0} |
| `settings.moduleAuthSupersedes` | 接管声明 | Supersede claims |
| `settings.moduleAuthUndecided` | 未决（运行时恒拒） | Undecided (denied at runtime) |
| `settings.moduleAuthorization` | 模块与授权 | Modules & authorization |
| `settings.moduleCapabilities` | 声明能力：{0} | Declared capabilities: {0} |
| `settings.moduleDirEmpty` | 暂无第三方模块 | No third-party modules |
| `settings.moduleImport` | 导入模块 | Import module |
| `settings.moduleImportFailed` | 模块导入失败：{0} | Module install failed: {0} |
| `settings.moduleImportOk` | 模块导入成功：{0} | Module installed: {0} |
| `settings.modulePickTitle` | 选择模块包 | Select module package |
| `settings.moduleSectionHint` | 从 zip 包安装第三方模块；安装前会列出它声明的能力。 | Install third-party modules from a zip package; the capabilities it declares are listed before install. |
| `settings.moduleSectionTitle` | 第三方模块 | Third-party modules |
| `settings.moduleUninstallConfirm` | 确认卸载模块「{0}」？ | Uninstall module "{0}"? |
| `settings.moduleUninstallHint` | 卸载后其授权记账一并抹除；重装不会继承旧授权。 | Uninstalling also clears its authorization record; reinstalling will not inherit the old grant. |
| `settings.moduleUninstalled` | 模块已卸载 | Module uninstalled |
| `settings.moduleZipFilter` | 模块包 (*.zip)\|*.zip | Module package (*.zip)\|*.zip |
| `settings.noNotes` | 暂无笔记 | No notes |
| `settings.noNotesAdd` | 暂无笔记。可在侧边栏添加「笔记」卡片创建。 | No notes. Add the "Notes" card in the sidebar to create one. |
| `settings.pluginSettings` | 插件设置 | Plugin Settings |
| `settings.pluginSettingsHint` | 打开该插件的 HTML 设置页 | Open this plugin's HTML settings page |
| `settings.s3AccessKeyId` | Access Key ID | Access Key ID |
| `settings.s3Bucket` | S3 存储桶 | Bucket |
| `settings.s3Endpoint` | S3 服务端点 | Endpoint |
| `settings.s3Prefix` | 存储根前缀（可选） | Root prefix (optional) |
| `settings.s3Region` | S3 区域 | Region |
| `settings.s3SecretKey` | Secret Access Key | Secret Access Key |
| `settings.s3SessionToken` | 会话令牌（可选） | Session token (optional) |
| `settings.voiceEngine` | 识别引擎 | Recognition engine |
| `settings.voiceEngineAuto` | 自动（推荐） | Auto (recommended) |
| `settings.voiceEngineSapi` | 系统语音 | System speech |
| `settings.voiceEngineWhisper` | 本地 Whisper | Local Whisper |
| `settings.voiceInjectMaxRetract` | 回改上限（退格数） | Max retract (backspaces) |
| `settings.voiceOutputHint` | 松手后粘贴：识别文字实时显示在浮动窗，松开热键才粘贴到焦点位置。边说边打字：文字边说边直接打进当前输入框（微信式），说话中途改口会自动回退重打；目标应用无法接收按键时（如以管理员权限运行）自动降级为松手后粘贴。 | Paste on release: recognized text shows live in the floating panel and is pasted to the focused field only when you release the hotkey. Type as you speak: text is typed straight into the focused input as you talk (WeChat style); if you change your mind mid-sentence it retracts and retypes. Falls back to paste-on-release if the target app rejects synthetic keystrokes (e.g. it runs elevated). |
| `settings.voiceOutputInject` | 边说边打字（微信式） | Type as you speak (WeChat style) |
| `settings.voiceOutputMode` | 出字位置 | Text output |
| `settings.voiceOutputPaste` | 松手后粘贴（默认） | Paste on release (default) |
| `settings.webdavPassword` | WebDAV 密码 | Password |
| `settings.webdavUrl` | WebDAV 服务器地址 | Server address |
| `settings.webdavUser` | WebDAV 用户名 | Username |
| `sticky.pasteImageFailed` | 图片插入失败，请重试 | Failed to insert image. Please try again. |
| `sticky.searchClear` | 清除搜索 | Clear search |
| `sticky.searchNoMatch` | 没有匹配的便签 | No matching notes |
| `sticky.searchPlaceholder` | 搜索便签… | Search notes… |
| `voice.polishText` | 整理文字 | Tidy up text |

## it（167 条）

| 语义键 | 中文原文 | 英文 |
|---|---|---|
| `agent.install.body` | 将执行：{0} | Will run: {0} |
| `agent.install.claude` | 安装 Claude Code（npm -g） | Install Claude Code (npm -g) |
| `agent.install.done` | 安装完成，重发一次任务即可使用 | Installed — send the task again to use it |
| `agent.install.failed` | 安装失败（退出码 {0}）：{1} | Install failed (exit {0}): {1} |
| `agent.install.noNpm` | 未找到 npm：请先安装 Node.js（npm 随附），再重试 | npm not found: install Node.js first (npm ships with it), then retry |
| `agent.install.running` | 正在安装 {0}… | Installing {0}… |
| `agentMarket.catalogLoadFailed` | 工具目录加载失败：{0} | Tool catalog failed to load: {0} |
| `agentMarket.catalogLoaded` | 已加载 {0} 个工具 | Loaded {0} tools |
| `agentMarket.confirmInstallBody` | 将执行以下命令： {0} | The following command will be run: {0} |
| `agentMarket.confirmInstallTitle` | 确认安装 | Confirm install |
| `agentMarket.gatewayReady` | 已接入 | Connected |
| `agentMarket.homepage` | 官网 | Homepage |
| `agentMarket.installSuccess` | 安装成功：{0} | Installed: {0} |
| `agentMarket.installed` | 已安装 | Installed |
| `agentMarket.loading` | 正在加载工具目录… | Loading tool catalog… |
| `agentMarket.noNpm` | 未找到 npm，请先安装 Node.js | npm not found; please install Node.js first |
| `agentMarket.openHomepage` | 查看官网 | Visit homepage |
| `aiChat.agentConnecting` | 正在连接 {0}… | Connecting to {0}… |
| `aiChat.agentDisconnected` | Agent 会话已断开 | Agent session disconnected |
| `aiChat.agentEngineUnavailable` | 引擎 {0} 未安装或不支持会话 | Engine {0} is not installed or does not support sessions |
| `aiChat.agentFailed` | Agent 出错：{0} | Agent error: {0} |
| `aiChat.agentSuffix` | （Agent） |  (Agent) |
| `aiChat.agentToolCall` | 工具：{0} | Tool: {0} |
| `aiChat.agentUnavailable` | Agent 不可用：{0} | Agent unavailable: {0} |
| `common.copySuffix` | {0} 副本 | {0} (Copy) |
| `common.hideAllModuleFrames` | 全部隐藏卡片外框 | Hide all card frames |
| `common.liveScreenshot` | 实时截屏 | Live Screenshot |
| `common.todoItem` | 待办项 | To-do item |
| `liveShot.asIcon` | 作为图标 | As icon |
| `liveShot.captureFailed` | 无法截取该窗口，请重试 | Couldn't capture this window; please try again |
| `liveShot.confirmTitle` | 确认截屏区域 | Confirm Capture Regions |
| `liveShot.deleteRegion` | 删除区域 | Delete region |
| `liveShot.emptyHint` | 点击添加截屏区域 | Click to add a capture region |
| `liveShot.labelHint` | 描述标题 | Description |
| `liveShot.overlayHint` | 在窗口「{0}」上拖动鼠标框选，可框选多个区域 | Drag on window "{0}" to select regions; you can select several |
| `liveShot.previewUnavailable` | 预览暂不可用 | Preview unavailable |
| `liveShot.regionCount` | 已框选 {0} 个区域 | {0} region(s) selected |
| `liveShot.selectTitle` | 框选截屏区域 | Select Capture Regions |
| `liveShot.undo` | 撤销上一个 | Undo last |
| `liveShot.windowClosed` | 窗口已关闭 | Window closed |
| `liveShot.windowMinimized` | 窗口已最小化，暂显示最后一帧 | Window minimized; showing last frame |
| `login.accountSwitchedRestartConfirm` | 已切换账号。本地数据按账号隔离，需重启应用加载新账号的数据。是否立即重启？ | Account switched. Local data is isolated per account. Restart the app to load the new account's data. Restart now? |
| `login.loggedOutRestartConfirm` | 已退出登录。本地数据按账号隔离，需重启应用加载未登录（本地）数据。是否立即重启？ | Signed out. Local data is isolated per account. Restart the app to load the signed-out (local) data. Restart now? |
| `login.sessionExpiredRestartConfirm` | 登录已失效。本地数据按账号隔离，请重启应用后重新登录。是否立即重启？ | Your session has expired. Local data is isolated per account. Please restart the app and sign in again. Restart now? |
| `login.switchAccount` | 切换账号 | Switch Account |
| `market.imageLoadFailed` | 图片加载失败 | Failed to load image |
| `market.pluginHtmlLoadFailed` | HTML 插件包校验失败：缺少 plugin.json 中声明的 moduleHtml 文件 | HTML plugin package validation failed: the moduleHtml file declared in plugin.json is missing |
| `market.tabAgentTools` | Agent 工具 | Agent Tools |
| `market.tabModels` | 模型 | Models |
| `modelMarket.apply` | 使用该模型 | Use this model |
| `modelMarket.applyNeedsApiKey` | 已切换到「{0}」，但该厂商还未配置 API Key，请先到 AI 设置中配置 | Switched to "{0}", but this provider has no API Key yet — configure it in AI settings first. |
| `modelMarket.applySuccess` | 已切换到「{0}」 | Switched to "{0}" |
| `modelMarket.benchmarkLabel` | 跑分 | Benchmarks |
| `modelMarket.catalogLoadFailed` | 模型目录加载失败：{0} | Failed to load model catalog: {0} |
| `modelMarket.catalogLoaded` | 已加载 {0} 个模型 | Loaded {0} models |
| `modelMarket.contextLabel` | 上下文 | Context |
| `modelMarket.filterAllProviders` | 全部厂商 | All providers |
| `modelMarket.filterAllRegions` | 全部区域 | All regions |
| `modelMarket.loading` | 正在加载模型目录… | Loading model catalog… |
| `modelMarket.moreBenchmarks` | 等 {0} 项 | and {0} more |
| `modelMarket.perMillionTokens` | 每百万 token | per 1M tokens |
| `modelMarket.priceLabel` | 价格 | Price |
| `modelMarket.regionCn` | 国内 | China |
| `modelMarket.regionIntl` | 国际 | International |
| `modelMarket.sortBenchmark` | 跑分最高 | Highest benchmark |
| `modelMarket.sortDefault` | 默认排序 | Default order |
| `modelMarket.sortPriceInput` | 输入价最低 | Lowest input price |
| `modelMarket.sortPriceOutput` | 输出价最低 | Lowest output price |
| `modelMarket.sortThroughput` | 吞吐最高 | Highest throughput |
| `modelMarket.sortTtft` | 首 token 最快 | Fastest first token |
| `modelMarket.throughputLabel` | 吞吐 | Speed |
| `modelMarket.ttftLabel` | 首 token | TTFT |
| `modelMarket.updatedAt` | 数据更新于 {0} | Data updated {0} |
| `moduleInvoke.artifactMissing` | 模块已安装但入口产物缺失：{0} | Module installed but its entry file is missing: {0} |
| `moduleInvoke.badName` | 模块或方法名不合法：{0} | Invalid module or method name: {0} |
| `moduleInvoke.badScheme` | 不是模块调用词法：{0} | Not a module invocation: {0} |
| `moduleInvoke.badSyntax` | 模块调用词法格式错误（应为 {0}<id>::<method>） | Malformed module invocation (expected {0}<id>::<method>) |
| `moduleInvoke.empty` | 调用词法为空 | Invocation is empty |
| `moduleInvoke.failed` | 模块调用失败 | Module invocation failed |
| `moduleInvoke.moduleError` | 模块返回错误：{0}（错误码 {1}）{2} | Module returned an error: {0} (code {1}) {2} |
| `moduleInvoke.notInstalled` | 模块未安装：{0} | Module not installed: {0} |
| `moduleInvoke.ok` | 模块调用成功 | Module invocation succeeded |
| `moduleInvoke.spawnFailed` | 模块进程无法启动：{0}（{1}） | Module process failed to start: {0} ({1}) |
| `moduleUi.declarationRejected` | 模块 {0} 声明的界面未通过校验（已拒绝，详见日志）。 | The UI declared by module {0} failed validation (rejected; see the log). |
| `moduleUi.notInstalled` | 模块未安装或产物缺失：{0} | Module not installed or its files are missing: {0} |
| `moduleUi.notPicked` | 未选择模块——右键本卡选择已装模块。 | No module selected — right-click this card to pick an installed module. |
| `moduleUi.waitingDeclaration` | 等待模块声明界面… | Waiting for the module to declare its UI… |
| `nativePanel.addLiveShot` | 添加截屏区域 | Add capture region |
| `nativePanel.moduleUi` | 模块卡 | Module card |
| `nativePanel.openFullAiAssistant` | 打开满血 AI 助手 | Open Full-Powered AI Assistant |
| `notes.deleteNoteConfirm` | 确定删除笔记「{0}」？此操作不可撤销。 | Delete note "{0}"? This cannot be undone. |
| `notes.detailsTitle` | 笔记 · 详情 | Note · Details |
| `onboarding.step2.body` | 鼠标悬停侧栏可浮动展开加宽，右键侧栏打开菜单 | Hover the sidebar edge to expand it; right-click to open the menu |
| `onboarding.step2.title` | 侧栏这样用 | How the sidebar works |
| `onboarding.step3.body` | 右键侧栏添加模块：网页、便签、待办、数据看板，或从插件市场安装扩展 | Right-click to add panels: web pages, notes, to-dos, dashboards—or install extensions from the plugin market |
| `onboarding.step3.title` | 装点什么 | Add something |
| `onboarding.step4.body` | 设置里可切换深浅主题与 10 套配色，侧栏宽度随时可调 | Switch light/dark themes and 10 color schemes in settings; sidebar width is adjustable anytime |
| `onboarding.step4.title` | 调成你的样子 | Make it yours |
| `settings.diagnostics` | 诊断 | Diagnostics |
| `settings.diagnosticsBundleManifest` | 诊断包内容：版本、环境、日志、插件清单 | Bundle contents: version, environment, logs, plugin list |
| `settings.diagnosticsBundleSkipped` | 以下文件被占用或超长，未收入诊断包： | The following files were skipped (in use or too large): |
| `settings.diagnosticsExport` | 导出诊断包 | Export diagnostics |
| `settings.diagnosticsExportFailed` | 导出失败：{0} | Export failed: {0} |
| `settings.diagnosticsExported` | 已导出：{0} | Exported: {0} |
| `settings.diagnosticsHint` | 报障时一键导出日志、版本、环境与插件清单 | Export logs, version, environment and plugin list when reporting a problem |
| `settings.diagnosticsKeyboardLog` | 键盘事件日志 | Keyboard event log |
| `settings.diagnosticsKeyboardLogHint` | 记录按键的 VK 键名（不含输入内容），默认开启 | Records VK key names only, never what you type (on by default) |
| `settings.diagnosticsLogLevel` | 日志级别 | Log level |
| `settings.diagnosticsLogLevelApplied` | 日志级别已切为 {0}（SIDESK_LOG_LEVEL 环境变量优先时以其为准） | Log level set to {0} (the SIDESK_LOG_LEVEL environment variable takes precedence) |
| `settings.diagnosticsLogLevelHint` | 写入 app.log 的最低级别，排查问题时调低（默认 Info） | Minimum level written to app.log; lower it when troubleshooting (default Info) |
| `settings.diagnosticsOpenLog` | 打开日志目录 | Open log folder |
| `settings.moduleAuthConfirmSupersede` | 确认接管 | Confirm supersede |
| `settings.moduleAuthConsumes` | 消费能力 | Consumes |
| `settings.moduleAuthDenied` | 已拒绝（运行时恒拒） | Denied (denied at runtime) |
| `settings.moduleAuthGrant` | 授予 | Grant |
| `settings.moduleAuthGranted` | 已授权 | Authorized |
| `settings.moduleAuthHint` | 受信任模块的能力与授权状态。模块只能经能力 API 访问宿主，授权在每次调用时刻校验。 | Capabilities and authorization of trusted modules. Modules reach the host only through the capability API, and grants are checked on every call. |
| `settings.moduleAuthOpen` | 模块授权 | Module authorization |
| `settings.moduleAuthPrefix` | 授权：{0} | Authorization: {0} |
| `settings.moduleAuthProvides` | 提供能力 | Provides |
| `settings.moduleAuthRevokeSupersede` | 撤销接管 | Revoke supersede |
| `settings.moduleAuthSaved` | 授权决定已保存：{0} | Authorization saved: {0} |
| `settings.moduleAuthSupersedeConfirmed` | 接管已确认：{0}（原提供方 {1}） | Supersede confirmed: {0} (previous provider {1}) |
| `settings.moduleAuthSupersedeRevoked` | 接管已撤销：{0} | Supersede revoked: {0} |
| `settings.moduleAuthSupersedes` | 接管声明 | Supersede claims |
| `settings.moduleAuthUndecided` | 未决（运行时恒拒） | Undecided (denied at runtime) |
| `settings.moduleAuthorization` | 模块与授权 | Modules & authorization |
| `settings.moduleCapabilities` | 声明能力：{0} | Declared capabilities: {0} |
| `settings.moduleDirEmpty` | 暂无第三方模块 | No third-party modules |
| `settings.moduleImport` | 导入模块 | Import module |
| `settings.moduleImportFailed` | 模块导入失败：{0} | Module install failed: {0} |
| `settings.moduleImportOk` | 模块导入成功：{0} | Module installed: {0} |
| `settings.modulePickTitle` | 选择模块包 | Select module package |
| `settings.moduleSectionHint` | 从 zip 包安装第三方模块；安装前会列出它声明的能力。 | Install third-party modules from a zip package; the capabilities it declares are listed before install. |
| `settings.moduleSectionTitle` | 第三方模块 | Third-party modules |
| `settings.moduleUninstallConfirm` | 确认卸载模块「{0}」？ | Uninstall module "{0}"? |
| `settings.moduleUninstallHint` | 卸载后其授权记账一并抹除；重装不会继承旧授权。 | Uninstalling also clears its authorization record; reinstalling will not inherit the old grant. |
| `settings.moduleUninstalled` | 模块已卸载 | Module uninstalled |
| `settings.moduleZipFilter` | 模块包 (*.zip)\|*.zip | Module package (*.zip)\|*.zip |
| `settings.noNotes` | 暂无笔记 | No notes |
| `settings.noNotesAdd` | 暂无笔记。可在侧边栏添加「笔记」卡片创建。 | No notes. Add the "Notes" card in the sidebar to create one. |
| `settings.pluginSettings` | 插件设置 | Plugin Settings |
| `settings.pluginSettingsHint` | 打开该插件的 HTML 设置页 | Open this plugin's HTML settings page |
| `settings.s3AccessKeyId` | Access Key ID | Access Key ID |
| `settings.s3Bucket` | S3 存储桶 | Bucket |
| `settings.s3Endpoint` | S3 服务端点 | Endpoint |
| `settings.s3Prefix` | 存储根前缀（可选） | Root prefix (optional) |
| `settings.s3Region` | S3 区域 | Region |
| `settings.s3SecretKey` | Secret Access Key | Secret Access Key |
| `settings.s3SessionToken` | 会话令牌（可选） | Session token (optional) |
| `settings.voiceEngine` | 识别引擎 | Recognition engine |
| `settings.voiceEngineAuto` | 自动（推荐） | Auto (recommended) |
| `settings.voiceEngineSapi` | 系统语音 | System speech |
| `settings.voiceEngineWhisper` | 本地 Whisper | Local Whisper |
| `settings.voiceInjectMaxRetract` | 回改上限（退格数） | Max retract (backspaces) |
| `settings.voiceOutputHint` | 松手后粘贴：识别文字实时显示在浮动窗，松开热键才粘贴到焦点位置。边说边打字：文字边说边直接打进当前输入框（微信式），说话中途改口会自动回退重打；目标应用无法接收按键时（如以管理员权限运行）自动降级为松手后粘贴。 | Paste on release: recognized text shows live in the floating panel and is pasted to the focused field only when you release the hotkey. Type as you speak: text is typed straight into the focused input as you talk (WeChat style); if you change your mind mid-sentence it retracts and retypes. Falls back to paste-on-release if the target app rejects synthetic keystrokes (e.g. it runs elevated). |
| `settings.voiceOutputInject` | 边说边打字（微信式） | Type as you speak (WeChat style) |
| `settings.voiceOutputMode` | 出字位置 | Text output |
| `settings.voiceOutputPaste` | 松手后粘贴（默认） | Paste on release (default) |
| `settings.webdavPassword` | WebDAV 密码 | Password |
| `settings.webdavUrl` | WebDAV 服务器地址 | Server address |
| `settings.webdavUser` | WebDAV 用户名 | Username |
| `sticky.pasteImageFailed` | 图片插入失败，请重试 | Failed to insert image. Please try again. |
| `sticky.searchClear` | 清除搜索 | Clear search |
| `sticky.searchNoMatch` | 没有匹配的便签 | No matching notes |
| `sticky.searchPlaceholder` | 搜索便签… | Search notes… |
| `voice.polishText` | 整理文字 | Tidy up text |

## ja（167 条）

| 语义键 | 中文原文 | 英文 |
|---|---|---|
| `agent.install.body` | 将执行：{0} | Will run: {0} |
| `agent.install.claude` | 安装 Claude Code（npm -g） | Install Claude Code (npm -g) |
| `agent.install.done` | 安装完成，重发一次任务即可使用 | Installed — send the task again to use it |
| `agent.install.failed` | 安装失败（退出码 {0}）：{1} | Install failed (exit {0}): {1} |
| `agent.install.noNpm` | 未找到 npm：请先安装 Node.js（npm 随附），再重试 | npm not found: install Node.js first (npm ships with it), then retry |
| `agent.install.running` | 正在安装 {0}… | Installing {0}… |
| `agentMarket.catalogLoadFailed` | 工具目录加载失败：{0} | Tool catalog failed to load: {0} |
| `agentMarket.catalogLoaded` | 已加载 {0} 个工具 | Loaded {0} tools |
| `agentMarket.confirmInstallBody` | 将执行以下命令： {0} | The following command will be run: {0} |
| `agentMarket.confirmInstallTitle` | 确认安装 | Confirm install |
| `agentMarket.gatewayReady` | 已接入 | Connected |
| `agentMarket.homepage` | 官网 | Homepage |
| `agentMarket.installSuccess` | 安装成功：{0} | Installed: {0} |
| `agentMarket.installed` | 已安装 | Installed |
| `agentMarket.loading` | 正在加载工具目录… | Loading tool catalog… |
| `agentMarket.noNpm` | 未找到 npm，请先安装 Node.js | npm not found; please install Node.js first |
| `agentMarket.openHomepage` | 查看官网 | Visit homepage |
| `aiChat.agentConnecting` | 正在连接 {0}… | Connecting to {0}… |
| `aiChat.agentDisconnected` | Agent 会话已断开 | Agent session disconnected |
| `aiChat.agentEngineUnavailable` | 引擎 {0} 未安装或不支持会话 | Engine {0} is not installed or does not support sessions |
| `aiChat.agentFailed` | Agent 出错：{0} | Agent error: {0} |
| `aiChat.agentSuffix` | （Agent） |  (Agent) |
| `aiChat.agentToolCall` | 工具：{0} | Tool: {0} |
| `aiChat.agentUnavailable` | Agent 不可用：{0} | Agent unavailable: {0} |
| `common.copySuffix` | {0} 副本 | {0} (Copy) |
| `common.hideAllModuleFrames` | 全部隐藏卡片外框 | Hide all card frames |
| `common.liveScreenshot` | 实时截屏 | Live Screenshot |
| `common.todoItem` | 待办项 | To-do item |
| `liveShot.asIcon` | 作为图标 | As icon |
| `liveShot.captureFailed` | 无法截取该窗口，请重试 | Couldn't capture this window; please try again |
| `liveShot.confirmTitle` | 确认截屏区域 | Confirm Capture Regions |
| `liveShot.deleteRegion` | 删除区域 | Delete region |
| `liveShot.emptyHint` | 点击添加截屏区域 | Click to add a capture region |
| `liveShot.labelHint` | 描述标题 | Description |
| `liveShot.overlayHint` | 在窗口「{0}」上拖动鼠标框选，可框选多个区域 | Drag on window "{0}" to select regions; you can select several |
| `liveShot.previewUnavailable` | 预览暂不可用 | Preview unavailable |
| `liveShot.regionCount` | 已框选 {0} 个区域 | {0} region(s) selected |
| `liveShot.selectTitle` | 框选截屏区域 | Select Capture Regions |
| `liveShot.undo` | 撤销上一个 | Undo last |
| `liveShot.windowClosed` | 窗口已关闭 | Window closed |
| `liveShot.windowMinimized` | 窗口已最小化，暂显示最后一帧 | Window minimized; showing last frame |
| `login.accountSwitchedRestartConfirm` | 已切换账号。本地数据按账号隔离，需重启应用加载新账号的数据。是否立即重启？ | Account switched. Local data is isolated per account. Restart the app to load the new account's data. Restart now? |
| `login.loggedOutRestartConfirm` | 已退出登录。本地数据按账号隔离，需重启应用加载未登录（本地）数据。是否立即重启？ | Signed out. Local data is isolated per account. Restart the app to load the signed-out (local) data. Restart now? |
| `login.sessionExpiredRestartConfirm` | 登录已失效。本地数据按账号隔离，请重启应用后重新登录。是否立即重启？ | Your session has expired. Local data is isolated per account. Please restart the app and sign in again. Restart now? |
| `login.switchAccount` | 切换账号 | Switch Account |
| `market.imageLoadFailed` | 图片加载失败 | Failed to load image |
| `market.pluginHtmlLoadFailed` | HTML 插件包校验失败：缺少 plugin.json 中声明的 moduleHtml 文件 | HTML plugin package validation failed: the moduleHtml file declared in plugin.json is missing |
| `market.tabAgentTools` | Agent 工具 | Agent Tools |
| `market.tabModels` | 模型 | Models |
| `modelMarket.apply` | 使用该模型 | Use this model |
| `modelMarket.applyNeedsApiKey` | 已切换到「{0}」，但该厂商还未配置 API Key，请先到 AI 设置中配置 | Switched to "{0}", but this provider has no API Key yet — configure it in AI settings first. |
| `modelMarket.applySuccess` | 已切换到「{0}」 | Switched to "{0}" |
| `modelMarket.benchmarkLabel` | 跑分 | Benchmarks |
| `modelMarket.catalogLoadFailed` | 模型目录加载失败：{0} | Failed to load model catalog: {0} |
| `modelMarket.catalogLoaded` | 已加载 {0} 个模型 | Loaded {0} models |
| `modelMarket.contextLabel` | 上下文 | Context |
| `modelMarket.filterAllProviders` | 全部厂商 | All providers |
| `modelMarket.filterAllRegions` | 全部区域 | All regions |
| `modelMarket.loading` | 正在加载模型目录… | Loading model catalog… |
| `modelMarket.moreBenchmarks` | 等 {0} 项 | and {0} more |
| `modelMarket.perMillionTokens` | 每百万 token | per 1M tokens |
| `modelMarket.priceLabel` | 价格 | Price |
| `modelMarket.regionCn` | 国内 | China |
| `modelMarket.regionIntl` | 国际 | International |
| `modelMarket.sortBenchmark` | 跑分最高 | Highest benchmark |
| `modelMarket.sortDefault` | 默认排序 | Default order |
| `modelMarket.sortPriceInput` | 输入价最低 | Lowest input price |
| `modelMarket.sortPriceOutput` | 输出价最低 | Lowest output price |
| `modelMarket.sortThroughput` | 吞吐最高 | Highest throughput |
| `modelMarket.sortTtft` | 首 token 最快 | Fastest first token |
| `modelMarket.throughputLabel` | 吞吐 | Speed |
| `modelMarket.ttftLabel` | 首 token | TTFT |
| `modelMarket.updatedAt` | 数据更新于 {0} | Data updated {0} |
| `moduleInvoke.artifactMissing` | 模块已安装但入口产物缺失：{0} | Module installed but its entry file is missing: {0} |
| `moduleInvoke.badName` | 模块或方法名不合法：{0} | Invalid module or method name: {0} |
| `moduleInvoke.badScheme` | 不是模块调用词法：{0} | Not a module invocation: {0} |
| `moduleInvoke.badSyntax` | 模块调用词法格式错误（应为 {0}<id>::<method>） | Malformed module invocation (expected {0}<id>::<method>) |
| `moduleInvoke.empty` | 调用词法为空 | Invocation is empty |
| `moduleInvoke.failed` | 模块调用失败 | Module invocation failed |
| `moduleInvoke.moduleError` | 模块返回错误：{0}（错误码 {1}）{2} | Module returned an error: {0} (code {1}) {2} |
| `moduleInvoke.notInstalled` | 模块未安装：{0} | Module not installed: {0} |
| `moduleInvoke.ok` | 模块调用成功 | Module invocation succeeded |
| `moduleInvoke.spawnFailed` | 模块进程无法启动：{0}（{1}） | Module process failed to start: {0} ({1}) |
| `moduleUi.declarationRejected` | 模块 {0} 声明的界面未通过校验（已拒绝，详见日志）。 | The UI declared by module {0} failed validation (rejected; see the log). |
| `moduleUi.notInstalled` | 模块未安装或产物缺失：{0} | Module not installed or its files are missing: {0} |
| `moduleUi.notPicked` | 未选择模块——右键本卡选择已装模块。 | No module selected — right-click this card to pick an installed module. |
| `moduleUi.waitingDeclaration` | 等待模块声明界面… | Waiting for the module to declare its UI… |
| `nativePanel.addLiveShot` | 添加截屏区域 | Add capture region |
| `nativePanel.moduleUi` | 模块卡 | Module card |
| `nativePanel.openFullAiAssistant` | 打开满血 AI 助手 | Open Full-Powered AI Assistant |
| `notes.deleteNoteConfirm` | 确定删除笔记「{0}」？此操作不可撤销。 | Delete note "{0}"? This cannot be undone. |
| `notes.detailsTitle` | 笔记 · 详情 | Note · Details |
| `onboarding.step2.body` | 鼠标悬停侧栏可浮动展开加宽，右键侧栏打开菜单 | Hover the sidebar edge to expand it; right-click to open the menu |
| `onboarding.step2.title` | 侧栏这样用 | How the sidebar works |
| `onboarding.step3.body` | 右键侧栏添加模块：网页、便签、待办、数据看板，或从插件市场安装扩展 | Right-click to add panels: web pages, notes, to-dos, dashboards—or install extensions from the plugin market |
| `onboarding.step3.title` | 装点什么 | Add something |
| `onboarding.step4.body` | 设置里可切换深浅主题与 10 套配色，侧栏宽度随时可调 | Switch light/dark themes and 10 color schemes in settings; sidebar width is adjustable anytime |
| `onboarding.step4.title` | 调成你的样子 | Make it yours |
| `settings.diagnostics` | 诊断 | Diagnostics |
| `settings.diagnosticsBundleManifest` | 诊断包内容：版本、环境、日志、插件清单 | Bundle contents: version, environment, logs, plugin list |
| `settings.diagnosticsBundleSkipped` | 以下文件被占用或超长，未收入诊断包： | The following files were skipped (in use or too large): |
| `settings.diagnosticsExport` | 导出诊断包 | Export diagnostics |
| `settings.diagnosticsExportFailed` | 导出失败：{0} | Export failed: {0} |
| `settings.diagnosticsExported` | 已导出：{0} | Exported: {0} |
| `settings.diagnosticsHint` | 报障时一键导出日志、版本、环境与插件清单 | Export logs, version, environment and plugin list when reporting a problem |
| `settings.diagnosticsKeyboardLog` | 键盘事件日志 | Keyboard event log |
| `settings.diagnosticsKeyboardLogHint` | 记录按键的 VK 键名（不含输入内容），默认开启 | Records VK key names only, never what you type (on by default) |
| `settings.diagnosticsLogLevel` | 日志级别 | Log level |
| `settings.diagnosticsLogLevelApplied` | 日志级别已切为 {0}（SIDESK_LOG_LEVEL 环境变量优先时以其为准） | Log level set to {0} (the SIDESK_LOG_LEVEL environment variable takes precedence) |
| `settings.diagnosticsLogLevelHint` | 写入 app.log 的最低级别，排查问题时调低（默认 Info） | Minimum level written to app.log; lower it when troubleshooting (default Info) |
| `settings.diagnosticsOpenLog` | 打开日志目录 | Open log folder |
| `settings.moduleAuthConfirmSupersede` | 确认接管 | Confirm supersede |
| `settings.moduleAuthConsumes` | 消费能力 | Consumes |
| `settings.moduleAuthDenied` | 已拒绝（运行时恒拒） | Denied (denied at runtime) |
| `settings.moduleAuthGrant` | 授予 | Grant |
| `settings.moduleAuthGranted` | 已授权 | Authorized |
| `settings.moduleAuthHint` | 受信任模块的能力与授权状态。模块只能经能力 API 访问宿主，授权在每次调用时刻校验。 | Capabilities and authorization of trusted modules. Modules reach the host only through the capability API, and grants are checked on every call. |
| `settings.moduleAuthOpen` | 模块授权 | Module authorization |
| `settings.moduleAuthPrefix` | 授权：{0} | Authorization: {0} |
| `settings.moduleAuthProvides` | 提供能力 | Provides |
| `settings.moduleAuthRevokeSupersede` | 撤销接管 | Revoke supersede |
| `settings.moduleAuthSaved` | 授权决定已保存：{0} | Authorization saved: {0} |
| `settings.moduleAuthSupersedeConfirmed` | 接管已确认：{0}（原提供方 {1}） | Supersede confirmed: {0} (previous provider {1}) |
| `settings.moduleAuthSupersedeRevoked` | 接管已撤销：{0} | Supersede revoked: {0} |
| `settings.moduleAuthSupersedes` | 接管声明 | Supersede claims |
| `settings.moduleAuthUndecided` | 未决（运行时恒拒） | Undecided (denied at runtime) |
| `settings.moduleAuthorization` | 模块与授权 | Modules & authorization |
| `settings.moduleCapabilities` | 声明能力：{0} | Declared capabilities: {0} |
| `settings.moduleDirEmpty` | 暂无第三方模块 | No third-party modules |
| `settings.moduleImport` | 导入模块 | Import module |
| `settings.moduleImportFailed` | 模块导入失败：{0} | Module install failed: {0} |
| `settings.moduleImportOk` | 模块导入成功：{0} | Module installed: {0} |
| `settings.modulePickTitle` | 选择模块包 | Select module package |
| `settings.moduleSectionHint` | 从 zip 包安装第三方模块；安装前会列出它声明的能力。 | Install third-party modules from a zip package; the capabilities it declares are listed before install. |
| `settings.moduleSectionTitle` | 第三方模块 | Third-party modules |
| `settings.moduleUninstallConfirm` | 确认卸载模块「{0}」？ | Uninstall module "{0}"? |
| `settings.moduleUninstallHint` | 卸载后其授权记账一并抹除；重装不会继承旧授权。 | Uninstalling also clears its authorization record; reinstalling will not inherit the old grant. |
| `settings.moduleUninstalled` | 模块已卸载 | Module uninstalled |
| `settings.moduleZipFilter` | 模块包 (*.zip)\|*.zip | Module package (*.zip)\|*.zip |
| `settings.noNotes` | 暂无笔记 | No notes |
| `settings.noNotesAdd` | 暂无笔记。可在侧边栏添加「笔记」卡片创建。 | No notes. Add the "Notes" card in the sidebar to create one. |
| `settings.pluginSettings` | 插件设置 | Plugin Settings |
| `settings.pluginSettingsHint` | 打开该插件的 HTML 设置页 | Open this plugin's HTML settings page |
| `settings.s3AccessKeyId` | Access Key ID | Access Key ID |
| `settings.s3Bucket` | S3 存储桶 | Bucket |
| `settings.s3Endpoint` | S3 服务端点 | Endpoint |
| `settings.s3Prefix` | 存储根前缀（可选） | Root prefix (optional) |
| `settings.s3Region` | S3 区域 | Region |
| `settings.s3SecretKey` | Secret Access Key | Secret Access Key |
| `settings.s3SessionToken` | 会话令牌（可选） | Session token (optional) |
| `settings.voiceEngine` | 识别引擎 | Recognition engine |
| `settings.voiceEngineAuto` | 自动（推荐） | Auto (recommended) |
| `settings.voiceEngineSapi` | 系统语音 | System speech |
| `settings.voiceEngineWhisper` | 本地 Whisper | Local Whisper |
| `settings.voiceInjectMaxRetract` | 回改上限（退格数） | Max retract (backspaces) |
| `settings.voiceOutputHint` | 松手后粘贴：识别文字实时显示在浮动窗，松开热键才粘贴到焦点位置。边说边打字：文字边说边直接打进当前输入框（微信式），说话中途改口会自动回退重打；目标应用无法接收按键时（如以管理员权限运行）自动降级为松手后粘贴。 | Paste on release: recognized text shows live in the floating panel and is pasted to the focused field only when you release the hotkey. Type as you speak: text is typed straight into the focused input as you talk (WeChat style); if you change your mind mid-sentence it retracts and retypes. Falls back to paste-on-release if the target app rejects synthetic keystrokes (e.g. it runs elevated). |
| `settings.voiceOutputInject` | 边说边打字（微信式） | Type as you speak (WeChat style) |
| `settings.voiceOutputMode` | 出字位置 | Text output |
| `settings.voiceOutputPaste` | 松手后粘贴（默认） | Paste on release (default) |
| `settings.webdavPassword` | WebDAV 密码 | Password |
| `settings.webdavUrl` | WebDAV 服务器地址 | Server address |
| `settings.webdavUser` | WebDAV 用户名 | Username |
| `sticky.pasteImageFailed` | 图片插入失败，请重试 | Failed to insert image. Please try again. |
| `sticky.searchClear` | 清除搜索 | Clear search |
| `sticky.searchNoMatch` | 没有匹配的便签 | No matching notes |
| `sticky.searchPlaceholder` | 搜索便签… | Search notes… |
| `voice.polishText` | 整理文字 | Tidy up text |

## ko（167 条）

| 语义键 | 中文原文 | 英文 |
|---|---|---|
| `agent.install.body` | 将执行：{0} | Will run: {0} |
| `agent.install.claude` | 安装 Claude Code（npm -g） | Install Claude Code (npm -g) |
| `agent.install.done` | 安装完成，重发一次任务即可使用 | Installed — send the task again to use it |
| `agent.install.failed` | 安装失败（退出码 {0}）：{1} | Install failed (exit {0}): {1} |
| `agent.install.noNpm` | 未找到 npm：请先安装 Node.js（npm 随附），再重试 | npm not found: install Node.js first (npm ships with it), then retry |
| `agent.install.running` | 正在安装 {0}… | Installing {0}… |
| `agentMarket.catalogLoadFailed` | 工具目录加载失败：{0} | Tool catalog failed to load: {0} |
| `agentMarket.catalogLoaded` | 已加载 {0} 个工具 | Loaded {0} tools |
| `agentMarket.confirmInstallBody` | 将执行以下命令： {0} | The following command will be run: {0} |
| `agentMarket.confirmInstallTitle` | 确认安装 | Confirm install |
| `agentMarket.gatewayReady` | 已接入 | Connected |
| `agentMarket.homepage` | 官网 | Homepage |
| `agentMarket.installSuccess` | 安装成功：{0} | Installed: {0} |
| `agentMarket.installed` | 已安装 | Installed |
| `agentMarket.loading` | 正在加载工具目录… | Loading tool catalog… |
| `agentMarket.noNpm` | 未找到 npm，请先安装 Node.js | npm not found; please install Node.js first |
| `agentMarket.openHomepage` | 查看官网 | Visit homepage |
| `aiChat.agentConnecting` | 正在连接 {0}… | Connecting to {0}… |
| `aiChat.agentDisconnected` | Agent 会话已断开 | Agent session disconnected |
| `aiChat.agentEngineUnavailable` | 引擎 {0} 未安装或不支持会话 | Engine {0} is not installed or does not support sessions |
| `aiChat.agentFailed` | Agent 出错：{0} | Agent error: {0} |
| `aiChat.agentSuffix` | （Agent） |  (Agent) |
| `aiChat.agentToolCall` | 工具：{0} | Tool: {0} |
| `aiChat.agentUnavailable` | Agent 不可用：{0} | Agent unavailable: {0} |
| `common.copySuffix` | {0} 副本 | {0} (Copy) |
| `common.hideAllModuleFrames` | 全部隐藏卡片外框 | Hide all card frames |
| `common.liveScreenshot` | 实时截屏 | Live Screenshot |
| `common.todoItem` | 待办项 | To-do item |
| `liveShot.asIcon` | 作为图标 | As icon |
| `liveShot.captureFailed` | 无法截取该窗口，请重试 | Couldn't capture this window; please try again |
| `liveShot.confirmTitle` | 确认截屏区域 | Confirm Capture Regions |
| `liveShot.deleteRegion` | 删除区域 | Delete region |
| `liveShot.emptyHint` | 点击添加截屏区域 | Click to add a capture region |
| `liveShot.labelHint` | 描述标题 | Description |
| `liveShot.overlayHint` | 在窗口「{0}」上拖动鼠标框选，可框选多个区域 | Drag on window "{0}" to select regions; you can select several |
| `liveShot.previewUnavailable` | 预览暂不可用 | Preview unavailable |
| `liveShot.regionCount` | 已框选 {0} 个区域 | {0} region(s) selected |
| `liveShot.selectTitle` | 框选截屏区域 | Select Capture Regions |
| `liveShot.undo` | 撤销上一个 | Undo last |
| `liveShot.windowClosed` | 窗口已关闭 | Window closed |
| `liveShot.windowMinimized` | 窗口已最小化，暂显示最后一帧 | Window minimized; showing last frame |
| `login.accountSwitchedRestartConfirm` | 已切换账号。本地数据按账号隔离，需重启应用加载新账号的数据。是否立即重启？ | Account switched. Local data is isolated per account. Restart the app to load the new account's data. Restart now? |
| `login.loggedOutRestartConfirm` | 已退出登录。本地数据按账号隔离，需重启应用加载未登录（本地）数据。是否立即重启？ | Signed out. Local data is isolated per account. Restart the app to load the signed-out (local) data. Restart now? |
| `login.sessionExpiredRestartConfirm` | 登录已失效。本地数据按账号隔离，请重启应用后重新登录。是否立即重启？ | Your session has expired. Local data is isolated per account. Please restart the app and sign in again. Restart now? |
| `login.switchAccount` | 切换账号 | Switch Account |
| `market.imageLoadFailed` | 图片加载失败 | Failed to load image |
| `market.pluginHtmlLoadFailed` | HTML 插件包校验失败：缺少 plugin.json 中声明的 moduleHtml 文件 | HTML plugin package validation failed: the moduleHtml file declared in plugin.json is missing |
| `market.tabAgentTools` | Agent 工具 | Agent Tools |
| `market.tabModels` | 模型 | Models |
| `modelMarket.apply` | 使用该模型 | Use this model |
| `modelMarket.applyNeedsApiKey` | 已切换到「{0}」，但该厂商还未配置 API Key，请先到 AI 设置中配置 | Switched to "{0}", but this provider has no API Key yet — configure it in AI settings first. |
| `modelMarket.applySuccess` | 已切换到「{0}」 | Switched to "{0}" |
| `modelMarket.benchmarkLabel` | 跑分 | Benchmarks |
| `modelMarket.catalogLoadFailed` | 模型目录加载失败：{0} | Failed to load model catalog: {0} |
| `modelMarket.catalogLoaded` | 已加载 {0} 个模型 | Loaded {0} models |
| `modelMarket.contextLabel` | 上下文 | Context |
| `modelMarket.filterAllProviders` | 全部厂商 | All providers |
| `modelMarket.filterAllRegions` | 全部区域 | All regions |
| `modelMarket.loading` | 正在加载模型目录… | Loading model catalog… |
| `modelMarket.moreBenchmarks` | 等 {0} 项 | and {0} more |
| `modelMarket.perMillionTokens` | 每百万 token | per 1M tokens |
| `modelMarket.priceLabel` | 价格 | Price |
| `modelMarket.regionCn` | 国内 | China |
| `modelMarket.regionIntl` | 国际 | International |
| `modelMarket.sortBenchmark` | 跑分最高 | Highest benchmark |
| `modelMarket.sortDefault` | 默认排序 | Default order |
| `modelMarket.sortPriceInput` | 输入价最低 | Lowest input price |
| `modelMarket.sortPriceOutput` | 输出价最低 | Lowest output price |
| `modelMarket.sortThroughput` | 吞吐最高 | Highest throughput |
| `modelMarket.sortTtft` | 首 token 最快 | Fastest first token |
| `modelMarket.throughputLabel` | 吞吐 | Speed |
| `modelMarket.ttftLabel` | 首 token | TTFT |
| `modelMarket.updatedAt` | 数据更新于 {0} | Data updated {0} |
| `moduleInvoke.artifactMissing` | 模块已安装但入口产物缺失：{0} | Module installed but its entry file is missing: {0} |
| `moduleInvoke.badName` | 模块或方法名不合法：{0} | Invalid module or method name: {0} |
| `moduleInvoke.badScheme` | 不是模块调用词法：{0} | Not a module invocation: {0} |
| `moduleInvoke.badSyntax` | 模块调用词法格式错误（应为 {0}<id>::<method>） | Malformed module invocation (expected {0}<id>::<method>) |
| `moduleInvoke.empty` | 调用词法为空 | Invocation is empty |
| `moduleInvoke.failed` | 模块调用失败 | Module invocation failed |
| `moduleInvoke.moduleError` | 模块返回错误：{0}（错误码 {1}）{2} | Module returned an error: {0} (code {1}) {2} |
| `moduleInvoke.notInstalled` | 模块未安装：{0} | Module not installed: {0} |
| `moduleInvoke.ok` | 模块调用成功 | Module invocation succeeded |
| `moduleInvoke.spawnFailed` | 模块进程无法启动：{0}（{1}） | Module process failed to start: {0} ({1}) |
| `moduleUi.declarationRejected` | 模块 {0} 声明的界面未通过校验（已拒绝，详见日志）。 | The UI declared by module {0} failed validation (rejected; see the log). |
| `moduleUi.notInstalled` | 模块未安装或产物缺失：{0} | Module not installed or its files are missing: {0} |
| `moduleUi.notPicked` | 未选择模块——右键本卡选择已装模块。 | No module selected — right-click this card to pick an installed module. |
| `moduleUi.waitingDeclaration` | 等待模块声明界面… | Waiting for the module to declare its UI… |
| `nativePanel.addLiveShot` | 添加截屏区域 | Add capture region |
| `nativePanel.moduleUi` | 模块卡 | Module card |
| `nativePanel.openFullAiAssistant` | 打开满血 AI 助手 | Open Full-Powered AI Assistant |
| `notes.deleteNoteConfirm` | 确定删除笔记「{0}」？此操作不可撤销。 | Delete note "{0}"? This cannot be undone. |
| `notes.detailsTitle` | 笔记 · 详情 | Note · Details |
| `onboarding.step2.body` | 鼠标悬停侧栏可浮动展开加宽，右键侧栏打开菜单 | Hover the sidebar edge to expand it; right-click to open the menu |
| `onboarding.step2.title` | 侧栏这样用 | How the sidebar works |
| `onboarding.step3.body` | 右键侧栏添加模块：网页、便签、待办、数据看板，或从插件市场安装扩展 | Right-click to add panels: web pages, notes, to-dos, dashboards—or install extensions from the plugin market |
| `onboarding.step3.title` | 装点什么 | Add something |
| `onboarding.step4.body` | 设置里可切换深浅主题与 10 套配色，侧栏宽度随时可调 | Switch light/dark themes and 10 color schemes in settings; sidebar width is adjustable anytime |
| `onboarding.step4.title` | 调成你的样子 | Make it yours |
| `settings.diagnostics` | 诊断 | Diagnostics |
| `settings.diagnosticsBundleManifest` | 诊断包内容：版本、环境、日志、插件清单 | Bundle contents: version, environment, logs, plugin list |
| `settings.diagnosticsBundleSkipped` | 以下文件被占用或超长，未收入诊断包： | The following files were skipped (in use or too large): |
| `settings.diagnosticsExport` | 导出诊断包 | Export diagnostics |
| `settings.diagnosticsExportFailed` | 导出失败：{0} | Export failed: {0} |
| `settings.diagnosticsExported` | 已导出：{0} | Exported: {0} |
| `settings.diagnosticsHint` | 报障时一键导出日志、版本、环境与插件清单 | Export logs, version, environment and plugin list when reporting a problem |
| `settings.diagnosticsKeyboardLog` | 键盘事件日志 | Keyboard event log |
| `settings.diagnosticsKeyboardLogHint` | 记录按键的 VK 键名（不含输入内容），默认开启 | Records VK key names only, never what you type (on by default) |
| `settings.diagnosticsLogLevel` | 日志级别 | Log level |
| `settings.diagnosticsLogLevelApplied` | 日志级别已切为 {0}（SIDESK_LOG_LEVEL 环境变量优先时以其为准） | Log level set to {0} (the SIDESK_LOG_LEVEL environment variable takes precedence) |
| `settings.diagnosticsLogLevelHint` | 写入 app.log 的最低级别，排查问题时调低（默认 Info） | Minimum level written to app.log; lower it when troubleshooting (default Info) |
| `settings.diagnosticsOpenLog` | 打开日志目录 | Open log folder |
| `settings.moduleAuthConfirmSupersede` | 确认接管 | Confirm supersede |
| `settings.moduleAuthConsumes` | 消费能力 | Consumes |
| `settings.moduleAuthDenied` | 已拒绝（运行时恒拒） | Denied (denied at runtime) |
| `settings.moduleAuthGrant` | 授予 | Grant |
| `settings.moduleAuthGranted` | 已授权 | Authorized |
| `settings.moduleAuthHint` | 受信任模块的能力与授权状态。模块只能经能力 API 访问宿主，授权在每次调用时刻校验。 | Capabilities and authorization of trusted modules. Modules reach the host only through the capability API, and grants are checked on every call. |
| `settings.moduleAuthOpen` | 模块授权 | Module authorization |
| `settings.moduleAuthPrefix` | 授权：{0} | Authorization: {0} |
| `settings.moduleAuthProvides` | 提供能力 | Provides |
| `settings.moduleAuthRevokeSupersede` | 撤销接管 | Revoke supersede |
| `settings.moduleAuthSaved` | 授权决定已保存：{0} | Authorization saved: {0} |
| `settings.moduleAuthSupersedeConfirmed` | 接管已确认：{0}（原提供方 {1}） | Supersede confirmed: {0} (previous provider {1}) |
| `settings.moduleAuthSupersedeRevoked` | 接管已撤销：{0} | Supersede revoked: {0} |
| `settings.moduleAuthSupersedes` | 接管声明 | Supersede claims |
| `settings.moduleAuthUndecided` | 未决（运行时恒拒） | Undecided (denied at runtime) |
| `settings.moduleAuthorization` | 模块与授权 | Modules & authorization |
| `settings.moduleCapabilities` | 声明能力：{0} | Declared capabilities: {0} |
| `settings.moduleDirEmpty` | 暂无第三方模块 | No third-party modules |
| `settings.moduleImport` | 导入模块 | Import module |
| `settings.moduleImportFailed` | 模块导入失败：{0} | Module install failed: {0} |
| `settings.moduleImportOk` | 模块导入成功：{0} | Module installed: {0} |
| `settings.modulePickTitle` | 选择模块包 | Select module package |
| `settings.moduleSectionHint` | 从 zip 包安装第三方模块；安装前会列出它声明的能力。 | Install third-party modules from a zip package; the capabilities it declares are listed before install. |
| `settings.moduleSectionTitle` | 第三方模块 | Third-party modules |
| `settings.moduleUninstallConfirm` | 确认卸载模块「{0}」？ | Uninstall module "{0}"? |
| `settings.moduleUninstallHint` | 卸载后其授权记账一并抹除；重装不会继承旧授权。 | Uninstalling also clears its authorization record; reinstalling will not inherit the old grant. |
| `settings.moduleUninstalled` | 模块已卸载 | Module uninstalled |
| `settings.moduleZipFilter` | 模块包 (*.zip)\|*.zip | Module package (*.zip)\|*.zip |
| `settings.noNotes` | 暂无笔记 | No notes |
| `settings.noNotesAdd` | 暂无笔记。可在侧边栏添加「笔记」卡片创建。 | No notes. Add the "Notes" card in the sidebar to create one. |
| `settings.pluginSettings` | 插件设置 | Plugin Settings |
| `settings.pluginSettingsHint` | 打开该插件的 HTML 设置页 | Open this plugin's HTML settings page |
| `settings.s3AccessKeyId` | Access Key ID | Access Key ID |
| `settings.s3Bucket` | S3 存储桶 | Bucket |
| `settings.s3Endpoint` | S3 服务端点 | Endpoint |
| `settings.s3Prefix` | 存储根前缀（可选） | Root prefix (optional) |
| `settings.s3Region` | S3 区域 | Region |
| `settings.s3SecretKey` | Secret Access Key | Secret Access Key |
| `settings.s3SessionToken` | 会话令牌（可选） | Session token (optional) |
| `settings.voiceEngine` | 识别引擎 | Recognition engine |
| `settings.voiceEngineAuto` | 自动（推荐） | Auto (recommended) |
| `settings.voiceEngineSapi` | 系统语音 | System speech |
| `settings.voiceEngineWhisper` | 本地 Whisper | Local Whisper |
| `settings.voiceInjectMaxRetract` | 回改上限（退格数） | Max retract (backspaces) |
| `settings.voiceOutputHint` | 松手后粘贴：识别文字实时显示在浮动窗，松开热键才粘贴到焦点位置。边说边打字：文字边说边直接打进当前输入框（微信式），说话中途改口会自动回退重打；目标应用无法接收按键时（如以管理员权限运行）自动降级为松手后粘贴。 | Paste on release: recognized text shows live in the floating panel and is pasted to the focused field only when you release the hotkey. Type as you speak: text is typed straight into the focused input as you talk (WeChat style); if you change your mind mid-sentence it retracts and retypes. Falls back to paste-on-release if the target app rejects synthetic keystrokes (e.g. it runs elevated). |
| `settings.voiceOutputInject` | 边说边打字（微信式） | Type as you speak (WeChat style) |
| `settings.voiceOutputMode` | 出字位置 | Text output |
| `settings.voiceOutputPaste` | 松手后粘贴（默认） | Paste on release (default) |
| `settings.webdavPassword` | WebDAV 密码 | Password |
| `settings.webdavUrl` | WebDAV 服务器地址 | Server address |
| `settings.webdavUser` | WebDAV 用户名 | Username |
| `sticky.pasteImageFailed` | 图片插入失败，请重试 | Failed to insert image. Please try again. |
| `sticky.searchClear` | 清除搜索 | Clear search |
| `sticky.searchNoMatch` | 没有匹配的便签 | No matching notes |
| `sticky.searchPlaceholder` | 搜索便签… | Search notes… |
| `voice.polishText` | 整理文字 | Tidy up text |

## pl（167 条）

| 语义键 | 中文原文 | 英文 |
|---|---|---|
| `agent.install.body` | 将执行：{0} | Will run: {0} |
| `agent.install.claude` | 安装 Claude Code（npm -g） | Install Claude Code (npm -g) |
| `agent.install.done` | 安装完成，重发一次任务即可使用 | Installed — send the task again to use it |
| `agent.install.failed` | 安装失败（退出码 {0}）：{1} | Install failed (exit {0}): {1} |
| `agent.install.noNpm` | 未找到 npm：请先安装 Node.js（npm 随附），再重试 | npm not found: install Node.js first (npm ships with it), then retry |
| `agent.install.running` | 正在安装 {0}… | Installing {0}… |
| `agentMarket.catalogLoadFailed` | 工具目录加载失败：{0} | Tool catalog failed to load: {0} |
| `agentMarket.catalogLoaded` | 已加载 {0} 个工具 | Loaded {0} tools |
| `agentMarket.confirmInstallBody` | 将执行以下命令： {0} | The following command will be run: {0} |
| `agentMarket.confirmInstallTitle` | 确认安装 | Confirm install |
| `agentMarket.gatewayReady` | 已接入 | Connected |
| `agentMarket.homepage` | 官网 | Homepage |
| `agentMarket.installSuccess` | 安装成功：{0} | Installed: {0} |
| `agentMarket.installed` | 已安装 | Installed |
| `agentMarket.loading` | 正在加载工具目录… | Loading tool catalog… |
| `agentMarket.noNpm` | 未找到 npm，请先安装 Node.js | npm not found; please install Node.js first |
| `agentMarket.openHomepage` | 查看官网 | Visit homepage |
| `aiChat.agentConnecting` | 正在连接 {0}… | Connecting to {0}… |
| `aiChat.agentDisconnected` | Agent 会话已断开 | Agent session disconnected |
| `aiChat.agentEngineUnavailable` | 引擎 {0} 未安装或不支持会话 | Engine {0} is not installed or does not support sessions |
| `aiChat.agentFailed` | Agent 出错：{0} | Agent error: {0} |
| `aiChat.agentSuffix` | （Agent） |  (Agent) |
| `aiChat.agentToolCall` | 工具：{0} | Tool: {0} |
| `aiChat.agentUnavailable` | Agent 不可用：{0} | Agent unavailable: {0} |
| `common.copySuffix` | {0} 副本 | {0} (Copy) |
| `common.hideAllModuleFrames` | 全部隐藏卡片外框 | Hide all card frames |
| `common.liveScreenshot` | 实时截屏 | Live Screenshot |
| `common.todoItem` | 待办项 | To-do item |
| `liveShot.asIcon` | 作为图标 | As icon |
| `liveShot.captureFailed` | 无法截取该窗口，请重试 | Couldn't capture this window; please try again |
| `liveShot.confirmTitle` | 确认截屏区域 | Confirm Capture Regions |
| `liveShot.deleteRegion` | 删除区域 | Delete region |
| `liveShot.emptyHint` | 点击添加截屏区域 | Click to add a capture region |
| `liveShot.labelHint` | 描述标题 | Description |
| `liveShot.overlayHint` | 在窗口「{0}」上拖动鼠标框选，可框选多个区域 | Drag on window "{0}" to select regions; you can select several |
| `liveShot.previewUnavailable` | 预览暂不可用 | Preview unavailable |
| `liveShot.regionCount` | 已框选 {0} 个区域 | {0} region(s) selected |
| `liveShot.selectTitle` | 框选截屏区域 | Select Capture Regions |
| `liveShot.undo` | 撤销上一个 | Undo last |
| `liveShot.windowClosed` | 窗口已关闭 | Window closed |
| `liveShot.windowMinimized` | 窗口已最小化，暂显示最后一帧 | Window minimized; showing last frame |
| `login.accountSwitchedRestartConfirm` | 已切换账号。本地数据按账号隔离，需重启应用加载新账号的数据。是否立即重启？ | Account switched. Local data is isolated per account. Restart the app to load the new account's data. Restart now? |
| `login.loggedOutRestartConfirm` | 已退出登录。本地数据按账号隔离，需重启应用加载未登录（本地）数据。是否立即重启？ | Signed out. Local data is isolated per account. Restart the app to load the signed-out (local) data. Restart now? |
| `login.sessionExpiredRestartConfirm` | 登录已失效。本地数据按账号隔离，请重启应用后重新登录。是否立即重启？ | Your session has expired. Local data is isolated per account. Please restart the app and sign in again. Restart now? |
| `login.switchAccount` | 切换账号 | Switch Account |
| `market.imageLoadFailed` | 图片加载失败 | Failed to load image |
| `market.pluginHtmlLoadFailed` | HTML 插件包校验失败：缺少 plugin.json 中声明的 moduleHtml 文件 | HTML plugin package validation failed: the moduleHtml file declared in plugin.json is missing |
| `market.tabAgentTools` | Agent 工具 | Agent Tools |
| `market.tabModels` | 模型 | Models |
| `modelMarket.apply` | 使用该模型 | Use this model |
| `modelMarket.applyNeedsApiKey` | 已切换到「{0}」，但该厂商还未配置 API Key，请先到 AI 设置中配置 | Switched to "{0}", but this provider has no API Key yet — configure it in AI settings first. |
| `modelMarket.applySuccess` | 已切换到「{0}」 | Switched to "{0}" |
| `modelMarket.benchmarkLabel` | 跑分 | Benchmarks |
| `modelMarket.catalogLoadFailed` | 模型目录加载失败：{0} | Failed to load model catalog: {0} |
| `modelMarket.catalogLoaded` | 已加载 {0} 个模型 | Loaded {0} models |
| `modelMarket.contextLabel` | 上下文 | Context |
| `modelMarket.filterAllProviders` | 全部厂商 | All providers |
| `modelMarket.filterAllRegions` | 全部区域 | All regions |
| `modelMarket.loading` | 正在加载模型目录… | Loading model catalog… |
| `modelMarket.moreBenchmarks` | 等 {0} 项 | and {0} more |
| `modelMarket.perMillionTokens` | 每百万 token | per 1M tokens |
| `modelMarket.priceLabel` | 价格 | Price |
| `modelMarket.regionCn` | 国内 | China |
| `modelMarket.regionIntl` | 国际 | International |
| `modelMarket.sortBenchmark` | 跑分最高 | Highest benchmark |
| `modelMarket.sortDefault` | 默认排序 | Default order |
| `modelMarket.sortPriceInput` | 输入价最低 | Lowest input price |
| `modelMarket.sortPriceOutput` | 输出价最低 | Lowest output price |
| `modelMarket.sortThroughput` | 吞吐最高 | Highest throughput |
| `modelMarket.sortTtft` | 首 token 最快 | Fastest first token |
| `modelMarket.throughputLabel` | 吞吐 | Speed |
| `modelMarket.ttftLabel` | 首 token | TTFT |
| `modelMarket.updatedAt` | 数据更新于 {0} | Data updated {0} |
| `moduleInvoke.artifactMissing` | 模块已安装但入口产物缺失：{0} | Module installed but its entry file is missing: {0} |
| `moduleInvoke.badName` | 模块或方法名不合法：{0} | Invalid module or method name: {0} |
| `moduleInvoke.badScheme` | 不是模块调用词法：{0} | Not a module invocation: {0} |
| `moduleInvoke.badSyntax` | 模块调用词法格式错误（应为 {0}<id>::<method>） | Malformed module invocation (expected {0}<id>::<method>) |
| `moduleInvoke.empty` | 调用词法为空 | Invocation is empty |
| `moduleInvoke.failed` | 模块调用失败 | Module invocation failed |
| `moduleInvoke.moduleError` | 模块返回错误：{0}（错误码 {1}）{2} | Module returned an error: {0} (code {1}) {2} |
| `moduleInvoke.notInstalled` | 模块未安装：{0} | Module not installed: {0} |
| `moduleInvoke.ok` | 模块调用成功 | Module invocation succeeded |
| `moduleInvoke.spawnFailed` | 模块进程无法启动：{0}（{1}） | Module process failed to start: {0} ({1}) |
| `moduleUi.declarationRejected` | 模块 {0} 声明的界面未通过校验（已拒绝，详见日志）。 | The UI declared by module {0} failed validation (rejected; see the log). |
| `moduleUi.notInstalled` | 模块未安装或产物缺失：{0} | Module not installed or its files are missing: {0} |
| `moduleUi.notPicked` | 未选择模块——右键本卡选择已装模块。 | No module selected — right-click this card to pick an installed module. |
| `moduleUi.waitingDeclaration` | 等待模块声明界面… | Waiting for the module to declare its UI… |
| `nativePanel.addLiveShot` | 添加截屏区域 | Add capture region |
| `nativePanel.moduleUi` | 模块卡 | Module card |
| `nativePanel.openFullAiAssistant` | 打开满血 AI 助手 | Open Full-Powered AI Assistant |
| `notes.deleteNoteConfirm` | 确定删除笔记「{0}」？此操作不可撤销。 | Delete note "{0}"? This cannot be undone. |
| `notes.detailsTitle` | 笔记 · 详情 | Note · Details |
| `onboarding.step2.body` | 鼠标悬停侧栏可浮动展开加宽，右键侧栏打开菜单 | Hover the sidebar edge to expand it; right-click to open the menu |
| `onboarding.step2.title` | 侧栏这样用 | How the sidebar works |
| `onboarding.step3.body` | 右键侧栏添加模块：网页、便签、待办、数据看板，或从插件市场安装扩展 | Right-click to add panels: web pages, notes, to-dos, dashboards—or install extensions from the plugin market |
| `onboarding.step3.title` | 装点什么 | Add something |
| `onboarding.step4.body` | 设置里可切换深浅主题与 10 套配色，侧栏宽度随时可调 | Switch light/dark themes and 10 color schemes in settings; sidebar width is adjustable anytime |
| `onboarding.step4.title` | 调成你的样子 | Make it yours |
| `settings.diagnostics` | 诊断 | Diagnostics |
| `settings.diagnosticsBundleManifest` | 诊断包内容：版本、环境、日志、插件清单 | Bundle contents: version, environment, logs, plugin list |
| `settings.diagnosticsBundleSkipped` | 以下文件被占用或超长，未收入诊断包： | The following files were skipped (in use or too large): |
| `settings.diagnosticsExport` | 导出诊断包 | Export diagnostics |
| `settings.diagnosticsExportFailed` | 导出失败：{0} | Export failed: {0} |
| `settings.diagnosticsExported` | 已导出：{0} | Exported: {0} |
| `settings.diagnosticsHint` | 报障时一键导出日志、版本、环境与插件清单 | Export logs, version, environment and plugin list when reporting a problem |
| `settings.diagnosticsKeyboardLog` | 键盘事件日志 | Keyboard event log |
| `settings.diagnosticsKeyboardLogHint` | 记录按键的 VK 键名（不含输入内容），默认开启 | Records VK key names only, never what you type (on by default) |
| `settings.diagnosticsLogLevel` | 日志级别 | Log level |
| `settings.diagnosticsLogLevelApplied` | 日志级别已切为 {0}（SIDESK_LOG_LEVEL 环境变量优先时以其为准） | Log level set to {0} (the SIDESK_LOG_LEVEL environment variable takes precedence) |
| `settings.diagnosticsLogLevelHint` | 写入 app.log 的最低级别，排查问题时调低（默认 Info） | Minimum level written to app.log; lower it when troubleshooting (default Info) |
| `settings.diagnosticsOpenLog` | 打开日志目录 | Open log folder |
| `settings.moduleAuthConfirmSupersede` | 确认接管 | Confirm supersede |
| `settings.moduleAuthConsumes` | 消费能力 | Consumes |
| `settings.moduleAuthDenied` | 已拒绝（运行时恒拒） | Denied (denied at runtime) |
| `settings.moduleAuthGrant` | 授予 | Grant |
| `settings.moduleAuthGranted` | 已授权 | Authorized |
| `settings.moduleAuthHint` | 受信任模块的能力与授权状态。模块只能经能力 API 访问宿主，授权在每次调用时刻校验。 | Capabilities and authorization of trusted modules. Modules reach the host only through the capability API, and grants are checked on every call. |
| `settings.moduleAuthOpen` | 模块授权 | Module authorization |
| `settings.moduleAuthPrefix` | 授权：{0} | Authorization: {0} |
| `settings.moduleAuthProvides` | 提供能力 | Provides |
| `settings.moduleAuthRevokeSupersede` | 撤销接管 | Revoke supersede |
| `settings.moduleAuthSaved` | 授权决定已保存：{0} | Authorization saved: {0} |
| `settings.moduleAuthSupersedeConfirmed` | 接管已确认：{0}（原提供方 {1}） | Supersede confirmed: {0} (previous provider {1}) |
| `settings.moduleAuthSupersedeRevoked` | 接管已撤销：{0} | Supersede revoked: {0} |
| `settings.moduleAuthSupersedes` | 接管声明 | Supersede claims |
| `settings.moduleAuthUndecided` | 未决（运行时恒拒） | Undecided (denied at runtime) |
| `settings.moduleAuthorization` | 模块与授权 | Modules & authorization |
| `settings.moduleCapabilities` | 声明能力：{0} | Declared capabilities: {0} |
| `settings.moduleDirEmpty` | 暂无第三方模块 | No third-party modules |
| `settings.moduleImport` | 导入模块 | Import module |
| `settings.moduleImportFailed` | 模块导入失败：{0} | Module install failed: {0} |
| `settings.moduleImportOk` | 模块导入成功：{0} | Module installed: {0} |
| `settings.modulePickTitle` | 选择模块包 | Select module package |
| `settings.moduleSectionHint` | 从 zip 包安装第三方模块；安装前会列出它声明的能力。 | Install third-party modules from a zip package; the capabilities it declares are listed before install. |
| `settings.moduleSectionTitle` | 第三方模块 | Third-party modules |
| `settings.moduleUninstallConfirm` | 确认卸载模块「{0}」？ | Uninstall module "{0}"? |
| `settings.moduleUninstallHint` | 卸载后其授权记账一并抹除；重装不会继承旧授权。 | Uninstalling also clears its authorization record; reinstalling will not inherit the old grant. |
| `settings.moduleUninstalled` | 模块已卸载 | Module uninstalled |
| `settings.moduleZipFilter` | 模块包 (*.zip)\|*.zip | Module package (*.zip)\|*.zip |
| `settings.noNotes` | 暂无笔记 | No notes |
| `settings.noNotesAdd` | 暂无笔记。可在侧边栏添加「笔记」卡片创建。 | No notes. Add the "Notes" card in the sidebar to create one. |
| `settings.pluginSettings` | 插件设置 | Plugin Settings |
| `settings.pluginSettingsHint` | 打开该插件的 HTML 设置页 | Open this plugin's HTML settings page |
| `settings.s3AccessKeyId` | Access Key ID | Access Key ID |
| `settings.s3Bucket` | S3 存储桶 | Bucket |
| `settings.s3Endpoint` | S3 服务端点 | Endpoint |
| `settings.s3Prefix` | 存储根前缀（可选） | Root prefix (optional) |
| `settings.s3Region` | S3 区域 | Region |
| `settings.s3SecretKey` | Secret Access Key | Secret Access Key |
| `settings.s3SessionToken` | 会话令牌（可选） | Session token (optional) |
| `settings.voiceEngine` | 识别引擎 | Recognition engine |
| `settings.voiceEngineAuto` | 自动（推荐） | Auto (recommended) |
| `settings.voiceEngineSapi` | 系统语音 | System speech |
| `settings.voiceEngineWhisper` | 本地 Whisper | Local Whisper |
| `settings.voiceInjectMaxRetract` | 回改上限（退格数） | Max retract (backspaces) |
| `settings.voiceOutputHint` | 松手后粘贴：识别文字实时显示在浮动窗，松开热键才粘贴到焦点位置。边说边打字：文字边说边直接打进当前输入框（微信式），说话中途改口会自动回退重打；目标应用无法接收按键时（如以管理员权限运行）自动降级为松手后粘贴。 | Paste on release: recognized text shows live in the floating panel and is pasted to the focused field only when you release the hotkey. Type as you speak: text is typed straight into the focused input as you talk (WeChat style); if you change your mind mid-sentence it retracts and retypes. Falls back to paste-on-release if the target app rejects synthetic keystrokes (e.g. it runs elevated). |
| `settings.voiceOutputInject` | 边说边打字（微信式） | Type as you speak (WeChat style) |
| `settings.voiceOutputMode` | 出字位置 | Text output |
| `settings.voiceOutputPaste` | 松手后粘贴（默认） | Paste on release (default) |
| `settings.webdavPassword` | WebDAV 密码 | Password |
| `settings.webdavUrl` | WebDAV 服务器地址 | Server address |
| `settings.webdavUser` | WebDAV 用户名 | Username |
| `sticky.pasteImageFailed` | 图片插入失败，请重试 | Failed to insert image. Please try again. |
| `sticky.searchClear` | 清除搜索 | Clear search |
| `sticky.searchNoMatch` | 没有匹配的便签 | No matching notes |
| `sticky.searchPlaceholder` | 搜索便签… | Search notes… |
| `voice.polishText` | 整理文字 | Tidy up text |

## pt-BR（167 条）

| 语义键 | 中文原文 | 英文 |
|---|---|---|
| `agent.install.body` | 将执行：{0} | Will run: {0} |
| `agent.install.claude` | 安装 Claude Code（npm -g） | Install Claude Code (npm -g) |
| `agent.install.done` | 安装完成，重发一次任务即可使用 | Installed — send the task again to use it |
| `agent.install.failed` | 安装失败（退出码 {0}）：{1} | Install failed (exit {0}): {1} |
| `agent.install.noNpm` | 未找到 npm：请先安装 Node.js（npm 随附），再重试 | npm not found: install Node.js first (npm ships with it), then retry |
| `agent.install.running` | 正在安装 {0}… | Installing {0}… |
| `agentMarket.catalogLoadFailed` | 工具目录加载失败：{0} | Tool catalog failed to load: {0} |
| `agentMarket.catalogLoaded` | 已加载 {0} 个工具 | Loaded {0} tools |
| `agentMarket.confirmInstallBody` | 将执行以下命令： {0} | The following command will be run: {0} |
| `agentMarket.confirmInstallTitle` | 确认安装 | Confirm install |
| `agentMarket.gatewayReady` | 已接入 | Connected |
| `agentMarket.homepage` | 官网 | Homepage |
| `agentMarket.installSuccess` | 安装成功：{0} | Installed: {0} |
| `agentMarket.installed` | 已安装 | Installed |
| `agentMarket.loading` | 正在加载工具目录… | Loading tool catalog… |
| `agentMarket.noNpm` | 未找到 npm，请先安装 Node.js | npm not found; please install Node.js first |
| `agentMarket.openHomepage` | 查看官网 | Visit homepage |
| `aiChat.agentConnecting` | 正在连接 {0}… | Connecting to {0}… |
| `aiChat.agentDisconnected` | Agent 会话已断开 | Agent session disconnected |
| `aiChat.agentEngineUnavailable` | 引擎 {0} 未安装或不支持会话 | Engine {0} is not installed or does not support sessions |
| `aiChat.agentFailed` | Agent 出错：{0} | Agent error: {0} |
| `aiChat.agentSuffix` | （Agent） |  (Agent) |
| `aiChat.agentToolCall` | 工具：{0} | Tool: {0} |
| `aiChat.agentUnavailable` | Agent 不可用：{0} | Agent unavailable: {0} |
| `common.copySuffix` | {0} 副本 | {0} (Copy) |
| `common.hideAllModuleFrames` | 全部隐藏卡片外框 | Hide all card frames |
| `common.liveScreenshot` | 实时截屏 | Live Screenshot |
| `common.todoItem` | 待办项 | To-do item |
| `liveShot.asIcon` | 作为图标 | As icon |
| `liveShot.captureFailed` | 无法截取该窗口，请重试 | Couldn't capture this window; please try again |
| `liveShot.confirmTitle` | 确认截屏区域 | Confirm Capture Regions |
| `liveShot.deleteRegion` | 删除区域 | Delete region |
| `liveShot.emptyHint` | 点击添加截屏区域 | Click to add a capture region |
| `liveShot.labelHint` | 描述标题 | Description |
| `liveShot.overlayHint` | 在窗口「{0}」上拖动鼠标框选，可框选多个区域 | Drag on window "{0}" to select regions; you can select several |
| `liveShot.previewUnavailable` | 预览暂不可用 | Preview unavailable |
| `liveShot.regionCount` | 已框选 {0} 个区域 | {0} region(s) selected |
| `liveShot.selectTitle` | 框选截屏区域 | Select Capture Regions |
| `liveShot.undo` | 撤销上一个 | Undo last |
| `liveShot.windowClosed` | 窗口已关闭 | Window closed |
| `liveShot.windowMinimized` | 窗口已最小化，暂显示最后一帧 | Window minimized; showing last frame |
| `login.accountSwitchedRestartConfirm` | 已切换账号。本地数据按账号隔离，需重启应用加载新账号的数据。是否立即重启？ | Account switched. Local data is isolated per account. Restart the app to load the new account's data. Restart now? |
| `login.loggedOutRestartConfirm` | 已退出登录。本地数据按账号隔离，需重启应用加载未登录（本地）数据。是否立即重启？ | Signed out. Local data is isolated per account. Restart the app to load the signed-out (local) data. Restart now? |
| `login.sessionExpiredRestartConfirm` | 登录已失效。本地数据按账号隔离，请重启应用后重新登录。是否立即重启？ | Your session has expired. Local data is isolated per account. Please restart the app and sign in again. Restart now? |
| `login.switchAccount` | 切换账号 | Switch Account |
| `market.imageLoadFailed` | 图片加载失败 | Failed to load image |
| `market.pluginHtmlLoadFailed` | HTML 插件包校验失败：缺少 plugin.json 中声明的 moduleHtml 文件 | HTML plugin package validation failed: the moduleHtml file declared in plugin.json is missing |
| `market.tabAgentTools` | Agent 工具 | Agent Tools |
| `market.tabModels` | 模型 | Models |
| `modelMarket.apply` | 使用该模型 | Use this model |
| `modelMarket.applyNeedsApiKey` | 已切换到「{0}」，但该厂商还未配置 API Key，请先到 AI 设置中配置 | Switched to "{0}", but this provider has no API Key yet — configure it in AI settings first. |
| `modelMarket.applySuccess` | 已切换到「{0}」 | Switched to "{0}" |
| `modelMarket.benchmarkLabel` | 跑分 | Benchmarks |
| `modelMarket.catalogLoadFailed` | 模型目录加载失败：{0} | Failed to load model catalog: {0} |
| `modelMarket.catalogLoaded` | 已加载 {0} 个模型 | Loaded {0} models |
| `modelMarket.contextLabel` | 上下文 | Context |
| `modelMarket.filterAllProviders` | 全部厂商 | All providers |
| `modelMarket.filterAllRegions` | 全部区域 | All regions |
| `modelMarket.loading` | 正在加载模型目录… | Loading model catalog… |
| `modelMarket.moreBenchmarks` | 等 {0} 项 | and {0} more |
| `modelMarket.perMillionTokens` | 每百万 token | per 1M tokens |
| `modelMarket.priceLabel` | 价格 | Price |
| `modelMarket.regionCn` | 国内 | China |
| `modelMarket.regionIntl` | 国际 | International |
| `modelMarket.sortBenchmark` | 跑分最高 | Highest benchmark |
| `modelMarket.sortDefault` | 默认排序 | Default order |
| `modelMarket.sortPriceInput` | 输入价最低 | Lowest input price |
| `modelMarket.sortPriceOutput` | 输出价最低 | Lowest output price |
| `modelMarket.sortThroughput` | 吞吐最高 | Highest throughput |
| `modelMarket.sortTtft` | 首 token 最快 | Fastest first token |
| `modelMarket.throughputLabel` | 吞吐 | Speed |
| `modelMarket.ttftLabel` | 首 token | TTFT |
| `modelMarket.updatedAt` | 数据更新于 {0} | Data updated {0} |
| `moduleInvoke.artifactMissing` | 模块已安装但入口产物缺失：{0} | Module installed but its entry file is missing: {0} |
| `moduleInvoke.badName` | 模块或方法名不合法：{0} | Invalid module or method name: {0} |
| `moduleInvoke.badScheme` | 不是模块调用词法：{0} | Not a module invocation: {0} |
| `moduleInvoke.badSyntax` | 模块调用词法格式错误（应为 {0}<id>::<method>） | Malformed module invocation (expected {0}<id>::<method>) |
| `moduleInvoke.empty` | 调用词法为空 | Invocation is empty |
| `moduleInvoke.failed` | 模块调用失败 | Module invocation failed |
| `moduleInvoke.moduleError` | 模块返回错误：{0}（错误码 {1}）{2} | Module returned an error: {0} (code {1}) {2} |
| `moduleInvoke.notInstalled` | 模块未安装：{0} | Module not installed: {0} |
| `moduleInvoke.ok` | 模块调用成功 | Module invocation succeeded |
| `moduleInvoke.spawnFailed` | 模块进程无法启动：{0}（{1}） | Module process failed to start: {0} ({1}) |
| `moduleUi.declarationRejected` | 模块 {0} 声明的界面未通过校验（已拒绝，详见日志）。 | The UI declared by module {0} failed validation (rejected; see the log). |
| `moduleUi.notInstalled` | 模块未安装或产物缺失：{0} | Module not installed or its files are missing: {0} |
| `moduleUi.notPicked` | 未选择模块——右键本卡选择已装模块。 | No module selected — right-click this card to pick an installed module. |
| `moduleUi.waitingDeclaration` | 等待模块声明界面… | Waiting for the module to declare its UI… |
| `nativePanel.addLiveShot` | 添加截屏区域 | Add capture region |
| `nativePanel.moduleUi` | 模块卡 | Module card |
| `nativePanel.openFullAiAssistant` | 打开满血 AI 助手 | Open Full-Powered AI Assistant |
| `notes.deleteNoteConfirm` | 确定删除笔记「{0}」？此操作不可撤销。 | Delete note "{0}"? This cannot be undone. |
| `notes.detailsTitle` | 笔记 · 详情 | Note · Details |
| `onboarding.step2.body` | 鼠标悬停侧栏可浮动展开加宽，右键侧栏打开菜单 | Hover the sidebar edge to expand it; right-click to open the menu |
| `onboarding.step2.title` | 侧栏这样用 | How the sidebar works |
| `onboarding.step3.body` | 右键侧栏添加模块：网页、便签、待办、数据看板，或从插件市场安装扩展 | Right-click to add panels: web pages, notes, to-dos, dashboards—or install extensions from the plugin market |
| `onboarding.step3.title` | 装点什么 | Add something |
| `onboarding.step4.body` | 设置里可切换深浅主题与 10 套配色，侧栏宽度随时可调 | Switch light/dark themes and 10 color schemes in settings; sidebar width is adjustable anytime |
| `onboarding.step4.title` | 调成你的样子 | Make it yours |
| `settings.diagnostics` | 诊断 | Diagnostics |
| `settings.diagnosticsBundleManifest` | 诊断包内容：版本、环境、日志、插件清单 | Bundle contents: version, environment, logs, plugin list |
| `settings.diagnosticsBundleSkipped` | 以下文件被占用或超长，未收入诊断包： | The following files were skipped (in use or too large): |
| `settings.diagnosticsExport` | 导出诊断包 | Export diagnostics |
| `settings.diagnosticsExportFailed` | 导出失败：{0} | Export failed: {0} |
| `settings.diagnosticsExported` | 已导出：{0} | Exported: {0} |
| `settings.diagnosticsHint` | 报障时一键导出日志、版本、环境与插件清单 | Export logs, version, environment and plugin list when reporting a problem |
| `settings.diagnosticsKeyboardLog` | 键盘事件日志 | Keyboard event log |
| `settings.diagnosticsKeyboardLogHint` | 记录按键的 VK 键名（不含输入内容），默认开启 | Records VK key names only, never what you type (on by default) |
| `settings.diagnosticsLogLevel` | 日志级别 | Log level |
| `settings.diagnosticsLogLevelApplied` | 日志级别已切为 {0}（SIDESK_LOG_LEVEL 环境变量优先时以其为准） | Log level set to {0} (the SIDESK_LOG_LEVEL environment variable takes precedence) |
| `settings.diagnosticsLogLevelHint` | 写入 app.log 的最低级别，排查问题时调低（默认 Info） | Minimum level written to app.log; lower it when troubleshooting (default Info) |
| `settings.diagnosticsOpenLog` | 打开日志目录 | Open log folder |
| `settings.moduleAuthConfirmSupersede` | 确认接管 | Confirm supersede |
| `settings.moduleAuthConsumes` | 消费能力 | Consumes |
| `settings.moduleAuthDenied` | 已拒绝（运行时恒拒） | Denied (denied at runtime) |
| `settings.moduleAuthGrant` | 授予 | Grant |
| `settings.moduleAuthGranted` | 已授权 | Authorized |
| `settings.moduleAuthHint` | 受信任模块的能力与授权状态。模块只能经能力 API 访问宿主，授权在每次调用时刻校验。 | Capabilities and authorization of trusted modules. Modules reach the host only through the capability API, and grants are checked on every call. |
| `settings.moduleAuthOpen` | 模块授权 | Module authorization |
| `settings.moduleAuthPrefix` | 授权：{0} | Authorization: {0} |
| `settings.moduleAuthProvides` | 提供能力 | Provides |
| `settings.moduleAuthRevokeSupersede` | 撤销接管 | Revoke supersede |
| `settings.moduleAuthSaved` | 授权决定已保存：{0} | Authorization saved: {0} |
| `settings.moduleAuthSupersedeConfirmed` | 接管已确认：{0}（原提供方 {1}） | Supersede confirmed: {0} (previous provider {1}) |
| `settings.moduleAuthSupersedeRevoked` | 接管已撤销：{0} | Supersede revoked: {0} |
| `settings.moduleAuthSupersedes` | 接管声明 | Supersede claims |
| `settings.moduleAuthUndecided` | 未决（运行时恒拒） | Undecided (denied at runtime) |
| `settings.moduleAuthorization` | 模块与授权 | Modules & authorization |
| `settings.moduleCapabilities` | 声明能力：{0} | Declared capabilities: {0} |
| `settings.moduleDirEmpty` | 暂无第三方模块 | No third-party modules |
| `settings.moduleImport` | 导入模块 | Import module |
| `settings.moduleImportFailed` | 模块导入失败：{0} | Module install failed: {0} |
| `settings.moduleImportOk` | 模块导入成功：{0} | Module installed: {0} |
| `settings.modulePickTitle` | 选择模块包 | Select module package |
| `settings.moduleSectionHint` | 从 zip 包安装第三方模块；安装前会列出它声明的能力。 | Install third-party modules from a zip package; the capabilities it declares are listed before install. |
| `settings.moduleSectionTitle` | 第三方模块 | Third-party modules |
| `settings.moduleUninstallConfirm` | 确认卸载模块「{0}」？ | Uninstall module "{0}"? |
| `settings.moduleUninstallHint` | 卸载后其授权记账一并抹除；重装不会继承旧授权。 | Uninstalling also clears its authorization record; reinstalling will not inherit the old grant. |
| `settings.moduleUninstalled` | 模块已卸载 | Module uninstalled |
| `settings.moduleZipFilter` | 模块包 (*.zip)\|*.zip | Module package (*.zip)\|*.zip |
| `settings.noNotes` | 暂无笔记 | No notes |
| `settings.noNotesAdd` | 暂无笔记。可在侧边栏添加「笔记」卡片创建。 | No notes. Add the "Notes" card in the sidebar to create one. |
| `settings.pluginSettings` | 插件设置 | Plugin Settings |
| `settings.pluginSettingsHint` | 打开该插件的 HTML 设置页 | Open this plugin's HTML settings page |
| `settings.s3AccessKeyId` | Access Key ID | Access Key ID |
| `settings.s3Bucket` | S3 存储桶 | Bucket |
| `settings.s3Endpoint` | S3 服务端点 | Endpoint |
| `settings.s3Prefix` | 存储根前缀（可选） | Root prefix (optional) |
| `settings.s3Region` | S3 区域 | Region |
| `settings.s3SecretKey` | Secret Access Key | Secret Access Key |
| `settings.s3SessionToken` | 会话令牌（可选） | Session token (optional) |
| `settings.voiceEngine` | 识别引擎 | Recognition engine |
| `settings.voiceEngineAuto` | 自动（推荐） | Auto (recommended) |
| `settings.voiceEngineSapi` | 系统语音 | System speech |
| `settings.voiceEngineWhisper` | 本地 Whisper | Local Whisper |
| `settings.voiceInjectMaxRetract` | 回改上限（退格数） | Max retract (backspaces) |
| `settings.voiceOutputHint` | 松手后粘贴：识别文字实时显示在浮动窗，松开热键才粘贴到焦点位置。边说边打字：文字边说边直接打进当前输入框（微信式），说话中途改口会自动回退重打；目标应用无法接收按键时（如以管理员权限运行）自动降级为松手后粘贴。 | Paste on release: recognized text shows live in the floating panel and is pasted to the focused field only when you release the hotkey. Type as you speak: text is typed straight into the focused input as you talk (WeChat style); if you change your mind mid-sentence it retracts and retypes. Falls back to paste-on-release if the target app rejects synthetic keystrokes (e.g. it runs elevated). |
| `settings.voiceOutputInject` | 边说边打字（微信式） | Type as you speak (WeChat style) |
| `settings.voiceOutputMode` | 出字位置 | Text output |
| `settings.voiceOutputPaste` | 松手后粘贴（默认） | Paste on release (default) |
| `settings.webdavPassword` | WebDAV 密码 | Password |
| `settings.webdavUrl` | WebDAV 服务器地址 | Server address |
| `settings.webdavUser` | WebDAV 用户名 | Username |
| `sticky.pasteImageFailed` | 图片插入失败，请重试 | Failed to insert image. Please try again. |
| `sticky.searchClear` | 清除搜索 | Clear search |
| `sticky.searchNoMatch` | 没有匹配的便签 | No matching notes |
| `sticky.searchPlaceholder` | 搜索便签… | Search notes… |
| `voice.polishText` | 整理文字 | Tidy up text |

## ru（167 条）

| 语义键 | 中文原文 | 英文 |
|---|---|---|
| `agent.install.body` | 将执行：{0} | Will run: {0} |
| `agent.install.claude` | 安装 Claude Code（npm -g） | Install Claude Code (npm -g) |
| `agent.install.done` | 安装完成，重发一次任务即可使用 | Installed — send the task again to use it |
| `agent.install.failed` | 安装失败（退出码 {0}）：{1} | Install failed (exit {0}): {1} |
| `agent.install.noNpm` | 未找到 npm：请先安装 Node.js（npm 随附），再重试 | npm not found: install Node.js first (npm ships with it), then retry |
| `agent.install.running` | 正在安装 {0}… | Installing {0}… |
| `agentMarket.catalogLoadFailed` | 工具目录加载失败：{0} | Tool catalog failed to load: {0} |
| `agentMarket.catalogLoaded` | 已加载 {0} 个工具 | Loaded {0} tools |
| `agentMarket.confirmInstallBody` | 将执行以下命令： {0} | The following command will be run: {0} |
| `agentMarket.confirmInstallTitle` | 确认安装 | Confirm install |
| `agentMarket.gatewayReady` | 已接入 | Connected |
| `agentMarket.homepage` | 官网 | Homepage |
| `agentMarket.installSuccess` | 安装成功：{0} | Installed: {0} |
| `agentMarket.installed` | 已安装 | Installed |
| `agentMarket.loading` | 正在加载工具目录… | Loading tool catalog… |
| `agentMarket.noNpm` | 未找到 npm，请先安装 Node.js | npm not found; please install Node.js first |
| `agentMarket.openHomepage` | 查看官网 | Visit homepage |
| `aiChat.agentConnecting` | 正在连接 {0}… | Connecting to {0}… |
| `aiChat.agentDisconnected` | Agent 会话已断开 | Agent session disconnected |
| `aiChat.agentEngineUnavailable` | 引擎 {0} 未安装或不支持会话 | Engine {0} is not installed or does not support sessions |
| `aiChat.agentFailed` | Agent 出错：{0} | Agent error: {0} |
| `aiChat.agentSuffix` | （Agent） |  (Agent) |
| `aiChat.agentToolCall` | 工具：{0} | Tool: {0} |
| `aiChat.agentUnavailable` | Agent 不可用：{0} | Agent unavailable: {0} |
| `common.copySuffix` | {0} 副本 | {0} (Copy) |
| `common.hideAllModuleFrames` | 全部隐藏卡片外框 | Hide all card frames |
| `common.liveScreenshot` | 实时截屏 | Live Screenshot |
| `common.todoItem` | 待办项 | To-do item |
| `liveShot.asIcon` | 作为图标 | As icon |
| `liveShot.captureFailed` | 无法截取该窗口，请重试 | Couldn't capture this window; please try again |
| `liveShot.confirmTitle` | 确认截屏区域 | Confirm Capture Regions |
| `liveShot.deleteRegion` | 删除区域 | Delete region |
| `liveShot.emptyHint` | 点击添加截屏区域 | Click to add a capture region |
| `liveShot.labelHint` | 描述标题 | Description |
| `liveShot.overlayHint` | 在窗口「{0}」上拖动鼠标框选，可框选多个区域 | Drag on window "{0}" to select regions; you can select several |
| `liveShot.previewUnavailable` | 预览暂不可用 | Preview unavailable |
| `liveShot.regionCount` | 已框选 {0} 个区域 | {0} region(s) selected |
| `liveShot.selectTitle` | 框选截屏区域 | Select Capture Regions |
| `liveShot.undo` | 撤销上一个 | Undo last |
| `liveShot.windowClosed` | 窗口已关闭 | Window closed |
| `liveShot.windowMinimized` | 窗口已最小化，暂显示最后一帧 | Window minimized; showing last frame |
| `login.accountSwitchedRestartConfirm` | 已切换账号。本地数据按账号隔离，需重启应用加载新账号的数据。是否立即重启？ | Account switched. Local data is isolated per account. Restart the app to load the new account's data. Restart now? |
| `login.loggedOutRestartConfirm` | 已退出登录。本地数据按账号隔离，需重启应用加载未登录（本地）数据。是否立即重启？ | Signed out. Local data is isolated per account. Restart the app to load the signed-out (local) data. Restart now? |
| `login.sessionExpiredRestartConfirm` | 登录已失效。本地数据按账号隔离，请重启应用后重新登录。是否立即重启？ | Your session has expired. Local data is isolated per account. Please restart the app and sign in again. Restart now? |
| `login.switchAccount` | 切换账号 | Switch Account |
| `market.imageLoadFailed` | 图片加载失败 | Failed to load image |
| `market.pluginHtmlLoadFailed` | HTML 插件包校验失败：缺少 plugin.json 中声明的 moduleHtml 文件 | HTML plugin package validation failed: the moduleHtml file declared in plugin.json is missing |
| `market.tabAgentTools` | Agent 工具 | Agent Tools |
| `market.tabModels` | 模型 | Models |
| `modelMarket.apply` | 使用该模型 | Use this model |
| `modelMarket.applyNeedsApiKey` | 已切换到「{0}」，但该厂商还未配置 API Key，请先到 AI 设置中配置 | Switched to "{0}", but this provider has no API Key yet — configure it in AI settings first. |
| `modelMarket.applySuccess` | 已切换到「{0}」 | Switched to "{0}" |
| `modelMarket.benchmarkLabel` | 跑分 | Benchmarks |
| `modelMarket.catalogLoadFailed` | 模型目录加载失败：{0} | Failed to load model catalog: {0} |
| `modelMarket.catalogLoaded` | 已加载 {0} 个模型 | Loaded {0} models |
| `modelMarket.contextLabel` | 上下文 | Context |
| `modelMarket.filterAllProviders` | 全部厂商 | All providers |
| `modelMarket.filterAllRegions` | 全部区域 | All regions |
| `modelMarket.loading` | 正在加载模型目录… | Loading model catalog… |
| `modelMarket.moreBenchmarks` | 等 {0} 项 | and {0} more |
| `modelMarket.perMillionTokens` | 每百万 token | per 1M tokens |
| `modelMarket.priceLabel` | 价格 | Price |
| `modelMarket.regionCn` | 国内 | China |
| `modelMarket.regionIntl` | 国际 | International |
| `modelMarket.sortBenchmark` | 跑分最高 | Highest benchmark |
| `modelMarket.sortDefault` | 默认排序 | Default order |
| `modelMarket.sortPriceInput` | 输入价最低 | Lowest input price |
| `modelMarket.sortPriceOutput` | 输出价最低 | Lowest output price |
| `modelMarket.sortThroughput` | 吞吐最高 | Highest throughput |
| `modelMarket.sortTtft` | 首 token 最快 | Fastest first token |
| `modelMarket.throughputLabel` | 吞吐 | Speed |
| `modelMarket.ttftLabel` | 首 token | TTFT |
| `modelMarket.updatedAt` | 数据更新于 {0} | Data updated {0} |
| `moduleInvoke.artifactMissing` | 模块已安装但入口产物缺失：{0} | Module installed but its entry file is missing: {0} |
| `moduleInvoke.badName` | 模块或方法名不合法：{0} | Invalid module or method name: {0} |
| `moduleInvoke.badScheme` | 不是模块调用词法：{0} | Not a module invocation: {0} |
| `moduleInvoke.badSyntax` | 模块调用词法格式错误（应为 {0}<id>::<method>） | Malformed module invocation (expected {0}<id>::<method>) |
| `moduleInvoke.empty` | 调用词法为空 | Invocation is empty |
| `moduleInvoke.failed` | 模块调用失败 | Module invocation failed |
| `moduleInvoke.moduleError` | 模块返回错误：{0}（错误码 {1}）{2} | Module returned an error: {0} (code {1}) {2} |
| `moduleInvoke.notInstalled` | 模块未安装：{0} | Module not installed: {0} |
| `moduleInvoke.ok` | 模块调用成功 | Module invocation succeeded |
| `moduleInvoke.spawnFailed` | 模块进程无法启动：{0}（{1}） | Module process failed to start: {0} ({1}) |
| `moduleUi.declarationRejected` | 模块 {0} 声明的界面未通过校验（已拒绝，详见日志）。 | The UI declared by module {0} failed validation (rejected; see the log). |
| `moduleUi.notInstalled` | 模块未安装或产物缺失：{0} | Module not installed or its files are missing: {0} |
| `moduleUi.notPicked` | 未选择模块——右键本卡选择已装模块。 | No module selected — right-click this card to pick an installed module. |
| `moduleUi.waitingDeclaration` | 等待模块声明界面… | Waiting for the module to declare its UI… |
| `nativePanel.addLiveShot` | 添加截屏区域 | Add capture region |
| `nativePanel.moduleUi` | 模块卡 | Module card |
| `nativePanel.openFullAiAssistant` | 打开满血 AI 助手 | Open Full-Powered AI Assistant |
| `notes.deleteNoteConfirm` | 确定删除笔记「{0}」？此操作不可撤销。 | Delete note "{0}"? This cannot be undone. |
| `notes.detailsTitle` | 笔记 · 详情 | Note · Details |
| `onboarding.step2.body` | 鼠标悬停侧栏可浮动展开加宽，右键侧栏打开菜单 | Hover the sidebar edge to expand it; right-click to open the menu |
| `onboarding.step2.title` | 侧栏这样用 | How the sidebar works |
| `onboarding.step3.body` | 右键侧栏添加模块：网页、便签、待办、数据看板，或从插件市场安装扩展 | Right-click to add panels: web pages, notes, to-dos, dashboards—or install extensions from the plugin market |
| `onboarding.step3.title` | 装点什么 | Add something |
| `onboarding.step4.body` | 设置里可切换深浅主题与 10 套配色，侧栏宽度随时可调 | Switch light/dark themes and 10 color schemes in settings; sidebar width is adjustable anytime |
| `onboarding.step4.title` | 调成你的样子 | Make it yours |
| `settings.diagnostics` | 诊断 | Diagnostics |
| `settings.diagnosticsBundleManifest` | 诊断包内容：版本、环境、日志、插件清单 | Bundle contents: version, environment, logs, plugin list |
| `settings.diagnosticsBundleSkipped` | 以下文件被占用或超长，未收入诊断包： | The following files were skipped (in use or too large): |
| `settings.diagnosticsExport` | 导出诊断包 | Export diagnostics |
| `settings.diagnosticsExportFailed` | 导出失败：{0} | Export failed: {0} |
| `settings.diagnosticsExported` | 已导出：{0} | Exported: {0} |
| `settings.diagnosticsHint` | 报障时一键导出日志、版本、环境与插件清单 | Export logs, version, environment and plugin list when reporting a problem |
| `settings.diagnosticsKeyboardLog` | 键盘事件日志 | Keyboard event log |
| `settings.diagnosticsKeyboardLogHint` | 记录按键的 VK 键名（不含输入内容），默认开启 | Records VK key names only, never what you type (on by default) |
| `settings.diagnosticsLogLevel` | 日志级别 | Log level |
| `settings.diagnosticsLogLevelApplied` | 日志级别已切为 {0}（SIDESK_LOG_LEVEL 环境变量优先时以其为准） | Log level set to {0} (the SIDESK_LOG_LEVEL environment variable takes precedence) |
| `settings.diagnosticsLogLevelHint` | 写入 app.log 的最低级别，排查问题时调低（默认 Info） | Minimum level written to app.log; lower it when troubleshooting (default Info) |
| `settings.diagnosticsOpenLog` | 打开日志目录 | Open log folder |
| `settings.moduleAuthConfirmSupersede` | 确认接管 | Confirm supersede |
| `settings.moduleAuthConsumes` | 消费能力 | Consumes |
| `settings.moduleAuthDenied` | 已拒绝（运行时恒拒） | Denied (denied at runtime) |
| `settings.moduleAuthGrant` | 授予 | Grant |
| `settings.moduleAuthGranted` | 已授权 | Authorized |
| `settings.moduleAuthHint` | 受信任模块的能力与授权状态。模块只能经能力 API 访问宿主，授权在每次调用时刻校验。 | Capabilities and authorization of trusted modules. Modules reach the host only through the capability API, and grants are checked on every call. |
| `settings.moduleAuthOpen` | 模块授权 | Module authorization |
| `settings.moduleAuthPrefix` | 授权：{0} | Authorization: {0} |
| `settings.moduleAuthProvides` | 提供能力 | Provides |
| `settings.moduleAuthRevokeSupersede` | 撤销接管 | Revoke supersede |
| `settings.moduleAuthSaved` | 授权决定已保存：{0} | Authorization saved: {0} |
| `settings.moduleAuthSupersedeConfirmed` | 接管已确认：{0}（原提供方 {1}） | Supersede confirmed: {0} (previous provider {1}) |
| `settings.moduleAuthSupersedeRevoked` | 接管已撤销：{0} | Supersede revoked: {0} |
| `settings.moduleAuthSupersedes` | 接管声明 | Supersede claims |
| `settings.moduleAuthUndecided` | 未决（运行时恒拒） | Undecided (denied at runtime) |
| `settings.moduleAuthorization` | 模块与授权 | Modules & authorization |
| `settings.moduleCapabilities` | 声明能力：{0} | Declared capabilities: {0} |
| `settings.moduleDirEmpty` | 暂无第三方模块 | No third-party modules |
| `settings.moduleImport` | 导入模块 | Import module |
| `settings.moduleImportFailed` | 模块导入失败：{0} | Module install failed: {0} |
| `settings.moduleImportOk` | 模块导入成功：{0} | Module installed: {0} |
| `settings.modulePickTitle` | 选择模块包 | Select module package |
| `settings.moduleSectionHint` | 从 zip 包安装第三方模块；安装前会列出它声明的能力。 | Install third-party modules from a zip package; the capabilities it declares are listed before install. |
| `settings.moduleSectionTitle` | 第三方模块 | Third-party modules |
| `settings.moduleUninstallConfirm` | 确认卸载模块「{0}」？ | Uninstall module "{0}"? |
| `settings.moduleUninstallHint` | 卸载后其授权记账一并抹除；重装不会继承旧授权。 | Uninstalling also clears its authorization record; reinstalling will not inherit the old grant. |
| `settings.moduleUninstalled` | 模块已卸载 | Module uninstalled |
| `settings.moduleZipFilter` | 模块包 (*.zip)\|*.zip | Module package (*.zip)\|*.zip |
| `settings.noNotes` | 暂无笔记 | No notes |
| `settings.noNotesAdd` | 暂无笔记。可在侧边栏添加「笔记」卡片创建。 | No notes. Add the "Notes" card in the sidebar to create one. |
| `settings.pluginSettings` | 插件设置 | Plugin Settings |
| `settings.pluginSettingsHint` | 打开该插件的 HTML 设置页 | Open this plugin's HTML settings page |
| `settings.s3AccessKeyId` | Access Key ID | Access Key ID |
| `settings.s3Bucket` | S3 存储桶 | Bucket |
| `settings.s3Endpoint` | S3 服务端点 | Endpoint |
| `settings.s3Prefix` | 存储根前缀（可选） | Root prefix (optional) |
| `settings.s3Region` | S3 区域 | Region |
| `settings.s3SecretKey` | Secret Access Key | Secret Access Key |
| `settings.s3SessionToken` | 会话令牌（可选） | Session token (optional) |
| `settings.voiceEngine` | 识别引擎 | Recognition engine |
| `settings.voiceEngineAuto` | 自动（推荐） | Auto (recommended) |
| `settings.voiceEngineSapi` | 系统语音 | System speech |
| `settings.voiceEngineWhisper` | 本地 Whisper | Local Whisper |
| `settings.voiceInjectMaxRetract` | 回改上限（退格数） | Max retract (backspaces) |
| `settings.voiceOutputHint` | 松手后粘贴：识别文字实时显示在浮动窗，松开热键才粘贴到焦点位置。边说边打字：文字边说边直接打进当前输入框（微信式），说话中途改口会自动回退重打；目标应用无法接收按键时（如以管理员权限运行）自动降级为松手后粘贴。 | Paste on release: recognized text shows live in the floating panel and is pasted to the focused field only when you release the hotkey. Type as you speak: text is typed straight into the focused input as you talk (WeChat style); if you change your mind mid-sentence it retracts and retypes. Falls back to paste-on-release if the target app rejects synthetic keystrokes (e.g. it runs elevated). |
| `settings.voiceOutputInject` | 边说边打字（微信式） | Type as you speak (WeChat style) |
| `settings.voiceOutputMode` | 出字位置 | Text output |
| `settings.voiceOutputPaste` | 松手后粘贴（默认） | Paste on release (default) |
| `settings.webdavPassword` | WebDAV 密码 | Password |
| `settings.webdavUrl` | WebDAV 服务器地址 | Server address |
| `settings.webdavUser` | WebDAV 用户名 | Username |
| `sticky.pasteImageFailed` | 图片插入失败，请重试 | Failed to insert image. Please try again. |
| `sticky.searchClear` | 清除搜索 | Clear search |
| `sticky.searchNoMatch` | 没有匹配的便签 | No matching notes |
| `sticky.searchPlaceholder` | 搜索便签… | Search notes… |
| `voice.polishText` | 整理文字 | Tidy up text |

## tr（167 条）

| 语义键 | 中文原文 | 英文 |
|---|---|---|
| `agent.install.body` | 将执行：{0} | Will run: {0} |
| `agent.install.claude` | 安装 Claude Code（npm -g） | Install Claude Code (npm -g) |
| `agent.install.done` | 安装完成，重发一次任务即可使用 | Installed — send the task again to use it |
| `agent.install.failed` | 安装失败（退出码 {0}）：{1} | Install failed (exit {0}): {1} |
| `agent.install.noNpm` | 未找到 npm：请先安装 Node.js（npm 随附），再重试 | npm not found: install Node.js first (npm ships with it), then retry |
| `agent.install.running` | 正在安装 {0}… | Installing {0}… |
| `agentMarket.catalogLoadFailed` | 工具目录加载失败：{0} | Tool catalog failed to load: {0} |
| `agentMarket.catalogLoaded` | 已加载 {0} 个工具 | Loaded {0} tools |
| `agentMarket.confirmInstallBody` | 将执行以下命令： {0} | The following command will be run: {0} |
| `agentMarket.confirmInstallTitle` | 确认安装 | Confirm install |
| `agentMarket.gatewayReady` | 已接入 | Connected |
| `agentMarket.homepage` | 官网 | Homepage |
| `agentMarket.installSuccess` | 安装成功：{0} | Installed: {0} |
| `agentMarket.installed` | 已安装 | Installed |
| `agentMarket.loading` | 正在加载工具目录… | Loading tool catalog… |
| `agentMarket.noNpm` | 未找到 npm，请先安装 Node.js | npm not found; please install Node.js first |
| `agentMarket.openHomepage` | 查看官网 | Visit homepage |
| `aiChat.agentConnecting` | 正在连接 {0}… | Connecting to {0}… |
| `aiChat.agentDisconnected` | Agent 会话已断开 | Agent session disconnected |
| `aiChat.agentEngineUnavailable` | 引擎 {0} 未安装或不支持会话 | Engine {0} is not installed or does not support sessions |
| `aiChat.agentFailed` | Agent 出错：{0} | Agent error: {0} |
| `aiChat.agentSuffix` | （Agent） |  (Agent) |
| `aiChat.agentToolCall` | 工具：{0} | Tool: {0} |
| `aiChat.agentUnavailable` | Agent 不可用：{0} | Agent unavailable: {0} |
| `common.copySuffix` | {0} 副本 | {0} (Copy) |
| `common.hideAllModuleFrames` | 全部隐藏卡片外框 | Hide all card frames |
| `common.liveScreenshot` | 实时截屏 | Live Screenshot |
| `common.todoItem` | 待办项 | To-do item |
| `liveShot.asIcon` | 作为图标 | As icon |
| `liveShot.captureFailed` | 无法截取该窗口，请重试 | Couldn't capture this window; please try again |
| `liveShot.confirmTitle` | 确认截屏区域 | Confirm Capture Regions |
| `liveShot.deleteRegion` | 删除区域 | Delete region |
| `liveShot.emptyHint` | 点击添加截屏区域 | Click to add a capture region |
| `liveShot.labelHint` | 描述标题 | Description |
| `liveShot.overlayHint` | 在窗口「{0}」上拖动鼠标框选，可框选多个区域 | Drag on window "{0}" to select regions; you can select several |
| `liveShot.previewUnavailable` | 预览暂不可用 | Preview unavailable |
| `liveShot.regionCount` | 已框选 {0} 个区域 | {0} region(s) selected |
| `liveShot.selectTitle` | 框选截屏区域 | Select Capture Regions |
| `liveShot.undo` | 撤销上一个 | Undo last |
| `liveShot.windowClosed` | 窗口已关闭 | Window closed |
| `liveShot.windowMinimized` | 窗口已最小化，暂显示最后一帧 | Window minimized; showing last frame |
| `login.accountSwitchedRestartConfirm` | 已切换账号。本地数据按账号隔离，需重启应用加载新账号的数据。是否立即重启？ | Account switched. Local data is isolated per account. Restart the app to load the new account's data. Restart now? |
| `login.loggedOutRestartConfirm` | 已退出登录。本地数据按账号隔离，需重启应用加载未登录（本地）数据。是否立即重启？ | Signed out. Local data is isolated per account. Restart the app to load the signed-out (local) data. Restart now? |
| `login.sessionExpiredRestartConfirm` | 登录已失效。本地数据按账号隔离，请重启应用后重新登录。是否立即重启？ | Your session has expired. Local data is isolated per account. Please restart the app and sign in again. Restart now? |
| `login.switchAccount` | 切换账号 | Switch Account |
| `market.imageLoadFailed` | 图片加载失败 | Failed to load image |
| `market.pluginHtmlLoadFailed` | HTML 插件包校验失败：缺少 plugin.json 中声明的 moduleHtml 文件 | HTML plugin package validation failed: the moduleHtml file declared in plugin.json is missing |
| `market.tabAgentTools` | Agent 工具 | Agent Tools |
| `market.tabModels` | 模型 | Models |
| `modelMarket.apply` | 使用该模型 | Use this model |
| `modelMarket.applyNeedsApiKey` | 已切换到「{0}」，但该厂商还未配置 API Key，请先到 AI 设置中配置 | Switched to "{0}", but this provider has no API Key yet — configure it in AI settings first. |
| `modelMarket.applySuccess` | 已切换到「{0}」 | Switched to "{0}" |
| `modelMarket.benchmarkLabel` | 跑分 | Benchmarks |
| `modelMarket.catalogLoadFailed` | 模型目录加载失败：{0} | Failed to load model catalog: {0} |
| `modelMarket.catalogLoaded` | 已加载 {0} 个模型 | Loaded {0} models |
| `modelMarket.contextLabel` | 上下文 | Context |
| `modelMarket.filterAllProviders` | 全部厂商 | All providers |
| `modelMarket.filterAllRegions` | 全部区域 | All regions |
| `modelMarket.loading` | 正在加载模型目录… | Loading model catalog… |
| `modelMarket.moreBenchmarks` | 等 {0} 项 | and {0} more |
| `modelMarket.perMillionTokens` | 每百万 token | per 1M tokens |
| `modelMarket.priceLabel` | 价格 | Price |
| `modelMarket.regionCn` | 国内 | China |
| `modelMarket.regionIntl` | 国际 | International |
| `modelMarket.sortBenchmark` | 跑分最高 | Highest benchmark |
| `modelMarket.sortDefault` | 默认排序 | Default order |
| `modelMarket.sortPriceInput` | 输入价最低 | Lowest input price |
| `modelMarket.sortPriceOutput` | 输出价最低 | Lowest output price |
| `modelMarket.sortThroughput` | 吞吐最高 | Highest throughput |
| `modelMarket.sortTtft` | 首 token 最快 | Fastest first token |
| `modelMarket.throughputLabel` | 吞吐 | Speed |
| `modelMarket.ttftLabel` | 首 token | TTFT |
| `modelMarket.updatedAt` | 数据更新于 {0} | Data updated {0} |
| `moduleInvoke.artifactMissing` | 模块已安装但入口产物缺失：{0} | Module installed but its entry file is missing: {0} |
| `moduleInvoke.badName` | 模块或方法名不合法：{0} | Invalid module or method name: {0} |
| `moduleInvoke.badScheme` | 不是模块调用词法：{0} | Not a module invocation: {0} |
| `moduleInvoke.badSyntax` | 模块调用词法格式错误（应为 {0}<id>::<method>） | Malformed module invocation (expected {0}<id>::<method>) |
| `moduleInvoke.empty` | 调用词法为空 | Invocation is empty |
| `moduleInvoke.failed` | 模块调用失败 | Module invocation failed |
| `moduleInvoke.moduleError` | 模块返回错误：{0}（错误码 {1}）{2} | Module returned an error: {0} (code {1}) {2} |
| `moduleInvoke.notInstalled` | 模块未安装：{0} | Module not installed: {0} |
| `moduleInvoke.ok` | 模块调用成功 | Module invocation succeeded |
| `moduleInvoke.spawnFailed` | 模块进程无法启动：{0}（{1}） | Module process failed to start: {0} ({1}) |
| `moduleUi.declarationRejected` | 模块 {0} 声明的界面未通过校验（已拒绝，详见日志）。 | The UI declared by module {0} failed validation (rejected; see the log). |
| `moduleUi.notInstalled` | 模块未安装或产物缺失：{0} | Module not installed or its files are missing: {0} |
| `moduleUi.notPicked` | 未选择模块——右键本卡选择已装模块。 | No module selected — right-click this card to pick an installed module. |
| `moduleUi.waitingDeclaration` | 等待模块声明界面… | Waiting for the module to declare its UI… |
| `nativePanel.addLiveShot` | 添加截屏区域 | Add capture region |
| `nativePanel.moduleUi` | 模块卡 | Module card |
| `nativePanel.openFullAiAssistant` | 打开满血 AI 助手 | Open Full-Powered AI Assistant |
| `notes.deleteNoteConfirm` | 确定删除笔记「{0}」？此操作不可撤销。 | Delete note "{0}"? This cannot be undone. |
| `notes.detailsTitle` | 笔记 · 详情 | Note · Details |
| `onboarding.step2.body` | 鼠标悬停侧栏可浮动展开加宽，右键侧栏打开菜单 | Hover the sidebar edge to expand it; right-click to open the menu |
| `onboarding.step2.title` | 侧栏这样用 | How the sidebar works |
| `onboarding.step3.body` | 右键侧栏添加模块：网页、便签、待办、数据看板，或从插件市场安装扩展 | Right-click to add panels: web pages, notes, to-dos, dashboards—or install extensions from the plugin market |
| `onboarding.step3.title` | 装点什么 | Add something |
| `onboarding.step4.body` | 设置里可切换深浅主题与 10 套配色，侧栏宽度随时可调 | Switch light/dark themes and 10 color schemes in settings; sidebar width is adjustable anytime |
| `onboarding.step4.title` | 调成你的样子 | Make it yours |
| `settings.diagnostics` | 诊断 | Diagnostics |
| `settings.diagnosticsBundleManifest` | 诊断包内容：版本、环境、日志、插件清单 | Bundle contents: version, environment, logs, plugin list |
| `settings.diagnosticsBundleSkipped` | 以下文件被占用或超长，未收入诊断包： | The following files were skipped (in use or too large): |
| `settings.diagnosticsExport` | 导出诊断包 | Export diagnostics |
| `settings.diagnosticsExportFailed` | 导出失败：{0} | Export failed: {0} |
| `settings.diagnosticsExported` | 已导出：{0} | Exported: {0} |
| `settings.diagnosticsHint` | 报障时一键导出日志、版本、环境与插件清单 | Export logs, version, environment and plugin list when reporting a problem |
| `settings.diagnosticsKeyboardLog` | 键盘事件日志 | Keyboard event log |
| `settings.diagnosticsKeyboardLogHint` | 记录按键的 VK 键名（不含输入内容），默认开启 | Records VK key names only, never what you type (on by default) |
| `settings.diagnosticsLogLevel` | 日志级别 | Log level |
| `settings.diagnosticsLogLevelApplied` | 日志级别已切为 {0}（SIDESK_LOG_LEVEL 环境变量优先时以其为准） | Log level set to {0} (the SIDESK_LOG_LEVEL environment variable takes precedence) |
| `settings.diagnosticsLogLevelHint` | 写入 app.log 的最低级别，排查问题时调低（默认 Info） | Minimum level written to app.log; lower it when troubleshooting (default Info) |
| `settings.diagnosticsOpenLog` | 打开日志目录 | Open log folder |
| `settings.moduleAuthConfirmSupersede` | 确认接管 | Confirm supersede |
| `settings.moduleAuthConsumes` | 消费能力 | Consumes |
| `settings.moduleAuthDenied` | 已拒绝（运行时恒拒） | Denied (denied at runtime) |
| `settings.moduleAuthGrant` | 授予 | Grant |
| `settings.moduleAuthGranted` | 已授权 | Authorized |
| `settings.moduleAuthHint` | 受信任模块的能力与授权状态。模块只能经能力 API 访问宿主，授权在每次调用时刻校验。 | Capabilities and authorization of trusted modules. Modules reach the host only through the capability API, and grants are checked on every call. |
| `settings.moduleAuthOpen` | 模块授权 | Module authorization |
| `settings.moduleAuthPrefix` | 授权：{0} | Authorization: {0} |
| `settings.moduleAuthProvides` | 提供能力 | Provides |
| `settings.moduleAuthRevokeSupersede` | 撤销接管 | Revoke supersede |
| `settings.moduleAuthSaved` | 授权决定已保存：{0} | Authorization saved: {0} |
| `settings.moduleAuthSupersedeConfirmed` | 接管已确认：{0}（原提供方 {1}） | Supersede confirmed: {0} (previous provider {1}) |
| `settings.moduleAuthSupersedeRevoked` | 接管已撤销：{0} | Supersede revoked: {0} |
| `settings.moduleAuthSupersedes` | 接管声明 | Supersede claims |
| `settings.moduleAuthUndecided` | 未决（运行时恒拒） | Undecided (denied at runtime) |
| `settings.moduleAuthorization` | 模块与授权 | Modules & authorization |
| `settings.moduleCapabilities` | 声明能力：{0} | Declared capabilities: {0} |
| `settings.moduleDirEmpty` | 暂无第三方模块 | No third-party modules |
| `settings.moduleImport` | 导入模块 | Import module |
| `settings.moduleImportFailed` | 模块导入失败：{0} | Module install failed: {0} |
| `settings.moduleImportOk` | 模块导入成功：{0} | Module installed: {0} |
| `settings.modulePickTitle` | 选择模块包 | Select module package |
| `settings.moduleSectionHint` | 从 zip 包安装第三方模块；安装前会列出它声明的能力。 | Install third-party modules from a zip package; the capabilities it declares are listed before install. |
| `settings.moduleSectionTitle` | 第三方模块 | Third-party modules |
| `settings.moduleUninstallConfirm` | 确认卸载模块「{0}」？ | Uninstall module "{0}"? |
| `settings.moduleUninstallHint` | 卸载后其授权记账一并抹除；重装不会继承旧授权。 | Uninstalling also clears its authorization record; reinstalling will not inherit the old grant. |
| `settings.moduleUninstalled` | 模块已卸载 | Module uninstalled |
| `settings.moduleZipFilter` | 模块包 (*.zip)\|*.zip | Module package (*.zip)\|*.zip |
| `settings.noNotes` | 暂无笔记 | No notes |
| `settings.noNotesAdd` | 暂无笔记。可在侧边栏添加「笔记」卡片创建。 | No notes. Add the "Notes" card in the sidebar to create one. |
| `settings.pluginSettings` | 插件设置 | Plugin Settings |
| `settings.pluginSettingsHint` | 打开该插件的 HTML 设置页 | Open this plugin's HTML settings page |
| `settings.s3AccessKeyId` | Access Key ID | Access Key ID |
| `settings.s3Bucket` | S3 存储桶 | Bucket |
| `settings.s3Endpoint` | S3 服务端点 | Endpoint |
| `settings.s3Prefix` | 存储根前缀（可选） | Root prefix (optional) |
| `settings.s3Region` | S3 区域 | Region |
| `settings.s3SecretKey` | Secret Access Key | Secret Access Key |
| `settings.s3SessionToken` | 会话令牌（可选） | Session token (optional) |
| `settings.voiceEngine` | 识别引擎 | Recognition engine |
| `settings.voiceEngineAuto` | 自动（推荐） | Auto (recommended) |
| `settings.voiceEngineSapi` | 系统语音 | System speech |
| `settings.voiceEngineWhisper` | 本地 Whisper | Local Whisper |
| `settings.voiceInjectMaxRetract` | 回改上限（退格数） | Max retract (backspaces) |
| `settings.voiceOutputHint` | 松手后粘贴：识别文字实时显示在浮动窗，松开热键才粘贴到焦点位置。边说边打字：文字边说边直接打进当前输入框（微信式），说话中途改口会自动回退重打；目标应用无法接收按键时（如以管理员权限运行）自动降级为松手后粘贴。 | Paste on release: recognized text shows live in the floating panel and is pasted to the focused field only when you release the hotkey. Type as you speak: text is typed straight into the focused input as you talk (WeChat style); if you change your mind mid-sentence it retracts and retypes. Falls back to paste-on-release if the target app rejects synthetic keystrokes (e.g. it runs elevated). |
| `settings.voiceOutputInject` | 边说边打字（微信式） | Type as you speak (WeChat style) |
| `settings.voiceOutputMode` | 出字位置 | Text output |
| `settings.voiceOutputPaste` | 松手后粘贴（默认） | Paste on release (default) |
| `settings.webdavPassword` | WebDAV 密码 | Password |
| `settings.webdavUrl` | WebDAV 服务器地址 | Server address |
| `settings.webdavUser` | WebDAV 用户名 | Username |
| `sticky.pasteImageFailed` | 图片插入失败，请重试 | Failed to insert image. Please try again. |
| `sticky.searchClear` | 清除搜索 | Clear search |
| `sticky.searchNoMatch` | 没有匹配的便签 | No matching notes |
| `sticky.searchPlaceholder` | 搜索便签… | Search notes… |
| `voice.polishText` | 整理文字 | Tidy up text |

## zh-TW（145 条）

| 语义键 | 中文原文 | 英文 |
|---|---|---|
| `agent.install.body` | 将执行：{0} | Will run: {0} |
| `agent.install.claude` | 安装 Claude Code（npm -g） | Install Claude Code (npm -g) |
| `agent.install.done` | 安装完成，重发一次任务即可使用 | Installed — send the task again to use it |
| `agent.install.failed` | 安装失败（退出码 {0}）：{1} | Install failed (exit {0}): {1} |
| `agent.install.noNpm` | 未找到 npm：请先安装 Node.js（npm 随附），再重试 | npm not found: install Node.js first (npm ships with it), then retry |
| `agent.install.running` | 正在安装 {0}… | Installing {0}… |
| `agentMarket.catalogLoadFailed` | 工具目录加载失败：{0} | Tool catalog failed to load: {0} |
| `agentMarket.catalogLoaded` | 已加载 {0} 个工具 | Loaded {0} tools |
| `agentMarket.confirmInstallBody` | 将执行以下命令： {0} | The following command will be run: {0} |
| `agentMarket.confirmInstallTitle` | 确认安装 | Confirm install |
| `agentMarket.gatewayReady` | 已接入 | Connected |
| `agentMarket.homepage` | 官网 | Homepage |
| `agentMarket.installSuccess` | 安装成功：{0} | Installed: {0} |
| `agentMarket.installed` | 已安装 | Installed |
| `agentMarket.loading` | 正在加载工具目录… | Loading tool catalog… |
| `agentMarket.noNpm` | 未找到 npm，请先安装 Node.js | npm not found; please install Node.js first |
| `agentMarket.openHomepage` | 查看官网 | Visit homepage |
| `common.copySuffix` | {0} 副本 | {0} (Copy) |
| `common.hideAllModuleFrames` | 全部隐藏卡片外框 | Hide all card frames |
| `common.todoItem` | 待办项 | To-do item |
| `login.accountSwitchedRestartConfirm` | 已切换账号。本地数据按账号隔离，需重启应用加载新账号的数据。是否立即重启？ | Account switched. Local data is isolated per account. Restart the app to load the new account's data. Restart now? |
| `login.loggedOutRestartConfirm` | 已退出登录。本地数据按账号隔离，需重启应用加载未登录（本地）数据。是否立即重启？ | Signed out. Local data is isolated per account. Restart the app to load the signed-out (local) data. Restart now? |
| `login.sessionExpiredRestartConfirm` | 登录已失效。本地数据按账号隔离，请重启应用后重新登录。是否立即重启？ | Your session has expired. Local data is isolated per account. Please restart the app and sign in again. Restart now? |
| `login.switchAccount` | 切换账号 | Switch Account |
| `market.imageLoadFailed` | 图片加载失败 | Failed to load image |
| `market.pluginHtmlLoadFailed` | HTML 插件包校验失败：缺少 plugin.json 中声明的 moduleHtml 文件 | HTML plugin package validation failed: the moduleHtml file declared in plugin.json is missing |
| `market.tabAgentTools` | Agent 工具 | Agent Tools |
| `market.tabModels` | 模型 | Models |
| `modelMarket.apply` | 使用该模型 | Use this model |
| `modelMarket.applyNeedsApiKey` | 已切换到「{0}」，但该厂商还未配置 API Key，请先到 AI 设置中配置 | Switched to "{0}", but this provider has no API Key yet — configure it in AI settings first. |
| `modelMarket.applySuccess` | 已切换到「{0}」 | Switched to "{0}" |
| `modelMarket.benchmarkLabel` | 跑分 | Benchmarks |
| `modelMarket.catalogLoadFailed` | 模型目录加载失败：{0} | Failed to load model catalog: {0} |
| `modelMarket.catalogLoaded` | 已加载 {0} 个模型 | Loaded {0} models |
| `modelMarket.contextLabel` | 上下文 | Context |
| `modelMarket.filterAllProviders` | 全部厂商 | All providers |
| `modelMarket.filterAllRegions` | 全部区域 | All regions |
| `modelMarket.loading` | 正在加载模型目录… | Loading model catalog… |
| `modelMarket.moreBenchmarks` | 等 {0} 项 | and {0} more |
| `modelMarket.perMillionTokens` | 每百万 token | per 1M tokens |
| `modelMarket.priceLabel` | 价格 | Price |
| `modelMarket.regionCn` | 国内 | China |
| `modelMarket.regionIntl` | 国际 | International |
| `modelMarket.sortBenchmark` | 跑分最高 | Highest benchmark |
| `modelMarket.sortDefault` | 默认排序 | Default order |
| `modelMarket.sortPriceInput` | 输入价最低 | Lowest input price |
| `modelMarket.sortPriceOutput` | 输出价最低 | Lowest output price |
| `modelMarket.sortThroughput` | 吞吐最高 | Highest throughput |
| `modelMarket.sortTtft` | 首 token 最快 | Fastest first token |
| `modelMarket.throughputLabel` | 吞吐 | Speed |
| `modelMarket.ttftLabel` | 首 token | TTFT |
| `modelMarket.updatedAt` | 数据更新于 {0} | Data updated {0} |
| `moduleInvoke.artifactMissing` | 模块已安装但入口产物缺失：{0} | Module installed but its entry file is missing: {0} |
| `moduleInvoke.badName` | 模块或方法名不合法：{0} | Invalid module or method name: {0} |
| `moduleInvoke.badScheme` | 不是模块调用词法：{0} | Not a module invocation: {0} |
| `moduleInvoke.badSyntax` | 模块调用词法格式错误（应为 {0}<id>::<method>） | Malformed module invocation (expected {0}<id>::<method>) |
| `moduleInvoke.empty` | 调用词法为空 | Invocation is empty |
| `moduleInvoke.failed` | 模块调用失败 | Module invocation failed |
| `moduleInvoke.moduleError` | 模块返回错误：{0}（错误码 {1}）{2} | Module returned an error: {0} (code {1}) {2} |
| `moduleInvoke.notInstalled` | 模块未安装：{0} | Module not installed: {0} |
| `moduleInvoke.ok` | 模块调用成功 | Module invocation succeeded |
| `moduleInvoke.spawnFailed` | 模块进程无法启动：{0}（{1}） | Module process failed to start: {0} ({1}) |
| `moduleUi.declarationRejected` | 模块 {0} 声明的界面未通过校验（已拒绝，详见日志）。 | The UI declared by module {0} failed validation (rejected; see the log). |
| `moduleUi.notInstalled` | 模块未安装或产物缺失：{0} | Module not installed or its files are missing: {0} |
| `moduleUi.notPicked` | 未选择模块——右键本卡选择已装模块。 | No module selected — right-click this card to pick an installed module. |
| `moduleUi.waitingDeclaration` | 等待模块声明界面… | Waiting for the module to declare its UI… |
| `nativePanel.moduleUi` | 模块卡 | Module card |
| `nativePanel.openFullAiAssistant` | 打开满血 AI 助手 | Open Full-Powered AI Assistant |
| `notes.deleteNoteConfirm` | 确定删除笔记「{0}」？此操作不可撤销。 | Delete note "{0}"? This cannot be undone. |
| `notes.detailsTitle` | 笔记 · 详情 | Note · Details |
| `onboarding.step2.body` | 鼠标悬停侧栏可浮动展开加宽，右键侧栏打开菜单 | Hover the sidebar edge to expand it; right-click to open the menu |
| `onboarding.step2.title` | 侧栏这样用 | How the sidebar works |
| `onboarding.step3.body` | 右键侧栏添加模块：网页、便签、待办、数据看板，或从插件市场安装扩展 | Right-click to add panels: web pages, notes, to-dos, dashboards—or install extensions from the plugin market |
| `onboarding.step3.title` | 装点什么 | Add something |
| `onboarding.step4.body` | 设置里可切换深浅主题与 10 套配色，侧栏宽度随时可调 | Switch light/dark themes and 10 color schemes in settings; sidebar width is adjustable anytime |
| `onboarding.step4.title` | 调成你的样子 | Make it yours |
| `settings.diagnostics` | 诊断 | Diagnostics |
| `settings.diagnosticsBundleManifest` | 诊断包内容：版本、环境、日志、插件清单 | Bundle contents: version, environment, logs, plugin list |
| `settings.diagnosticsBundleSkipped` | 以下文件被占用或超长，未收入诊断包： | The following files were skipped (in use or too large): |
| `settings.diagnosticsExport` | 导出诊断包 | Export diagnostics |
| `settings.diagnosticsExportFailed` | 导出失败：{0} | Export failed: {0} |
| `settings.diagnosticsExported` | 已导出：{0} | Exported: {0} |
| `settings.diagnosticsHint` | 报障时一键导出日志、版本、环境与插件清单 | Export logs, version, environment and plugin list when reporting a problem |
| `settings.diagnosticsKeyboardLog` | 键盘事件日志 | Keyboard event log |
| `settings.diagnosticsKeyboardLogHint` | 记录按键的 VK 键名（不含输入内容），默认开启 | Records VK key names only, never what you type (on by default) |
| `settings.diagnosticsLogLevel` | 日志级别 | Log level |
| `settings.diagnosticsLogLevelApplied` | 日志级别已切为 {0}（SIDESK_LOG_LEVEL 环境变量优先时以其为准） | Log level set to {0} (the SIDESK_LOG_LEVEL environment variable takes precedence) |
| `settings.diagnosticsLogLevelHint` | 写入 app.log 的最低级别，排查问题时调低（默认 Info） | Minimum level written to app.log; lower it when troubleshooting (default Info) |
| `settings.diagnosticsOpenLog` | 打开日志目录 | Open log folder |
| `settings.moduleAuthConfirmSupersede` | 确认接管 | Confirm supersede |
| `settings.moduleAuthConsumes` | 消费能力 | Consumes |
| `settings.moduleAuthDenied` | 已拒绝（运行时恒拒） | Denied (denied at runtime) |
| `settings.moduleAuthGrant` | 授予 | Grant |
| `settings.moduleAuthGranted` | 已授权 | Authorized |
| `settings.moduleAuthHint` | 受信任模块的能力与授权状态。模块只能经能力 API 访问宿主，授权在每次调用时刻校验。 | Capabilities and authorization of trusted modules. Modules reach the host only through the capability API, and grants are checked on every call. |
| `settings.moduleAuthOpen` | 模块授权 | Module authorization |
| `settings.moduleAuthPrefix` | 授权：{0} | Authorization: {0} |
| `settings.moduleAuthProvides` | 提供能力 | Provides |
| `settings.moduleAuthRevokeSupersede` | 撤销接管 | Revoke supersede |
| `settings.moduleAuthSaved` | 授权决定已保存：{0} | Authorization saved: {0} |
| `settings.moduleAuthSupersedeConfirmed` | 接管已确认：{0}（原提供方 {1}） | Supersede confirmed: {0} (previous provider {1}) |
| `settings.moduleAuthSupersedeRevoked` | 接管已撤销：{0} | Supersede revoked: {0} |
| `settings.moduleAuthSupersedes` | 接管声明 | Supersede claims |
| `settings.moduleAuthUndecided` | 未决（运行时恒拒） | Undecided (denied at runtime) |
| `settings.moduleAuthorization` | 模块与授权 | Modules & authorization |
| `settings.moduleCapabilities` | 声明能力：{0} | Declared capabilities: {0} |
| `settings.moduleDirEmpty` | 暂无第三方模块 | No third-party modules |
| `settings.moduleImport` | 导入模块 | Import module |
| `settings.moduleImportFailed` | 模块导入失败：{0} | Module install failed: {0} |
| `settings.moduleImportOk` | 模块导入成功：{0} | Module installed: {0} |
| `settings.modulePickTitle` | 选择模块包 | Select module package |
| `settings.moduleSectionHint` | 从 zip 包安装第三方模块；安装前会列出它声明的能力。 | Install third-party modules from a zip package; the capabilities it declares are listed before install. |
| `settings.moduleSectionTitle` | 第三方模块 | Third-party modules |
| `settings.moduleUninstallConfirm` | 确认卸载模块「{0}」？ | Uninstall module "{0}"? |
| `settings.moduleUninstallHint` | 卸载后其授权记账一并抹除；重装不会继承旧授权。 | Uninstalling also clears its authorization record; reinstalling will not inherit the old grant. |
| `settings.moduleUninstalled` | 模块已卸载 | Module uninstalled |
| `settings.moduleZipFilter` | 模块包 (*.zip)\|*.zip | Module package (*.zip)\|*.zip |
| `settings.noNotes` | 暂无笔记 | No notes |
| `settings.noNotesAdd` | 暂无笔记。可在侧边栏添加「笔记」卡片创建。 | No notes. Add the "Notes" card in the sidebar to create one. |
| `settings.pluginSettings` | 插件设置 | Plugin Settings |
| `settings.pluginSettingsHint` | 打开该插件的 HTML 设置页 | Open this plugin's HTML settings page |
| `settings.s3AccessKeyId` | Access Key ID | Access Key ID |
| `settings.s3Bucket` | S3 存储桶 | Bucket |
| `settings.s3Endpoint` | S3 服务端点 | Endpoint |
| `settings.s3Prefix` | 存储根前缀（可选） | Root prefix (optional) |
| `settings.s3Region` | S3 区域 | Region |
| `settings.s3SecretKey` | Secret Access Key | Secret Access Key |
| `settings.s3SessionToken` | 会话令牌（可选） | Session token (optional) |
| `settings.voiceEngine` | 识别引擎 | Recognition engine |
| `settings.voiceEngineAuto` | 自动（推荐） | Auto (recommended) |
| `settings.voiceEngineSapi` | 系统语音 | System speech |
| `settings.voiceEngineWhisper` | 本地 Whisper | Local Whisper |
| `settings.voiceInjectMaxRetract` | 回改上限（退格数） | Max retract (backspaces) |
| `settings.voiceOutputHint` | 松手后粘贴：识别文字实时显示在浮动窗，松开热键才粘贴到焦点位置。边说边打字：文字边说边直接打进当前输入框（微信式），说话中途改口会自动回退重打；目标应用无法接收按键时（如以管理员权限运行）自动降级为松手后粘贴。 | Paste on release: recognized text shows live in the floating panel and is pasted to the focused field only when you release the hotkey. Type as you speak: text is typed straight into the focused input as you talk (WeChat style); if you change your mind mid-sentence it retracts and retypes. Falls back to paste-on-release if the target app rejects synthetic keystrokes (e.g. it runs elevated). |
| `settings.voiceOutputInject` | 边说边打字（微信式） | Type as you speak (WeChat style) |
| `settings.voiceOutputMode` | 出字位置 | Text output |
| `settings.voiceOutputPaste` | 松手后粘贴（默认） | Paste on release (default) |
| `settings.webdavPassword` | WebDAV 密码 | Password |
| `settings.webdavUrl` | WebDAV 服务器地址 | Server address |
| `settings.webdavUser` | WebDAV 用户名 | Username |
| `sticky.pasteImageFailed` | 图片插入失败，请重试 | Failed to insert image. Please try again. |
| `sticky.searchClear` | 清除搜索 | Clear search |
| `sticky.searchNoMatch` | 没有匹配的便签 | No matching notes |
| `sticky.searchPlaceholder` | 搜索便签… | Search notes… |
| `voice.polishText` | 整理文字 | Tidy up text |

