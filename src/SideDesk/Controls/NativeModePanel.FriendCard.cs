using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using SideDesk.Models;
using SideDesk.Services;
using SideDesk.UI.Yaml;
using SideDesk.UI.Yaml.Cards;
using SideDesk.UI.Yaml.Nodes;

namespace SideDesk.Controls;

/// <summary>
/// 「好友」卡片的宿主侧（[UI-2] #72 Stage 4e 第十二批）：构建声明式卡片
/// （<c>resources/ui/cards/friend.yaml</c>）+ 宿主自绘节点 <see cref="FriendBoardNode"/>。
///
/// <para><b>混合形态</b>：行视觉与空态占位在节点里；**真实头像的异步下载/解码**（网络与 base64）
/// 与**占位点击**（打开好友选择器）在宿主 —— 节点把每行的头像 <see cref="Border"/> 经 <c>Rows</c>
/// 暴露，宿主在自己的处理器里回填（同打卡徽标、员工状态点的「就地更新暴露的子元素」）。
/// 展示列表的解析也归宿主：取决于面板记录的 Id 顺序与后端缓存（<c>ResolveShownFriends</c>）。</para>
///
/// <para><b>状态只经 <see cref="PanelCardContext"/></b>：本分片不引用宿主的私有状态名，已登记进
/// check-ui-decoupling 规则 [5] 的受检名单。</para>
/// </summary>
public partial class NativeModePanel
{
    private UIElement BuildFriendCard(PanelItem item)
    {
        item.FriendUserIds ??= new List<string>();

        // 缓存为空时触发异步加载（加载完成后重绘；解析见 ResolveShownFriends）
        TriggerFriendListLoad();

        var shown = ResolveShownFriends(item);
        var source = new FriendSource(shown);
        var view = UiCardHost.Build("friend", source, null, out var reason);

        UIElement content;
        if (view == null)
        {
            content = DeclFailedTip("friend", reason);
        }
        else
        {
            var board = (FriendBoardNode)((FrameworkElement)view.Element).Tag;

            // 宿主 Wire：位置对应是节点契约（Rows[i].Avatar ↔ shown[i]）
            for (var i = 0; i < board.Rows.Count && i < shown.Count; i++)
                ApplyFriendAvatarAsync(board.Rows[i].Avatar, shown[i].Avatar);

            // 空态占位：点击打开好友选择器（编辑模式下不响应，与旧实现同点）
            if (board.Placeholder is { } placeholder)
                placeholder.MouseLeftButtonUp += (_, _) =>
                {
                    if (!CardCtx.IsEditMode) ShowFriendPickerDialog(item);
                };

            content = view.Element;
        }

        // 基于 ModuleControl 基础组件包装（直接添加菜单项，保留子菜单）
        var module = CreateModuleControl(Framework.Lang.T("common.friends"), item);

        // 选择好友（从后端好友列表勾选展示，可多选）
        var selectMi = new MenuItem { Header = Framework.Lang.T("nativePanel.selectFriends") };
        selectMi.Click += (_, _) => ShowFriendPickerDialog(item);
        module.AddCustomMenuItem(selectMi);

        // 添加新好友
        var addMi = new MenuItem { Header = Framework.Lang.T("nativePanel.addNewFriend") };
        addMi.Click += (_, _) => ShowAddFriendByCodeDialog();
        module.AddCustomMenuItem(addMi);

        module.SetContent(content);
        return module;
    }
}
