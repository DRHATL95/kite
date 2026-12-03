using System.Globalization;
using Avalonia;
using Avalonia.Data.Converters;

namespace Kite.App.Theming;

/// <summary>A focus ring's corner radius: the button's own plus 4, because the ring sits 4 px out (2 px gap + its 2 px stroke).</summary>
internal sealed class RingRadius : IValueConverter
{
    public static readonly RingRadius Instance = new();

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is CornerRadius c ? new CornerRadius(c.TopLeft + 4, c.TopRight + 4, c.BottomRight + 4, c.BottomLeft + 4) : value;

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}
