using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace SideDesk.UI.Yaml;

/// <summary>
/// **图片节点**（#657 批 2）：把一张图摆进卡片（截图、生成的图、附件预览）。
///
/// <para><b>v1 只接本地文件路径</b>（<c>{path}</c> 给绝对路径，槽位名 <c>file</c>）：不接 URL —— 让卡片声明去取网络
/// 会把宿主变成任意远端的取图器，踩 ADR-0028 的出口白名单那条线。要远程图请让**数据源**先落盘
/// 再把路径给卡片（取图的出口策略归数据源那一侧管）。</para>
///
/// <para>加载失败**不静默**：退化成一行为弱化提示（与 <c>PluginHostNode</c> 的三条失败分支同款），
/// 否则用户看到的是一块什么都没有的空白。</para>
///
/// <para><b>解码纪律</b>：限宽解码（<c>decodeWidth</c>），避免一张大图把内存吃穿
/// —— 与轮播节点同一条理由。</para>
/// </summary>
public static partial class UiRenderer
{
    private static UIElement RenderImage(UiNode node, Ctx ctx, string source, string here)
    {
        var img = new Image { Stretch = StretchFor(Prop(node, "stretch")) };
        img.Height = Num(StructuralProp(node, "height", here), double.NaN);
        var decodeWidth = (int)Num(StructuralProp(node, "decodeWidth", here), 0);

        var tip = new TextBlock { Text = Framework.Lang.T("market.imageLoadFailed"), Opacity = 0.6, TextWrapping = TextWrapping.Wrap };
        UiTokens.SetBrush(tip, TextBlock.ForegroundProperty, "text.muted");

        var host = new Grid();
        host.Children.Add(img);
        host.Children.Add(tip);
        tip.Visibility = Visibility.Collapsed;

        ApplyValueSlot(node, "file", ctx, here, v =>
        {
            try
            {
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.UriSource = new Uri(v, UriKind.Absolute);
                bmp.CacheOption = BitmapCacheOption.OnLoad;      // 读完即放手，不占文件锁
                if (decodeWidth > 0) bmp.DecodePixelWidth = decodeWidth;
                bmp.EndInit();
                img.Source = bmp;
                img.Visibility = Visibility.Visible;
                tip.Visibility = Visibility.Collapsed;
            }
            catch (Exception ex)
            {
                Log($"{here} 图片加载失败：{ex.Message}");
                img.Source = null;
                img.Visibility = Visibility.Collapsed;
                tip.Visibility = Visibility.Visible;
            }
        });

        ApplyCommon(host, node, ctx, here);
        return host;
    }

    private static Stretch StretchFor(string spec) => spec switch
    {
        "Fill" => Stretch.Fill,
        "UniformToFill" => Stretch.UniformToFill,
        "None" => Stretch.None,
        _ => Stretch.Uniform,
    };
}
