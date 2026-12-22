using System;
using Avalonia.Data.Converters;

namespace SukiUI.Converters;

public static class ComboBoxConverters
{
    public static readonly IValueConverter DropdownHeight = new FuncValueConverter<double, double>(height => Math.Max(0, height - 60));
    public static readonly IValueConverter DropdownWidth = new FuncValueConverter<double, double>(width => width * 1.2);
}
