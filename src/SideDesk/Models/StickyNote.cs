using System;
using System.Linq;
using Newtonsoft.Json;

namespace SideDesk.Models
{
    public class StickyNote
    {
        public string Id { get; set; }
        public string Content { get; set; } = "";
        public DateTime CreatedAt { get; set; }
        public DateTime UpdatedAt { get; set; }

        // === 钉选到桌面（issue #300）：选中后以黄色便签悬浮窗常驻屏幕 ===
        /// <summary>是否钉选到桌面（显示为 topmost 黄色便签悬浮窗）。</summary>
        public bool Pinned { get; set; }
        /// <summary>悬浮窗左上角 X（屏幕坐标）；0 = 尚未定位，首次打开走级联默认位置。</summary>
        public double PinLeft { get; set; }
        /// <summary>悬浮窗左上角 Y（屏幕坐标）；0 = 尚未定位。</summary>
        public double PinTop { get; set; }
        /// <summary>悬浮窗宽；&lt;=0 = 尚未调整过尺寸，首次打开用默认尺寸。</summary>
        public double PinWidth { get; set; }
        /// <summary>悬浮窗高；&lt;=0 = 尚未调整过尺寸。</summary>
        public double PinHeight { get; set; }

        public StickyNote()
        {
            Id = Guid.NewGuid().ToString("N");
            CreatedAt = DateTime.Now;
            UpdatedAt = DateTime.Now;
        }

        /// <summary>
        /// 获取预览文字：取第一行，最多30字，无内容时返回"(空)"
        /// </summary>
        [JsonIgnore]
        public string Preview
        {
            get
            {
                if (string.IsNullOrWhiteSpace(Content))
                    return Framework.Lang.T("sticky.empty");
                string firstLine = Content.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
                    .FirstOrDefault() ?? "";
                return firstLine.Length > 30 ? firstLine.Substring(0, 30) + "…" : firstLine;
            }
        }
    }
}
