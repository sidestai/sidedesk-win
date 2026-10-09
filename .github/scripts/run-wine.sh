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
# ── 五个必须保留的细节（少一个都会以极难反查的方式失败）──────────────
# 1. **必须在 pty 下运行**：PowerShell 的 ConsoleHost 需要控制台。纯管道下
#    `ConsoleHost.CreateSingletonInstance()` 抛 HostException、被 PowerShell 自己
#    catch 掉，随后解引用 null → FailFast；症状是「侧车子进程莫名 Exited」。
#    故用 `script -qec` 给一个伪终端。测试里用 `powershell.exe` 当假侧车，缺了这条必挂。
# 2. **输出重定向到文件、事后再回显**：`script` 的 pty 会丢尾部的输出，而 vstest 的
#    汇总行（`已通过! - 失败: N …`）恰好在最后 —— 实测在 CI 上就是这样丢的：
#    编译完成后**一行测试输出都没有**，只剩 `Process completed with exit code 1`，
#    完全无法判断是挂了还是测试真失败。落盘后即使 pty 丢尾也不影响取证。
#    （pty 仍是必须的：控制台来自「控制终端」，与 stdout 指向哪里无关 —— 已实测。）
# 3. **清掉宿主环境里的 .NET 变量**：runner 的 systemd 环境带着
#    `DOTNET_ROOT=/home/wangyi/.dotnet`（**Linux** 路径）。它会被 Wine 里的
#    `dotnet.exe` 读到，去解析一个不存在的运行时 —— 实测同一套测试从 7s 拖到 27s。
# 4. **WINEFSYNC/WINEESYNC=1**：实测全量重编 40s → 29s（−28%）。
set -euo pipefail

REPO_DIR="${REPO_DIR:-$PWD}"
WINEPREFIX="${CI_WINEPREFIX:-/home/wangyi/.wine-ci}"
WINE="${CI_WINE:-/home/wangyi/wine-mr11700/bin/wine}"
NUGET_HOST_DIR="${NUGET_HOST_DIR:-$HOME/.nuget/packages}"
DOTNET_LOG="${CI_DOTNET_LOG:-/tmp/wine-ci-dotnet.log}"

[ -x "$WINE" ] || { echo "::error::找不到打过补丁的 Wine：$WINE"; exit 1; }
[ -d "$WINEPREFIX/drive_c" ] || { echo "::error::找不到 Wine prefix：$WINEPREFIX"; exit 1; }
[ $# -ge 1 ] || { echo "用法: $0 <dotnet 子命令与参数…>"; exit 2; }

# ── 细节 5：必须有显示，否则用 Xvfb 兜底 ─────────────────────────────
# Wine 拿不到显示驱动时，**创建窗口**会直接失败：
#     err:winediag:nodrv_CreateWindow Application tried to create a window,
#     but no driver could be loaded.
# 后果不是「某个测试红」而是**成片红、且 testhost 可能被一起打崩** ——
# 实测 CI 上测试跑到 351 个就「测试主机进程崩溃」，
# 本地清掉 DISPLAY 复现出 91 个失败（全是需要建窗口的 WPF 用例）。
# 本机桌面会话里 DISPLAY=:0 是在的，所以本地看不出问题；runner 是 systemd
# 系统服务，没有 DISPLAY。故用 Xvfb 起一块虚拟显示，CI 因此不依赖
# 「当前是否有人登录着桌面」。
XVFB_PID=""
if [ -z "${DISPLAY:-}" ]; then
  for d in 99 98 97 96 95; do
    if [ ! -e "/tmp/.X11-unix/X$d" ]; then
      Xvfb ":$d" -screen 0 1920x1080x24 -nolisten tcp >/dev/null 2>&1 &
      XVFB_PID=$!
      export DISPLAY=":$d"
      sleep 1
      echo "没有现成的 DISPLAY —— 已用 Xvfb 起虚拟显示 :$d（pid $XVFB_PID）"
      break
    fi
  done
  [ -n "$XVFB_PID" ] || { echo "::error::无法启动 Xvfb（:95~:99 都被占用？）"; exit 1; }
fi
cleanup() { [ -n "$XVFB_PID" ] && kill "$XVFB_PID" 2>/dev/null || true; }
trap 'rm -f "${inner:-}"; cleanup' EXIT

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

inner=$(mktemp)   # 清理由上面的 cleanup trap 统一负责（含 Xvfb）
{
  echo '#!/usr/bin/env bash'
  echo "export WINEPREFIX='$WINEPREFIX'"
  echo 'export WINEDEBUG=-all'
  echo 'export WINEFSYNC=1 WINEESYNC=1'
  echo "export NUGET_PACKAGES='$NUGET_WIN'"
  echo 'unset WINEDLLOVERRIDES'
  echo 'unset DOTNET_ROOT DOTNET_HOST_PATH'   # 见细节 3
  printf "exec '%s' 'C:\\\\Program Files\\\\dotnet\\\\dotnet.exe'" "$WINE"
  for a in "${win_args[@]}"; do printf ' %q' "$a"; done
  printf " > '%s' 2>&1\n" "$DOTNET_LOG"      # 见细节 2
} > "$inner"
chmod +x "$inner"

# 用 `script` 给出伪终端（见细节 1）；参数已逐个 %q 转义（--filter 的值常含 `|`/`&`）
set +e
script -qec "$inner" /dev/null
rc=$?
set -e

# 回显落盘的输出（见细节 2）
if [ -f "$DOTNET_LOG" ]; then
  echo "──── dotnet 输出（来自 $DOTNET_LOG）────"
  cat "$DOTNET_LOG"
  echo "──── 输出结束 ────"
else
  echo "::warning::没有拿到 dotnet 输出文件（$DOTNET_LOG）——pty 可能异常退出"
fi
exit $rc
