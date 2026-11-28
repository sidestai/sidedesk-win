using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Controls;
using SideDesk.Models;
using SideDesk.Services.Modules;
using SideDesk.UI;
using Xunit;

namespace SideDesk.Tests;

/// <summary>
/// #732 的最后一环：<c>ModuleUiCardBuilder.BuildPicker</c> 是否真的把 card 形态模块列进菜单。
///
/// <para>前面两段已被测试钉住——先是「字符串 → Manifest → HasMount(Card)」（ModuleCardMountTests），
/// 再是「文件系统 → Scan → HasMount(Card)」（ModuleCatalogScanTests）。这条补最后一段：
/// 真正调用那个产出右键菜单的函数，看它的 Items 里有没有该模块。</para>
///
/// <para>需要 STA：<see cref="ContextMenu"/> 是 DispatcherObject，在 MTA 线程上构造会抛。</para>
/// </summary>
public class ModulePickerTests : IDisposable
{
    private readonly string _root;

    public ModulePickerTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "sidedesk-732-picker-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
        ModuleCatalog.DirOverride = _root;
    }

    public void Dispose()
    {
        ModuleCatalog.DirOverride = null;
        try { Directory.Delete(_root, recursive: true); } catch { }
    }

    private void WriteModule(string dirName, string json)
    {
        var d = Path.Combine(_root, dirName);
        Directory.CreateDirectory(d);
        File.WriteAllText(Path.Combine(d, "module.json"), json);
    }

    /// <summary>在 STA 线程上跑一段代码（ContextMenu 要求）。</summary>
    private static T OnSta<T>(Func<T> fn)
    {
        T result = default!;
        Exception? error = null;
        var t = new Thread(() =>
        {
            try { result = fn(); }
            catch (Exception ex) { error = ex; }
        });
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        t.Join(TimeSpan.FromSeconds(30));
        if (error != null) throw error;
        return result;
    }

    private const string VcodeManifest = """
    {
      "id": "vcode",
      "name": "Vcode",
      "entry": "vcode.exe",
      "mounts": ["card"],
      "apiVersion": 1
    }
    """;

    [Fact]
    public void BuildPicker_声明card的模块应出现在菜单里()
    {
        WriteModule("vcode", VcodeManifest);

        var headers = OnSta(() =>
        {
            var menu = ModuleUiCardBuilder.BuildPicker(new PanelItem(), () => { }, () => { });
            return menu.Items.OfType<MenuItem>().Select(mi => mi.Header?.ToString() ?? "").ToList();
        });

        Assert.Contains("Vcode", headers);
    }

    [Fact]
    public void BuildPicker_无card模块时给空态提示而非空菜单()
    {
        WriteModule("bg", """{"id":"bg","name":"BG","entry":"bg.exe","mounts":["background"]}""");

        var headers = OnSta(() =>
        {
            var menu = ModuleUiCardBuilder.BuildPicker(new PanelItem(), () => { }, () => { });
            return menu.Items.OfType<MenuItem>().Select(mi => mi.Header?.ToString() ?? "").ToList();
        });

        Assert.Single(headers);
        Assert.DoesNotContain("BG", headers);
    }

    [Fact]
    public void BuildPicker_一个模块都没装时给目录空提示()
    {
        var headers = OnSta(() =>
        {
            var menu = ModuleUiCardBuilder.BuildPicker(new PanelItem(), () => { }, () => { });
            return menu.Items.OfType<MenuItem>().Select(mi => mi.Header?.ToString() ?? "").ToList();
        });

        Assert.Single(headers);
    }
}
