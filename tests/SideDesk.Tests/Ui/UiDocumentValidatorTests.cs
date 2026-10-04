using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;
using SideDesk.UI.Yaml;
using Xunit;

namespace SideDesk.Tests.Ui
{
    /// <summary>
    /// 卡片声明的**结构级**校验（ADR-0017 §6「权威道」）。
    ///
    /// <para>与快道（<c>tools/check-ui-yaml.ps1</c>）互补：快道是 PowerShell 词法扫描、**不解析 YAML**，
    /// 所以「属性是否属于**该节点**」「根对象未知键」「容器/叶子的 children 义务」这些它做不到。
    /// 这里逐条钉住 —— 每一类都有一条**会变红**的用例。</para>
    ///
    /// <para>下半部分是**漂移锁**，锁的是 ADR-0017 那句"注册表是唯一判据源"：
    /// token 表引用的资源键必须真实存在于主题，且落在某条换肤/字号管线上 ——
    /// 否则取色会静默拿到 null（不跟随主题），而**没有任何门禁看得见**。</para>
    /// </summary>
    public class UiDocumentValidatorTests
    {
        private static readonly UiRegistries Reg =
            UiRegistries.Load(Path.Combine(AppContext.BaseDirectory, "resources", "ui"));

        /// <summary>一份合法声明 —— 所有"会变红"的用例都从它改一处得来，保证差异只有一个变量</summary>
        private const string Valid = """
schema: sideui/v1
id: system-monitor
title: "@nativePanel.systemInfo"
category: data
card:
  resizable: true
body:
  type: Stack
  props:
    spacing: 6
    orientation: vertical
  children:
    - type: Section
      props:
        label: "@nativePanel.usageStatistics"
      children:
        - type: Meter
          bind:
            value: "{stats.cpu}"
            max: "{stats.cpuMax}"
          props:
            color: accent
        - type: Text
          props:
            text: "{stats.cpuText}"
            color: text.muted
            size: small
            wrap: true
""";

        private static IReadOnlyList<string> Validate(string yaml) => UiDocumentValidator.Validate(yaml, Reg, "fixture");

        // ---------- 基线：合法声明必须通过 ----------

        [Fact]
        public void 合法声明_无错误()
        {
            var errs = Validate(Valid);
            Assert.True(errs.Count == 0, "合法声明被判错：\n" + string.Join("\n", errs));
        }

        // ---------- 快道做不到的那几类（每一类都必须变红）----------

        [Fact]
        public void 根对象未知键_报错()
        {
            var errs = Validate(Valid + "\nunknownRootKey: 1\n");
            Assert.Contains(errs, e => e.Contains("根对象的未知键") && e.Contains("unknownRootKey"));
        }

        [Fact]
        public void 属性不属于该节点_报错()
        {
            // 'label' 是 Section 的属性，Text 没有 —— **词法扫描分不出这一层**，正是权威道的价值
            var errs = Validate(Valid.Replace("            size: small", "            label: \"@common.x\""));
            Assert.Contains(errs, e => e.Contains("Text") && e.Contains("不支持属性 'label'"));
        }

        [Fact]
        public void 叶子节点带children_报错()
        {
            var errs = Validate(Valid.Replace("            wrap: true", "            wrap: true\n          children:\n            - type: Text"));
            Assert.Contains(errs, e => e.Contains("叶子节点") && e.Contains("不接受 children"));
        }

        [Fact]
        public void 容器节点缺children_报错()
        {
            var errs = Validate("""
schema: sideui/v1
title: "@common.x"
body:
  type: Stack
  props:
    spacing: 6
""");
            Assert.Contains(errs, e => e.Contains("容器节点") && e.Contains("缺少 children"));
        }

        [Fact]
        public void Repeat缺repeat_报错()
        {
            // Repeat 在 P1 实现渲染器时被移回 planned（它要集合绑定 + 子作用域，P1 两张卡都不需要），
            // P2 补上实现后又移回已实现集合。这条钉的是注册表 requires 的**义务检查**：
            // 声明了 Repeat 却不说从哪展开，必须报错而不是渲染成空。
            var errs = Validate("""
schema: sideui/v1
title: "@common.x"
body:
  type: Repeat
  children:
    - type: Text
      props:
        text: "{item.label}"
""");
            Assert.Contains(errs, e => e.Contains("必须声明 repeat"));
        }

        [Fact]
        public void 注册表_节点集合必须与渲染器实现逐字相等()
        {
            // ADR-0017 §6 点名的"节点注册表与代码工厂的漂移锁"。
            // 两个方向都会坏：注册了没实现的（YAML 通过校验但渲染时抛）与实现了没注册的
            // （渲染器支持，但没有任何 YAML 能用它 —— 死代码）。
            var registered = Reg.Nodes.Keys.OrderBy(x => x, StringComparer.Ordinal).ToArray();
            var rendered = UiRenderer.RenderableTypes.OrderBy(x => x, StringComparer.Ordinal).ToArray();
            Assert.Equal(registered, rendered);
        }

        [Fact]
        public void 条件里出现比较运算_报错()
        {
            // ADR-0017 §1：只允许布尔路径；出现运算就等于给 YAML 开了一门语言的口子
            var errs = Validate(Valid.Replace("    orientation: vertical", "    orientation: vertical\n  if: \"{stats.cpu > 80}\""));
            Assert.Contains(errs, e => e.Contains("比较/运算"));
        }

        [Fact]
        public void 布尔路径_合法()
        {
            var errs = Validate(Valid.Replace("    orientation: vertical", "    orientation: vertical\n  if: \"{stats.hasData}\""));
            Assert.DoesNotContain(errs, e => e.Contains("if"));
        }

        [Fact]
        public void schema版本不认识_报错且不静默降级()
        {
            var errs = Validate(Valid.Replace("schema: sideui/v1", "schema: sideui/v2"));
            Assert.Contains(errs, e => e.Contains("不认识的 schema"));
        }

        [Fact]
        public void 未知节点类型_报错()
        {
            var errs = Validate(Valid.Replace("  type: Stack", "  type: Wizard"));
            Assert.Contains(errs, e => e.Contains("未知节点类型 'Wizard'"));
        }

        // ---------- 值契约 ----------

        [Fact]
        public void 文本槽位写裸字面量_报错()
        {
            var errs = Validate(Valid.Replace("text: \"{stats.cpuText}\"", "text: \"cpu usage\""));
            Assert.Contains(errs, e => e.Contains("必须是 '@key' 或 '{path}'"));
        }

        [Fact]
        public void 颜色走非token值_报错()
        {
            var errs = Validate(Valid.Replace("color: accent", "color: red"));
            Assert.Contains(errs, e => e.Contains("不是 brush 语义名"));
        }

        [Fact]
        public void hex颜色_报错()
        {
            var errs = Validate(Valid.Replace("color: accent", "color: \"#FF0000\""));
            Assert.Contains(errs, e => e.Contains("颜色字面量"));
        }

        [Fact]
        public void bind到不可绑定的属性_报错()
        {
            // Meter 只声明 value/max 可绑定，height 是 props
            var errs = Validate(Valid.Replace("            max: \"{stats.cpuMax}\"", "            height: \"{stats.h}\""));
            Assert.Contains(errs, e => e.Contains("不可绑定"));
        }

        [Fact]
        public void 收集文案键_供词典校验()
        {
            var keys = UiDocumentValidator.CollectTextKeys(Valid);
            Assert.Contains("nativePanel.systemInfo", keys);
            Assert.Contains("nativePanel.usageStatistics", keys);
            Assert.DoesNotContain("stats.cpu", keys);      // 绑定不是键
        }

        // ---------- 漂移锁三：文案键 → 13 部词典 ----------
        //
        // 这是 P0 之前**唯一没有任何门禁看得见**的洞：快道的 G1 只查 `@key` 的**形态**，
        // 而 `@nativePanel.cpu`（词典里并不存在这个键）形态完全合法 —— 一路绿到运行期，
        // 用户看到的是原始键名或空白。**本文件最初的 fixture 用的就是这个不存在的键**，
        // 恰好证明了这条检查有牙齿。

        /// <summary>
        /// 语义键全集的判据源：<c>tools/i18n/keymap.json</c> 的**值**去重。
        ///
        /// <para><b>为什么比一次就等于"存在于全部 13 部词典"</b>：<c>check-i18n.ps1</c> 的
        /// <c>[1/5]</c> 断言每部词典的键集合**等于** refSet（= keymap 的值去重），多一个或少一个都
        /// ERROR。所以 13 部词典之间是**同一个集合**，这里只需比一次。
        /// <b>该前提若被改动（比如词典被允许各有差异），本测试要同步改</b>，否则会静默失去覆盖。</para>
        ///
        /// <para>注意键的形态：YAML 直接写 <c>@语义键</c>，**不经过 <c>keymap</c> 的"中文原文 → 键"
        /// 映射**（那是 .cs/.xaml 调用点的路径）。所以这里比的是 <b>Values</b>，不是 Keys。</para>
        /// </summary>
        private static readonly Lazy<HashSet<string>> DictKeys = new(() =>
        {
            var km = JObject.Parse(File.ReadAllText(
                Path.Combine(RepoRoot(), "tools", "i18n", "keymap.json")));
            return km.Properties().Select(p => (string?)p.Value ?? "").ToHashSet(StringComparer.Ordinal);
        });

        private static IReadOnlyList<string> MissingDictKeys(string yaml) =>
            UiDocumentValidator.CollectTextKeys(yaml).Where(k => !DictKeys.Value.Contains(k)).ToList();

        [Fact]
        public void 文案键_收集结果必须精确匹配()
        {
            // 先钉住收集器本身。否则下面的"⊆ 词典"会在收集器**静默返回空集**时永远为真 ——
            // 本项目踩过这个坑（Tuning 读不到嵌套 section，27 处调用全死，门禁无感）。
            Assert.Equal(
                new[] { "nativePanel.systemInfo", "nativePanel.usageStatistics" },
                UiDocumentValidator.CollectTextKeys(Valid).ToArray());
        }

        [Fact]
        public void 文案键_必须存在于词典()
        {
            var missing = MissingDictKeys(Valid);
            Assert.True(missing.Count == 0,
                "这些文案键在词典里不存在（快道只看形态，看不见这个）：" + string.Join(", ", missing));
        }

        [Fact]
        public void 文案键_拼错必须被抓到()
        {
            // 阳性对照：把 systemInfo 误拼成 systmInfo，形态完全合法
            var missing = MissingDictKeys(Valid.Replace("@nativePanel.systemInfo", "@nativePanel.systmInfo"));
            Assert.Equal(new[] { "nativePanel.systmInfo" }, missing.ToArray());
        }

        [Fact]
        public void 文案键_仓库里每份YAML声明都必须过词典()
        {
            // 扫描面**刻意与快道对齐**（已核对 tools/check-ui-yaml.ps1:94-105）：
            //   ① 同一组根目录 src/SideDesk/resources/ui 与 plugins
            //   ② 同样吃 *.yaml **与 *.yml** —— 只扫 .yaml 会让 card.yml 从权威道漏过去，
            //      而快道仍会查它，两条道对同一份文件给出"一个查一个不查"的分裂结论
            //   ③ 同样排除 bin / obj / node_modules
            // **今天的覆盖是诚实的有限覆盖**：P0 仓库里 0 份生产 YAML（只有 fixture），
            // 所以此刻真正被验的是下面并入的 fixture；P1 第一张卡落盘时本测试自动开始覆盖真卡片 ——
            // 这正是把它写在这里而不是"等 P1 再写"的理由。
            var scanned = new List<string>();
            var keys = new SortedSet<string>(StringComparer.Ordinal);
            string[] skip = { $"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}",
                              $"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}",
                              $"{Path.DirectorySeparatorChar}node_modules{Path.DirectorySeparatorChar}" };

            foreach (var dir in new[] { "src/SideDesk/resources/ui", "plugins" })
            {
                var full = Path.Combine(RepoRoot(), dir.Replace('/', Path.DirectorySeparatorChar));
                if (!Directory.Exists(full)) continue;
                foreach (var f in Directory.EnumerateFiles(full, "*", SearchOption.AllDirectories))
                {
                    var ext = Path.GetExtension(f);
                    if (ext != ".yaml" && ext != ".yml") continue;
                    if (skip.Any(s => f.Contains(s))) continue;
                    scanned.Add(f.Substring(RepoRoot().Length + 1));
                    keys.UnionWith(UiDocumentValidator.CollectTextKeys(File.ReadAllText(f)));
                }
            }

            keys.UnionWith(UiDocumentValidator.CollectTextKeys(Valid));   // fixture 并入，保证今天不为空转

            var missing = keys.Where(k => !DictKeys.Value.Contains(k)).ToList();
            Assert.True(missing.Count == 0,
                $"扫描 {scanned.Count} 份 YAML + fixture，以下文案键在词典里不存在：{string.Join(", ", missing)}");
        }

        // ---------- 版面词汇的取值契约（P2 加）----------

        // ⚠️ 这几条**必须挂在确实声明了该属性的节点上**（Valid 里的 Text 有 margin/align）。
        // 第一版挂在 Meter 上 —— 它的 props 只有 color/height，于是报的是"不支持属性"，
        // 而那两条"合法取值通过"更糟：断言只查"不含边距"四字，压根没走到边距校验，**在空转**。
        [Theory]
        [InlineData("0,0,0,8")]
        [InlineData("2")]
        [InlineData("{stats.margin}")]
        public void 边距_合法取值通过(string margin)
        {
            var errs = Validate(Valid.Replace("            size: small", $"            size: small\n            margin: \"{margin}\""));
            Assert.DoesNotContain(errs, e => e.Contains("边距") || e.Contains("不支持属性"));
        }

        [Theory]
        [InlineData("0,0,0")]
        [InlineData("a,b,c,d")]
        public void 边距_非法取值报错(string margin)
        {
            var errs = Validate(Valid.Replace("            size: small", $"            size: small\n            margin: \"{margin}\""));
            Assert.Contains(errs, e => e.Contains("边距"));
        }

        private static string GridYaml(string spec) => """
schema: sideui/v1
title: "@common.add"
body:
  type: Grid
  props:
    columns: "SPEC"
  children:
    - type: Text
      props:
        text: "@common.add"
""".Replace("SPEC", spec);

        [Theory]
        [InlineData("7")]
        [InlineData("52,auto,*")]
        public void 列宽_合法取值通过(string spec)
            => Assert.DoesNotContain(Validate(GridYaml(spec)), e => e.Contains("列宽"));

        [Theory]
        [InlineData("52,foo,*")]
        [InlineData("52,,*")]
        public void 列宽_非法取值报错(string spec)
            => Assert.Contains(Validate(GridYaml(spec)), e => e.Contains("列宽"));

        [Fact]
        public void 对齐_非法取值报错()
        {
            var errs = Validate(Valid.Replace("            size: small", "            size: small\n            align: middle"));
            Assert.Contains(errs, e => e.Contains("水平对齐"));
        }

        [Fact]
        public void Box可以没有子元素_纯色块与占位格()
        {
            // Box 是**子元素可选**的容器：月度热力图的格子和它的占位格都是"没有子元素的纯色块"。
            // 所以它不该套用 Stack/Grid/Repeat 那种"容器必须有 children"的义务。
            var errs = Validate("""
schema: sideui/v1
title: "@common.add"
body:
  type: Box
  props:
    width: 26
    height: 26
    radius: small
    color: accent
""");
            Assert.DoesNotContain(errs, e => e.Contains("缺少 children"));
        }

        // ================= 漂移锁 =================

        // ---------- 锁一：注册表内部自洽 ----------

        private static JObject NodesJson() => JObject.Parse(
            File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "resources", "ui", "nodes.v1.json")));

        private static string KindOf(JToken prop) =>
            prop is JObject o ? (string?)o["kind"] ?? "" : (string?)prop ?? "";

        [Fact]
        public void 注册表_属性kind均已声明()
        {
            var declared = ((JObject)NodesJson()["propKinds"]!).Properties()
                .Select(p => p.Name).Where(n => !n.StartsWith("_")).ToHashSet(StringComparer.Ordinal);

            foreach (var node in (JObject)NodesJson()["nodes"]!)
                foreach (var prop in (JObject)node.Value!["props"]!)
                    Assert.True(declared.Contains(KindOf(prop.Value!)),
                        $"节点 {node.Key} 的属性 {prop.Key} 用了未声明的 kind '{KindOf(prop.Value!)}'");
        }

        [Fact]
        public void 注册表_planned里的节点此刻不可用()
        {
            var planned = ((JArray)NodesJson()["reserved"]!["planned"]!)
                .Select(v => (string?)v ?? "").ToList();
            // 四个 planned 节点已于 #238 全部兑现，planned 现为空 —— 保留下面那条不变式即可
            // 列在 planned 里的**不得**同时可用 —— 否则"注册表说支持、实现还没有"
            foreach (var p in planned)
                Assert.False(Reg.Nodes.ContainsKey(p), $"'{p}' 同时出现在 planned 与可用节点里");
        }

        [Fact]
        public void 注册表_bindable的kind也必须已声明()
        {
            // nodes.v1.json 里 bindable 是 { 名: kind }（如 Meter 的 value/max 是 number），
            // 但 UiRegistries 只取名字、把 kind 丢了 —— 于是**没有代码在读它**，写错也不会响。
            // 这条把它接上：bindable 的 kind 与 props 的 kind 受同一张白名单约束。
            var declared = ((JObject)NodesJson()["propKinds"]!).Properties()
                .Select(p => p.Name).Where(n => !n.StartsWith("_")).ToHashSet(StringComparer.Ordinal);

            foreach (var node in (JObject)NodesJson()["nodes"]!)
                foreach (var b in (JObject?)node.Value!["bindable"] ?? new JObject())
                    Assert.True(declared.Contains((string?)b.Value ?? ""),
                        $"节点 {node.Key} 的 bindable.{b.Key} 用了未声明的 kind '{(string?)b.Value}'");
        }

        // ---------- 锁二：token 表的资源键必须真实存在，且落在某条管线上 ----------

        /// <summary>tokens.v1.json 的 (段落, 语义名, 资源键)</summary>
        private static IReadOnlyList<(string Section, string Name, string Key)> TokenEntries()
        {
            var root = JObject.Parse(File.ReadAllText(
                Path.Combine(AppContext.BaseDirectory, "resources", "ui", "tokens.v1.json")));
            return new[] { "brush", "color", "font", "radius", "constant", "other" }
                .SelectMany(sec => ((JObject)root[sec]!).Properties()
                    .Select(p => (sec, p.Name, (string?)p.Value ?? "")))
                .ToList();
        }

        private static string RepoRoot()
        {
            var d = AppContext.BaseDirectory;
            while (d != null && !File.Exists(Path.Combine(d, "SideDesk.slnx")))
                d = Directory.GetParent(d)?.FullName;
            // 找不到仓库根**不能静默跳过** —— 那会让漂移锁变成永远绿
            Assert.NotNull(d);
            return d!;
        }

        /// <summary>
        /// 判据是**扫描写入点**，不是我手挑文件 —— 这条一开始就差点写错：
        /// radius 的四个键在 <c>Themes/Styles.xaml</c> 而**不在** DarkTheme.xaml；
        /// <c>UiAnimDuration</c> 由 <c>Framework/Motion.cs</c> 按"减弱动态效果"偏好写入，与 ThemeManager 无关。
        /// 手挑文件会对这两处**假红**。
        /// </summary>
        private static (HashSet<string> Design, HashSet<string> Runtime) KeySources()
        {
            // ① 设计期默认值：Themes/*.xaml 的 x:Key
            var design = Directory.EnumerateFiles(Path.Combine(RepoRoot(), "src", "SideDesk", "Themes"), "*.xaml")
                .SelectMany(f => Regex.Matches(File.ReadAllText(f), "x:Key=\"([A-Za-z0-9_]+)\"")
                    .Select(m => m.Groups[1].Value))
                .ToHashSet(StringComparer.Ordinal);

            // ② 运行期：资源字典的写入点（换肤 / 字号档位 / 动态效果偏好）
            var runtime = new HashSet<string>(StringComparer.Ordinal);
            var appDir = Path.Combine(RepoRoot(), "src", "SideDesk");
            foreach (var f in Directory.EnumerateFiles(appDir, "*.cs", SearchOption.AllDirectories))
            {
                if (f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") ||
                    f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"))
                    continue;
                var src = File.ReadAllText(f);
                foreach (Match m in Regex.Matches(src, @"Set\(res,\s*""([A-Za-z0-9_]+)"""))
                    runtime.Add(m.Groups[1].Value);
                foreach (Match m in Regex.Matches(src, @"res\[""([A-Za-z0-9_]+)""\]\s*="))
                    runtime.Add(m.Groups[1].Value);
            }

            // 字号是批量赋值的（键在数据表里，不在赋值语句上）
            var tm = File.ReadAllText(Path.Combine(appDir, "Services", "ThemeManager.cs"));
            var fontTable = Regex.Match(tm, @"BaseFontSizes\s*=\s*\{(?<b>.*?)\};", RegexOptions.Singleline);
            Assert.True(fontTable.Success, "在 ThemeManager.cs 里找不到 BaseFontSizes 表 —— 漂移锁的判据已失效，必须更新本测试");
            foreach (Match m in Regex.Matches(fontTable.Groups["b"].Value, @"""([A-Za-z0-9_]+)"""))
                runtime.Add(m.Groups[1].Value);

            return (design, runtime);
        }

        [Fact]
        public void token表的每个资源键_都真实存在()
        {
            var (design, runtime) = KeySources();
            var orphans = TokenEntries()
                .Where(e => !design.Contains(e.Key) && !runtime.Contains(e.Key)).ToList();

            Assert.True(orphans.Count == 0,
                "tokens.v1.json 引用了主题里不存在的资源键（取色会静默拿到 null、不跟随主题）：\n" +
                string.Join("\n", orphans.Select(o => $"  {o.Section}.{o.Name} → {o.Key}")));
        }

        [Fact]
        public void token表的每个资源键_都落在某条运行期管线上()
        {
            // 只存在于 XAML 默认值、没有任何代码覆盖它的键，换主题/换档位/开"减弱动态效果"时**不会变** ——
            // 那是最难发现的一类主题 bug：深色下看着对，切浅色才露。这里把它变成红灯。
            //
            // **constant 段例外**：那一段的语义就是"随包常量，刻意不随主题变"，
            // 要求它有运行期写入点等于要求它跟随主题 —— 与它的定义相反。
            // 它的正确性由下面那条**专门的**锁来管（必须放在与主题无关的样式表里）。
            var (_, runtime) = KeySources();
            var stuck = TokenEntries().Where(e => e.Section != "constant" && !runtime.Contains(e.Key)).ToList();

            Assert.True(stuck.Count == 0,
                "以下 token 的资源键没有运行期写入点，不会跟随换肤/档位/无障碍设置变化：\n" +
                string.Join("\n", stuck.Select(o => $"  {o.Section}.{o.Name} → {o.Key}")));
        }

        [Fact]
        public void constant段的键_必须放在与主题无关的样式表里()
        {
            // constant 是"刻意不随主题变"的随包常量（如活跃度色阶）。放进 DarkTheme.xaml 的话，
            // 浅色主题下就没人定义它 —— 那是一个只在切主题时才露的 bug。
            // 所以它必须落在**与主题无关**的样式表（Styles.xaml / Controls.xaml）里。
            var entries = TokenEntries().Where(e => e.Section == "constant").ToList();
            Assert.NotEmpty(entries);   // 空的话这条会变成永远绿

            foreach (var sheet in new[] { "Styles.xaml", "Controls.xaml" })
            {
                var xaml = File.ReadAllText(Path.Combine(RepoRoot(), "src", "SideDesk", "Themes", sheet));
                var defined = Regex.Matches(xaml, "x:Key=\"([A-Za-z0-9_]+)\"")
                                   .Select(m => m.Groups[1].Value).ToHashSet(StringComparer.Ordinal);
                entries.RemoveAll(e => defined.Contains(e.Key));
            }
            Assert.True(entries.Count == 0,
                "以下常量没有出现在与主题无关的样式表里（Styles.xaml / Controls.xaml）：\n" +
                string.Join("\n", entries.Select(o => $"  {o.Section}.{o.Name} → {o.Key}")));
        }

        [Fact]
        public void constant段的语义名_必须被颜色槽位接受()
        {
            // 渲染器与校验器两侧都得认它（IsToken 与 ResourceKey 的回落规则必须一致），
            // 否则会出现"校验过了但渲染时查不到键"。
            Assert.True(Reg.IsToken("brush", "activity.level2"));
            Assert.False(Reg.IsToken("font", "activity.level2"));   // 常量是颜色，不该出现在字号槽位
            Assert.Equal("BrushActivityLevel2", Reg.ResourceKey("brush", "activity.level2"));
        }

        [Fact]
        public void token语义名_命名形态一致()
        {
            // 快道按**字面值**在 JSON 里查表、权威道按 kind 查表，两条道唯一的共同前提是"语义名形态统一"。
            // 钉住它，否则将来冒出 `text-muted` 这种名字时，两边会对同一个值给出不同判决。
            var rx = new Regex(@"^[a-z][A-Za-z0-9]*(\.[A-Za-z][A-Za-z0-9]*)*$", RegexOptions.Compiled);
            var bad = TokenEntries().Where(e => !rx.IsMatch(e.Name)).ToList();
            Assert.True(bad.Count == 0,
                "语义名不合规范（小写字母起头、点分）：\n" + string.Join("\n", bad.Select(o => $"  {o.Section}.{o.Name}")));
        }

        [Fact]
        public void 同名属性在各节点下的kind一致()
        {
            // 快道把"属性名 → token 类别"建成**全局**表（一个属性名一个类别），权威道按节点查。
            // 两者等价的前提是：同名属性在任何节点下 kind 相同。若哪天 Meter.height 是 number
            // 而 Box.height 是 sizeToken，快道会按后写入的那个判 —— 静默给出错误结论。
            var seen = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var node in (JObject)NodesJson()["nodes"]!)
                foreach (var prop in (JObject)node.Value!["props"]!)
                {
                    var kind = KindOf(prop.Value!);
                    if (seen.TryGetValue(prop.Key, out var prev))
                        Assert.True(prev == kind,
                            $"属性 '{prop.Key}' 在 {node.Key} 下是 '{kind}'，在别处是 '{prev}' —— 快道的全局表只能二选一，需改为按节点判定");
                    else
                        seen[prop.Key] = kind;
                }
        }
    }
}
