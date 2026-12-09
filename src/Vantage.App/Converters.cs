using System.Globalization;
using System.Windows.Data;
using Wpf.Ui.Controls;

namespace Vantage.App;

public sealed class InverseBooleanConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        => value is bool b && !b;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => value is bool b && !b;
}

/// <summary>Visible when the bound flag is false — the mirror of BooleanToVisibilityConverter.</summary>
public sealed class InverseBooleanToVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        => value is bool b && b ? System.Windows.Visibility.Collapsed : System.Windows.Visibility.Visible;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

public sealed class StringToSymbolConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        => value is string s && Enum.TryParse<SymbolRegular>(s, out var symbol) ? symbol : SymbolRegular.Desktop24;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

/// <summary>"  ·  text" for a non-empty string, "" otherwise — for a part that trails another on one line.</summary>
public sealed class SeparatorPrefixConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        => value is string { Length: > 0 } s ? "  ·  " + s : "";

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

/// <summary>Null for an empty string, so an empty tooltip doesn't pop up as a blank box.</summary>
public sealed class EmptyToNullConverter : IValueConverter
{
    public object? Convert(object value, Type targetType, object parameter, CultureInfo culture)
        => value is string { Length: > 0 } s ? s : null;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

/// <summary>
/// Mouse wheel over a brightness slider: 5% a notch, the way the Windows flyout and Twinkle
/// Tray do it. Handled so the page doesn't scroll at the same time.
/// </summary>
public static class BrightnessWheel
{
    public static void Handle(object sender, System.Windows.Input.MouseWheelEventArgs e)
    {
        if (sender is not System.Windows.Controls.Slider slider)
            return;
        var step = e.Delta > 0 ? 5 : -5;
        slider.Value = Math.Clamp(Math.Round((slider.Value + step) / 5) * 5, slider.Minimum, slider.Maximum);
        e.Handled = true;
    }
}
