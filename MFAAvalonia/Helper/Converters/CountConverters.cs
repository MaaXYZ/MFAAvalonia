using Avalonia.Data.Converters;

namespace MFAAvalonia.Helper.Converters;

public static class CountConverters
{
    public static readonly IValueConverter IsZero = new FuncValueConverter<int, bool>(value => value == 0);
    public static readonly IValueConverter IsOne = new FuncValueConverter<int, bool>(value => value == 1);
    public static readonly IValueConverter HasItems = new FuncValueConverter<int, bool>(value => value > 0);
    public static readonly IValueConverter HasMultiple = new FuncValueConverter<int, bool>(value => value > 1);
}
