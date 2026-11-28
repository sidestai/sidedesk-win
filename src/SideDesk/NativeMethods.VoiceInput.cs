using System;
using System.Runtime.InteropServices;

namespace SideDesk
{
    /// <summary>
    /// <see cref="NativeMethods"/> 的语音注入分片（ADR-0014，红线 #8：不往冻结的 NativeMethods.cs 回填）。
    ///
    /// <para>复用主文件里已有的 <c>INPUT</c>/<c>KEYBDINPUT</c>/<c>KEYEVENTF_UNICODE</c>/<c>SendInput</c>
    /// 声明（partial 类共享成员），本片只补注入所需的动作与 IME 探测。</para>
    ///
    /// <para><b>为什么用 SendInput 而不是已有的 keybd_event</b>：两者在提权目标窗口下都会被 UIPI 静默丢弃，
    /// 但 <c>SendInput</c> 会**返回实际插入的事件数**——为 0 即可判定"被系统拒绝了"，据此降级为松手粘贴。
    /// 用 keybd_event 的话失败是无声的，用户会看到文字"打不进去"却没有任何解释。</para>
    /// </summary>
    internal static partial class NativeMethods
    {
        internal const ushort VK_BACK = 0x08;

        /// <summary>imm32：组合串（未上屏的输入法候选）</summary>
        private const int GCS_COMPSTR = 0x0008;

        /// <summary>一次 SendInput 批量输入的最大字符数（避免超长数组；Windows 无硬限，纯保守取值）</summary>
        private const int UnicodeChunkChars = 128;

        /// <summary>
        /// 发送 <paramref name="count"/> 次退格。返回 false 表示 SendInput 一个事件都没插进去
        /// （典型原因：目标窗口以管理员权限运行，UIPI 拦截）。调用方据此降级。
        /// </summary>
        internal static bool SendBackspaces(int count)
        {
            if (count <= 0) return true;
            var inputs = new INPUT[count * 2];
            for (int i = 0; i < count; i++)
            {
                inputs[i * 2] = new INPUT
                {
                    type = INPUT_KEYBOARD,
                    U = new INPUTUNION { ki = new KEYBDINPUT { wVk = VK_BACK, wScan = 0, dwFlags = 0, time = 0, dwExtraInfo = IntPtr.Zero } },
                };
                inputs[i * 2 + 1] = new INPUT
                {
                    type = INPUT_KEYBOARD,
                    U = new INPUTUNION { ki = new KEYBDINPUT { wVk = VK_BACK, wScan = 0, dwFlags = KEYEVENTF_KEYUP, time = 0, dwExtraInfo = IntPtr.Zero } },
                };
            }
            return SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>()) > 0;
        }

        /// <summary>
        /// 逐字符输入 Unicode 文本（<c>KEYEVENTF_UNICODE</c>）：绕过输入法直接送达 WM_CHAR，
        /// 中文按字面到达，不受当前 IME 状态影响。返回 false 表示事件被系统拒绝。
        /// </summary>
        internal static bool SendUnicodeText(string text)
        {
            if (string.IsNullOrEmpty(text)) return true;
            for (int start = 0; start < text.Length; start += UnicodeChunkChars)
            {
                int n = Math.Min(UnicodeChunkChars, text.Length - start);
                var inputs = new INPUT[n * 2];
                for (int i = 0; i < n; i++)
                {
                    ushort scan = text[start + i];
                    inputs[i * 2] = new INPUT
                    {
                        type = INPUT_KEYBOARD,
                        U = new INPUTUNION { ki = new KEYBDINPUT { wVk = 0, wScan = scan, dwFlags = KEYEVENTF_UNICODE, time = 0, dwExtraInfo = IntPtr.Zero } },
                    };
                    inputs[i * 2 + 1] = new INPUT
                    {
                        type = INPUT_KEYBOARD,
                        U = new INPUTUNION { ki = new KEYBDINPUT { wVk = 0, wScan = scan, dwFlags = KEYEVENTF_UNICODE | KEYEVENTF_KEYUP, time = 0, dwExtraInfo = IntPtr.Zero } },
                    };
                }
                if (SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>()) == 0) return false;
            }
            return true;
        }

        /// <summary>
        /// 目标窗口当前是否有输入法组合态（候选字还没上屏）。
        ///
        /// <para><b>为什么必须探测</b>：组合态下按退格删的是**输入法的候选字**，不是我们注入的文本——
        /// 我们以为在回改自己的字，实际在拆用户的候选。探测到就**挂起**注入（不清空、不降级：
        /// 用户可能只是临时切了输入法，切回来还能继续）。</para>
        /// </summary>
        internal static bool HasImeComposition(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero) return false;
            IntPtr hImc = IntPtr.Zero;
            try
            {
                hImc = ImmGetContext(hwnd);
                if (hImc == IntPtr.Zero) return false;
                int len = ImmGetCompositionStringW(hImc, GCS_COMPSTR, null, 0);
                return len > 0;
            }
            catch
            {
                return false;   // 探测失败按"无组合态"处理：不因探测本身把功能卡死
            }
            finally
            {
                if (hImc != IntPtr.Zero)
                {
                    try { ImmReleaseContext(hwnd, hImc); } catch { }
                }
            }
        }

        [DllImport("imm32.dll")]
        private static extern IntPtr ImmGetContext(IntPtr hWnd);

        [DllImport("imm32.dll", CharSet = CharSet.Unicode)]
        private static extern int ImmGetCompositionStringW(IntPtr hIMC, int dwIndex, byte[]? lpBuf, int dwBufLen);

        [DllImport("imm32.dll")]
        private static extern bool ImmReleaseContext(IntPtr hWnd, IntPtr hIMC);
    }
}
