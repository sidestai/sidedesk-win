using System;
using System.Collections.Generic;
using SideDesk.Models;

namespace SideDesk.UI.Yaml.Cards;

/// <summary>信号灯卡片的数据源：把面板的灯配置与版面设置暴露给声明（typed 直通 + 标量）。</summary>
public sealed class SignalLightSource : IUiDataSource
{
    private readonly PanelItem _item;

    public SignalLightSource(PanelItem item) => _item = item;

    /// <summary>灯集合变化走宿主的全量重建（RenderPanels），本源不做增量通知</summary>
    public event Action? Changed { add { } remove { } }

    public bool TryGet(string path, out object? value)
    {
        switch (path)
        {
            case "sl.lights":
                _item.SignalLights ??= new List<SignalLightItem>();
                value = _item.SignalLights;
                return true;
            case "sl.vertical": value = _item.SignalLightVertical ? "true" : "false"; return true;
            case "sl.spacing": value = _item.SignalLightSpacing.ToString(System.Globalization.CultureInfo.InvariantCulture); return true;
            case "sl.align": value = _item.SignalLightAlignment switch { "Left" => "left", "Right" => "right", _ => "center" }; return true;
            default: value = null; return false;
        }
    }
}
