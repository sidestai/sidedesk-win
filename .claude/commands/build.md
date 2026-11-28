---
description: 构建主工程并汇总错误/警告
---

构建 SideDesk：

```
dotnet build SideDesk.slnx -c Debug
```

- 0 错误即成功；既有 ~529 个警告属基线，只报告**新增**警告
- 若涉及国际版，追加 `dotnet build src/SideDesk/SideDesk.csproj -p:ApiRegion=en`
- 构建说明见 docs/build.md
