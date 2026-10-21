using System;
using System.Runtime.InteropServices;

namespace SideDesk.TestKit;

/// <summary>
/// 鼠标注入器（测试基建）：向系统会话注入真实鼠标事件（SendInput）——与 <see cref="KeyboardInjector"/>
/// 同构的姊妹件，用来替代 xdotool 点击这类**站外合成**（XTEST）。
///
/// <para><b>为什么必须有它</b>：Wine 下「合成输入能否激活 WPF 弹出菜单」是 #693 的判别核心——
/// 用测试进程内的 SendInput 走与物理鼠标相同的输入栈（含 <c>LLMHF_INJECTED</c> 之外的常规路由），
/// 才能把「菜单项点不动」定位到 WPF/Wine 弹出层还是应用侧。站外 xdotool 还叠加了坐标竞速
/// （悬停展开、菜单自关、窗口收起都会让坐标失效），进程内注入可与 UI 状态同步取坐标。</para>
///
/// <para><b>坐标</b>：一律屏幕坐标（<see cref="MoveTo"/> 用虚拟屏度量归一化到 SendInput 的 0..65535）。
/// 取坐标请用 <c>PointToScreen</c>（相对元素），别硬编码——布局一动就漂。</para>
///
/// <para>⚠️ 真桌面瞬时侵入：注入的鼠标会真的移动指针并点击，跑在用户活桌面时避开用户操作窗口。</para>
/// </summary>
public static class MouseInjector
{
    private const uint INPUT_MOUSE = 0;
    private const uint MOUSEEVENTF_MOVE = 0x0001;
    private const uint MOUSEEVENTF_LEFTDOWN = 0x0002;
    private const uint MOUSEEVENTF_LEFTUP = 0x0004;
    private const uint MOUSEEVENTF_RIGHTDOWN = 0x0008;
    private const uint MOUSEEVENTF_RIGHTUP = 0x0010;
    private const uint MOUSEEVENTF_ABSOLUTE = 0x8000;

    private const int SM_XVIRTUALSCREEN = 76;
    private const int SM_YVIRTUALSCREEN = 77;
    private const int SM_CXVIRTUALSCREEN = 78;
    private const int SM_CYVIRTUALSCREEN = 79;

    /// <summary>把指针移到屏幕坐标（不动按键）。</summary>
    public static void MoveTo(int x, int y) => Send(MouseMove(x, y));

    /// <summary>在屏幕坐标完成一次左键点击（移动 → 按下 → 抬起），按下与抬起之间留 30ms。</summary>
    public static void Click(int x, int y) => ClickSequence(x, y, MOUSEEVENTF_LEFTDOWN, MOUSEEVENTF_LEFTUP);

    /// <summary>在屏幕坐标完成一次右键点击（右键常用于弹出卡片菜单）。</summary>
    public static void RightClick(int x, int y) => ClickSequence(x, y, MOUSEEVENTF_RIGHTDOWN, MOUSEEVENTF_RIGHTUP);

    /// <summary>在当前位置按下左键（供「按住→移动→抬起」类拖拽/长按场景组合使用）。</summary>
    public static void LeftDown() => Send(Mouse(MOUSEEVENTF_LEFTDOWN));

    /// <summary>在当前位置抬起左键。</summary>
    public static void LeftUp() => Send(Mouse(MOUSEEVENTF_LEFTUP));

    private static void ClickSequence(int x, int y, uint down, uint up)
    {
        var inputs = new[]
        {
            MouseMove(x, y),
            Mouse(down),
            Mouse(up),
        };
        // 三连注入为一次 SendInput：坐标与按键之间不给其他输入插队的机会（消除站外合成的竞速）
        Send(inputs);
        Throttle();
    }

    private static void Send(params INPUT[] inputs)
    {
        var injected = SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>());
        if (injected != inputs.Length)
            throw new InvalidOperationException($"SendInput 注入不完整：{injected}/{inputs.Length}（err={Marshal.GetLastWin32Error()}）");
    }

    private static void Throttle() => System.Threading.Thread.Sleep(30);

    /// <summary>屏幕坐标 → SendInput 的绝对坐标（0..65535，按虚拟屏归一化）。</summary>
    private static INPUT MouseMove(int x, int y)
    {
        int vx = GetSystemMetrics(SM_XVIRTUALSCREEN);
        int vy = GetSystemMetrics(SM_YVIRTUALSCREEN);
        int vw = Math.Max(1, GetSystemMetrics(SM_CXVIRTUALSCREEN));
        int vh = Math.Max(1, GetSystemMetrics(SM_CYVIRTUALSCREEN));
        var i = Mouse(MOUSEEVENTF_MOVE | MOUSEEVENTF_ABSOLUTE);
        i.U.mi.dx = (int)Math.Round((x - vx) * 65535.0 / Math.Max(1, vw - 1));
        i.U.mi.dy = (int)Math.Round((y - vy) * 65535.0 / Math.Max(1, vh - 1));
        return i;
    }

    private static INPUT Mouse(uint flags) => new()
    {
        type = INPUT_MOUSE,
        U = new InputUnion { mi = new MOUSEINPUT { dwFlags = flags } },
    };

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
    private struct KEYBDINPUT
    {
        public ushort wVk;
        public ushort wScan;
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

    [StructLayout(LayoutKind.Explicit)]
    private struct InputUnion
    {
        [FieldOffset(0)] public MOUSEINPUT mi;
        [FieldOffset(0)] public KEYBDINPUT ki;
        [FieldOffset(0)] public HARDWAREINPUT hi;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct INPUT
    {
        public uint type;
        public InputUnion U;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int nIndex);
}
