# docs/ 索引

单文件单主题，按需加载；技术文档彼此不交叉引用，统一从这里出发。**例外**：末尾两份产品文档按分工互相引用，详见各自开头的「文档定位」小节。

英文文档入口：[en/INDEX.md](en/INDEX.md)（中文版为单一事实源，英文版跟随式翻译；全部主题文档与 ADR 均有英文版，CHANGELOG 仅中文）。

| 文档 | 主题 | 何时读 |
|---|---|---|
| [architecture.md](architecture.md)（[英](en/architecture.md)） | 分层结构、数据流、插件管线、i18n 管线 | 改架构、理清模块边界 |
| [backend-framework-audit.md](backend-framework-audit.md)（[英](en/backend-framework-audit.md)） | 后端框架化候选清单：可测信号、逐个能力体检、建议批次 | 决定"哪块业务该被微屏自己的后端框架收编" |
| [build.md](build.md)（[英](en/build.md)） | 构建命令、ApiRegion 开关、插件构建、vpk 打包 | 构建失败、发版 |
| [i18n.md](i18n.md)（[英](en/i18n.md)） | 多语言全流程：键命名/词典生成/校验/回退链 | 改任何用户可见文案 |
| [plugins.md](plugins.md)（[英](en/plugins.md)） | 插件系统：native DLL + HTML 双模式、工程规范 | 写插件、改插件宿主 |
| [html-plugin-spec.md](html-plugin-spec.md)（[英](en/html-plugin-spec.md)） | HTML 插件规范全文（apiVersion 1） | 开发 HTML 插件 |
| [module-tool-guide.md](module-tool-guide.md)（英待补） | 第三方 sidecar 模块 `tool` 挂载形态对接说明（发给外部模块作者） | 编写或对接 sidecar 模块的工具面板 |
| [module-window-protocol.md](module-window-protocol.md)（英待补） | 模块窗口激活协议（`ui.lifecycle`/`ui.open`/`ui.close` 帧族 + 单实例 + 深度链接） | 对接已加载模块的窗口开/关/聚焦 |
| [workflow.md](workflow.md)（[英](en/workflow.md)） | 开发飞轮：issue→分支→测试→CI→合并全流程、PR 自查单、GitHub 使用规范（标签 / 里程碑 / 评审） | 开始任何工作之前 |
| [conventions.md](conventions.md)（[英](en/conventions.md)） | 代码风格、命名、日志、提交规范 | 写任何代码之前 |
| [issue-dedup.md](issue-dedup.md)（[英](en/issue-dedup.md)） | issue 查重：向量相似度判重、四种入口、后端与阈值标定 | 建/改 issue 流程、调查重阈值 |
| [issue-triage-2026-10-10.md](issue-triage-2026-10-10.md)（[英](en/issue-triage-2026-10-10.md)） | open issue 盘点与实现计划（**快照**，非长期维护） | 排批次计划、核对 issue↔PR 对应关系 |
| [issue-triage-2026-10-11.md](issue-triage-2026-10-11.md)（[英](en/issue-triage-2026-10-11.md)） | open issue 盘点与实现计划（**快照**，非长期维护；**最新一轮**） | 排批次计划、核对 issue↔PR 对应关系 |
| [ui-componentization.md](ui-componentization.md)（[英](en/ui-componentization.md)） | UI 组件化：ViewModel/XAML 分工、代码落点、对话框、绑定与 i18n 写法 | 写或改任何界面之前 |
| [markdown-preview.md](markdown-preview.md)（[英](en/markdown-preview.md)） | 便签 Markdown 渲染管线、随包前端库（mermaid/KaTeX/Prism）取用与契约 | 改便签预览 / Markdown 渲染 |
| [wasm-sandbox.md](wasm-sandbox.md)（[英](en/wasm-sandbox.md)） | WASM 沙箱、不可信模块、统一契约 `IModuleRuntime` 与运行时池 | 改 WASM / 不可信模块 |
| [observability.md](observability.md)（[英](en/observability.md)） | 日志通道、RuntimeLog 用法、埋点 | 写日志/排查问题 |
| [voice-wechat-gap.md](voice-wechat-gap.md)（[英](en/voice-wechat-gap.md)） | 语音与微信链路差距分析 | 语音/微信相关改动 |
| [voice-ab-wechat.md](voice-ab-wechat.md)（[英](en/voice-ab-wechat.md)） | 语音 A/B 与微信对比实测 | 语音效果对比 |
| [voice-wasapi-capture-eval.md](voice-wasapi-capture-eval.md)（[英](en/voice-wasapi-capture-eval.md)） | WASAPI 采集链路评估 | 改语音采集 |
| [wechat-voice-local-flow.md](wechat-voice-local-flow.md)（[英](en/wechat-voice-local-flow.md)） | 微信语音本地流程 | 微信语音相关 |
| [wechat-voice-pipeline.md](wechat-voice-pipeline.md)（[英](en/wechat-voice-pipeline.md)） | 微信语音管线设计 | 微信语音管线改动 |
| [registry.md](registry.md)（[英](en/registry.md)） + [registry.json](registry.json) | 代码对象注册表：新对象登记流程与 AI 感知入口 | 新增 设置项/服务类/日志分类/环境资源 时 |
| [domains.md](domains.md) + [domains.json](domains.json) | 领域清单：单一职责/耦合度量（领域扇出棘轮）的共同单源 | 被扇出门禁拦下 / 调整领域划分 / AI 职责聚类审查 |
| [file-map.md](file-map.md)（[英](en/file-map.md)） | 巨型文件导航、功能入口速查 | 找代码位置 |
| [../CHANGELOG.md](../CHANGELOG.md) | 更新日志：按里程碑组织的版本迭代记录 | 查某个阶段做过什么、发包前补条目 |
| [decisions/](decisions/)（[英](en/decisions/)） | ADR 架构决策记录 | 想知道"为什么这么做" |
| [product-and-developer-docs.md](product-and-developer-docs.md)（[英](en/product-and-developer-docs.md)） | 产品 + 开发者参考：产品形态、组件数据模型、对外 API、插件/后端/构建约定 | 了解产品全貌、对接与二次开发 |
| [user-manual.md](user-manual.md)（[英](en/user-manual.md)） | 面向用户的使用手册：安装、界面、模块逐步操作、设置、FAQ（配截图） | 日常怎么用 |
