using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SideDesk.Models;
using Xunit;

namespace SideDesk.Tests;

/// <summary>
/// windows.json 冻结夹具（issue #136 闸门 3）：迁移前先冻结一份窗口配置，
/// 加载后断言**零字段丢失**。
/// <para>
/// 为什么是"冻结"而不是"按模型生成"：生成出来的夹具永远覆盖全部字段，等于没有守卫。
/// 冻结之后，将来给 <see cref="PanelItem"/> 加字段而夹具没跟着补，<c>覆盖全部字段</c>
/// 这一例就会红 —— 那正是要的效果：新增字段必须被显式看见一次。
/// </para>
/// 三条断言各自盯一类回归：
/// ① 字段覆盖（加字段没补夹具）；② 往返不丢字段也不改值（序列化契约漂移）；
/// ③ 面板类型齐全（迁移动的是 PanelType 分派，漏一个类型就是一张卡静默消失）。
/// </summary>
public class WindowsFrozenFixtureTests
{
    /// <summary>受检类型：夹具必须逐字段覆盖它们的所有可读写属性</summary>
    private static readonly Type[] GuardedTypes =
    {
        typeof(WindowConfigManager), typeof(WindowConfig), typeof(DockWindowState), typeof(PanelItem),
        typeof(TimerItem), typeof(CountdownItem), typeof(TodoItem), typeof(SignalLightItem),
        typeof(SignalLightCondition), typeof(PomodoroSettings), typeof(CheckInItem),
        typeof(FileAreaItem), typeof(ClipboardSavedItem), typeof(DataDashboardItem), typeof(QuickItem),
        typeof(LiveShotRegion),
    };

    private static string FixturePath =>
        Path.Combine(AppContext.BaseDirectory, "fixtures", "windows-frozen.json");

    private static string ReadFixture()
    {
        Assert.True(File.Exists(FixturePath), $"冻结夹具缺失：{FixturePath}");
        return File.ReadAllText(FixturePath);
    }

    private static IEnumerable<string> SerializedProperties(Type t) =>
        t.GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(p => p.CanRead && p.CanWrite)
            .Where(p => p.GetCustomAttribute<JsonIgnoreAttribute>() == null)
            .Select(p => p.Name);

    /// <summary>收集整棵 JSON 树里出现过的所有属性名</summary>
    private static HashSet<string> CollectKeys(JToken token)
    {
        var keys = new HashSet<string>(StringComparer.Ordinal);
        void Walk(JToken node)
        {
            switch (node)
            {
                case JObject obj:
                    foreach (var p in obj.Properties())
                    {
                        keys.Add(p.Name);
                        Walk(p.Value);
                    }
                    break;
                case JArray arr:
                    foreach (var item in arr) Walk(item);
                    break;
            }
        }
        Walk(token);
        return keys;
    }

    /// <summary>摊平成 路径 → 叶子值，用于逐个字段比对</summary>
    private static Dictionary<string, JToken> Flatten(JToken token, string prefix = "")
    {
        var map = new Dictionary<string, JToken>(StringComparer.Ordinal);
        void Walk(JToken node, string path)
        {
            switch (node)
            {
                case JObject obj:
                    foreach (var p in obj.Properties()) Walk(p.Value, path + "." + p.Name);
                    break;
                case JArray arr:
                    for (int i = 0; i < arr.Count; i++) Walk(arr[i], $"{path}[{i}]");
                    break;
                default:
                    map[path] = node;
                    break;
            }
        }
        Walk(token, prefix);
        return map;
    }

    [Fact]
    public void 夹具存在且能反序列化成窗口配置()
    {
        var mgr = JsonConvert.DeserializeObject<WindowConfigManager>(ReadFixture());

        Assert.NotNull(mgr);
        Assert.Single(mgr!.Windows);
        Assert.NotEmpty(mgr.Windows[0].Panels);
    }

    [Fact]
    public void 冻结夹具_覆盖受检类型的全部字段()
    {
        var keys = CollectKeys(JToken.Parse(ReadFixture()));

        foreach (var type in GuardedTypes)
        {
            var missing = SerializedProperties(type).Where(p => !keys.Contains(p)).ToList();
            Assert.True(missing.Count == 0,
                $"{type.Name} 有字段未进冻结夹具：{string.Join("、", missing)}" +
                " —— 给模型加了字段就要补夹具，否则这个闸门形同虚设");
        }
    }

    [Fact]
    // 注：这条曾经挂 RequiresWindows。它其实只是 JSON 往返（不碰 Windows 语义），
    // 在打过补丁的 Wine 上实测连跑 3 轮全绿，故摘掉 trait 恢复覆盖。
    public void 冻结夹具_往返不丢字段也不改值()
    {
        var json = ReadFixture();
        var raw = Flatten(JToken.Parse(json));
        var round = Flatten(JToken.Parse(JsonConvert.SerializeObject(
            JsonConvert.DeserializeObject<WindowConfigManager>(json))));

        var lost = raw.Keys.Where(k => !round.ContainsKey(k)).ToList();
        Assert.True(lost.Count == 0,
            $"往返后字段消失：{string.Join("、", lost.Take(10))}（共 {lost.Count} 处）");

        var changed = raw.Keys
            .Where(k => !JToken.DeepEquals(raw[k], round[k]))
            .ToList();
        Assert.True(changed.Count == 0,
            $"往返后值被改写：{string.Join("、", changed.Take(10))}（共 {changed.Count} 处）");
    }

    [Fact]
    public void 冻结夹具_覆盖全部面板类型()
    {
        var json = ReadFixture();
        var mgr = JsonConvert.DeserializeObject<WindowConfigManager>(json);
        var declared = Enum.GetValues<PanelType>().ToHashSet();

        // 面板递归统计：分组面板的子面板也要算进来（迁移时子面板同样走分派）
        var seen = new HashSet<PanelType>();
        void Walk(IEnumerable<PanelItem> panels)
        {
            foreach (var p in panels)
            {
                seen.Add(p.Type);
                if (p.ChildPanels != null) Walk(p.ChildPanels);
            }
        }
        foreach (var w in mgr!.Windows) Walk(w.Panels);

        var missing = declared.Where(t => !seen.Contains(t)).ToList();
        Assert.True(missing.Count == 0,
            $"冻结夹具缺少面板类型：{string.Join("、", missing)} —— 少一个类型就少一处迁移回归保护");
    }
}
