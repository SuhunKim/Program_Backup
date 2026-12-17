using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace PC_Backup2;

/// <summary>true → Visible. ConverterParameter "Invert" 는 반대로, "Hidden" 은 Collapsed 대신 Hidden 을 쓴다.</summary>
public sealed class BoolToVisibilityConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var flag = value is bool boolean && boolean;
        var text = parameter as string ?? string.Empty;
        if (text.Contains("Invert")) flag = !flag;
        return flag ? Visibility.Visible : text.Contains("Hidden") ? Visibility.Hidden : Visibility.Collapsed;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

public sealed class InverseBoolConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => !(value is bool flag && flag);
    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => !(value is bool flag && flag);
}

/// <summary>값이 null 이거나 빈 문자열이면 Collapsed. "Invert" 면 반대.</summary>
public sealed class NullToVisibilityConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var has = value is not null && !(value is string text && text.Length == 0);
        if (parameter as string == "Invert") has = !has;
        return has ? Visibility.Visible : Visibility.Collapsed;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>개수가 0 이면 Visible(빈 상태 안내용). "Invert" 면 개수가 있을 때 Visible.</summary>
public sealed class CountToVisibilityConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var count = value is int number ? number : 0;
        var visible = parameter as string == "Invert" ? count > 0 : count == 0;
        return visible ? Visibility.Visible : Visibility.Collapsed;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>열거형/문자열 값이 ConverterParameter 와 같으면 true (RadioButton 바인딩용). ConvertBack 은 true 일 때만 값을 돌려준다.</summary>
public sealed class EqualsConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        string.Equals(value?.ToString(), parameter?.ToString(), StringComparison.Ordinal);

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is not true || parameter is null) return Binding.DoNothing;
        return targetType.IsEnum ? Enum.Parse(targetType, parameter.ToString()!) : parameter.ToString()!;
    }
}

public sealed class BytesToTextConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is long bytes ? (bytes < 0 ? "-" : ByteFormat.Format(bytes)) : "-";

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}
