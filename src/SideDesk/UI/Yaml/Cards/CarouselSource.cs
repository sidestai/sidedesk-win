using System;
using System.Collections.Generic;
using System.Linq;
using SideDesk.Models;

namespace SideDesk.UI.Yaml.Cards;

/// <summary>
/// 轮播图卡片的数据源：目录枚举（图片路径列表）与版面/播放配置的标量暴露。
/// 目录枚举归这里（取数职责），节点只消费路径列表 —— 测试可直接喂路径。
/// </summary>
public sealed class CarouselSource : IUiDataSource
{
    private readonly PanelItem _item;
    private readonly bool _autoPlayEnabled;

    public CarouselSource(PanelItem item, bool autoPlayEnabled)
    {
        _item = item;
        _autoPlayEnabled = autoPlayEnabled;
    }

    /// <summary>目录内容变化走宿主的全量重建（RenderPanels），本源不做增量通知</summary>
    public event Action? Changed { add { } remove { } }

    public bool TryGet(string path, out object? value)
    {
        switch (path)
        {
            case "car.files": value = LoadFiles(_item); return true;
            case "car.stretch": value = _item.CarouselStretch switch { "UniformToFill" => "UniformToFill", "Fill" => "Fill", _ => "Uniform" }; return true;
            case "car.height": value = _item.CarouselHeight.ToString(System.Globalization.CultureInfo.InvariantCulture); return true;
            case "car.random": value = _item.CarouselRandom ? "true" : "false"; return true;
            case "car.interval": value = _item.CarouselIntervalSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture); return true;
            // 编辑模式禁播是宿主的面板状态，构造时合并进开关
            case "car.autoPlay": value = _autoPlayEnabled ? "true" : "false"; return true;
            default: value = null; return false;
        }
    }

    /// <summary>目录枚举（原样搬自 NativeModePanel.LoadCarouselImages：扩展名白名单 + 排序 + 静默容错）</summary>
    internal static List<string> LoadFiles(PanelItem item)
    {
        var result = new List<string>();
        if (string.IsNullOrWhiteSpace(item.CarouselFolder) || !System.IO.Directory.Exists(item.CarouselFolder))
            return result;
        var exts = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        { ".jpg", ".jpeg", ".png", ".gif", ".bmp", ".webp" };
        try
        {
            var opt = item.CarouselIncludeSubfolders
                ? System.IO.SearchOption.AllDirectories
                : System.IO.SearchOption.TopDirectoryOnly;
            foreach (var f in System.IO.Directory.EnumerateFiles(item.CarouselFolder, "*.*", opt))
                if (exts.Contains(System.IO.Path.GetExtension(f)))
                    result.Add(f);
            result.Sort(StringComparer.OrdinalIgnoreCase);
        }
        catch { }
        return result;
    }
}
