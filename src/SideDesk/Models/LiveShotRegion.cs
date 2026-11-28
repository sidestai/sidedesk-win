namespace SideDesk.Models;

/// <summary>
/// 「动态窗口」卡片的一个截取区域（#860）：目标窗口句柄 + 相对窗口左上角的矩形（物理像素）。
/// <para>
/// 坐标存**窗口相对值**而非屏幕绝对值：窗口移动后区域不错位，周期抓取时先取
/// GetWindowRect 再换算。窗口句柄重启后会失效——IsWindow 判假即行进入失效态，
/// 标题/进程名保留仅作展示，不用于重定位（重定位属于后续增强）。
/// </para>
/// </summary>
public class LiveShotRegion
{
    /// <summary>行级存储的稳定标识（#866，local_item_row.row_uid + 云同步行主键）。
    /// 构造即生成 Guid；从旧 item_data blob 载入的旧数据因 JSON 无 Id，保留初始化的新 Guid，
    /// 首次落盘时即以它写 live_shot 行（一次性迁移，此后跨重启/跨设备稳定）。</summary>
    public string Id { get; set; } = System.Guid.NewGuid().ToString();

    /// <summary>目标窗口句柄（IntPtr 存 long，JSON 友好）</summary>
    public long Hwnd { get; set; }

    /// <summary>框选时的窗口标题（展示用）</summary>
    public string WindowTitle { get; set; } = "";

    /// <summary>框选时的进程名（展示用，可空）</summary>
    public string? ProcessName { get; set; }

    /// <summary>矩形左上 X（相对目标窗口左上角，物理像素）</summary>
    public int X { get; set; }

    /// <summary>矩形左上 Y（相对目标窗口左上角，物理像素）</summary>
    public int Y { get; set; }

    /// <summary>矩形宽（物理像素）</summary>
    public int Width { get; set; }

    /// <summary>矩形高（物理像素）</summary>
    public int Height { get; set; }

    /// <summary>用户给该区域起的描述标题（卡片展示用；空则回退窗口标题/进程名）</summary>
    public string Label { get; set; } = "";

    /// <summary>是否以「图标 + 文字」紧凑模式展示（false = 文字 + 换行 + 图片）</summary>
    public bool AsIcon { get; set; }

    /// <summary>点击截图区域时是否把点击转发给采集时的目标窗口（旧配置默认关闭）。</summary>
    public bool IsClickable { get; set; }

    /// <summary>采集设备指纹；云同步到其他设备后禁用点击，避免陈旧句柄误命中本地窗口。</summary>
    public string OriginDeviceId { get; set; } = "";

    /// <summary>采集时目标进程 ID。</summary>
    public int TargetProcessId { get; set; }

    /// <summary>采集时目标进程启动时间（Ticks），用于拒绝进程重启后的句柄复用。</summary>
    public long TargetProcessStartTimeTicks { get; set; }

    /// <summary>采集时窗口类名，与进程身份共同拒绝句柄复用。</summary>
    public string TargetWindowClass { get; set; } = "";
}
