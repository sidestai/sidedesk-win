# 多语言工作流（新增/修改用户可见文案时生效）

- 新文案先定语义键：`{域}.{区域}.{语义}`，小写驼峰点分层最多 4 层（如 `settings.apiKey.deleteConfirm`）
- 流程：`tools/i18n/keymap.json` 加 `中文原文→语义键` 映射 → 跑 `gen-dicts.ps1` 重建词典 → 非英译文写入 `translations-override.json` 再跑一次 → `check-i18n.ps1` 校验
- C# 用 `Lang.T("键")` / `Lang.TF("键", args)`；XAML 用 `{l:T 键}`
- 例外（不接入翻译）：日志、协议固定文本、用户数据默认值/匹配标识（详见 docs/i18n.md）
- `langs/_legacy.json` 永久保留（插件市场旧键兼容），任何情况下不删除
- 占位符 `{0}` `{1}` 各语言必须一致
