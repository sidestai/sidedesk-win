using System;
using System.Runtime.InteropServices;

namespace SideDesk.TestKit;

/// <summary>
/// 键盘注入器（测试基建）：向系统会话注入真实按键（SendInput）——全局钩子（WH_KEYBOARD_LL）
/// 会像对待物理按键一样收到它（含注入标记位，本仓库钩子不过滤）。
///
/// <para>用例：语音热键**真钩子** E2E（#151）——从测试进程注入 Ctrl+B，断言
/// GlobalHotkeyService 触发 VoiceStartRequested 且取证日志落盘。</para>
///
/// <para>⚠️ 注入的按键会被全局钩子**吞掉**（钩子 return 1 时不达前台应用）——对前台应用
/// 无副作用；但若钩子未吞（未注册/不匹配），按键会送达前台窗口。</para>
/// </summary>
public static class KeyboardInjector
{
    private const uint INPUT_KEYBOARD = 1;
    private const uint KEYEVENTF_KEYUP = 0x0002;
    private const ushort VK_CONTROL = 0x11;

    /// <summary>注入 Ctrl+B 的完整按下-抬起序列（语音热键默认键）。</summary>
    public static void SendCtrlB() => SendCombo(VK_CONTROL, 0x42 /* B */);

    /// <summary>注入 Ctrl+主键 的完整按下-抬起序列（主键 = 字母/数字虚拟键码）。</summary>
    public static void SendCtrlCombo(ushort mainVk) => SendCombo(VK_CONTROL, mainVk);

    private static void SendCombo(ushort modifierVk, ushort mainVk)
    {
        var inputs = new[]
        {
            Key(modifierVk, 0),
            Key(mainVk, 0),
            Key(mainVk, KEYEVENTF_KEYUP),
            Key(modifierVk, KEYEVENTF_KEYUP),
        };
        var injected = SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>());
        if (injected != inputs.Length)
            throw new InvalidOperationException($"SendInput 注入不完整：{injected}/{inputs.Length}（err={Marshal.GetLastWin32Error()}）");
    }

    private static INPUT Key(ushort vk, uint flags) => new()
    {
        type = INPUT_KEYBOARD,
        U = new InputUnion { ki = new KEYBDINPUT { wVk = vk, dwFlags = flags } },
    };

    [StructLayout(LayoutKind.Sequential)]
    private struct INPUT
    {
        public uint type;
        public InputUnion U;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct InputUnion
    {
        [FieldOffset(0)] public MOUSEINPUT mi;      // 最大的成员（32B）——union 尺寸由它决定，
        [FieldOffset(0)] public KEYBDINPUT ki;      // 尺寸不足 = SendInput err 87（实测踩过）
        [FieldOffset(0)] public HARDWAREINPUT hi;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MOUSEINPUT
    {
        public int dx;
        public int dy;
        public uint mouseData;
        public uint dwFlags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct HARDWAREINPUT
    {
        public uint uMsg;
        public ushort wParamL;
        public ushort wParamH;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KEYBDINPUT
    {
        public ushort wVk;
        public ushort wScan;
        public uint dwFlags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);
}
