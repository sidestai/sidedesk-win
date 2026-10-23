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
# 适用范围：本仓库**两档 .NET 作业都走它**（都是自托管 Linux + Wine，不再依赖 Windows 池）——
#   · 单测档 build-test：`-c Debug` 全量，过滤 `Category!=Integration&Category!=RequiresWindows`
#   · 集成档 build-test-integration：`Category=Integration&Category!=RequiresWindows`，
#     且**构建与运行分成两次调用**（见细节 6）
# 被 `RequiresWindows` 精确排除的共 7 条（集成档 6 + 单测档 1），逐条原因写在各自测试源码的注释里：
#   集成档：AppBar 的 ABN_FULLSCREENAPP 通知 ×2 / LL 钩子的修饰键状态 ×1 /
#           便签类与兄弟测试类抢 Application.Current ×2（这条是**测试基建缺陷**，
#           不是 Wine 缺口）/ Wine 里没有 WebView2 运行时 ×1
#   单测档：Job Object 的 kill-on-close 标志 ×1
# （原第 8 条「WS 桥的 http.sys 升级 ×1」已随 #614 摘除——传输层不再走 http.sys，覆盖恢复）
# 一律按 trait 排除、**不整类排除** —— 整类排除会连带丢掉同类里本来能跑的用例。
#
# ── 七个必须保留的细节（少一个都会以极难反查的方式失败）──────────────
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
# 4. **同步后端是内核 ntsync —— 已在本机根治，别退回**：`WINEESYNC/WINEFSYNC` 在 Wine 11.19 上
#    是**空操作**（实测 grep：`dlls/ntdll/` 里没有任何地方读它们）；判定在 wineserver ——
#    `server/inproc_sync.c:50` 直接 `open("/dev/ntsync", O_RDONLY)`，开成功就用内核 ntsync、
#    失败才回退到服务端同步。而 /dev/ntsync 在本机全局存在，**也不能 chmod**（会连桌面用的
#    Wine —— 华为电脑管家那套 —— 一起废掉）。
#    ⚠️ **症状与取证**：走 ntsync 时会偶发**零输出、零 CPU 地挂死**（8~24 分钟）—— 进程
#    `state=S`、`wchan=ntsync_schedule`、wineserver 上数千个 `anon_inode:ntsync` fd
#    （同一条命令实测：旧构建 563 个、新构建 0 个）。**单测档与集成档都中过**。
#    ✅ **根治（本机已完成）**：`_setup/.build-wine-nontsync.sh` 把那一行短路成 `fd = -1`、装到
#    `~/wine-nontsync`，两个 runner 实例的 drop-in 里设 `CI_WINE=` 指向它 —— 挂死路径对该构建
#    结构性不可能（已验证：单测 1444/1444 ×2、集成 130/130 ×2 全绿）。
#    **若把 CI_WINE 改回默认的 `~/wine-mr11700`，挂死会回来。**
#    下面各 job 的「带超时重试」保留为兜底，不是主防线。
# 7. **dotnet.exe 的退出码走落盘，不信 wine → script → bash 链**：该链间歇性返回假非零——
#    测试汇总「已通过! 失败: 0」也会被判「未过」（#646，run 38113158519 / 38151062972）。
#    inner 里 wine 退出后把 $? 写进 rcfile，脚本尾部读出作唯一判据；script 的 rc 仅对照打印。
# 9. **汇总行全过后的宿主崩溃不判测试失败**：见脚本尾部「细节 9」块（#660）。
#    判据单源在 tools/tests/assess-test-run.ps1，此处只取结论、据此调整退出码；
#    pwsh 缺失时保持原退出码，绝不无判据放行。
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
  # 选显示前先**探活**，不能只看 socket 文件在不在：被杀掉/崩掉的 X 服务器会留下
  # `/tmp/.X11-unix/X9x`（`ss -xl` 里甚至还在 LISTEN，因为还有进程握着它的监听 fd），
  # 但没人应答 —— Wine 连上去之后所有窗口操作都阻塞，表现为整轮测试零输出地挂死。
  # 探测本身也要加超时：连上但不应答正是它要挡的情况。
  display_ok() {
    if   command -v xdpyinfo >/dev/null; then timeout 3 xdpyinfo -display ":$1" >/dev/null 2>&1
    elif command -v xset     >/dev/null; then timeout 3 xset -display ":$1" q >/dev/null 2>&1
    else return 0; fi   # 没有探测工具时只能相信它
  }
  for d in 99 98 97 96 95; do
    # 已经**活着**的服务器一律跳开，绝不共用：这台机器上跑着多个 runner 实例，两个 job
    # 可能真并发，共用一块显示会让全局键盘钩子/置顶窗口那类用例互相干扰（换下一个号）。
    if display_ok "$d"; then
      echo "  :$d 已有活的 X 服务器，跳过（不与他人共用显示）"
      continue
    fi
    # 走到这儿说明 :$d 没有应答的服务器。被杀掉的旧 Xvfb 会留下同名 socket 文件，
    # 而 Wine 的建窗口只认得出「连不上」、认不出「文件在但没人应答」——
    # 故在这个 **CI 专用号段（:95~:99）内**、且已探活确认无人应答之后，清掉残留再起自己的。
    rm -f "/tmp/.X11-unix/X$d"
    Xvfb ":$d" -screen 0 1920x1080x24 -nolisten tcp >/dev/null 2>&1 &
    XVFB_PID=$!
    for _ in 1 2 3 4 5 6 7 8 9 10; do display_ok "$d" && break; sleep 0.5; done
    if display_ok "$d"; then
      export DISPLAY=":$d"
      echo "没有可用的 DISPLAY —— 已用 Xvfb 起虚拟显示 :$d（pid $XVFB_PID）"
      break
    fi
    # 起不来（例如该号的抽象地址仍被别的进程占着）就换下一个，别停在这
    kill "$XVFB_PID" 2>/dev/null; XVFB_PID=""
  done
  [ -n "${DISPLAY:-}" ] || { echo "::error::没有可用的 X 显示，且 Xvfb 在 :95~:99 都起不来"; exit 1; }
fi
cleanup() { [ -n "$XVFB_PID" ] && kill "$XVFB_PID" 2>/dev/null || true; }
trap 'rm -f "${inner:-}" "${rcfile:-}"; cleanup' EXIT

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

# ── 细节 8：MSBuild 并行上限（共享宿主的内存防御，#652）─────────────
# MSBuild 默认 -m = CPU 核数，宿主 32 核 → 在 Wine 里同时拉起几十个 worker（各装一份
# SDK+Roslyn）。宿主是共享机（桌面 + 推理服务 + 多仓 runner），且 vm.overcommit_memory=2
# （严格 commit）——commit 余量一紧，csc.exe 直接起不来：MSB3883「意外的异常 … 内存不足」
# × MSB4166「子节点过早退出」，两档作业成片秒败（2026-10-12 run 38238197790 重跑实测）。
# 默认上限 4（CI_MSBUILD_M 可覆盖）；同时禁 nodeReuse，让 worker 用完即退，
# 不依赖每次调用前的 wineserver -k 兜底。调用方已显式传 -m/maxcpucount 时不重复注入。
if [[ "${1:-}" == "build" ]] \
   && ! printf '%s\n' "$@" | grep -qE '^(-m|maxcpucount)(:|$)'; then
  win_args+=("-maxcpucount:${CI_MSBUILD_M:-4}")
fi

# ── 细节 6：每次调用前先清掉旧 wineserver ─────────────────────────────
# 这条最初的动因是集成测试间歇性撞上 `X Error: BadWindow ... X_UnmapWindow`
# （Xlib 的默认错误处理器直接中止进程，整轮以「测试主机进程崩溃」结束）。
# **那个根因已经在 Wine 侧修掉了**：给 winex11.drv 的 ignore_error() 忽略清单加上
# X_UnmapWindow（本机 Wine 建设脚本 _setup/.build-wine-mr11700.sh 步骤 2.5），
# 实测补丁前 4/4 轮崩、补丁后连跑 5 轮 0 崩溃。
# 仍然保留 `wineserver -k`，因为它同时挡住另一种同源失败：崩溃/残留的 Wine 进程
# 锁住 bin/ 下的文件，下一次构建报 MSB3021/MSB3027「无法将文件…复制」。代价只有 1s。
#
# ⚠️ 多会话并发（#707）：`wineserver -k` 会把**本前缀里别的会话正在跑的测试**连同
# wineserver 一起打死（实测：两个 AI 会话共用 .wine-ci 前缀时互相打断）。多会话统一入口
# E2E 服务触发的作业若并发跑，也传 CI_WINE_SKIP_KILL=1 跳过本段（残留清理交给 E2eScheduler 归属化清扫
# 与 ProcessReaper）；CI 作业独占 runner，保持默认清杀不变。
if [ "${CI_WINE_SKIP_KILL:-0}" != "1" ]; then
  wineserver_bin="$(dirname "$WINE")/wineserver"
  # ⚠️ 必须显式带上 WINEPREFIX：上面那个变量是**本脚本的局部变量、没有 export**，
  # 光写 `"$wineserver_bin" -k` 会作用到**默认前缀 `~/.wine`**（桌面那个）——
  # 既清不掉 CI 前缀里的残留，又会去动用户桌面的 Wine 环境。实测踩过：
  # .wine-ci 的 wineserver 跨调用一直活着（上一轮的残留把下一轮的用例拖住）。
  [ -x "$wineserver_bin" ] && WINEPREFIX="$WINEPREFIX" "$wineserver_bin" -k 2>/dev/null || true
  sleep 1
fi

inner=$(mktemp)   # 清理由上面的 cleanup trap 统一负责（含 Xvfb）
rcfile="$inner.rc"   # dotnet.exe 退出码的落盘通道（见细节 7）；跟随 inner 唯一化，多 runner 并发不互相踩
{
  echo '#!/usr/bin/env bash'
  echo "export WINEPREFIX='$WINEPREFIX'"
  echo "export WINEDEBUG='${CI_WINEDEBUG:--all}'"   # 调试时可 CI_WINEDEBUG=+x11drv 打开
  # 注：这里原先写 `export WINEFSYNC=1 WINEESYNC=1`（注释称「省 28%」）—— 见文件头「细节 4」：
  # 这两个变量在 Wine 11.19 上是空操作，同步后端由 wineserver 自行决定，故删掉免得误导后来人。
  # Xvfb 没有 DRI3（实测 MESA 报 `DRI3 error: Could not get DRI3 device`），
  # 走软件渲染避免硬件 GL 路径。
  echo 'export LIBGL_ALWAYS_SOFTWARE=1'
  echo 'export MSBUILDDISABLENODEREUSE=1'   # 细节 8：worker 用完即退，不跨调用常驻
  echo "export NUGET_PACKAGES='$NUGET_WIN'"
  echo 'unset WINEDLLOVERRIDES'
  echo 'unset DOTNET_ROOT DOTNET_HOST_PATH'   # 见细节 3
  # #660 取证：测试主机（vstest）偶发 NullReferenceException 崩溃时，.NET 默认只打一行
  # 无堆栈的「Unhandled exception」，取不到现场。CI_CAPTURE_CRASH=1 时让运行时落 minidump
  # （含线程栈）。平时不开：dump 体积与导出耗时都不小。
  if [ "${CI_CAPTURE_CRASH:-0}" = "1" ]; then
    echo 'export DOTNET_DbgEnableMiniDump=1'
    echo 'export DOTNET_DbgMiniDumpType=3'
    echo "export DOTNET_DbgMiniDumpName='$WINEPREFIX/drive_c/crash-%p.dmp'"
  fi
  printf " '%s' 'C:\\\\Program Files\\\\dotnet\\\\dotnet.exe'" "$WINE"   # 不用 exec：wine 退出后还要把 $? 落盘（见细节 7）
  for a in "${win_args[@]}"; do printf ' %q' "$a"; done
  printf " > '%s' 2>&1\n" "$DOTNET_LOG"      # 见细节 2
  printf 'echo $? > %q\n' "$rcfile"            # 见细节 7：dotnet.exe 真实退出码落盘，绕开 wine/script 链路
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
# ── 细节 7：dotnet.exe 的退出码走落盘，不信 wine → script → bash 这条链（#646）──
# 实测该链路**间歇性返回假非零**：单测汇总「已通过! 失败: 0」连续两次被判「未通过」
# （run 38113158519），构建调用也在 20 秒内假失败、重试即过（run 38151062972）。
# 判据：inner 里 wine 退出后把 $? 写进 rcfile（跟 inner 同批 mktemp、防并发互踩），
# 此处读出作唯一结论；script 的 rc 仅作对照——两者不一致即链路又丢/改了码，一眼可归因。
# rcfile 缺失的正常路径只有挂死被 timeout 整链杀掉（inner 没活到落盘），回退链路码：
# 挂死场景链路码本就非零，判定结果不变，只是少了双码对照。
real_rc="$rc"
if [ -f "$rcfile" ]; then
  real_rc="$(cat "$rcfile" 2>/dev/null || true)"
  [[ "$real_rc" =~ ^[0-9]+$ ]] || real_rc="$rc"
else
  echo "::warning::没拿到 dotnet 退出码落盘文件（$rcfile）——进程可能被超时整链杀掉，回退 script 链路码 $rc"
fi
if [ "$real_rc" != "$rc" ]; then
  echo "::warning::退出码链路漂移：script 链路 rc=$rc，dotnet.exe 落盘 rc=$real_rc（以落盘为准，#646）"
fi
# ── 细节 9：汇总行全过后的宿主崩溃不判测试失败（#660）────────────────
# 实测：单测档用例**全过**（汇总行 `已通过! - 失败: 0，通过: 900`），测试主机随后在
# socket IO 完成回调里抛 `ArgumentException: The supplied System.Net.SocketAddress is an
# invalid size for the System.Net.IPEndPoint end point.` → 整个运行中止 → 落盘退出码 1
# → PR 无辜转红，且只有原生栈、没有「崩在哪条用例」的取证（run 38314516712 / 本机复现）。
# 判据只写一份在 tools/tests/assess-test-run.ps1（纯函数 + 不联网 -SelfTest），
# 这里只取它的结论、据此决定退出码语义；pwsh 不可用时**保持原退出码**（宁可保守不假绿）。
verdict=""
if command -v pwsh >/dev/null 2>&1; then
  verdict="$(
    pwsh -NoProfile -ExecutionPolicy Bypass -File "$REPO_DIR/tools/tests/assess-test-run.ps1" \
      -LogFile "$DOTNET_LOG" -ExitCode "$real_rc" 2>/dev/null \
      | sed -n 's/^VERDICT: //p' | tail -n 1
  )" || true
fi
case "$verdict" in
  all-passed-then-host-crash)
    echo "::warning::汇总行显示用例全过（失败 0、通过 > 0、账目齐、无中止标记），但进程退出码 $real_rc 非 0 —— 整轮已跑完、崩在收尾之后，不判测试失败（#660）"
    real_rc=0
    ;;
  run-aborted)
    # 汇总行的「总计」是已完成数、不是发现总数：有中止标记时它只反映跑完的那部分。
    # 放行会把没跑的用例静默吞成假绿（实测 run 38816542227：全量约 1875 只跑 1123）。
    echo "::error::运行被中止（测试主机崩溃 / vstest 主动中止），汇总行只反映跑完的那部分——不放行（#660 判据）"
    [ "$real_rc" != 0 ] || real_rc=1
    ;;
  empty-run|incomplete-run)
    echo "::error::汇总行账目不可信（empty-run=总计 0；incomplete-run=失败+通过+已跳过 ≠ 总计，有条目没跑完），不放行（#660 判据）"
    [ "$real_rc" != 0 ] || real_rc=1
    ;;
  no-summary)
    if [ "$real_rc" != 0 ]; then
      echo "::warning::没有汇总行且退出码 $real_rc —— 未跑到测试收尾（构建调用/真挂死/被 timeout 杀），按原退出码判"
    fi
    ;;
  test-failed|clean-pass)
    : ;;   # 结论已由汇总行本身说明，不额外改退出码
  *)
    echo "::warning::未取得判定结论（pwsh 不可用或 assess-test-run.ps1 缺失），保持原退出码 $real_rc"
    ;;
esac

echo "dotnet.exe 退出码：$real_rc（script 链路 rc：$rc；判定：${verdict:-未取得}）"
exit "$real_rc"
