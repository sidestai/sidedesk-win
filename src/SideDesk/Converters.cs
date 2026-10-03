using System;
using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;

namespace SideDesk
{
    public class PercentConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object? parameter, CultureInfo culture)
        {
            double _value = (double)value;

            return string.Format("{0:0}%", _value);
        }

        public object ConvertBack(object value, Type targetType, object? parameter, CultureInfo culture)
        {
            return null!;
        }
    }

    public class BoolInverseConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object? parameter, CultureInfo culture)
        {
            return !(bool)value;
        }

        public object ConvertBack(object value, Type targetType, object? parameter, CultureInfo culture)
        {
            return !(bool)value;
        }
    }

    public class MetricLabelConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object? parameter, CultureInfo culture)
        {
            string _value = (string)value;

            return string.Format("{0}:", _value);
        }

        public object ConvertBack(object value, Type targetType, object? parameter, CultureInfo culture)
        {
            return null!;
        }
    }

    public class FontToSpaceConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object? parameter, CultureInfo culture)
        {
            int _value = (int)value;

            return new Thickness(0, 0, _value * 0.4d, 0);
        }

        public object ConvertBack(object value, Type targetType, object? parameter, CultureInfo culture)
        {
            return null!;
        }
    }

    public class BoolToFontWeightConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object? parameter, CultureInfo culture)
        {
            if (value is bool b && b)
                return FontWeights.Bold;
            return FontWeights.Normal;
        }

        public object ConvertBack(object value, Type targetType, object? parameter, CultureInfo culture)
        {
            return value is FontWeight fw && fw == FontWeights.Bold;
        }
    }

    public class IntToCornerRadiusConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object? parameter, CultureInfo culture)
        {
            if (value is int i)
                return new CornerRadius(i);
            return new CornerRadius(0);
        }

        public object ConvertBack(object value, Type targetType, object? parameter, CultureInfo culture)
        {
            return null!;
        }
    }

    public class IntToThicknessConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object? parameter, CultureInfo culture)
        {
            if (value is int i)
            {
                string? param = parameter as string;
                if (param == "vertical")
                    return new Thickness(0, i, 0, i);
                if (param == "bottom")
                    return new Thickness(0, 0, 0, i);
                if (param == "horizontal")
                    return new Thickness(i, 0, i, 0);
                return new Thickness(i);
            }
            return new Thickness(0);
        }

        public object ConvertBack(object value, Type targetType, object? parameter, CultureInfo culture)
        {
            return null!;
        }
    }

    public class StringToSolidColorBrushConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object? parameter, CultureInfo culture)
        {
            try
            {
                if (value is string hex && !string.IsNullOrEmpty(hex))
                {
                    var color = (Color)ColorConverter.ConvertFromString(hex);
                    return new SolidColorBrush(color);
                }
            }
            catch { }
            return Brushes.Transparent;
        }

        public object ConvertBack(object value, Type targetType, object? parameter, CultureInfo culture)
        {
            return null!;
        }
    }

    /// <summary>语义图标名 → 矢量图标元素（红线 10 / issue #252）：文件类型图标表给语义名，XAML 经它取图。
    /// ConverterParameter 传尺寸（可选，默认 20）。空名返回 null（如树里的占位节点）。</summary>
    public class IconNameToElementConverter : IValueConverter
    {
        public object? Convert(object value, Type targetType, object? parameter, CultureInfo culture)
        {
            if (value is not string name || string.IsNullOrEmpty(name)) return null;
            double size = 20;
            if (parameter is string p && double.TryParse(p, NumberStyles.Float, CultureInfo.InvariantCulture, out var s)) size = s;
            return SideDesk.Controls.UiIcons.Create(name, size);
        }

        public object ConvertBack(object value, Type targetType, object? parameter, CultureInfo culture) => null!;
    }
}
