#!/usr/bin/env bash
# 在 Linux 自托管 runner 上用 Wine 执行 `dotnet`（Windows 版）。
#
# 为什么需要：本项目的测试项目是 `net10.0-windows` + `UseWPF`，**运行**需要
# `Microsoft.WindowsDesktop.App` 运行时，而微软不发布 Linux 版（dotnet/runtime#94078）。
# 编译能在 Linux 上做（`EnableWindowsTargeting`），运行不行 —— 故在 Wine 里跑
# **Windows 版 .NET SDK**。
#
# 用法（从仓库根执行，相对路径参数会自动转成 Wine 的 Z: 路径）：
#   .github/scripts/run-wine.sh test SideDesk.slnx -c Debug --filter "Category!=Integration"
#   .github/scripts/run-wine.sh build SideDesk.slnx -c Release --nologo
#
# 适用范围：`Category!=Integration`（实测 1826/1828）。
# **不适用** `Category=Integration` —— 那批要真 WPF 运行时语义（Dispatcher/STA/
# 绑定/全局键盘钩子），Wine 下 118/143，故单独放在 Windows 自托管 job。
#
# ── 三个必须保留的细节（少一个都会以极难反查的方式失败）──────────────
# 1. **必须在 pty 下运行**：PowerShell 的 ConsoleHost 需要控制台。纯管道下
#    `ConsoleHost.CreateSingletonInstance()` 抛 HostException、被 PowerShell 自己
#    catch 掉，随后解引用 null → FailFast；症状是「侧车子进程莫名 Exited」。
#    故用 `script -qec` 给一个伪终端。测试里用 `powershell.exe` 当假侧车，缺了这条必挂。
# 2. **NUGET_PACKAGES 指向宿主机的 Linux 缓存**（经 Wine 的 Z: 映射）：包跨平台，
#    省掉约 1.8GB 重复下载。自托管 runner 的本地缓存本来就持久，不该再用 actions/cache。
# 3. **WINEFSYNC/WINEESYNC=1**：实测全量重编 40s → 29s（−28%）。
set -euo pipefail

REPO_DIR="${REPO_DIR:-$PWD}"
WINEPREFIX="${CI_WINEPREFIX:-/home/wangyi/.wine-ci}"
WINE="${CI_WINE:-/home/wangyi/wine-mr11700/bin/wine}"
NUGET_HOST_DIR="${NUGET_HOST_DIR:-$HOME/.nuget/packages}"

[ -x "$WINE" ] || { echo "::error::找不到打过补丁的 Wine：$WINE（见 docs 的 Wine 环境搭建）"; exit 1; }
[ -d "$WINEPREFIX/drive_c" ] || { echo "::error::找不到 Wine prefix：$WINEPREFIX"; exit 1; }
[ $# -ge 1 ] || { echo "用法: $0 <dotnet 子命令与参数…>"; exit 2; }

REPO_WIN="Z:$(printf '%s' "$REPO_DIR" | tr '/' '\\')"
NUGET_WIN="Z:$(printf '%s' "$NUGET_HOST_DIR" | tr '/' '\\')"

# 把 .slnx/.csproj 参数转成 Wine 的 Windows 路径（其余参数原样）
win_args=()
for a in "$@"; do
  case "$a" in
    *.slnx|*.csproj) win_args+=("$REPO_WIN\\$(printf '%s' "$a" | tr '/' '\\')") ;;
    *)               win_args+=("$a") ;;
  esac
done

inner=$(mktemp); trap 'rm -f "$inner"' EXIT
{
  echo '#!/usr/bin/env bash'
  echo "export WINEPREFIX='$WINEPREFIX'"
  echo 'export WINEDEBUG=-all'
  echo 'export WINEFSYNC=1 WINEESYNC=1'
  echo "export NUGET_PACKAGES='$NUGET_WIN'"
  echo 'unset WINEDLLOVERRIDES'
  printf "exec '%s' 'C:\\Program Files\\dotnet\\dotnet.exe'" "$WINE"
  for a in "${win_args[@]}"; do printf ' %q' "$a"; done
  echo
} > "$inner"
chmod +x "$inner"

# 用 `script` 给出伪终端（见上面细节 1）
exec script -qec "$inner" /dev/null
