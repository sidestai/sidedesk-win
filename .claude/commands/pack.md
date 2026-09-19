---
description: vpk 打包命令模板（Velopack 增量更新包）
---

参数：$ARGUMENTS = 发布目录（Release 产物所在），缺省提示用户提供。

1. 从发布目录的 `SideDesk.exe` 读 FileVersion，取前三段作 packVersion（SemVer，粒度到天）：

```powershell
$exe = "<发布目录>\bin\Release\net10.0-windows10.0.19041\SideDesk.exe"
$vi = [System.Diagnostics.FileVersionInfo]::GetVersionInfo($exe)
$packVer = "$($vi.FileMajorPart).$($vi.FileMinorPart).$($vi.FileBuildPart)"
```

2. 生成更新包：

```powershell
vpk pack --packId com.desktxp.sidedesk `
  --packDir <发布目录>\bin\Release\net10.0-windows10.0.19041 `
  --mainExe SideDesk.exe --shortcuts None `
  --outputDir <发布目录>\bin\updates `
  --exclude ".*\.pdb$|.*/logs/.*|.*\.xml$" `
  --packVersion $packVer
```

注意：签名 `--signParams` 按发布环境配置，勿写入仓库。完整说明见 docs/build.md。
