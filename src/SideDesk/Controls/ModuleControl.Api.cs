using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;

namespace SideDesk.Controls;

/// <summary>
/// 卡片基础组件的**对外装配口**（#694 随 ADR-0011 巨类拆分迁出）：内容注入、标题栏微调、
/// 自定义菜单项与菜单钮字形——调用方（NativeModePanel 各 Build*Widget）唯一需要的一组方法。
/// 构建体在 ModuleControl.cs、菜单构建在同文件 RebuildMenu，此处只放装配面，不放渲染逻辑。
/// </summary>
public partial class ModuleControl
{
    /// <summary>设置卡片内容（替代直接设置 Content，确保内容放入正确的容器）</summary>
    public void SetContent(UIElement content)
    {
        _moduleContent = content;
        // 引用分享只读：包一层拦截层，阻断内容区一切点击操作（行数据的增删改），保留浏览与滚动
        var effective = EditBlocked ? WrapShareReadOnly(content) : content;
        if (_groupMode)
        {
            // Group 模式：内容直接放入主容器（无 ScrollViewer）
            _mainStack.Children.Add(effective);
            return;
        }
        if (_fillHost != null)
        {
            // 填充模式：内容直接拉伸铺满内容区（无滚动条，如内嵌网页）
            _fillHost.Child = effective;
            if (effective is FrameworkElement fillFe)
            {
                fillFe.HorizontalAlignment = HorizontalAlignment.Stretch;
                fillFe.VerticalAlignment = VerticalAlignment.Stretch;
            }
            // 未设置固定高度时给默认显示高度（网页等无固有高度的内容）
            if (!Item.PanelHeight.HasValue || Item.PanelHeight.Value <= 0)
                _fillHost.MinHeight = FillDefaultMinHeight;
            return;
        }
        _contentHost!.Content = effective;
        // 固定高度时让内容至少填满可视区域
        if (Item.PanelHeight.HasValue && Item.PanelHeight.Value > 0 && content is FrameworkElement cfe)
        {
            cfe.SetBinding(FrameworkElement.MinHeightProperty,
                new Binding(nameof(ScrollViewer.ViewportHeight)) { Source = _contentHost });
        }
    }

    /// <summary>添加自定义菜单项（插入到标准菜单项“卡片设置”之后）</summary>
    public void AddCustomMenuItem(UIElement menuItem)
    {
        _customMenuItems.Add(menuItem);
        // 直接插入到已有菜单中（位置：卡片设置之后、分隔线/标准项之前）
        if (_moduleMenu != null)
        {
            int insertIndex = 1 + _customMenuItems.Count - 1; // 1(卡片设置) + 已有自定义项数 - 1
            _moduleMenu.Items.Insert(insertIndex, menuItem);
            // 确保分隔线存在（第一个自定义项插入时添加）
            if (_customMenuItems.Count == 1)
            {
                _moduleMenu.Items.Insert(insertIndex + 1, new Separator());
            }
        }
    }

    /// <summary>批量添加自定义菜单项</summary>
    public void AddCustomMenuItems(IEnumerable<UIElement> menuItems)
    {
        foreach (var mi in menuItems)
            AddCustomMenuItem(mi);
    }

    /// <summary>获取显示标题（置顶卡片自动添加 📌 前缀）</summary>
    public virtual string GetDisplayTitle()
    {
        var title = string.IsNullOrEmpty(Item.Title) ? DefaultTitle : Item.Title;
        return Item.IsPinned ? $"⌖ {title}" : title;   // ⌖ 是文本字形不是彩色 emoji（红线 10 / issue #252）
    }

    /// <summary>在标题栏左侧插入元素（如展开/收起箭头），Dock.Left</summary>
    public void InsertHeaderLeft(UIElement element)
    {
        DockPanel.SetDock(element, Dock.Left);
        _header.Children.Insert(0, element);
    }

    /// <summary>设置标题栏 Margin</summary>
    public void SetHeaderMargin(Thickness margin)
    {
        _header.Margin = margin;
    }

    /// <summary>设置整个卡片的右键菜单（Group 模式使用自定义菜单替代标准菜单）</summary>
    public void SetModuleContextMenu(ContextMenu menu)
    {
        _rootBorder.ContextMenu = menu;
    }

    /// <summary>设置菜单按钮显示内容</summary>
    public void SetMenuButtonContent(string content)
    {
        _menuBtn.Content = content;
    }

    /// <summary>获取标题栏 DockPanel 引用（供外部设置 ContextMenu 等）</summary>
    public DockPanel Header => _header;
}
