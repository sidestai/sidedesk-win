using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using Newtonsoft.Json;

namespace SideDesk.Services
{
    /// <summary>
    /// JSON 自定义主题管理器。
    /// 扫描 resources/themes/*.json，把其中定义的颜色解析并覆盖到应用程序级资源字典，
    /// 从而在保留 XAML 主题底座（DarkTheme/LightTheme）的前提下实现"一套 JSON = 一套自定义主题"。
    /// 覆盖采用"根级资源键覆盖 + 记录已覆盖键"的方式：根级键优先于合并字典，清除时按键移除即可还原。
    /// </summary>
    public static class ThemeManager
    {
        #region JSON 主题模型

        public class JsonTheme
        {
            [JsonProperty("name")] public string Name { get; set; } = "";
            [JsonProperty("version")] public int Version { get; set; } = 1;
            [JsonProperty("color")] public JsonThemeColor Color { get; set; } = new();
            [JsonProperty("font")] public JsonThemeFont Font { get; set; } = new();
            [JsonProperty("layout")] public JsonThemeLayout Layout { get; set; } = new();

            /// <summary>来源文件名（不含扩展名），用于持久化标识</summary>
            [JsonIgnore] public string FileName { get; set; } = "";
        }

        public class JsonThemeColor
        {
            [JsonProperty("background")] public string Background { get; set; } = "";
            [JsonProperty("backgroundOpacity")] public double BackgroundOpacity { get; set; } = 1.0;
            [JsonProperty("textPrimary")] public string TextPrimary { get; set; } = "";
            [JsonProperty("textAlert")] public string TextAlert { get; set; } = "";
            [JsonProperty("groupBackground")] public string GroupBackground { get; set; } = "";
            [JsonProperty("accent")] public string Accent { get; set; } = "";
            [JsonProperty("accentBookmark")] public string AccentBookmark { get; set; } = "";
            [JsonProperty("accentAITool")] public string AccentAITool { get; set; } = "";
            [JsonProperty("accentBrowser")] public string AccentBrowser { get; set; } = "";
            [JsonProperty("accentProgram")] public string AccentProgram { get; set; } = "";
            [JsonProperty("accentCounter")] public string AccentCounter { get; set; } = "";
            [JsonProperty("accentTaskbar")] public string AccentTaskbar { get; set; } = "";
            [JsonProperty("separator")] public string Separator { get; set; } = "";
        }

        public class JsonThemeFont
        {
            [JsonProperty("family")] public string Family { get; set; } = "";
            [JsonProperty("size")] public double Size { get; set; } = 14;
            [JsonProperty("bold")] public bool Bold { get; set; } = false;
        }

        public class JsonThemeLayout
        {
            [JsonProperty("cornerRadius")] public int CornerRadius { get; set; } = 8;
            [JsonProperty("buttonPadding")] public int ButtonPadding { get; set; } = 8;
            [JsonProperty("groupSpacing")] public int GroupSpacing { get; set; } = 5;
            [JsonProperty("itemSpacing")] public int ItemSpacing { get; set; } = 2;
            [JsonProperty("sidebarPadding")] public int SidebarPadding { get; set; } = 5;
        }

        #endregion

        /// <summary>主题目录（输出目录下的 resources/themes）</summary>
        public static string ThemesDir => Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "resources", "themes");

        /// <summary>记录当前被 JSON 主题覆盖过的资源键，清除时按键还原</summary>
        private static readonly List<object> _overriddenKeys = new();

        /// <summary>当前已应用的 JSON 主题（null 表示使用默认 XAML 主题）</summary>
        public static JsonTheme? Current { get; private set; }

        /// <summary>
        /// 当前 JSON 自定义主题的 AppSettings 颜色桥值（背景/正文/分组底，不透明 #RRGGBB）；无自定义主题时为 null。
        /// 旧绑定（底部工具栏/状态栏/分组边框/正文样式类）只认 AppSettings 颜色桥，JSON 主题生效时若不同步，
        /// 这些底色会停留基础深浅色，与主题文字笔刷形成反色错配（浅底+白字=看不见）。
        /// </summary>
        public static (string BG, string Font, string GroupBG)? SettingsColorBridge
        {
            get
            {
                var t = Current;
                if (t == null) return null;
                var bg = ParseColor(t.Color.Background) ?? (Color)ColorConverter.ConvertFromString("#FF161616");
                var text = ParseColor(t.Color.TextPrimary) ?? (Color)ColorConverter.ConvertFromString("#FFFFFFFF");
                var groupBG = ParseColor(t.Color.GroupBackground)
                              ?? Blend(bg, Colors.White, Luminance(bg) > 0.5 ? 0.70 : 0.08);
                return (ToHex(bg), ToHex(text), ToHex(groupBG));
            }
        }

        /// <summary>颜色转不透明 #RRGGBB 字符串（AppSettings 颜色桥只接受不透明 hex）</summary>
        private static string ToHex(Color c) => $"#{c.R:X2}{c.G:X2}{c.B:X2}";

        #region 加载

        /// <summary>扫描主题目录，解析全部合法 JSON 主题（按名称排序）</summary>
        public static List<JsonTheme> LoadThemes()
        {
            var list = new List<JsonTheme>();
            try
            {
                if (!Directory.Exists(ThemesDir)) return list;
                foreach (var file in Directory.GetFiles(ThemesDir, "*.json"))
                {
                    var theme = TryParse(file);
                    if (theme != null) list.Add(theme);
                }
            }
            catch (Exception ex)
            {
                Framework.RuntimeLog.Debug($"[ThemeManager] failed to scan themes directory: {ex.Message}");
            }
            return list.OrderBy(t => t.Name, StringComparer.OrdinalIgnoreCase).ToList();
        }

        /// <summary>按主题名查找（不区分大小写）</summary>
        public static JsonTheme? GetThemeByName(string? name)
        {
            if (string.IsNullOrWhiteSpace(name)) return null;
            return LoadThemes().FirstOrDefault(t =>
                string.Equals(t.Name, name, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(t.FileName, name, StringComparison.OrdinalIgnoreCase));
        }

        private static JsonTheme? TryParse(string file)
        {
            try
            {
                var json = File.ReadAllText(file);
                var theme = JsonConvert.DeserializeObject<JsonTheme>(json);
                if (theme == null || string.IsNullOrWhiteSpace(theme.Name)) return null;
                theme.FileName = Path.GetFileNameWithoutExtension(file);
                return theme;
            }
            catch (Exception ex)
            {
                Framework.RuntimeLog.Debug($"[ThemeManager] failed to parse theme {Path.GetFileName(file)}: {ex.Message}");
                return null;
            }
        }

        #endregion

        #region 应用 / 清除

        /// <summary>
        /// 应用一个 JSON 主题：把其颜色派生出的全套资源键覆盖到应用程序级资源。
        /// 不会触发 ThemeChanged，调用方负责在应用后刷新 UI。
        /// </summary>
        public static void ApplyTheme(JsonTheme theme)
        {
            ClearOverrides(); // 先清掉上一套覆盖，避免残留

            var res = Application.Current.Resources;
            var c = theme.Color;

            var bg = ParseColor(c.Background) ?? (Color)ColorConverter.ConvertFromString("#FF161616");
            var text = ParseColor(c.TextPrimary) ?? (Color)ColorConverter.ConvertFromString("#FFFFFFFF");
            var accent = ParseColor(c.Accent) ?? (Color)ColorConverter.ConvertFromString("#FF3B82F6");
            var groupBG = ParseColor(c.GroupBackground);
            var sep = ParseColor(c.Separator);

            bool isLight = Luminance(bg) > 0.5;
            var white = Colors.White;
            var black = Colors.Black;

            // —— 派生次要颜色 ——
            var border = sep ?? Blend(bg, text, 0.15);
            var textSec = Blend(text, bg, 0.35);
            var textMuted = Blend(text, bg, 0.60);
            var inputBG = Blend(bg, white, isLight ? 0.70 : 0.08);
            var dialogBG = Blend(bg, white, isLight ? 0.50 : 0.04);
            var secondaryBtnBG = groupBG ?? inputBG;

            // —— 基础 Color 键 ——
            Set(res, "ColorBG", bg);
            Set(res, "ColorBorder", border);
            Set(res, "ColorAccent", accent);
            Set(res, "ColorTextMain", text);
            Set(res, "ColorTextSec", textSec);
            Set(res, "ColorTextMuted", textMuted);
            Set(res, "ColorInputBG", inputBG);

            // —— 主笔刷 ——
            Set(res, "BrushBG", Brush(bg));
            Set(res, "BrushBorder", Brush(border));
            Set(res, "BrushAccent", Brush(accent));
            Set(res, "BrushTextMain", Brush(text));
            Set(res, "BrushTextSec", Brush(textSec));
            Set(res, "BrushTextMuted", Brush(textMuted));
            Set(res, "BrushInputBG", Brush(inputBG));

            // —— 按钮 ——
            Set(res, "BrushAccentText", Brush(Luminance(accent) > 0.6 ? black : white));
            Set(res, "BrushItemButtonText", Brush(isLight ? black : white));
            Set(res, "BrushTagSelectedText", Brush(isLight ? accent : white));
            Set(res, "BrushSecondaryBtnBG", Brush(secondaryBtnBG));
            Set(res, "BrushSecondaryBtnBorder", Brush(border));
            Set(res, "BrushSecondaryBtnText", Brush(textSec));

            // —— 列表 ——
            Set(res, "BrushListViewItemMouseOver", Brush(WithAlpha(isLight ? black : white, isLight ? 0.05 : 0.08)));
            Set(res, "BrushListViewItemHeaderBG", Brush(secondaryBtnBG));
            Set(res, "BrushListViewItemSelectedBG", Brush(WithAlpha(accent, 0.20)));
            Set(res, "BrushListViewItemSelectedBorder", Brush(WithAlpha(accent, 0.40)));

            // —— 对话框 / 右键菜单 / 分隔线 ——
            Set(res, "BrushDialogBG", Brush(dialogBG));
            Set(res, "BrushContextMenuBG", Brush(WithAlpha(dialogBG, 0.95)));
            Set(res, "BrushContextMenuBorder", Brush(WithAlpha(isLight ? black : white, 0.15)));
            Set(res, "BrushSeparator", Brush(WithAlpha(sep ?? border, 0.50)));
            Set(res, "BrushMenuItemHighlightBG", Brush(WithAlpha(isLight ? black : white, isLight ? 0.06 : 0.15)));
            Set(res, "BrushMenuItemGestureText", Brush(WithAlpha(isLight ? black : white, 0.50)));
            Set(res, "BrushMenuItemDisabledText", Brush(WithAlpha(isLight ? black : white, 0.25)));

            // —— v2 样式层（issue #46）：字体/圆角随主题切换 ——
            // 版本门控：v1 主题（历史 10 套）只声明颜色，外观零变化；v2 主题启用 font/layout 应用。
            // 依据：真实 Codex 应用的样式令牌（reCodex/ui-harvest 采集自 Chromium 151 CSS）——
            // 中性灰 + hairline 边框 + 14px 基准 + 6px 圆角；现有主题的 font/layout 此前是"死字段"。
            if (theme.Version < 2)
                _themeFontFactor = 1.0; // v1：主题不碰字体，但文本缩放/档位管线仍需生效（issue #48）
            if (theme.Version >= 2)
            {
                var family = string.IsNullOrWhiteSpace(theme.Font.Family) ? "Microsoft YaHei UI" : theme.Font.Family;
                Set(res, "FontFamilyMain", new System.Windows.Media.FontFamily(family));

                // 字号：主题因子进管线（× 系统文本缩放 × 尺寸档位，issue #48）
                _themeFontFactor = theme.Font.Size > 0 ? theme.Font.Size / 13.0 : 1.0;
                ApplyFontScale();

                // 圆角四档派生：主题 cornerRadius 视作 Medium，上下各推一档
                var radii = DeriveRadii(theme.Layout.CornerRadius);
                Set(res, "CornerRadiusSmall", new CornerRadius(radii.Small));
                Set(res, "CornerRadiusMedium", new CornerRadius(radii.Medium));
                Set(res, "CornerRadiusLarge", new CornerRadius(radii.Large));
                Set(res, "CornerRadiusXLarge", new CornerRadius(radii.XLarge));
            }

            Current = theme;
            App.SyncSettingsColorBridge(); // 设置颜色桥跟随自定义主题（底部工具栏/状态栏/分组边框等旧绑定）
            Framework.RuntimeLog.Info("Theme", $"应用主题 {theme.Name} v{theme.Version}");

            // 通知 App 同步标题栏明暗（自定义主题背景可能与默认深浅模式不一致）
            App.SetCustomThemeLightOverride(isLight);

            // 驱动各面板/窗口重绘以应用新颜色
            App.RaiseThemeChanged();
        }

        /// <summary>清除 JSON 主题覆盖，还原为纯 XAML 主题（DarkTheme/LightTheme）</summary>
        public static void ClearTheme()
        {
            ClearOverrides();
            _themeFontFactor = 1.0;
            ApplyFontScale(); // 主题清掉后，系统文本缩放/尺寸档位继续生效（issue #48）
            Current = null;
            App.SetCustomThemeLightOverride(null);
            App.SyncSettingsColorBridge(); // 设置颜色桥还原为基础深浅调色板
            App.RaiseThemeChanged();
        }

        /// <summary>根据持久化的主题名恢复应用（启动时调用）。返回是否成功应用。</summary>
        public static bool RestoreFromName(string? name)
        {
            var theme = GetThemeByName(name);
            if (theme == null) return false;
            ApplyTheme(theme);
            return true;
        }

        // ==================== issue #48：环境适应层（文本缩放/尺寸档位/高对比度） ====================

        private static double _themeFontFactor = 1.0; // v2 主题 font.size/13；v1/无主题 = 1.0
        private static double _tierScale = 1.0;       // 侧栏停靠宽度档位（L2）

        /// <summary>字号合并管线：base × 主题因子 × 系统文本缩放 × 尺寸档位。任何一项变化后重调。</summary>
        internal static void ApplyFontScale()
        {
            var res = Application.Current?.Resources;
            if (res == null) return; // 单测/无 UI 环境
            double f = _themeFontFactor * Framework.SystemPreferences.TextScale * _tierScale;
            foreach (var (key, baseSize) in BaseFontSizes)
                Set(res, key, Math.Round(baseSize * f, 1));
        }

        /// <summary>尺寸档位缩放（纯函数，单测用）：停靠宽度 DIP 决定密度档——
        /// &lt;90 紧凑(0.92) / 90-159 标准(1.0，历史默认外观) / ≥160 宽松(1.08)。
        /// 借鉴 Codex 容器查询（按容器宽度而非视口自适应）；档位取"停靠静息宽度"而非悬浮瞬态，避免悬停时抖动</summary>
        internal static double ComputeTierScale(int restingWidthDip)
            => restingWidthDip == 0 ? 1.0 : restingWidthDip < 90 ? 0.92 : restingWidthDip < 160 ? 1.0 : 1.08;

        /// <summary>按当前停靠侧设置宽度更新档位（启动与布局重建后调用；值未变则免动）</summary>
        public static void UpdateTierFromSettings()
        {
            try
            {
                var s = (Application.Current as App)?.AppSettings;
                if (s == null) return;
                int width = s.Layout == LayoutMode.Right ? s.RightPanelWidth : s.LeftPanelWidth;
                double scale = ComputeTierScale(width);
                if (Math.Abs(scale - _tierScale) < 0.001) return;
                _tierScale = scale;
                ApplyFontScale();
                Framework.RuntimeLog.Info("Theme", $"尺寸档位: 停靠宽度={width} → 缩放={scale}");
            }
            catch (Exception ex) { Framework.RuntimeLog.Debug("Theme", $"档位更新失败: {ex.Message}"); }
        }

        /// <summary>
        /// 高对比度适配（issue #48）：系统 Contrast theme 开启时用 SystemColors 覆盖可见色键，
        /// 保证在任意主题下可读（Codex 对应物 = @media (forced-colors:active) ×16）。
        /// 关闭高对比度时由调用方重新应用普通主题。
        /// </summary>
        public static void ApplyHighContrast()
        {
            var res = Application.Current?.Resources;
            if (res == null) return;
            var bg = System.Windows.SystemColors.WindowColor;
            var fg = System.Windows.SystemColors.WindowTextColor;
            var accent = System.Windows.SystemColors.HighlightColor;
            var accentText = System.Windows.SystemColors.HighlightTextColor;
            var border = System.Windows.SystemColors.ActiveBorderColor;
            var input = System.Windows.SystemColors.ControlColor;

            Set(res, "ColorBG", bg); Set(res, "BrushBG", Brush(bg));
            Set(res, "BrushDialogBG", Brush(bg));
            Set(res, "BrushContextMenuBG", Brush(System.Windows.SystemColors.MenuColor));
            Set(res, "BrushContextMenuBorder", Brush(border));
            Set(res, "ColorTextMain", fg); Set(res, "BrushTextMain", Brush(fg));
            Set(res, "ColorTextSec", fg); Set(res, "BrushTextSec", Brush(fg));
            Set(res, "ColorTextMuted", fg); Set(res, "BrushTextMuted", Brush(fg));
            Set(res, "ColorAccent", accent); Set(res, "BrushAccent", Brush(accent));
            Set(res, "BrushAccentText", Brush(accentText));
            Set(res, "ColorBorder", border); Set(res, "BrushBorder", Brush(border));
            Set(res, "BrushSeparator", Brush(border));
            Set(res, "ColorInputBG", input); Set(res, "BrushInputBG", Brush(input));
            Set(res, "BrushListViewItemMouseOver", Brush(System.Windows.SystemColors.HighlightColor));
            Set(res, "BrushListViewItemSelectedBG", Brush(accent));
            Set(res, "BrushListViewItemSelectedBorder", Brush(accent));
            Set(res, "BrushMenuItemHighlightBG", Brush(accent));
            Current = null; // 高对比度接管：不保留 JSON 主题状态（关闭后由调用方恢复）
            Framework.RuntimeLog.Info("Theme", "高对比度适配已应用（SystemColors 覆盖）");
            App.RaiseThemeChanged(); // 窗口背景是快照式 SolidColorBrush（非 DynamicResource），须驱动重绘
        }

        private static void ClearOverrides()
        {
            var res = Application.Current.Resources;
            foreach (var key in _overriddenKeys)
                res.Remove(key);
            _overriddenKeys.Clear();
        }

        private static void Set(ResourceDictionary res, string key, object value)
        {
            res[key] = value;
            _overriddenKeys.Add(key);
        }

        private static SolidColorBrush Brush(Color c)
        {
            var b = new SolidColorBrush(c);
            b.Freeze();
            return b;
        }

        #endregion

        #region 颜色工具

        /// <summary>解析 #RGB / #RRGGBB / #AARRGGBB，失败返回 null</summary>
        public static Color? ParseColor(string? hex)
        {
            if (string.IsNullOrWhiteSpace(hex)) return null;
            try
            {
                var h = hex.Trim().TrimStart('#');
                return h.Length switch
                {
                    3 => Color.FromRgb(
                        (byte)(Convert.ToByte(h[..1] + h[..1], 16)),
                        (byte)(Convert.ToByte(h[1..2] + h[1..2], 16)),
                        (byte)(Convert.ToByte(h[2..3] + h[2..3], 16))),
                    6 => Color.FromRgb(
                        Convert.ToByte(h[..2], 16),
                        Convert.ToByte(h[2..4], 16),
                        Convert.ToByte(h[4..6], 16)),
                    8 => Color.FromArgb(
                        Convert.ToByte(h[..2], 16),
                        Convert.ToByte(h[2..4], 16),
                        Convert.ToByte(h[4..6], 16),
                        Convert.ToByte(h[6..8], 16)),
                    _ => null
                };
            }
            catch
            {
                return null;
            }
        }

        /// <summary>相对亮度（0~1），用于判断背景深浅</summary>
        public static double Luminance(Color c)
        {
            double R(double v) { v /= 255.0; return v <= 0.03928 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4); }
            return 0.2126 * R(c.R) + 0.7152 * R(c.G) + 0.0722 * R(c.B);
        }

        /// <summary>把颜色 a 向颜色 b 线性混合，t 为 b 的占比（0~1）</summary>
        public static Color Blend(Color a, Color b, double t)
        {
            t = Math.Clamp(t, 0, 1);
            return Color.FromArgb(
                (byte)(a.A + (b.A - a.A) * t),
                (byte)(a.R + (b.R - a.R) * t),
                (byte)(a.G + (b.G - a.G) * t),
                (byte)(a.B + (b.B - a.B) * t));
        }

        /// <summary>设置颜色透明度（alpha 0~1），保留原 RGB</summary>
        public static Color WithAlpha(Color c, double alpha)
        {
            return Color.FromArgb((byte)(Math.Clamp(alpha, 0, 1) * 255), c.R, c.G, c.B);
        }

        #endregion

        /// <summary>字号阶梯基表（与 Typography.xaml 的 11 个键一致；v2 主题按 font.size 等比缩放）</summary>
        internal static readonly (string Key, double BaseSize)[] BaseFontSizes =
        {
            ("FontSizeTiny", 10), ("FontSizeSmall", 11), ("FontSizeSmallPlus", 12),
            ("FontSizeNormal", 13), ("FontSizeNormalPlus", 14), ("FontSizeLarge", 15),
            ("FontSizeLargePlus", 16), ("FontSizeSubtitle", 18), ("FontSizeTitle", 20),
            ("FontSizeHeader", 24), ("FontSizeHero", 32),
        };

        /// <summary>v2 圆角派生（纯函数，单测用）：主题 cornerRadius 为 Medium，上下各推一档</summary>
        internal static (double Small, double Medium, double Large, double XLarge) DeriveRadii(double cornerRadius)
        {
            double r = Math.Max(0, cornerRadius);
            return (Math.Max(0, r - 2), r, r + 2, r + 4);
        }
    }

    /// <summary>
    /// C# 侧圆角令牌读取（issue #46）：动态创建的控件圆角随主题 v2 缩放；
    /// 取不到资源（无 Application/未加载主题）时回落传入的字面量，行为与改造前一致。
    /// </summary>
    internal static class ThemeTokens
    {
        /// <summary>按字面量档位取圆角：≤5→Small、6/8/10→Medium/Large/XLarge，其余原样返回</summary>
        public static CornerRadius Radius(double literal)
        {
            var key = literal switch
            {
                <= 5 => "CornerRadiusSmall",
                6 => "CornerRadiusMedium",
                8 => "CornerRadiusLarge",
                10 => "CornerRadiusXLarge",
                _ => null,
            };
            if (key == null) return new CornerRadius(literal);
            try
            {
                if (System.Windows.Application.Current?.Resources[key] is CornerRadius cr) return cr;
            }
            catch { /* 无 Application（单测/设计器）回落字面量 */ }
            return new CornerRadius(literal);
        }

        /// <summary>按字面量档位取字号：10/11/12/13/14/15/16/18/20/24/32→对应 Typography 键，其余原样返回</summary>
        public static double FontSize(double literal)
        {
            var key = literal switch
            {
                10 => "FontSizeTiny",
                11 => "FontSizeSmall",
                12 => "FontSizeSmallPlus",
                13 => "FontSizeNormal",
                14 => "FontSizeNormalPlus",
                15 => "FontSizeLarge",
                16 => "FontSizeLargePlus",
                18 => "FontSizeSubtitle",
                20 => "FontSizeTitle",
                24 => "FontSizeHeader",
                32 => "FontSizeHero",
                _ => null,
            };
            if (key == null) return literal;
            try
            {
                if (System.Windows.Application.Current?.Resources[key] is double d) return d;
            }
            catch { /* 无 Application（单测/设计器）回落字面量 */ }
            return literal;
        }
    }
}
