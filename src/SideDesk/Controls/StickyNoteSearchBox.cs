using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using SideDesk.Models;

namespace SideDesk.Controls
{
    /// <summary>
    /// 便签搜索框（#155）：输入框 + 清除按钮，外加一个把命中片段画成高亮的静态方法。
    ///
    /// <para><b>为什么是控件而不是"在列表方法里现搭一遍"</b>：两处便签列表都要它；更重要的是
    /// 它带**状态**（当前关键词、占位文案的显示态），而列表每次刷新都会重建 children——
    /// 状态放在调用方会被重建冲掉（输入一半被清空）。控件自己持状态，刷新只重建列表区。</para>
    ///
    /// <para><b>占位水印</b>：TextBox 没有 Watermark，用"占位文案即 Text + 灰字 + 聚焦清空"实现；
    /// <see cref="Keyword"/> 取值时排除占位文案，调用方不需要知道这一层。</para>
    ///
    /// <para><b>皮肤纪律</b>：颜色/字号一律 SetResourceReference，不写 FindResource 快照与硬编码值
    /// （见 check-theme-coupling.ps1）。</para>
    /// </summary>
    public sealed class StickyNoteSearchBox : Grid
    {
        private readonly TextBox _box;
        private readonly Button _clear;
        private readonly string _placeholder;

        /// <summary>关键词变化（已归一化；清空时传 null，调用方据此恢复全量）。</summary>
        public event Action<string?>? KeywordChanged;

        public StickyNoteSearchBox()
        {
            _placeholder = Framework.Lang.T("sticky.searchPlaceholder");

            ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            _box = new TextBox
            {
                Text = _placeholder,
                VerticalContentAlignment = VerticalAlignment.Center,
                Padding = new Thickness(8, 4, 8, 4),
                BorderThickness = new Thickness(1),
                Margin = new Thickness(0, 0, 6, 0),
            };
            _box.SetResourceReference(FrameworkElement.StyleProperty, "GlobalTextBoxStyle");
            _box.SetResourceReference(Control.ForegroundProperty, "BrushTextMuted");   // 占位态：灰字

            _box.GotFocus += (_, _) =>
            {
                if (_box.Text == _placeholder)
                {
                    _box.Text = "";
                    _box.SetResourceReference(Control.ForegroundProperty, "BrushTextMain");
                }
            };
            _box.LostFocus += (_, _) =>
            {
                if (string.IsNullOrEmpty(_box.Text))
                {
                    _box.Text = _placeholder;
                    _box.SetResourceReference(Control.ForegroundProperty, "BrushTextMuted");
                }
                UpdateClear();
            };
            _box.TextChanged += (_, _) =>
            {
                UpdateClear();
                if (_suppressEvents) return;   // SetKeyword  programmatically 写入：不回调，免调用方重复重建
                KeywordChanged?.Invoke(Keyword);
            };

            SetColumn(_box, 0);
            Children.Add(_box);

            _clear = new Button
            {
                Content = "✕",
                Width = 26,
                Padding = new Thickness(0),
                Visibility = Visibility.Collapsed,
                ToolTip = Framework.Lang.T("sticky.searchClear"),
            };
            _clear.SetResourceReference(FrameworkElement.StyleProperty, "GhostButtonStyle");
            _clear.Click += (_, _) =>
            {
                _box.Text = "";
                _box.SetResourceReference(Control.ForegroundProperty, "BrushTextMuted");
                _box.Text = _placeholder;
                UpdateClear();
                KeywordChanged?.Invoke(null);
            };
            SetColumn(_clear, 1);
            Children.Add(_clear);
        }

        /// <summary>当前关键词（已归一化；空/占位 → null）。</summary>
        public string? Keyword => StickyNoteSearch.Normalize(_box.Text == _placeholder ? "" : _box.Text);

        private bool _suppressEvents;

        /// <summary>
        /// 外部重设关键词（如切页恢复上次搜索）：不触发 <see cref="KeywordChanged"/>，
        /// 免得调用方在自己的重建流程里被回调再重建一次。
        /// </summary>
        public void SetKeyword(string? keyword, bool notify = false)
        {
            _suppressEvents = true;
            try
            {
                if (string.IsNullOrWhiteSpace(keyword))
                {
                    _box.Text = _placeholder;
                    _box.SetResourceReference(Control.ForegroundProperty, "BrushTextMuted");
                }
                else
                {
                    _box.Text = keyword;
                    _box.SetResourceReference(Control.ForegroundProperty, "BrushTextMain");
                }
            }
            finally { _suppressEvents = false; }
            UpdateClear();
            if (notify) KeywordChanged?.Invoke(Keyword);
        }

        private void UpdateClear() => _clear.Visibility = Keyword != null ? Visibility.Visible : Visibility.Collapsed;

        /// <summary>
        /// 把 <paramref name="text"/> 按 <paramref name="keyword"/> 画进 <paramref name="target"/>：
        /// 命中段 = 强调色底 + 反白字，其余原样。无关键词时走普通 Text（保住 emoji 渲染路径）。
        /// </summary>
        public static void ApplyHighlight(TextBlock target, string? text, string? keyword)
        {
            var kw = StickyNoteSearch.Normalize(keyword);
            var src = text ?? "";
            target.Inlines.Clear();
            if (kw == null)
            {
                target.Text = src;
                return;
            }

            foreach (var seg in StickyNoteSearch.Segments(src, kw))
            {
                var run = new Run(seg.Text);
                if (seg.IsHit)
                {
                    run.SetResourceReference(Run.ForegroundProperty, "BrushAccentText");
                    run.SetResourceReference(Run.BackgroundProperty, "BrushAccent");
                    run.FontWeight = FontWeights.SemiBold;
                }
                target.Inlines.Add(run);
            }
        }
    }
}
