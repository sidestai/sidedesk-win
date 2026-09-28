# tools/wetext —— 重建 `resources/itn/wetext_processor_c.dll` 的配方

「整理文字」的中文 ITN 原生库是**自建**的（上游不发 Windows 二进制）。
本目录是**可复现的重建配方**，与 `src/SideDesk/resources/itn/VENDOR.md` 配套。

> ⚠️ **先读 `VENDOR.md` 的「已知边界」**：这个规则 FST 会把常用词一起改掉
> （`一直` → `1直`、`十分` → `10分`、`第一` → `第1`）。**重建之前先确认是不是真的要发布它。**

## 上游

| | |
|---|---|
| 仓库 | https://github.com/wenet-e2e/WeTextProcessing |
| commit | `039007e6b819bd40c4c4a0644f3939da1da47e44` |
| 许可证 | Apache-2.0 |

## 构建

```bat
:: 一次性：拉源码到 Windows 可见路径（WSL 路径 Windows 侧看不到）
git clone https://github.com/wenet-e2e/WeTextProcessing.git C:\Users\<you>\wetext-src
:: 应用补丁（见下）
cd C:\Users\<you>
build-wetext.bat
```

产物：`C:\Users\<you>\wetext-build\processor\Release\wetext_processor_c.dll`

依赖（OpenFST / glog / gflags）由 CMake 的 `FetchContent` 在 **configure 阶段联网拉取**，
版本与 SHA256 都钉在上游 `runtime/cmake/*.cmake` 里，**不需自己准备**。
首次构建约 2–4 分钟（OpenFST 只编核心，`HAVE_*` 全 OFF）。

## 需要打的三处补丁（`patches/0001-msvc-portability.patch`）

**上游 README 的 Windows 构建命令今天跑不通**，三处都是 MSVC 可移植性问题，
不是本项目引入的缺陷：

| 现象 | 原因 | 修法 |
|---|---|---|
| `cl : error D8021: 无效的数值参数"/Wextra"` | `runtime/CMakeLists.txt` 无条件 `-Wall -Wextra`，CMake 原样转发给 cl | MSVC 分支改用 `/W3` |
| `randgen.h(369): error C2760/C3878 语法错误` | `windows.h` 把 `min`/`max` 定义成宏，撞上 `std::numeric_limits<...>::max()` | `/DNOMINMAX` |
| `signed-log-weight.h(132): error C3861: "M_LN2" 找不到标识符` | MSVC 的 `math.h` 默认不暴露 `M_LN2`/`M_PI` | `/D_USE_MATH_DEFINES` |

三处都收敛在同一个 `if(MSVC)` 分支里，升级上游时只需重新贴一次。

## FST 规则文件（**不在源码里**）

上游把它们放在 release 资产，不随源码：

```bash
curl -LO https://github.com/wenet-e2e/WeTextProcessing/releases/download/WeTextProcessing/zh_itn_tagger.fst
curl -LO https://github.com/wenet-e2e/WeTextProcessing/releases/download/WeTextProcessing/zh_itn_verbalizer.fst
```

**文件名不能改**：原生侧按子串 `zh_itn_` 决定解析类型，改名会让它 `LOG(FATAL)` → `abort()`。

## 产物校验（与 VENDOR.md 对照）

```
6c511ef7d907dc10...  wetext_processor_c.dll
ae9f5389aa65c1d2...  zh_itn_tagger.fst
6aead1b68211a2bb...  zh_itn_verbalizer.fst
```

DLL 的运行时依赖只有 MSVC 运行库 + `KERNEL32` + `dbghelp`；
glog / gflags / OpenFST **全部静态链入**，无需额外随包 DLL。

## 冒烟测试

见 `smoke.ps1`：加载 DLL，对一组中英数字短语跑 `wetext_normalize`，
打印 `输入 => 输出`。**纯 ASCII 源码**（BOM-less 的 .ps1 里有非 ASCII 会被 PowerShell 5.1
按 OEM 码页读，字符串字面量全废），中文测试语料放 UTF-8 数据文件，结果写 UTF-8 文件。
