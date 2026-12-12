using System;
using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace MuseumSpaceInstaller
{
    public class InverseBooleanConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
            => value is bool b ? !b : value;

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
            => value is bool b ? !b : value;
    }

    public class StringToVisibilityConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
            => string.IsNullOrWhiteSpace(value as string) ? Visibility.Collapsed : Visibility.Visible;

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
            => throw new NotImplementedException();
    }

    /// <summary>Общая часть конвертеров списка шагов: сравнивает текущий шаг с номером шага из параметра.</summary>
    public abstract class StepConverterBase : IValueConverter
    {
        protected static int Compare(object value, object parameter)
        {
            int current = value is int c ? c : 0;
            int step = int.TryParse(parameter?.ToString(), out var s) ? s : 0;
            return step.CompareTo(current); // <0 пройден, 0 текущий, >0 впереди
        }

        public abstract object Convert(object value, Type targetType, object parameter, CultureInfo culture);

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
            => throw new NotImplementedException();
    }

    public class StepOpacityConverter : StepConverterBase
    {
        public override object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            int cmp = Compare(value, parameter);
            return cmp == 0 ? 1.0 : cmp < 0 ? 0.8 : 0.45;
        }
    }

    public class StepWeightConverter : StepConverterBase
    {
        public override object Convert(object value, Type targetType, object parameter, CultureInfo culture)
            => Compare(value, parameter) == 0 ? FontWeights.Bold : FontWeights.Normal;
    }

    public class StepMarkConverter : StepConverterBase
    {
        public override object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            int cmp = Compare(value, parameter);
            return cmp < 0 ? "✓" : cmp == 0 ? "●" : "○";
        }
    }
}