using System;
using System.Collections.Generic;

namespace SideDesk.UI;

/// <summary>
/// 添加卡片目录的**数据形状**（ADR-0017 §2 的注册表思路用到卡片目录上）。
///
/// <para><b>杀掉了什么</b>：此前"可添加哪些卡片"写在**两处**且靠**方法名字符串**对齐 ——
/// <c>AddCardDialog.PopulateCardTypes</c> 的 33 行硬编码目录（icon/名称键/"AddXxx_Click" 字符串），
/// 与 <c>NativeModePanel.InvokeAddCardHandler</c> 的 20-case switch。字符串改一边名，另一边**静默断**
/// （switch 无 default 分支，未知名字直接什么都不做）。现在是编译期检查的委托，
/// 加一张卡 = 在目录里加一行（而不是三处：目录 + switch + 处理方法）。</para>
///
/// <para><b>故意不做的</b>：这里不管 <c>CreatePanelWidget</c> 的渲染侧 switch —— 那个按卡片
/// 逐张迁移时自然消失（P1/P2 正在做），不靠这张表。也不管插件卡片（P3 起走插件系统注册，
/// 不进这张静态表）。</para>
/// </summary>
public sealed record CardCategory(string Label, IReadOnlyList<CardEntry> Entries);

/// <summary>目录项。<paramref name="Icon"/> 是**语义图标名**（<see cref="Controls.UiIcons"/> 取矢量图），
/// 不是字形本身 —— 红线 10（图标一律 SVG）下的形态，见 issue #252。</summary>
public sealed record CardEntry(string Icon, string Name, Action OnClick);
